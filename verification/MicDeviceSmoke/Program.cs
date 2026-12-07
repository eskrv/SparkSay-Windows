using NAudio.Wave;
var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
using var device = new WaveInEvent { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 80 };
device.DataAvailable += (_, e) =>
{
    Array.Clear(e.Buffer, 0, e.BytesRecorded);
    ready.TrySetResult(e.BytesRecorded);
};
device.RecordingStopped += (_, e) =>
{
    if (e.Exception != null)
        ready.TrySetException(e.Exception);
    stopped.TrySetResult(true);
};
device.StartRecording();
try
{
    var bytes = await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
    if (bytes <= 0)
        throw new Exception("No microphone frames");
    Console.WriteLine("Microphone access and PCM buffer: PASS (content discarded)");
}
finally
{
    device.StopRecording();
    await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3));
}
Console.WriteLine("Microphone stopped: PASS");
