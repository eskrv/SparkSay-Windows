using System.IO;
using System.Windows;
using System.Threading;
namespace SparkSay;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? showRequest;
    private RegisteredWaitHandle? signalWait;
    private int unhandledCount;
    private long unhandledSince;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // First start of an unpacked folder: the bundled base model goes to the data folder.
        try
        {
            ModelFiles.InstallBundled();
        }
        catch { }
        if (e.Args.Contains("--self-test"))
        {
            try
            {
                using var asr = new TinyAsr("ru");
                for (int i = 0; i < 10; i++)
                    asr.Push(new float[1600]);
                Shutdown(string.IsNullOrWhiteSpace(asr.Finish()) ? 0 : 2);
            }
            catch
            {
                Shutdown(3);
            }
            return;
        }
        bool activateVersion = UpdateInstall.WaitAndActivate(e.Args);
        if (UpdateInstall.RedirectToNewer(e.Args))
        {
            Shutdown();
            return;
        }
        instance = new Mutex(true, @"Local\SparkSay.Windows.Instance", out bool first);
        showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SparkSay.Windows.Show");
        if (!first)
        {
            showRequest.Set();
            Shutdown();
            return;
        }
        MainWindow = new MainWindow();
        signalWait = ThreadPool.RegisterWaitForSingleObject(showRequest, (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (MainWindow is Window w)
            {
                w.Show();
                w.WindowState = WindowState.Normal;
                w.Activate();
            }
        })), null, Timeout.Infinite, false);
        MainWindow.Show();
        if (activateVersion)
            UpdateInstall.Activate();
        // Registered only once the window exists: a failure during startup must still end the process.
        DispatcherUnhandledException += (_, error) =>
        {
            // One failed handler (a busy clipboard, a locked settings file) must not end a
            // running dictation. A burst of failures means a broken state: let that stop.
            long now = Environment.TickCount64;
            if (now - unhandledSince > 10_000)
            {
                unhandledSince = now;
                unhandledCount = 0;
            }
            if (++unhandledCount > 5)
                return;
            DeliveryLog.Write("ui:unhandled " + error.Exception.GetType().Name);
            error.Handled = true;
            try
            {
                (MainWindow as SparkSay.MainWindow)?.ReportError("Ошибка: " + error.Exception.Message);
            }
            catch { }
        };
        _ = Task.Run(() =>
        {
            // Leftovers of interrupted model downloads and of earlier updates.
            try
            {
                AdditionalModels.RecoverInterruptedWork();
            }
            catch { }
            try
            {
                UpdateInstall.PruneOldVersions();
                UpdateInstall.DeletePackages(Path.Combine(ModelFiles.Root, "Updates"));
            }
            catch { }
        });
    }
    protected override void OnExit(ExitEventArgs e)
    {
        signalWait?.Unregister(null);
        showRequest?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
