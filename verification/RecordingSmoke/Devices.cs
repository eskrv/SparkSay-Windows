namespace SparkSay;

// A microphone that behaves like the real one, including its habit of ignoring a stop
// that arrives before it captures.
internal sealed class FakeMicrophone : IMicrophone
{
    internal readonly ManualResetEventSlim Opened = new(true);
    internal Exception? Refusal, StopRefusal;
    // Never says that it has stopped.
    internal bool Mute;
    // Captures only some time after Start has returned.
    internal bool StartsLater;
    internal volatile bool Asked, Answered, Capturing, Disposed;
    public event Action<byte[], int>? Data;
    public event Action<Exception?>? Stopped;
    public void Start()
    {
        Asked = true;
        Opened.Wait();
        if (Refusal != null)
            throw Refusal;
        Capturing = !StartsLater;
        Answered = true;
    }
    public void Stop()
    {
        if (!Capturing)
            return;
        Capturing = false;
        if (StopRefusal != null)
            throw StopRefusal;
        if (!Mute)
            Stopped?.Invoke(null);
    }
    internal void Unplug()
    {
        Capturing = false;
        Stopped?.Invoke(new InvalidOperationException("Unplugged"));
    }
    // Blocks of 80 ms at this level.
    internal void Speak(short level, int blocks = 1, int samples = 1280)
    {
        var buffer = new byte[samples * 2];
        for (int i = 0; i < buffer.Length; i += 2)
            BitConverter.TryWriteBytes(buffer.AsSpan(i), level);
        for (int i = 0; i < blocks; i++)
            Data?.Invoke(buffer, buffer.Length);
    }
    public void Dispose()
    {
        Disposed = true;
        Capturing = false;
    }
}

// Counts what it is given instead of recognising it.
internal sealed class TinyAsr : IDisposable
{
    internal static readonly ManualResetEventSlim Loaded = new(true), Finished = new(true);
    internal static long Heard;
    internal static bool Aborted;
    internal static void Reset()
    {
        Loaded.Set();
        Finished.Set();
        Heard = 0;
        Aborted = false;
    }
    internal Transcript Transcript { get; } = new();
    internal TinyAsr(string language) => Loaded.Wait();
    internal void Push(float[] samples) => Interlocked.Add(ref Heard, samples.Length);
    internal string Finish()
    {
        Finished.Wait();
        if (Aborted)
            throw new OperationCanceledException();
        return "heard " + Heard;
    }
    internal void Abort()
    {
        Aborted = true;
        Finished.Set();
    }
    public void Dispose() { }
}

internal sealed record BatchModelSpec;
internal static class AdditionalModels
{
    internal static BatchModelSpec? Find(string id) => id == "batch" ? new() : null;
}
internal sealed class BatchRecognizer : IDisposable
{
    private long heard;
    internal BatchRecognizer(BatchModelSpec spec, string language) { }
    internal static TimeSpan FinishLimit(TimeSpan audio) => TimeSpan.FromSeconds(10);
    internal void Push(float[] samples) => heard += samples.Length;
    internal Task<string> FinishAsync(CancellationToken token) => Task.FromResult("batch " + heard);
    public void Dispose() { }
}
internal static class DeliveryLog { internal static void Write(string message) { } }
