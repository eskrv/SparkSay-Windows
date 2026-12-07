using NAudio.Wave;
using System.Threading.Channels;
namespace SparkSay;

internal sealed class Recording
{
    // 512 blocks of 80 ms hold about 41 s: more than the 30 s a model is given to load.
    private readonly Channel<float[]> audio = Channel.CreateBounded<float[]>(new BoundedChannelOptions(512)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait
    });
    private const long MaximumSamples = 15L * 60 * 16000;
    private readonly CancellationTokenSource decodeCancel = new();
    private bool batchModel;
    private readonly TaskCompletionSource<bool> stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly WaveInEvent microphone = new() { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 80 };
    private Task<string>? worker;
    private Exception? captureError;
    // Set when the microphone itself failed (unplugged, say). What was captured until then is still recognised.
    private Exception? deviceError;
    private volatile bool deviceLost;
    internal bool DeviceLost => deviceLost;
    private int stopRequested, disposed;
    private float latestLevel;
    internal float LatestLevel => Volatile.Read(ref latestLevel);
    private long lastVoiceAt = Environment.TickCount64;
    internal long QuietMilliseconds => Math.Max(0, Environment.TickCount64 - Interlocked.Read(ref lastVoiceAt));
    private long capturedSamples;
    internal TimeSpan CapturedDuration => TimeSpan.FromSeconds(Interlocked.Read(ref capturedSamples) / 16000.0);
    internal event Action? Failed;
    internal async Task StartAsync(string language, string modelId, Action<string, string, string, float> preview)
    {
        batchModel = AdditionalModels.Find(modelId) != null;
        worker = Task.Run(async () =>
        {
            var spec = AdditionalModels.Find(modelId);
            if (spec != null)
            {
                using var batch = new BatchRecognizer(spec, language);
                started.TrySetResult(true);
                await foreach (var samples in audio.Reader.ReadAllAsync())
                {
                    try
                    {
                        batch.Push(samples);
                        preview("", "", "", Energy(samples));
                    }
                    finally
                    {
                        Array.Clear(samples);
                    }
                }
                ThrowUnlessDeviceLost();
                return await batch.FinishAsync(decodeCancel.Token);
            }
            var loadTime = System.Diagnostics.Stopwatch.StartNew();
            using var asr = new TinyAsr(language);
            DeliveryLog.Write($"perf:model-ready-ms={loadTime.ElapsedMilliseconds}");
            long blocks = 0, decodeTicks = 0, longestTicks = 0;
            string? detected = null;
            started.TrySetResult(true);
            await foreach (var samples in audio.Reader.ReadAllAsync())
            {
                try
                {
                    var tick = System.Diagnostics.Stopwatch.GetTimestamp();
                    asr.Push(samples);
                    if (asr.Transcript.DetectedLanguage is { } lang && lang != detected)
                    {
                        detected = lang;
                        DeliveryLog.Write("recognition:language=" + lang);
                    }
                    long cost = System.Diagnostics.Stopwatch.GetTimestamp() - tick;
                    blocks++;
                    decodeTicks += cost;
                    longestTicks = Math.Max(longestTicks, cost);
                    preview(asr.Transcript.Preview, string.Join(" ", asr.Transcript.Stable), asr.Transcript.Final, Energy(samples));
                }
                finally
                {
                    Array.Clear(samples);
                }
            }
            ThrowUnlessDeviceLost();
            var finalTime = System.Diagnostics.Stopwatch.StartNew();
            var result = asr.Finish();
            if (asr.Transcript.DetectedLanguage is { } finalLang && finalLang != detected)
                DeliveryLog.Write("recognition:language=" + finalLang);
            DeliveryLog.Write($"perf:decode-blocks={blocks} mean-ms={decodeTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(1, blocks):F1} max-ms={longestTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F1} finish-ms={finalTime.ElapsedMilliseconds}");
            return result;
        });
        _ = worker.ContinueWith(t =>
        {
            if (!t.IsFaulted)
                return;
            started.TrySetException(t.Exception!.InnerExceptions);
            audio.Writer.TryComplete();
            RequestStop();
            DrainQueuedAudio();
            Failed?.Invoke();
        }, TaskScheduler.Default);
        microphone.DataAvailable += (_, e) =>
        {
            // Buffers flushed by a stop request still carry the end of the last word,
            // so they are kept. Nothing is accepted beyond the 15-minute limit.
            if (Interlocked.Read(ref capturedSamples) >= MaximumSamples)
                return;
            // A block that would cross the limit is cut at it: a recognizer rejects anything longer.
            var samples = new float[(int)Math.Min(e.BytesRecorded / 2, MaximumSamples - Interlocked.Read(ref capturedSamples))];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
            float level = Energy(samples);
            Volatile.Write(ref latestLevel, level);
            if (level >= 0.012f)
                Interlocked.Exchange(ref lastVoiceAt, Environment.TickCount64);
            if (samples.Length > 0 && audio.Writer.TryWrite(samples))
            {
                Interlocked.Add(ref capturedSamples, samples.Length);
                if (Interlocked.Read(ref capturedSamples) >= MaximumSamples)
                    RequestStop();
            }
            // A full queue is an error only while recording; after a stop the queue is simply closed.
            else if (samples.Length > 0)
            {
                Array.Clear(samples);
                if (Volatile.Read(ref stopRequested) == 0)
                {
                    captureError = new InvalidOperationException("Буфер аудио переполнен");
                    RequestStop();
                }
            }
        };
        microphone.RecordingStopped += (_, e) =>
        {
            if (e.Exception != null && captureError == null)
                deviceError = e.Exception;
            captureError ??= e.Exception;
            audio.Writer.TryComplete();
            stopped.TrySetResult(true);
            Failed?.Invoke();
        };
        try
        {
            microphone.StartRecording();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch
        {
            RequestStop();
            audio.Writer.TryComplete();
            DisposeMic();
            if (worker != null)
                try
                {
                    await worker.WaitAsync(TimeSpan.FromSeconds(3));
                }
                catch { }
            throw;
        }
    }
    // A queue overflow lost audio in the middle, so it fails. A lost microphone only ended
    // the recording early: the audio captured before it is recognised and the caller told.
    private void ThrowUnlessDeviceLost()
    {
        if (captureError == null)
            return;
        if (!ReferenceEquals(captureError, deviceError) || Interlocked.Read(ref capturedSamples) == 0)
            throw new InvalidOperationException("Ошибка записи", captureError);
        deviceLost = true;
    }
    private static float Energy(float[] samples)
    {
        if (samples.Length == 0)
            return 0;
        float total = 0;
        foreach (var sample in samples)
            total += sample * sample;
        return MathF.Sqrt(total / samples.Length);
    }
    internal void RequestStop()
    {
        if (Interlocked.Exchange(ref stopRequested, 1) != 0)
            return;
        try
        {
            if (!stopped.Task.IsCompleted)
                microphone.StopRecording();
        }
        catch (Exception ex)
        {
            captureError ??= ex;
            audio.Writer.TryComplete();
            stopped.TrySetResult(true);
        }
    }
    internal async Task<string> StopAsync()
    {
        try
        {
            RequestStop();
            try
            {
                await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch (TimeoutException ex)
            {
                captureError ??= ex;
                audio.Writer.TryComplete();
            }
            if (worker == null)
                return "";
            // A batch model decodes only now, so its limit grows with the recording.
            var limit = batchModel ? BatchRecognizer.FinishLimit(CapturedDuration) : TimeSpan.FromMinutes(2);
            try
            {
                return await worker.WaitAsync(limit);
            }
            catch (TimeoutException)
            {
                decodeCancel.Cancel();
                throw new TimeoutException("Распознавание не уложилось в отведённое время и остановлено.");
            }
        }
        finally
        {
            DisposeMic();
            if (worker?.IsCompleted != false)
                DrainQueuedAudio();
        }
    }
    private void DrainQueuedAudio()
    {
        while (audio.Reader.TryRead(out var samples))
            Array.Clear(samples);
    }
    private void DisposeMic()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
            microphone.Dispose();
    }
}
