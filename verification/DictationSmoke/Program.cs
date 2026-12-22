using System.Windows.Threading;

namespace SparkSay;

// Dictations from the key press to the text in the field, through the real controller.
internal sealed class DictationSmoke : IDictationView
{
    private int failures;
    private string status = "", text = "previous result";
    private string? modelProblem;
    private readonly List<string> kept = new();
    private readonly UserSettings settings = new() { PushToTalk = true };
    private readonly DictationController dictation;

    private DictationSmoke() => dictation = new(settings, new DictationOverlay(), this);
    void IDictationView.PhaseChanged(DictationPhase phase) { }
    void IDictationView.ShowStatus(string value) => status = value;
    void IDictationView.ShowText(string value) => text = value;
    void IDictationView.ShowLevel(float level) { }
    string? IDictationView.ModelProblem() => modelProblem;
    string? IDictationView.KeepPhrase(string phrase)
    {
        kept.Add(phrase);
        return null;
    }
    string? IDictationView.CountPhrase(string phrase, TimeSpan spoken) => null;
    void IDictationView.Learned(List<(string From, string To)> found) { }

    [STAThread]
    private static int Main()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var smoke = new DictationSmoke();
        var frame = new DispatcherFrame();
        var run = smoke.Run();
        _ = run.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        run.GetAwaiter().GetResult();
        Console.WriteLine(smoke.failures == 0 ? "Dictation tests passed." : $"{smoke.failures} dictation check(s) failed.");
        return smoke.failures == 0 ? 0 : 1;
    }
    private void Require(bool condition, string message)
    {
        Console.WriteLine((condition ? "PASS " : "FAIL ") + message);
        if (!condition)
            failures++;
    }
    private static async Task<bool> Soon(Func<bool> condition)
    {
        for (int i = 0; i < 300 && !condition(); i++)
            await Task.Delay(10);
        return condition();
    }
    private void Reset()
    {
        World.Reset();
        status = "";
        text = "previous result";
        modelProblem = null;
        kept.Clear();
    }
    private Task<bool> Recording() => Soon(() => dictation.Phase == DictationPhase.Recording);
    private Task<bool> Idle() => Soon(() => !dictation.Active);

    private async Task Run()
    {
        Reset();
        World.FocusAnswer = new(false);
        World.Transcript = "said at once";
        dictation.Press();
        Require(World.Recordings.Count == 1 && World.Last.Started && !World.Last.Accepted,
            "the microphone opens with the key press, before the field has answered");
        dictation.Release();
        World.FocusAnswer.Set();
        Require(await Idle() && World.Field == "said at once" && kept.SequenceEqual(["said at once"]),
            "words said before a quick release are not lost");
        Require(World.Panel is ["begin", "listening", "processing", "end "], "the panel shows when it listens and closes after it");

        Reset();
        World.Spoken = TimeSpan.FromMilliseconds(200);
        World.Loading = new();
        dictation.Press();
        dictation.Release();
        World.Loading.SetResult();
        Require(await Idle() && text == "previous result" && World.Last.StopRequested && kept.Count == 0 && World.Panel[^1] == "end ",
            "a slip of the key leaves the previous result alone and is not remarked on");

        Reset();
        World.Password = true;
        World.Transcript = "secret";
        dictation.Press();
        Require(await Idle() && World.Last.Discarded && !World.Last.Accepted && World.Last.Stopped && kept.Count == 0 && World.Field == "",
            "nothing is recognised in a password field");
        Require(World.Panel.Contains("notice Диктовка недоступна в поле пароля."), "the panel says why a password field is refused");

        foreach (bool hold in new[] { true, false })
        {
            Reset();
            settings.PushToTalk = hold;
            World.Password = true;
            World.Loading = new();
            dictation.Press();
            await Soon(() => World.Panel.Any(p => p.StartsWith("notice")));
            if (hold)
                dictation.Release();
            else
                await Task.Delay(600);
            World.Password = false;
            dictation.Press();
            World.Loading.SetResult();
            Require(await Soon(() => World.Recordings.Count == 2 && dictation.Phase == DictationPhase.Recording),
                $"a press while a refused dictation is still being put away starts the next one ({(hold ? "hold" : "toggle")})");
            if (hold)
                dictation.Release();
            else
                dictation.Press();
            await Idle();
        }
        settings.PushToTalk = true;

        Reset();
        modelProblem = "Скачайте модель";
        dictation.Press();
        Require(World.Recordings.Count == 0 && !dictation.Active && World.Panel.SequenceEqual(["notice Скачайте модель"]),
            "a missing model is reported on the panel");

        Reset();
        World.Transcript = "one two three";
        dictation.Press();
        await Recording();
        World.Last.Preview("one two", "one two", "one two", 0);
        Require(await Soon(() => World.Field.StartsWith("one")), "words reach the field while the user speaks");
        dictation.Cancel();
        Require(await Idle() && kept.Count == 0, "a shortcut that shares the key leaves no phrase behind");

        Reset();
        World.Transcript = "One, two three";
        dictation.Press();
        await Recording();
        World.Last.Preview("one two", "one two", "one two", 0);
        await Soon(() => World.Field == "one two");
        dictation.Release();
        Require(await Idle() && World.Field == "One, two three" && World.Flown.SequenceEqual(["one", "two", "three"]),
            "only words that were not there before fly into the field");

        Reset();
        World.Transcript = "first";
        World.Recognising = new();
        dictation.Press();
        await Recording();
        dictation.Release();
        dictation.Press();
        Require(World.Recordings.Count == 1, "a press during recognition waits");
        World.Recognising.SetResult();
        Require(await Soon(() => World.Recordings.Count == 2 && dictation.Phase == DictationPhase.Recording),
            "and starts the next dictation");
        World.Recognising = new();
        dictation.Release();
        dictation.Press();
        dictation.Release();
        World.Recognising.SetResult();
        Require(await Idle() && World.Recordings.Count == 2, "unless the key went up again");

        Reset();
        World.StartError = new InvalidOperationException("Микрофон не найден");
        dictation.Press();
        Require(await Idle() && status == "Микрофон не найден" && World.Panel[^1] == "end Микрофон не найден" && text == "previous result",
            "a microphone that cannot open is reported");
        Reset();
        World.StartError = new DllNotFoundException("Unable to load DLL 'tinyasr.dll'");
        dictation.Press();
        Require(await Idle() && status.Contains("Скачайте SparkSay заново") && World.Panel[^1] == "end " + status,
            "an error that is not in Russian is explained");
        World.StartError = null;
        World.Transcript = "works again";
        dictation.Press();
        await Recording();
        dictation.Release();
        Require(await Idle() && World.Field == "works again", "and the next dictation works");

        Reset();
        World.RecognitionError = new TimeoutException("Слишком долго");
        dictation.Press();
        await Recording();
        World.FieldRefuses = true;
        World.Last.Preview("heard so far", "", "", 0);
        await Task.Delay(100);
        dictation.Release();
        Require(await Idle() && kept.SequenceEqual(["heard so far"]) && World.Clipboard == "heard so far" && text == "heard so far",
            "a failed recognition keeps the words heard so far");

        Reset();
        World.FieldAvailable = false;
        World.Transcript = "no field here";
        dictation.Press();
        await Recording();
        dictation.Release();
        Require(await Idle() && World.Clipboard == "no field here" && World.Panel[^1].Contains("Ctrl+V"), "without a field the text goes to the clipboard");

        Reset();
        World.FieldAvailable = false;
        World.ClipboardBusy = true;
        World.Transcript = "kept in the window";
        dictation.Press();
        await Recording();
        dictation.Release();
        Require(await Idle() && World.Panel[^1].Contains("в окне SparkSay") && text == "kept in the window", "a busy clipboard is reported");

        foreach (var (prepare, expected) in new (Action, string)[]
        {
            (() => World.DeviceLost = true, "Микрофон отключился"),
            (() => World.LimitReached = true, "Достигнут предел 15 минут"),
            (() => World.FellBehind = true, "Распознавание не успевает за речью"),
        })
        {
            Reset();
            prepare();
            World.Transcript = "words";
            dictation.Press();
            await Recording();
            World.Last.Fail();
            Require(await Idle() && status.StartsWith(expected) && World.Panel[^1].Contains(expected) && World.Field == "words", expected);
        }
        foreach (bool silent in new[] { true, false })
        {
            Reset();
            World.Silent = silent;
            dictation.Press();
            await Recording();
            dictation.Release();
            Require(await Idle() && status.StartsWith(silent ? "Микрофон молчит" : "Речь не распознана"),
                silent ? "a silent microphone is reported" : "speech that was not recognised is reported");
        }

        Reset();
        World.Transcript = "from the window";
        await dictation.Toggle(system: false);
        Require(dictation.Phase == DictationPhase.Recording && !dictation.UsesPanel, "the button in the window dictates without the panel");
        dictation.Release();
        Require(dictation.Phase == DictationPhase.Recording, "and the dictation key does not end it");
        await dictation.Toggle(system: false);
        Require(!dictation.Active && text == "from the window" && World.Panel.Count == 0 && World.Field == "", "its text stays in the window");

        Reset();
        World.Transcript = "last words";
        dictation.Press();
        await Recording();
        var idle = dictation.WhenIdle();
        Require(!idle.IsCompleted, "changes wait while a dictation runs");
        var shutdown = dictation.Shutdown();
        dictation.Press();
        await shutdown;
        await Task.Delay(50);
        Require(idle.IsCompleted && World.Field == "last words" && World.Recordings.Count == 1 && !dictation.Active,
            "closing finishes the dictation and starts no other");
    }
}
