using System.Diagnostics;
using System.Threading.Channels;
namespace SparkSay;

// Records one dictation and recognises it. The microphone opens at once and the sound
// waits in memory; nothing is recognised until Accept says that the dictation is wanted.
internal sealed class Recording(Func<string, IMicrophone>? open = null)
{
    // 512 blocks of 80 ms hold about 41 s: more than the 30 s a model is given to load.
    private readonly Channel<float[]> audio = Channel.CreateBounded<float[]>(new BoundedChannelOptions(512)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait
    });
    private const long MaximumSamples = 15L * 60 * 16000;
    internal TimeSpan LoadLimit { get; init; } = TimeSpan.FromSeconds(30);
    // A sound driver can hang; one that was only asleep needs a few seconds.
    internal TimeSpan OpenLimit { get; init; } = TimeSpan.FromSeconds(15);
    // How long the last words of a streaming model may take after the recording ends.
    internal TimeSpan FinishLimit { get; init; } = TimeSpan.FromMinutes(2);
    // The loudest sample of a microphone that is switched off: silence, give or take a rounding error.
    private const float NoSound = 3f / 32768;
    private readonly CancellationTokenSource decodeCancel = new();
    private bool batchModel;
    private static TaskCompletionSource<bool> Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> stopped = Signal(), started = Signal(), accepted = Signal();
    private readonly object gate = new();
    private IMicrophone? microphone;
    private Task opening = Task.CompletedTask;
    private Task<string>? worker;
    private Exception? deviceError;
    private volatile bool deviceLost, fellBehind, stopRequested, abandoned;
    // The microphone itself failed (unplugged, say), or recognition fell so far behind that
    // the queue filled up. What was captured until then is still recognised.
    internal bool DeviceLost => deviceLost;
    internal bool FellBehind => fellBehind;
    private bool disposed;
    private float latestLevel, peak;
    internal float LatestLevel => Volatile.Read(ref latestLevel);
    private long capturedSamples;
    internal TimeSpan CapturedDuration => TimeSpan.FromSeconds(Interlocked.Read(ref capturedSamples) / 16000.0);
    internal bool LimitReached => Interlocked.Read(ref capturedSamples) >= MaximumSamples;
    // Sound arrived but never carried anything: the microphone is switched off or muted.
    internal bool Silent => Interlocked.Read(ref capturedSamples) > 0 && Volatile.Read(ref peak) <= NoSound;
    // The microphone is capturing.
    internal event Action? Listening;
    internal event Action? Failed;

    // Completes when the microphone captures and the model is ready.
    internal async Task StartAsync(string language, string modelId, string device, Action<string, string, string, float> preview)
    {
        batchModel = AdditionalModels.Find(modelId) != null;
        var clock = Stopwatch.StartNew();
        opening = Task.Run(() => Open(device, clock));
        worker = Task.Run(() => Recognise(language, modelId, preview));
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
        try
        {
            try
            {
                await opening.WaitAsync(OpenLimit);
            }
            catch (TimeoutException ex)
            {
                throw new InvalidOperationException("Микрофон не отвечает. Переподключите его и повторите.", ex);
            }
            await started.Task.WaitAsync(LoadLimit);
        }
        catch (Exception ex)
        {
            abandoned = true;
            RequestStop();
            accepted.TrySetResult(false);
            audio.Writer.TryComplete();
            DisposeMic();
            try
            {
                await worker.WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch { }
            if (ex is TimeoutException)
                throw new TimeoutException("Модель загружается слишком долго. Повторите диктовку.", ex);
            throw;
        }
    }

    // The dictation is wanted: recognise what was captured since the key went down.
    internal void Accept() => accepted.TrySetResult(true);
    // It is not (a password field): the captured sound is wiped unheard.
    internal void Discard()
    {
        accepted.TrySetResult(false);
        RequestStop();
    }

    private void Open(string device, Stopwatch clock)
    {
        // Released before the microphone was even asked for: there is nothing to record.
        if (stopRequested)
        {
            Ended(null);
            return;
        }
        var source = (open ?? Microphones.Open)(device);
        source.Data += (buffer, bytes) =>
        {
            Capture(buffer, bytes);
            // A stop that came while the microphone was still opening takes effect here:
            // the device ignores one that arrives before it captures.
            if (stopRequested)
                StopMic();
        };
        source.Stopped += Ended;
        lock (gate)
            microphone = source;
        try
        {
            source.Start();
        }
        catch
        {
            Ended(null);
            throw;
        }
        DeliveryLog.Write($"perf:microphone-open-ms={clock.ElapsedMilliseconds}");
        bool late;
        lock (gate)
            late = disposed;
        // It answered after everyone had stopped waiting: it must not stay on.
        if (late)
            source.Dispose();
        else if (stopRequested)
            StopMic();
        else
            Listening?.Invoke();
    }

    private void Ended(Exception? error)
    {
        deviceError ??= error;
        audio.Writer.TryComplete();
        stopped.TrySetResult(true);
        Failed?.Invoke();
    }

    private void Capture(byte[] buffer, int bytes)
    {
        // Buffers flushed by a stop request still carry the end of the last word,
        // so they are kept. Nothing is accepted beyond the 15-minute limit.
        long captured = Interlocked.Read(ref capturedSamples);
        if (captured >= MaximumSamples)
            return;
        // A block that would cross the limit is cut at it: a recognizer rejects anything longer.
        var samples = new float[(int)Math.Min(bytes / 2, MaximumSamples - captured)];
        float loudest = peak;
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = BitConverter.ToInt16(buffer, i * 2) / 32768f;
            loudest = Math.Max(loudest, Math.Abs(samples[i]));
        }
        Volatile.Write(ref peak, loudest);
        Volatile.Write(ref latestLevel, Energy(samples));
        if (samples.Length == 0)
            return;
        if (audio.Writer.TryWrite(samples))
        {
            Interlocked.Add(ref capturedSamples, samples.Length);
            if (LimitReached)
                RequestStop();
            return;
        }
        Array.Clear(samples);
        // After a stop the queue is closed; before one it is full. Nothing may follow a gap.
        if (!stopRequested)
        {
            fellBehind = true;
            audio.Writer.TryComplete();
            RequestStop();
        }
    }

    private async Task<string> Recognise(string language, string modelId, Action<string, string, string, float> preview)
    {
        var spec = AdditionalModels.Find(modelId);
        if (spec != null)
        {
            using var batch = new BatchRecognizer(spec, language);
            started.TrySetResult(true);
            await foreach (var samples in Accepted())
            {
                batch.Push(samples);
                preview("", "", "", Energy(samples));
            }
            if (!accepted.Task.Result)
                return "";
            CheckMicrophone();
            return await batch.FinishAsync(decodeCancel.Token);
        }
        var loadTime = Stopwatch.StartNew();
        using var asr = new TinyAsr(language);
        // A pass over a long recording can take a while: a cancelled one must not go on in the background.
        using var abort = decodeCancel.Token.Register(asr.Abort);
        DeliveryLog.Write($"perf:model-ready-ms={loadTime.ElapsedMilliseconds}");
        long blocks = 0, decodeTicks = 0, longestTicks = 0;
        string? detected = null;
        started.TrySetResult(true);
        await foreach (var samples in Accepted())
        {
            var tick = Stopwatch.GetTimestamp();
            asr.Push(samples);
            if (asr.Transcript.DetectedLanguage is { } lang && lang != detected)
            {
                detected = lang;
                DeliveryLog.Write("recognition:language=" + lang);
            }
            long cost = Stopwatch.GetTimestamp() - tick;
            blocks++;
            decodeTicks += cost;
            longestTicks = Math.Max(longestTicks, cost);
            preview(asr.Transcript.Preview, string.Join(" ", asr.Transcript.Stable), asr.Transcript.Final, Energy(samples));
        }
        if (!accepted.Task.Result)
            return "";
        CheckMicrophone();
        var finalTime = Stopwatch.StartNew();
        var result = asr.Finish();
        if (asr.Transcript.DetectedLanguage is { } finalLang && finalLang != detected)
            DeliveryLog.Write("recognition:language=" + finalLang);
        double ms = 1000.0 / Stopwatch.Frequency;
        DeliveryLog.Write($"perf:decode-blocks={blocks} mean-ms={decodeTicks * ms / Math.Max(1, blocks):F1} max-ms={longestTicks * ms:F1} finish-ms={finalTime.ElapsedMilliseconds}");
        return result;
    }

    // The captured blocks, once the dictation is accepted; each is wiped after use.
    // Those of a refused dictation are wiped without being handed to anyone.
    private async IAsyncEnumerable<float[]> Accepted()
    {
        bool wanted = await accepted.Task;
        await foreach (var samples in audio.Reader.ReadAllAsync())
        {
            try
            {
                if (wanted)
                    yield return samples;
            }
            finally
            {
                Array.Clear(samples);
            }
        }
    }

    // A lost microphone only ended the recording early, unless it had not heard anything yet.
    private void CheckMicrophone()
    {
        if (deviceError == null)
            return;
        if (Interlocked.Read(ref capturedSamples) == 0)
            throw new InvalidOperationException("Микрофон отключился. Подключите его и повторите.", deviceError);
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
        if (stopRequested)
            return;
        stopRequested = true;
        StopMic();
    }
    private void StopMic()
    {
        IMicrophone? source;
        lock (gate)
            source = disposed ? null : microphone;
        try
        {
            if (!stopped.Task.IsCompleted)
                source?.Stop();
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("microphone:stop-failed " + ex.GetType().Name);
            Ended(null);
        }
    }
    internal async Task<string> StopAsync()
    {
        try
        {
            RequestStop();
            // Nobody asked for this sound to be recognised, so it is not.
            accepted.TrySetResult(false);
            // After a failed start there is nothing to wait for: the device may never answer.
            if (abandoned)
                return "";
            try
            {
                await opening.WaitAsync(OpenLimit);
                await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch (TimeoutException)
            {
                DeliveryLog.Write("microphone:stop-not-confirmed");
                audio.Writer.TryComplete();
            }
            if (worker == null)
                return "";
            // A batch model decodes only now, so its limit grows with the recording.
            var limit = batchModel ? BatchRecognizer.FinishLimit(CapturedDuration) : FinishLimit;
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
        IMicrophone? source;
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            source = microphone;
        }
        // Closing a device can take as long as opening it, so nobody waits for that.
        if (source != null)
            _ = Task.Run(source.Dispose);
    }
}
