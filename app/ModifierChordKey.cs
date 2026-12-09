using System.Runtime.InteropServices;
using System.Windows.Threading;
namespace SparkSay;

internal enum ChordSignal
{
    None, Pressed, Released, Cancelled
}
internal enum ChordVerdict
{
    Pass, Swallow, SwallowAndReplay
}

// Decides what happens to each key event while a modifier-only chord such as
// Ctrl+Win is held for dictation. Once the chord is complete, Windows is told the
// modifiers were released and their further events are hidden, so dictated text
// is not taken for Ctrl+letter shortcuts. If another key joins at once (Ctrl+Win+Right
// switches desktops), the modifiers are pressed again and the key replayed after them.
internal sealed class ModifierChordFilter(HotkeyChord chord, Func<bool> othersDown, Func<int, bool>? stillDown = null)
{
    internal const long CancelWindow = 700;
    private const int MenuMask = 0xE8;
    private enum State
    {
        Idle, Engaged, Draining, Passthrough
    }
    private State state;
    // Chord keys physically down, and those whose press Windows has seen.
    private readonly List<int> physical = new(), passed = new();
    private long engagedAt;
    internal HotkeyChord Chord => chord;

    internal ChordVerdict Handle(int vk, bool down, long now, List<(int Vk, bool Up)> inject, out ChordSignal signal)
    {
        signal = ChordSignal.None;
        if (!chord.Covers(vk))
        {
            if (state != State.Engaged || !down || now - engagedAt > CancelWindow)
                return ChordVerdict.Pass;
            foreach (int key in physical)
                inject.Add((key, false));
            passed.Clear();
            passed.AddRange(physical);
            state = State.Passthrough;
            signal = ChordSignal.Cancelled;
            return ChordVerdict.SwallowAndReplay;
        }
        bool repeat = down && physical.Contains(vk);
        if (down && !repeat)
            physical.Add(vk);
        if (!down)
            physical.Remove(vk);
        switch (state)
        {
            case State.Idle:
                if (!down)
                {
                    passed.Remove(vk);
                    return ChordVerdict.Pass;
                }
                DropUnseenReleases(vk);
                if (repeat || passed.Contains(vk) || !Satisfied() || othersDown())
                {
                    if (!passed.Contains(vk))
                        passed.Add(vk);
                    return ChordVerdict.Pass;
                }
                // Releasing Win or Alt alone would open Start or the menu bar.
                if (passed.Any(k => k is 0x5B or 0x5C or 0xA4 or 0xA5))
                {
                    inject.Add((MenuMask, false));
                    inject.Add((MenuMask, true));
                }
                foreach (int key in passed)
                    inject.Add((key, true));
                passed.Clear();
                state = State.Engaged;
                engagedAt = now;
                signal = ChordSignal.Pressed;
                return ChordVerdict.Swallow;
            case State.Engaged:
                if (!down && !Satisfied())
                {
                    signal = ChordSignal.Released;
                    state = physical.Count == 0 ? State.Idle : State.Draining;
                }
                return ChordVerdict.Swallow;
            case State.Draining:
                if (physical.Count == 0)
                    state = State.Idle;
                return ChordVerdict.Swallow;
            default:
                DropUnseenReleases(vk);
                if (physical.Count == 0)
                {
                    state = State.Idle;
                    passed.Clear();
                }
                return ChordVerdict.Pass;
        }
    }

    // A key released while an elevated window or a UAC prompt had the keyboard never
    // reaches the hook, and would stay counted as held: a lone Win would then start a
    // dictation. Before the chord and after a cancel Windows was shown every press, so
    // its own key state tells which keys are really still down. While the chord is
    // hidden (Engaged, Draining) Windows believes the keys are up and cannot be asked.
    private void DropUnseenReleases(int current)
    {
        if (stillDown == null)
            return;
        physical.RemoveAll(key => key != current && !stillDown(key));
        passed.RemoveAll(key => !physical.Contains(key));
    }

    // The releases were not seen (the session was locked while the chord was held).
    internal bool Release()
    {
        bool held = state == State.Engaged;
        state = State.Idle;
        physical.Clear();
        passed.Clear();
        return held;
    }

    private bool Satisfied() =>
        ((chord.Modifiers & HotkeyChord.Ctrl) == 0 || physical.Any(k => k is 0xA2 or 0xA3)) &&
        ((chord.Modifiers & HotkeyChord.Alt) == 0 || physical.Any(k => k is 0xA4 or 0xA5)) &&
        ((chord.Modifiers & HotkeyChord.Shift) == 0 || physical.Any(k => k is 0xA0 or 0xA1)) &&
        ((chord.Modifiers & HotkeyChord.Win) == 0 || physical.Any(k => k is 0x5B or 0x5C));
}

// The hook for a held modifier-only chord. Like the dedicated right Ctrl, it runs
// on its own thread; other keys are only passed on, never stored.
internal sealed class ModifierChordKey : IDisposable
{
    private readonly Dispatcher dispatcher;
    private readonly Action<ChordSignal> signal;
    private readonly ModifierChordFilter filter;
    private readonly KeyboardHook hook;
    private readonly object gate = new();
    private readonly List<(int Vk, bool Up)> inject = new();
    private volatile bool disposed;
    internal HotkeyChord Chord => filter.Chord;

    internal ModifierChordKey(HotkeyChord chord, Dispatcher dispatcher, Action<ChordSignal> signal)
    {
        this.dispatcher = dispatcher;
        this.signal = signal;
        filter = new ModifierChordFilter(chord, () => GlobalHotkey.AnyOtherKeyDown(chord), GlobalHotkey.KeyDown);
        try
        {
            hook = new KeyboardHook("SparkSay chord hook", OnKey);
        }
        catch (InvalidOperationException)
        {
            throw new InvalidOperationException("Cannot watch the shortcut");
        }
    }

    private bool OnKey(nint message, nint data)
    {
        if (disposed)
            return false;
        int vk = Marshal.ReadInt32(data), scan = Marshal.ReadInt32(data, 4), flags = Marshal.ReadInt32(data, 8);
        // Injected events, including SparkSay's own, pass untouched.
        if ((flags & 0x10) != 0)
            return false;
        bool down = message is 0x100 or 0x104, up = message is 0x101 or 0x105;
        if (!down && !up)
            return false;
        ChordVerdict verdict;
        ChordSignal result;
        lock (gate)
        {
            inject.Clear();
            verdict = filter.Handle(vk, down, Environment.TickCount64, inject, out result);
            foreach (var (key, release) in inject)
                Send(key, 0, release, key is 0x5B or 0x5C or 0xA3 or 0xA5);
            if (verdict == ChordVerdict.SwallowAndReplay)
                Send(vk, scan, false, (flags & 1) != 0);
        }
        if (result != ChordSignal.None)
            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!disposed)
                    signal(result);
            }));
        return verdict != ChordVerdict.Pass;
    }

    private static void Send(int vk, int scan, bool up, bool extended) =>
        keybd_event((byte)vk, (byte)scan, (up ? 2u : 0u) | (extended ? 1u : 0u), 0);

    internal bool Release()
    {
        lock (gate)
            return !disposed && filter.Release();
    }

    // The session was unlocked or the computer woke up: the hook may have been removed meanwhile.
    internal void Refresh() => hook.Refresh();

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        hook.Dispose();
    }

    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);
}
