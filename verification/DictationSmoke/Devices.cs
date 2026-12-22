using System.Windows;

namespace SparkSay;

// Stand-ins for the microphone, the recogniser, another program's field, the panel and
// the clipboard. A check sets World up, drives the controller and looks at what arrived.
internal static class World
{
    internal static bool Password, FieldAvailable, FieldRefuses, ClipboardBusy;
    internal static ManualResetEventSlim FocusAnswer = new(true);
    internal static TaskCompletionSource? Loading, Recognising;
    internal static Exception? StartError, RecognitionError;
    internal static string Transcript = "", Field = "", Clipboard = "";
    internal static TimeSpan Spoken = TimeSpan.FromSeconds(2);
    internal static bool DeviceLost, LimitReached, FellBehind, Silent;
    internal static readonly List<Recording> Recordings = new();
    internal static readonly List<string> Panel = new(), Flown = new();
    internal static Recording Last => Recordings[^1];

    internal static void Reset()
    {
        Password = FieldRefuses = ClipboardBusy = DeviceLost = LimitReached = FellBehind = Silent = false;
        FieldAvailable = true;
        FocusAnswer = new(true);
        Loading = Recognising = null;
        StartError = RecognitionError = null;
        Transcript = Field = Clipboard = "";
        Spoken = TimeSpan.FromSeconds(2);
        Recordings.Clear();
        Panel.Clear();
        Flown.Clear();
    }
}

internal sealed class Recording
{
    internal bool Started, Accepted, Discarded, StopRequested, Stopped;
    internal Action<string, string, string, float> Preview = (_, _, _, _) => { };
    internal event Action? Listening;
    internal event Action? Failed;
    internal bool DeviceLost => World.DeviceLost;
    internal bool LimitReached => World.LimitReached;
    internal bool FellBehind => World.FellBehind;
    internal bool Silent => World.Silent;
    internal float LatestLevel => 0;
    internal TimeSpan CapturedDuration => World.Spoken;
    internal Recording() => World.Recordings.Add(this);
    internal async Task StartAsync(string language, string model, string device, Action<string, string, string, float> preview)
    {
        Started = true;
        Preview = preview;
        Listening?.Invoke();
        if (World.Loading != null)
            await World.Loading.Task;
        if (World.StartError != null)
            throw World.StartError;
    }
    internal void Accept() => Accepted = true;
    internal void Discard() => Discarded = true;
    internal void RequestStop() => StopRequested = true;
    internal void Fail() => Failed?.Invoke();
    internal async Task<string> StopAsync()
    {
        Stopped = true;
        if (World.Recognising != null)
            await World.Recognising.Task;
        if (World.RecognitionError != null)
            throw World.RecognitionError;
        return Accepted && !Discarded ? World.Transcript : "";
    }
}

internal sealed class DesktopTarget
{
    internal static bool SecureFocused()
    {
        World.FocusAnswer.Wait();
        return World.Password;
    }
    internal static nint ForegroundWindow() => 1;
    internal static DesktopTarget? Capture() => World.FieldAvailable ? new() : null;
    internal static bool ModifiersHeld() => false;
    internal string Inserted { get; private set; } = "";
    internal bool HasUnconfirmedWrite => false;
    internal bool CanRetry() => !World.FieldRefuses;
    internal bool CanLiveWithModifiers() => true;
    internal bool Apply(string text, bool finalBatch)
    {
        if (World.FieldRefuses)
            return false;
        World.Field = Inserted = text;
        return true;
    }
    internal List<(string, Point)> WordLocations(IEnumerable<(int At, int Length)> words) =>
        words.Select(w => (Inserted.Substring(w.At, w.Length), new Point())).ToList();
}

internal sealed class PasteFallback
{
    internal static PasteFallback? Capture(nint window) => null;
    internal static bool Eligible(bool verified, bool failed, string written) => false;
    internal bool TryPaste(string text) => throw new NotSupportedException();
}

internal sealed class DictationOverlay
{
    internal void Begin(bool top, bool showText, bool showWave = true, bool listening = true) => World.Panel.Add("begin");
    internal void Listening() => World.Panel.Add("listening");
    internal void Update(string text, float level) { }
    internal void Processing() => World.Panel.Add("processing");
    internal void Flight(string word, Point at, string effect, double opacity, double size) => World.Flown.Add(word);
    internal void End(string? message = null, TimeSpan? hold = null) => World.Panel.Add("end " + message);
    internal void Notice(bool top, string message, TimeSpan? hold = null) => World.Panel.Add("notice " + message);
}

internal sealed class CorrectionWatch
{
    internal static CorrectionWatch? Start(DesktopTarget target, TimeSpan window, Action<List<(string From, string To)>> learned) => null;
    internal void Stop() { }
}

internal static class ClipboardText
{
    internal static bool TrySet(string text)
    {
        if (World.ClipboardBusy)
            return false;
        World.Clipboard = text;
        return true;
    }
}

internal static class DeliveryLog { internal static void Write(string message) { } }
