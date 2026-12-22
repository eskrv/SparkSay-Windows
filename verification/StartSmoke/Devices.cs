using System.Windows;

namespace SparkSay;

// No microphone, model, editor or clipboard is used in this test.
internal sealed class DesktopTarget
{
    internal static readonly ManualResetEventSlim Answer = new();
    internal static bool SecureFocused()
    {
        Answer.Wait(TimeSpan.FromSeconds(2));
        return false;
    }

    internal static nint ForegroundWindow() => 0;
    internal static DesktopTarget? Capture() => null;
    internal static bool ModifiersHeld() => false;
    internal nint Window => 0;
    internal string Inserted => "";
    internal bool HasUnconfirmedWrite => false;
    internal string? ReadText() => throw new NotSupportedException();
    internal bool TryGetResult(out string text, out int from, out int to) => throw new NotSupportedException();
    internal bool CanRetry() => false;
    internal bool CanLiveWithModifiers() => false;
    internal bool Apply(string text, bool finalBatch) => throw new NotSupportedException();
    internal List<(string, Point)> WordLocations(IEnumerable<(int At, int Length)> words) => throw new NotSupportedException();
}

internal sealed class Recording
{
    internal static int Started { get; private set; }
    internal static string Words = "";
    internal event Action? Listening { add { } remove { } }
    internal event Action? Failed { add { } remove { } }
    internal bool DeviceLost => false;
    internal bool LimitReached => false;
    internal bool FellBehind => false;
    internal bool Silent => false;
    internal float LatestLevel => 0;
    internal TimeSpan CapturedDuration => TimeSpan.Zero;
    internal void Accept() { }
    internal void Discard() { }
    internal void RequestStop() { }
    internal async Task<string> StopAsync()
    {
        await Task.Delay(30);
        return Words;
    }
    internal Task StartAsync(string language, string model, string device, Action<string, string, string, float> preview)
    {
        Started++;
        return Task.CompletedTask;
    }
}

internal static class ModelFiles
{
    internal static bool Available => true;
    internal static bool Damaged => false;
    internal static string Asr => typeof(ModelFiles).Assembly.Location;
    internal static string Vad => Asr;
    internal static string Root => AppContext.BaseDirectory;
    internal static readonly TaskCompletionSource Download = new();
    internal static Task DownloadAsync(CancellationToken token) => Download.Task.WaitAsync(token);
}
internal static class Microphones { internal static IReadOnlyList<string> List() => ["Test microphone"]; }
internal static class ClipboardText
{
    internal static bool TrySet(string text) => false;
    internal static bool Run(Action<Func<bool>> action, TimeSpan? limit = null) => throw new NotSupportedException();
}

internal static class DeliveryLog { internal static void Write(string message) { } }
internal static class TinyAsr { internal static void ClearCache() { } }
internal static class BatchRecognizer { internal static void ClearCache() { } }
