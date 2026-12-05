using System.Windows;
using System.Threading;
namespace SparkSay;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? showRequest;
    private RegisteredWaitHandle? signalWait;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if(e.Args.Contains("--self-test")){
            try{
                using var asr=new TinyAsr("ru");
                for(int i=0;i<10;i++)asr.Push(new float[1600]);
                Shutdown(string.IsNullOrWhiteSpace(asr.Finish())?0:2);
            }catch{Shutdown(3);}
            return;
        }
        bool activateVersion=UpdateInstall.WaitAndActivate(e.Args);if(UpdateInstall.RedirectToNewer(e.Args)){Shutdown();return;}
        instance = new Mutex(true, @"Local\SparkSay.Windows.Instance", out bool first);
        showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SparkSay.Windows.Show");
        if (!first) { showRequest.Set(); Shutdown(); return; }
        MainWindow = new MainWindow();
        signalWait = ThreadPool.RegisterWaitForSingleObject(showRequest, (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (MainWindow is Window w) { w.Show(); w.WindowState = WindowState.Normal; w.Activate(); }
        })), null, Timeout.Infinite, false);
        MainWindow.Show();if(activateVersion)UpdateInstall.Activate();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        signalWait?.Unregister(null); showRequest?.Dispose(); instance?.Dispose(); base.OnExit(e);
    }
}