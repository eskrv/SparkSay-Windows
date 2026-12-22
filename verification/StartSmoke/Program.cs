using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace SparkSay;

// Exercise the real window around a dictation without showing it, registering
// shortcuts or depending on a microphone, model, editor or the user's clipboard.
public partial class MainWindow
{
    [STAThread]
    public static int Main()
    {
        foreach (var file in new[] { "history.json", "statistics.json", "settings.json" })
            File.Delete(Path.Combine(ModelFiles.Root, file));
        var app = new Application();
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var window = new MainWindow(verification: true);
        var frame = new DispatcherFrame();
        var check = window.Check();
        _ = check.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        app.Shutdown();
        check.GetAwaiter().GetResult();
        return 0;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
        Console.WriteLine("PASS " + message);
    }
    private async Task Check()
    {
        Result.Text = "Previous result";
        _ = dictation.Toggle(system: true);
        Require(Dictating && PanelInUse, "a dictation is under way while the focus check waits");
        await dictation.Toggle(system: true);
        DesktopTarget.Answer.Set();
        await WhenIdle();
        Require(!Dictating && !PanelInUse && RecordButton.IsEnabled && "Начать запись".Equals(RecordButton.Content),
            "a stop during the focus check returns the window to idle");
        Require(Result.Text == "Previous result" && CopyResultButton.IsEnabled, "and leaves the previous result alone");

        DownloadModel(this, new RoutedEventArgs());
        Require(ModelBusy && !Dictating, "a model download is not a dictation");
        Recording.Words = "Said during the download";
        await dictation.Toggle(system: false);
        Require("Остановить запись".Equals(RecordButton.Content) && !CopyResultButton.IsEnabled, "dictation starts during a download");
        await dictation.Toggle(system: false);
        Require(Result.Text == Recording.Words && history.Count == 1 && CopyResultButton.IsEnabled, "and its phrase reaches the window and the journal");
        ModelFiles.Download.SetResult();
        await modelWork;
        Require(!ModelBusy && ModelStatus.Text == "Загрузка завершена", "the download ends on its own");

        Recording.Words = "Said before leaving";
        await dictation.Toggle(system: false);
        bool gone = false;
        Closed += (_, _) => gone = true;
        var exit = Exit();
        Require(!gone && Dictating, "leaving waits for the dictation");
        await exit;
        Require(gone && history.Count == 2 && Recording.Started == 3, "and closes the window once its phrase is kept");
        Console.WriteLine("Window tests passed.");
    }
}
