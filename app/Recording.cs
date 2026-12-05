using NAudio.Wave;
using System.Threading.Channels;
namespace SparkSay;

internal sealed class Recording
{
    private readonly Channel<float[]> audio = Channel.CreateBounded<float[]>(new BoundedChannelOptions(256) { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait });
    private readonly TaskCompletionSource<bool> stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly WaveInEvent microphone = new() { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 80 };
    private Task<string>? worker;
    private Exception? captureError;
    private int stopRequested, disposed; private float latestLevel; internal float LatestLevel => Volatile.Read(ref latestLevel); private long lastVoiceAt=Environment.TickCount64; internal long QuietMilliseconds => Math.Max(0,Environment.TickCount64-Interlocked.Read(ref lastVoiceAt)); private long capturedSamples; internal TimeSpan CapturedDuration => TimeSpan.FromSeconds(Interlocked.Read(ref capturedSamples) / 16000.0);
    internal event Action? Failed;
    internal async Task StartAsync(string language, string modelId, Action<string, string, string, float> preview)
    {
        worker = Task.Run(async () =>
        {
            var spec = AdditionalModels.Find(modelId);
            if (spec != null)
            {
                using var batch = new BatchRecognizer(spec, language);
                started.TrySetResult(true);
                await foreach (var samples in audio.Reader.ReadAllAsync())
                {
                    try { batch.Push(samples); preview("", "", "", Energy(samples)); } finally { Array.Clear(samples); }
                }
                if (captureError != null) throw new InvalidOperationException("Ошибка записи", captureError);
                return await batch.FinishAsync();
            }
            var loadTime = System.Diagnostics.Stopwatch.StartNew();
            using var asr = new TinyAsr(language);
            DeliveryLog.Write($"perf:model-ready-ms={loadTime.ElapsedMilliseconds}");
            long blocks = 0, decodeTicks = 0, longestTicks = 0; string? detected = null;
            started.TrySetResult(true);
            await foreach (var samples in audio.Reader.ReadAllAsync())
            {
                try { var tick = System.Diagnostics.Stopwatch.GetTimestamp(); asr.Push(samples); if(asr.Transcript.DetectedLanguage is { } lang && lang!=detected) { detected=lang; DeliveryLog.Write("recognition:language="+lang); } long cost = System.Diagnostics.Stopwatch.GetTimestamp() - tick; blocks++; decodeTicks += cost; longestTicks = Math.Max(longestTicks, cost); preview(asr.Transcript.Preview, string.Join(" ", asr.Transcript.Stable), asr.Transcript.Final, Energy(samples)); }
                finally { Array.Clear(samples); }
            }
            if (captureError != null) throw new InvalidOperationException("Ошибка записи", captureError);
            var finalTime = System.Diagnostics.Stopwatch.StartNew(); var result = asr.Finish(); if(asr.Transcript.DetectedLanguage is { } finalLang && finalLang!=detected) DeliveryLog.Write("recognition:language="+finalLang);
            DeliveryLog.Write($"perf:decode-blocks={blocks} mean-ms={decodeTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(1, blocks):F1} max-ms={longestTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F1} finish-ms={finalTime.ElapsedMilliseconds}");
            return result;
        });
        _ = worker.ContinueWith(t =>
        {
            if (!t.IsFaulted) return;
            started.TrySetException(t.Exception!.InnerExceptions);
            audio.Writer.TryComplete(); RequestStop(); DrainQueuedAudio(); Failed?.Invoke();
        }, TaskScheduler.Default);
        microphone.DataAvailable += (_, e) =>
        {
            if (Volatile.Read(ref stopRequested) != 0) return;
            var samples = new float[e.BytesRecorded / 2];
            for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
            float level = Energy(samples); Volatile.Write(ref latestLevel, level); if(level >= 0.012f)Interlocked.Exchange(ref lastVoiceAt,Environment.TickCount64);
            if (samples.Length > 0 && audio.Writer.TryWrite(samples)) { Interlocked.Add(ref capturedSamples, samples.Length); if (Interlocked.Read(ref capturedSamples) >= 15L * 60 * 16000) RequestStop(); } else if (samples.Length > 0) { Array.Clear(samples); captureError = new InvalidOperationException("Буфер аудио переполнен"); RequestStop(); }
        };
        microphone.RecordingStopped += (_, e) => { captureError ??= e.Exception; audio.Writer.TryComplete(); stopped.TrySetResult(true); Failed?.Invoke(); };
        try { microphone.StartRecording(); await started.Task.WaitAsync(TimeSpan.FromSeconds(30)); }
        catch { RequestStop(); audio.Writer.TryComplete(); DisposeMic(); if (worker != null) try { await worker.WaitAsync(TimeSpan.FromSeconds(3)); } catch { } throw; }
    }
    private static float Energy(float[] samples) { if (samples.Length == 0) return 0; float total = 0; foreach (var sample in samples) total += sample * sample; return MathF.Sqrt(total / samples.Length); }
    internal void RequestStop()
    {
        if (Interlocked.Exchange(ref stopRequested, 1) != 0) return;
        try { if (!stopped.Task.IsCompleted) microphone.StopRecording(); }
        catch (Exception ex) { captureError ??= ex; audio.Writer.TryComplete(); stopped.TrySetResult(true); }
    }
    internal async Task<string> StopAsync()
    {
        try
        {
            RequestStop();
            try { await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException ex) { captureError ??= ex; audio.Writer.TryComplete(); }
            return worker == null ? "" : await worker.WaitAsync(TimeSpan.FromMinutes(2));
        }
        finally { DisposeMic(); if(worker?.IsCompleted!=false)DrainQueuedAudio(); }
    }
    private void DrainQueuedAudio(){while(audio.Reader.TryRead(out var samples)) Array.Clear(samples);}
    private void DisposeMic() { if (Interlocked.Exchange(ref disposed, 1) == 0) microphone.Dispose(); }
}
