using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace SparkSay;

// The real window, the dictation panel and the dictionary card on a desktop of their own:
// nothing appears on the screen, and the keyboard and the mouse stay free.
// With a word on the command line only the checks that mention it run.
public partial class MainWindow
{
    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var log = Path.Combine(AppContext.BaseDirectory, "checks.log");
        if (args.FirstOrDefault() != "there")
            return HiddenDesktop.RunThere(log, args.FirstOrDefault() ?? "", TimeSpan.FromMinutes(5));
        using var writer = new StreamWriter(log) { AutoFlush = true };
        Console.SetOut(writer);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        int failed = 0;
        foreach (var (name, check) in Checks().Where(c => c.Name.Contains(args.ElementAtOrDefault(1) ?? "")))
            try
            {
                check();
                Console.WriteLine("PASS " + name);
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine("FAIL " + name + ": " + (ex is CheckFailed ? ex.Message : ex.ToString()));
            }
        Console.WriteLine(failed == 0 ? "Window checks passed." : $"Failed checks: {failed}");
        return failed;
    }

    private static IEnumerable<(string Name, Action Check)> Checks() =>
        [.. PanelChecks.All, .. ReachChecks, .. SettingsChecks, .. ListChecks, .. LookChecks, .. CardChecks];
}

internal sealed class CheckFailed(string message) : Exception(message);

internal static class Checking
{
    internal static void Require(bool condition, string otherwise)
    {
        if (!condition)
            throw new CheckFailed(otherwise);
    }

    // Lets the window lay itself out, draw and run its timers.
    internal static void Wait(int milliseconds = 60)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}

internal static class HiddenDesktop
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateProcessW")]
    private static extern bool CreateProcess(string? application, StringBuilder command, IntPtr process, IntPtr thread, bool inherit,
        uint flags, IntPtr environment, string? folder, ref StartupInfo start, out ProcessInfo info);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr process, out int code);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        internal int Size;
        internal string? Reserved, Desktop, Title;
        internal int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        internal short Show, Reserved2;
        internal IntPtr Reserved3, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        internal IntPtr Process, Thread;
        internal int ProcessId, ThreadId;
    }

    // Starts this program again on a desktop nobody sees and repeats what it reports.
    internal static int RunThere(string log, string only, TimeSpan limit)
    {
        const string name = "SparkSayChecks";
        const uint everything = 0x10000000;
        File.Delete(log);
        var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = name };
        if (CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, everything, IntPtr.Zero) == IntPtr.Zero
            || !CreateProcess(null, new StringBuilder($"\"{Environment.ProcessPath}\" there \"{only}\""), IntPtr.Zero, IntPtr.Zero, false,
                0, IntPtr.Zero, null, ref start, out var info))
        {
            Console.WriteLine("No hidden desktop: error " + Marshal.GetLastWin32Error());
            return 1;
        }
        bool ended = WaitForSingleObject(info.Process, (uint)limit.TotalMilliseconds) == 0;
        if (!ended)
            TerminateProcess(info.Process, 1);
        if (File.Exists(log))
            Console.Write(File.ReadAllText(log));
        if (!ended)
            Console.WriteLine("The checks did not end in time.");
        return ended && GetExitCodeProcess(info.Process, out int code) ? code : 1;
    }
}
