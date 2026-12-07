using System.Runtime.InteropServices;
using System.Windows.Threading;
namespace SparkSay;

// A dedicated dictation key: only the selected right Ctrl is reserved. Other
// keyboard input is passed through immediately, not stored or inspected.
// The hook lives on its own thread: every keystroke in the system waits for it,
// so a busy interface thread must never be in that path, and Windows silently
// removes a hook that answers too slowly.
internal sealed class DedicatedCtrlKey : IDisposable
{
    private const int RightCtrl = 0xA3;
    private const uint WmQuit = 0x0012;
    private readonly Dispatcher dispatcher;
    private readonly Action<bool> edge;
    private readonly KeyboardProc callback;
    private readonly Thread thread;
    private readonly ManualResetEventSlim ready = new();
    private nint hook;
    private uint threadId;
    // `down` is written by the hook thread and by Release on the interface thread.
    private volatile bool down;
    private bool armed;
    private volatile bool disposed;
    internal DedicatedCtrlKey(Dispatcher dispatcher, Action<bool> edge)
    {
        this.dispatcher = dispatcher;
        this.edge = edge;
        callback = OnKey;
        armed = (GetAsyncKeyState(RightCtrl) & 0x8000) == 0;
        // Every keystroke in the system waits for this thread: it must not queue behind busy decoding threads.
        thread = new Thread(Run) { IsBackground = true, Name = "SparkSay right Ctrl hook", Priority = ThreadPriority.Highest };
        thread.Start();
        ready.Wait();
        if (hook == 0)
            throw new InvalidOperationException("Cannot reserve Right Ctrl");
    }
    private void Run()
    {
        threadId = GetCurrentThreadId();
        // Create this thread's message queue before anything can be posted to it.
        PeekMessage(out _, 0, 0, 0, 0);
        hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        ready.Set();
        if (hook == 0)
            return;
        // The hook is called from inside GetMessage; the loop ends on WM_QUIT.
        try
        {
            while (GetMessage(out _, 0, 0, 0) > 0)
            {
            }
        }
        finally
        {
            UnhookWindowsHookEx(hook);
        }
    }
    private nint OnKey(int code, nint message, nint data)
    {
        if (code < 0 || disposed || Marshal.ReadInt32(data) != RightCtrl)
            return CallNextHookEx(hook, code, message, data);
        // Ignore injected events, including SparkSay's own standard text input.
        if ((Marshal.ReadInt32(data, 8) & 0x10) != 0)
            return CallNextHookEx(hook, code, message, data);
        bool press = message == 0x100 || message == 0x104;
        bool release = message == 0x101 || message == 0x105;
        if (!armed)
        {
            if (release)
                armed = true;
            return CallNextHookEx(hook, code, message, data);
        }
        if (!press && !release)
            return CallNextHookEx(hook, code, message, data);
        if (press && !down)
        {
            down = true;
            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!disposed)
                    edge(true);
            }));
        }
        if (release && down)
        {
            down = false;
            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!disposed)
                    edge(false);
            }));
        }
        return 1;
    }
    // The release was not seen (the session was locked while the key was held).
    // Returns true when the key was considered held.
    internal bool Release()
    {
        if (disposed || !down)
            return false;
        down = false;
        return true;
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        if (hook != 0)
        {
            PostThreadMessage(threadId, WmQuit, 0, 0);
            thread.Join(2000);
        }
    }
    private delegate nint KeyboardProc(int code, nint message, nint data);
    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        internal nint Window;
        internal uint Id;
        internal nint WParam, LParam;
        internal uint Time;
        internal int X, Y;
    }
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, KeyboardProc callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, nint window, uint first, uint last);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, nint window, uint first, uint last, uint remove);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint message, nint wParam, nint lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
