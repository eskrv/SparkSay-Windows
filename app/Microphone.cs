using NAudio;
using NAudio.Wave;
namespace SparkSay;

// Where the sound comes from: 16 kHz, one channel, 16 bits.
internal interface IMicrophone : IDisposable
{
    // Raised on the microphone's own thread. The buffer is reused after the call returns.
    event Action<byte[], int>? Data;
    // Raised once, with what went wrong when the microphone itself failed (unplugged, say).
    event Action<Exception?>? Stopped;
    // Returns once sound is being captured. It can take seconds after the computer slept.
    void Start();
    void Stop();
}

internal static class Microphones
{
    // Windows cuts these names at 31 characters.
    internal static IReadOnlyList<string> List()
    {
        var names = new List<string>();
        try
        {
            for (int i = 0; i < WaveInEvent.DeviceCount; i++)
                names.Add(WaveInEvent.GetCapabilities(i).ProductName);
        }
        catch (MmException) { /* a device went away while the list was read */ }
        return names;
    }

    // Opens the microphone with this name; the one Windows uses when the name is empty
    // or that microphone is not connected.
    internal static IMicrophone Open(string name)
    {
        int device = -1;
        if (!string.IsNullOrEmpty(name))
        {
            device = List().ToList().IndexOf(name);
            if (device < 0)
                DeliveryLog.Write("microphone:chosen-not-connected");
        }
        return new WaveMicrophone(device);
    }

    internal static string Explain(MmException error) => error.Result switch
    {
        MmResult.BadDeviceId or MmResult.NoDriver => "Микрофон не найден. Подключите его и повторите.",
        MmResult.AlreadyAllocated => "Микрофон занят другой программой.",
        _ => "Не удалось включить микрофон. Проверьте, что он подключён и что Windows разрешает доступ к нему."
    };
}

internal sealed class WaveMicrophone : IMicrophone
{
    // Several buffers wait at the device, so a busy moment in SparkSay loses no sound.
    private readonly WaveInEvent device;
    public event Action<byte[], int>? Data;
    public event Action<Exception?>? Stopped;

    // device: its number, or -1 for the one Windows uses.
    internal WaveMicrophone(int number)
    {
        device = new WaveInEvent
        {
            DeviceNumber = number,
            WaveFormat = new WaveFormat(16000, 16, 1),
            BufferMilliseconds = 80,
            NumberOfBuffers = 6
        };
        device.DataAvailable += (_, e) => Data?.Invoke(e.Buffer, e.BytesRecorded);
        device.RecordingStopped += (_, e) => Stopped?.Invoke(e.Exception);
    }

    public void Start()
    {
        try
        {
            device.StartRecording();
        }
        catch (MmException ex)
        {
            throw new InvalidOperationException(Microphones.Explain(ex), ex);
        }
    }

    public void Stop() => device.StopRecording();
    public void Dispose() => device.Dispose();
}
