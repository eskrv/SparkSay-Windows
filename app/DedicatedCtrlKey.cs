using System.Runtime.InteropServices;
using System.Windows.Threading;
namespace SparkSay;

// A low-level keyboard hook on a thread of its own. Every keystroke in the system waits
// for that thread, so a busy interface thread must never be in that path.
// Windows silently removes a hook that answered too slowly (a system under load, waking
// from sleep) and tells nobody: the dictation key would then do nothing until SparkSay
// is restarted. Nothing reports the removal, so a hook that has not been called for a
// while is installed afresh. If it was alive, nothing changes; if it was gone, the key
// works again within seconds. A held key repeats, so this never happens during a hold.
internal sealed class KeyboardHook : IDisposable
{
    // A hook not called for Silence milliseconds is installed afresh; this is looked at every CheckEvery.
    internal const long Silence = 20000, CheckEvery = 5000;
    private const uint WmQuit = 0x0012, WmTimer = 0x0113, WmRefresh = 0x8001;
    // message, data: true keeps the key event from other programs.
    private readonly Func<nint, nint, bool> swallow;
    private readonly KeyboardProc callback;
    private readonly Thread thread;
    private readonly ManualResetEventSlim ready = new();
    private readonly long silence, checkEvery;
    private nint hook;
    private uint threadId;
    // When the hook was last called, or installed.
    private long lastCall;
    private volatile bool disposed;

    internal KeyboardHook(string name, Func<nint, nint, bool> swallow, long silence = Silence, long checkEvery = CheckEvery)
    {
        this.swallow = swallow;
        this.silence = silence;
        this.checkEvery = checkEvery;
        callback = OnKey;
        // Every keystroke in the system waits for this thread: it must not queue behind busy decoding threads.
        thread = new Thread(Run) { IsBackground = true, Name = name, Priority = ThreadPriority.Highest };
        thread.Start();
        ready.Wait();
        if (hook == 0)
            throw new InvalidOperationException("Cannot watch the keyboard");
    }

    private void Run()
    {
        threadId = GetCurrentThreadId();
        // Create this thread's message queue before anything can be posted to it.
        PeekMessage(out _, 0, 0, 0, 0);
        hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        Volatile.Write(ref lastCall, Environment.TickCount64);
        ready.Set();
        if (hook == 0)
            return;
        nuint timer = SetTimer(0, 0, (uint)checkEvery, 0);
        // The hook is called from inside GetMessage; the loop ends on WM_QUIT.
        try
        {
            while (GetMessage(out var message, 0, 0, 0) > 0)
            {
                if (message.Id == WmRefresh
                    || message.Id == WmTimer && Environment.TickCount64 - Volatile.Read(ref lastCall) >= silence)
                    Reinstall();
            }
        }
        finally
        {
            KillTimer(0, timer);
            UnhookWindowsHookEx(hook);
        }
    }

    // Runs on the hook's own thread between two messages, so no key is handled half-way.
    // The new hook is in place before the old one goes: no key passes unseen.
    private void Reinstall()
    {
        nint fresh = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        if (fresh == 0)
            return;
        UnhookWindowsHookEx(hook);
        hook = fresh;
        Volatile.Write(ref lastCall, Environment.TickCount64);
    }

    // Asks for a fresh hook now: the session was unlocked or the computer woke up.
    internal void Refresh()
    {
        if (!disposed && hook != 0)
            PostThreadMessage(threadId, WmRefresh, 0, 0);
    }

    private nint OnKey(int code, nint message, nint data)
    {
        Volatile.Write(ref lastCall, Environment.TickCount64);
        return code < 0 || disposed || !swallow(message, data) ? CallNextHookEx(hook, code, message, data) : 1;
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
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, nint window, uint first, uint last);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, nint window, uint first, uint last, uint remove);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nuint SetTimer(nint window, nuint id, uint milliseconds, nint callback);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint window, nuint id);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}

// A dedicated dictation key: only the selected right Ctrl is reserved. Other
// keyboard input is passed through immediately, not stored or inspected.
internal sealed class DedicatedCtrlKey : IDisposable
{
    private const int RightCtrl = 0xA3;
    private readonly Dispatcher dispatcher;
    private readonly Action<bool> edge;
    private readonly KeyboardHook hook;
    private readonly DedicatedKeyState state;
    private volatile bool disposed;
    internal DedicatedCtrlKey(Dispatcher dispatcher, Action<bool> edge)
    {
        this.dispatcher = dispatcher;
        this.edge = edge;
        state = new DedicatedKeyState((GetAsyncKeyState(RightCtrl) & 0x8000) == 0);
        try
        {
            hook = new KeyboardHook("SparkSay right Ctrl hook", OnKey);
        }
        catch (InvalidOperationException)
        {
            throw new InvalidOperationException("Cannot reserve Right Ctrl");
        }
    }
    private bool OnKey(nint message, nint data)
    {
        if (disposed || Marshal.ReadInt32(data) != RightCtrl)
            return false;
        // Ignore injected events, including SparkSay's own standard text input.
        if ((Marshal.ReadInt32(data, 8) & 0x10) != 0)
            return false;
        bool kept = state.Handle(message == 0x100 || message == 0x104, message == 0x101 || message == 0x105, out bool? went);
        if (went is bool pressed)
            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!disposed)
                    edge(pressed);
            }));
        return kept;
    }
    // The release was not seen (the session was locked while the key was held).
    // Returns true when the key was considered held.
    internal bool Release() => !disposed && state.Release();
    // The session was unlocked or the computer woke up: the hook may have been removed meanwhile.
    internal void Refresh() => hook.Refresh();
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        hook.Dispose();
    }
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
}

// What happens to each event of the reserved key. `armed` is false when the key was
// already down at the moment it was reserved: it is left alone until it is released.
internal sealed class DedicatedKeyState(bool armed)
{
    // Written by the hook thread and by Release on the interface thread.
    private volatile bool down;
    private bool armed = armed;
    // True keeps the event from other programs. `went` says the key went down (true)
    // or up (false) for dictation.
    internal bool Handle(bool press, bool release, out bool? went)
    {
        went = null;
        if (!armed)
        {
            if (release)
                armed = true;
            return false;
        }
        if (!press && !release)
            return false;
        if (press && !down)
        {
            down = true;
            went = true;
        }
        if (release)
        {
            // A release whose press went by unseen is not kept: other programs saw the
            // press, and without its release the key would stay down for them.
            if (!down)
                return false;
            down = false;
            went = false;
        }
        return true;
    }
    internal bool Release()
    {
        if (!down)
            return false;
        down = false;
        return true;
    }
}
