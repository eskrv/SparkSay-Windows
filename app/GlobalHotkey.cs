using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace SparkSay;

internal readonly record struct HotkeyChord(uint Modifiers, uint Key)
{
    internal const uint Alt = 1, Ctrl = 2, Shift = 4, Win = 8;
    internal const uint RightAlt = 0xA5;
    internal bool IsStandaloneModifier => Modifiers == 0 && Key is >= 0xA0 and <= 0xA5;
    // Two or more modifiers with no other key, such as Ctrl+Win. Windows cannot
    // register these, so they are polled like a standalone modifier.
    internal bool IsModifierOnly => Key == 0 && Modifiers is > 0 and <= 15 && System.Numerics.BitOperations.PopCount(Modifiers) >= 2;
    internal bool IsPolled => IsStandaloneModifier || IsModifierOnly;
    // Releasing Win or Alt on its own opens Start or the menu bar.
    internal bool NeedsMenuMask => IsModifierOnly && (Modifiers & (Win | Alt)) != 0;
    internal uint MessageValue => (Key << 16) | Modifiers;

    internal bool IsValid => IsStandaloneModifier || IsModifierOnly || (Modifiers == 0 && Key is >= 0x70 and <= 0x7A) ||
        (Modifiers is > 0 and <= 15 && Key is > 0 and <= 0xFE &&
        Key is not (0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0x7B or
            0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5));

    internal bool IsDown(Func<int, bool> isDown) =>
        (Key == 0 || isDown((int)Key)) &&
        ((Modifiers & Alt) == 0 || isDown(0x12)) &&
        ((Modifiers & Ctrl) == 0 || isDown(0x11)) &&
        ((Modifiers & Shift) == 0 || isDown(0x10)) &&
        ((Modifiers & Win) == 0 || isDown(0x5B) || isDown(0x5C));

    // Keys that belong to the chord itself, including left/right and generic variants.
    internal bool Covers(int vk)
    {
        if (Key != 0 && vk == Key)
            return true;
        if (Key is 0xA0 or 0xA1 && vk == 0x10 || Key is 0xA2 or 0xA3 && vk == 0x11 || Key is 0xA4 or 0xA5 && vk == 0x12)
            return true;
        return (Modifiers & Shift) != 0 && vk is 0x10 or 0xA0 or 0xA1 ||
            (Modifiers & Ctrl) != 0 && vk is 0x11 or 0xA2 or 0xA3 ||
            (Modifiers & Alt) != 0 && vk is 0x12 or 0xA4 or 0xA5 ||
            (Modifiers & Win) != 0 && vk is 0x5B or 0x5C;
    }

    private static uint ModifierValue(string part) => part.ToUpperInvariant() switch
    {
        "ALT" => Alt,
        "CTRL" or "CONTROL" => Ctrl,
        "SHIFT" => Shift,
        "WIN" or "WINDOWS" => Win,
        _ => 0
    };

    internal static bool TryParse(string? text, out HotkeyChord chord)
    {
        chord = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;
        if (Enum.TryParse<Key>(text.Trim(), true, out var single)
            && single is System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift or System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt)
        {
            chord = new(0, (uint)KeyInterop.VirtualKeyFromKey(single));
            return chord.IsValid;
        }
        if (Enum.TryParse<Key>(text.Trim(), true, out var functionKey)
            && Enum.GetNames<Key>().Contains(text.Trim(), StringComparer.OrdinalIgnoreCase)
            && functionKey is >= System.Windows.Input.Key.F1 and <= System.Windows.Input.Key.F11)
        {
            chord = new(0, (uint)KeyInterop.VirtualKeyFromKey(functionKey));
            return chord.IsValid;
        }
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length is < 2 or > 5 || parts.Any(string.IsNullOrWhiteSpace))
            return false;
        uint modifiers = 0;
        foreach (string part in parts.SkipLast(1))
        {
            uint value = ModifierValue(part);
            if (value == 0 || (modifiers & value) != 0)
                return false;
            modifiers |= value;
        }
        string keyName = parts[^1];
        if (ModifierValue(keyName) is var lastModifier && lastModifier != 0)
        {
            if ((modifiers & lastModifier) != 0)
                return false;
            chord = new(modifiers | lastModifier, 0);
            return chord.IsValid;
        }
        if (!Enum.GetNames<Key>().Contains(keyName, StringComparer.OrdinalIgnoreCase) ||
            !Enum.TryParse<Key>(keyName, true, out var key) ||
            key is System.Windows.Input.Key.None or System.Windows.Input.Key.System or System.Windows.Input.Key.ImeProcessed or System.Windows.Input.Key.DeadCharProcessed)
            return false;
        chord = new(modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
        return chord.IsValid;
    }
}

internal interface IHotkeyPlatform
{
    bool Register(int id, HotkeyChord chord);
    bool Unregister(int id);
    bool IsDown(int vk);
    // True while any key or mouse button outside the chord is down.
    bool AnyOtherKeyDown(HotkeyChord chord);
    // Keeps a Win or Alt release from opening Start or the menu bar.
    void MaskMenu();
}

// Only one registered chord at a time. A standalone modifier is opt-in and polls
// its own high-order key-state bit; no general keyboard hook or keyboard log.
// While that modifier is down, other keys are checked only as "is anything else
// down", so that a shortcut such as Ctrl+C is not taken for a dictation.
internal sealed class HotkeyController(IHotkeyPlatform platform, Func<long>? clock = null) : IDisposable
{
    private const int FirstId = 7549, MaxId = 0xBFFF;
    // A lone modifier toggles on a tap no longer than TapLimit. A hold is dropped
    // when another key joins it within ChordWindow milliseconds.
    private const long TapLimit = 600, ChordWindow = 700;
    private readonly Func<long> now = clock ?? (() => Environment.TickCount64);
    private int nextId = FirstId;
    private int? activeId;
    private HotkeyChord? active;
    private bool holdMode, held, armed, disposed;
    private bool dedicated;
    private bool tapping;
    private long pressedAt;
    internal string LastError { get; private set; } = "";
    internal bool ShouldPoll => !disposed && !dedicated && (held || active?.IsPolled == true);
    internal event Action? Pressed;
    internal event Action? Released;
    // The hold that just started belongs to a shortcut; discard its dictation.
    internal event Action? Cancelled;

    internal bool Configure(HotkeyChord chord, bool pushToTalk)
    {
        LastError = "";
        if (disposed || !chord.IsValid)
            return Fail("Некорректная или зарезервированная комбинация.");

        // Changing visual/language settings must not churn registration.
        if (active == chord && holdMode == pushToTalk)
            return true;
        if (held)
            return Fail("Сначала отпустите горячую клавишу.");
        if (active == chord)
        {
            holdMode = pushToTalk;
            tapping = false;
            if (chord.IsPolled)
                armed = !chord.IsDown(platform.IsDown);
            return true;
        }

        int? newId = null;
        if (!chord.IsPolled)
        {
            int id = nextId;
            nextId = nextId == MaxId ? FirstId : nextId + 1;
            // Register the requested chord first. On conflict the old shortcut survives.
            if (!platform.Register(id, chord))
                return Fail("Комбинация занята или зарезервирована Windows." + (active == null ? "" : " Предыдущая сохранена."));
            newId = id;
        }
        if (activeId is int previousId && !platform.Unregister(previousId))
        {
            if (newId is int rollbackId)
                platform.Unregister(rollbackId);
            return Fail("Не удалось заменить предыдущую комбинацию.");
        }
        active = chord;
        activeId = newId;
        holdMode = pushToTalk;
        tapping = false;
        armed = !chord.IsPolled || !chord.IsDown(platform.IsDown);
        return true;
    }

    private bool Fail(string message)
    {
        LastError = message;
        return false;
    }

    internal bool HandleMessage(int id, uint packed)
    {
        if (disposed || active is not HotkeyChord chord || activeId != id ||
            ((packed & 0xFFFF000F) != chord.MessageValue))
            return false;
        if (holdMode)
        {
            // A delayed message for a chord already released must not start recording.
            if (held || !chord.IsDown(platform.IsDown))
                return true;
            held = true;
        }
        Pressed?.Invoke();
        return true;
    }

    internal void SetDedicated(bool enabled)
    {
        dedicated = enabled;
        held = false;
        tapping = false;
        armed = true;
    }
    internal void DedicatedEdge(bool down)
    {
        if (disposed || !dedicated || active is not HotkeyChord chord || !chord.IsPolled)
            return;
        if (down && !held)
        {
            held = true;
            Pressed?.Invoke();
        }
        else if (!down && held)
        {
            held = false;
            if (holdMode)
                Released?.Invoke();
        }
    }
    // The dedicated chord turned out to be part of a shortcut (Ctrl+Win+Right).
    internal void DedicatedCancel()
    {
        if (disposed || !dedicated || !held)
            return;
        held = false;
        Cancelled?.Invoke();
    }
    internal void Tick()
    {
        if (disposed || dedicated || active is not HotkeyChord chord)
            return;
        if (held)
        {
            if (!chord.IsDown(platform.IsDown))
            {
                held = false;
                armed = true;
                if (holdMode)
                    Released?.Invoke();
            }
            else if (chord.IsPolled && holdMode && now() - pressedAt <= ChordWindow && platform.AnyOtherKeyDown(chord))
            {
                // The modifier turned out to be part of a shortcut; wait for its release.
                held = false;
                armed = false;
                Cancelled?.Invoke();
            }
        }
        else if (chord.IsPolled)
        {
            if (!chord.IsDown(platform.IsDown))
            {
                bool tapped = tapping && now() - pressedAt <= TapLimit;
                tapping = false;
                armed = true;
                if (tapped)
                    Pressed?.Invoke();
            }
            else if (armed)
            {
                armed = false;
                // Joining keys that are already down makes it a chord, not a dictation key.
                if (platform.AnyOtherKeyDown(chord))
                    return;
                if (chord.NeedsMenuMask)
                    platform.MaskMenu();
                pressedAt = now();
                if (holdMode)
                {
                    held = true;
                    Pressed?.Invoke();
                }
                else
                    tapping = true;
            }
            else if (tapping && platform.AnyOtherKeyDown(chord))
                tapping = false;
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        held = false;
        if (activeId is int id)
            platform.Unregister(id);
        activeId = null;
        active = null;
    }
}

// The dictation key pressed while the previous dictation is still being finished.
// The press is kept, and the next dictation starts as soon as that work ends.
internal sealed class QueuedPress
{
    // In toggle mode a press this soon after the one that stopped the dictation repeats
    // that press (an impatient double press); it does not ask for another dictation.
    internal const long RepeatWindow = 500;
    private bool waiting;
    // A held key waits until it is released; in toggle mode a second press takes the first back.
    // sinceStop: milliseconds since the previous dictation began to be finished.
    internal void Press(bool hold, long sinceStop)
    {
        if (hold)
            waiting = true;
        else if (sinceStop >= RepeatWindow)
            waiting = !waiting;
    }
    // The held key went up, or turned out to be part of a shortcut, before recording could start.
    internal void Release() => waiting = false;
    internal bool Take()
    {
        bool taken = waiting;
        waiting = false;
        return taken;
    }
}

internal sealed class GlobalHotkey : IDisposable
{
    // The line beside the status on the dictation page. A shortcut that could not be
    // registered (another program holds it) is reported instead of being offered.
    internal static string Hint(string hotkey, bool hold, bool working) => working
        ? (hold ? "Удерживайте " : "Нажмите ") + hotkey + " в любом поле"
        : hotkey + " не работает: выберите другое сочетание в настройках";
    private const int WmHotkey = 0x0312;
    private readonly HwndSource source;
    private readonly DispatcherTimer timer;
    private readonly HotkeyController controller;
    private bool disposed;
    private DedicatedCtrlKey? dedicatedCtrl;
    private ModifierChordKey? chordHook;
    private string setupError = "";

    internal event Action? Pressed;
    internal event Action? Released;
    internal event Action? Cancelled;
    internal string LastError => string.IsNullOrEmpty(setupError) ? controller.LastError : setupError;

    internal GlobalHotkey(HwndSource source)
    {
        this.source = source;
        timer = new DispatcherTimer(DispatcherPriority.Input, source.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(25)
        };
        controller = new HotkeyController(new Win32HotkeyPlatform(source.Handle));
        controller.Pressed += () => Pressed?.Invoke();
        controller.Released += () => Released?.Invoke();
        controller.Cancelled += () => Cancelled?.Invoke();
        // Keys released on the lock screen or a UAC prompt never reach the hook:
        // a held dedicated key would keep recording behind the lock screen.
        Microsoft.Win32.SystemEvents.SessionSwitch += SessionSwitched;
        Microsoft.Win32.SystemEvents.PowerModeChanged += PowerChanged;
        timer.Tick += (_, _) =>
        {
            controller.Tick();
            RefreshTimer();
        };
        source.AddHook(Hook);
    }

    internal static bool TryParse(string? text, out uint modifiers, out uint vk)
    {
        bool ok = HotkeyChord.TryParse(text, out var chord);
        modifiers = chord.Modifiers;
        vk = chord.Key;
        return ok;
    }

    internal bool Configure(uint modifiers, uint vk, bool pushToTalk)
    {
        setupError = "";
        var chord = new HotkeyChord(modifiers, vk);
        bool useDedicated = modifiers == 0 && vk == 0xA3;
        // A held Ctrl+Win is hidden from Windows so that text can stream while it is down.
        bool useChordHook = chord.IsModifierOnly && pushToTalk;
        DedicatedCtrlKey? candidate = null;
        ModifierChordKey? chordCandidate = null;
        if (useDedicated && dedicatedCtrl == null)
        {
            try
            {
                candidate = new DedicatedCtrlKey(source.Dispatcher, controller.DedicatedEdge);
            }
            catch (Exception ex)
            {
                DeliveryLog.Write("hotkey:hook-failed " + ex.GetType().Name);
                setupError = "Не удалось занять правый Ctrl. Выберите другую клавишу.";
                return false;
            }
        }
        if (useChordHook && chordHook?.Chord != chord)
        {
            try
            {
                chordCandidate = new ModifierChordKey(chord, source.Dispatcher, ChordSignalled);
            }
            catch (Exception ex)
            {
                DeliveryLog.Write("hotkey:hook-failed " + ex.GetType().Name);
                setupError = "Не удалось отслеживать сочетание. Выберите другое.";
                return false;
            }
        }
        bool wasDedicated = dedicatedCtrl != null || chordHook != null;
        bool ok = controller.Configure(chord, pushToTalk);
        if (!ok)
        {
            candidate?.Dispose();
            chordCandidate?.Dispose();
            return false;
        }
        if (useDedicated)
        {
            if (dedicatedCtrl == null)
                dedicatedCtrl = candidate;
        }
        else if (dedicatedCtrl != null)
        {
            dedicatedCtrl.Dispose();
            dedicatedCtrl = null;
        }
        if (useChordHook)
        {
            if (chordCandidate != null)
            {
                chordHook?.Dispose();
                chordHook = chordCandidate;
            }
        }
        else if (chordHook != null)
        {
            chordHook.Dispose();
            chordHook = null;
        }
        bool isDedicated = dedicatedCtrl != null || chordHook != null;
        if (isDedicated != wasDedicated)
            controller.SetDedicated(isDedicated);
        RefreshTimer();
        return true;
    }

    private void ChordSignalled(ChordSignal signal)
    {
        if (signal == ChordSignal.Pressed)
            controller.DedicatedEdge(true);
        else if (signal == ChordSignal.Released)
            controller.DedicatedEdge(false);
        else if (signal == ChordSignal.Cancelled)
            controller.DedicatedCancel();
    }

    private nint Hook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmHotkey && controller.HandleMessage((int)wParam, unchecked((uint)lParam)))
        {
            handled = true;
            RefreshTimer();
        }
        return 0;
    }

    private void RefreshTimer()
    {
        if (controller.ShouldPoll)
            timer.Start();
        else
            timer.Stop();
    }

    // Windows may have removed the keyboard hooks while the session was locked or the
    // computer slept (it does so when a hook answers too slowly, and tells nobody).
    private void RefreshHooks() => source.Dispatcher.BeginInvoke(new Action(() =>
    {
        if (disposed)
            return;
        dedicatedCtrl?.Refresh();
        chordHook?.Refresh();
    }));

    private void PowerChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            RefreshHooks();
    }

    private void SessionSwitched(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionUnlock or Microsoft.Win32.SessionSwitchReason.ConsoleConnect or Microsoft.Win32.SessionSwitchReason.RemoteConnect)
            RefreshHooks();
        if (e.Reason is not (Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect))
            return;
        source.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (disposed)
                return;
            bool wasHeld = dedicatedCtrl?.Release() == true;
            if (chordHook?.Release() == true)
                wasHeld = true;
            if (wasHeld)
                controller.DedicatedEdge(false);
        }));
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        Microsoft.Win32.SystemEvents.SessionSwitch -= SessionSwitched;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= PowerChanged;
        timer.Stop();
        dedicatedCtrl?.Dispose();
        dedicatedCtrl = null;
        chordHook?.Dispose();
        chordHook = null;
        controller.Dispose();
        if (!source.IsDisposed)
            source.RemoveHook(Hook);
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);
    // An unassigned key (as other hotkey tools do): Start and the menu bar
    // open on a Win or Alt release only when nothing was pressed with it.
    internal static void SendMenuMask()
    {
        keybd_event(0xE8, 0, 0, 0);
        keybd_event(0xE8, 0, 2, 0);
    }

    private sealed class Win32HotkeyPlatform(nint hwnd) : IHotkeyPlatform
    {
        private const uint ModNoRepeat = 0x4000;
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(nint hwnd, int id);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vk);

        public bool Register(int id, HotkeyChord chord) =>
            RegisterHotKey(hwnd, id, chord.Modifiers | ModNoRepeat, chord.Key);
        public bool Unregister(int id) => UnregisterHotKey(hwnd, id);
        public bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
        public void MaskMenu() => SendMenuMask();
        public bool AnyOtherKeyDown(HotkeyChord chord) => GlobalHotkey.AnyOtherKeyDown(chord);
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);
    // The key as Windows sees it: presses hidden by a hook do not count.
    internal static bool KeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
    internal static bool AnyOtherKeyDown(HotkeyChord chord)
    {
        int key = (int)chord.Key;
        for (int vk = 1; vk < 0xFF; vk++)
        {
            if (chord.Covers(vk))
                continue;
            // AltGr arrives as right Alt together with a synthetic left Ctrl.
            if (key == 0xA5 && vk is 0xA2 or 0x11)
                continue;
            // Reserved codes, and VK_PACKET, which carries injected text rather than a key.
            if (vk is 0x07 or 0x0A or 0x0B or 0x0E or 0x0F or 0xE7 or 0xE8)
                continue;
            if ((GetAsyncKeyState(vk) & 0x8000) != 0)
                return true;
        }
        return false;
    }
}
