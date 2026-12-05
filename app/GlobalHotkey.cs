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
    internal uint MessageValue => (Key << 16) | Modifiers;

    internal bool IsValid => IsStandaloneModifier || (Modifiers == 0 && Key is >= 0x70 and <= 0x7A) ||
        (Modifiers is > 0 and <= 15 && Key is > 0 and <= 0xFE &&
        Key is not (0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0x7B or
            0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5));

    internal bool IsDown(Func<int, bool> isDown) =>
        isDown((int)Key) &&
        ((Modifiers & Alt) == 0 || isDown(0x12)) &&
        ((Modifiers & Ctrl) == 0 || isDown(0x11)) &&
        ((Modifiers & Shift) == 0 || isDown(0x10)) &&
        ((Modifiers & Win) == 0 || isDown(0x5B) || isDown(0x5C));

    internal static bool TryParse(string? text, out HotkeyChord chord)
    {
        chord = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (Enum.TryParse<Key>(text.Trim(),true,out var single) && single is System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift or System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt)
        {
            chord = new(0,(uint)KeyInterop.VirtualKeyFromKey(single));
            return chord.IsValid;
        }
        if (Enum.TryParse<Key>(text.Trim(), true, out var functionKey) && Enum.GetNames<Key>().Contains(text.Trim(), StringComparer.OrdinalIgnoreCase) && functionKey is >= System.Windows.Input.Key.F1 and <= System.Windows.Input.Key.F11) { chord = new(0, (uint)KeyInterop.VirtualKeyFromKey(functionKey)); return chord.IsValid; }
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length is < 2 or > 5 || parts.Any(string.IsNullOrWhiteSpace)) return false;
        uint modifiers = 0;
        foreach (string part in parts.SkipLast(1))
        {
            uint value = part.ToUpperInvariant() switch
            {
                "ALT" => Alt,
                "CTRL" or "CONTROL" => Ctrl,
                "SHIFT" => Shift,
                "WIN" or "WINDOWS" => Win,
                _ => 0
            };
            if (value == 0 || (modifiers & value) != 0) return false;
            modifiers |= value;
        }
        string keyName = parts[^1];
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
}

// Only one registered chord at a time. Standalone Right Alt is opt-in and polls
// its own high-order key-state bit; no general keyboard hook or keyboard log.
internal sealed class HotkeyController(IHotkeyPlatform platform) : IDisposable
{
    private const int FirstId = 7549, MaxId = 0xBFFF;
    private int nextId = FirstId;
    private int? activeId;
    private HotkeyChord? active;
    private bool holdMode, held, armed, disposed; private bool dedicated;
    internal string LastError { get; private set; } = "";
    internal bool ShouldPoll => !disposed && !dedicated && (held || active?.IsStandaloneModifier == true);
    internal event Action? Pressed;
    internal event Action? Released;

    internal bool Configure(HotkeyChord chord, bool pushToTalk)
    {
        LastError = "";
        if (disposed || !chord.IsValid)
            return Fail("Некорректная или зарезервированная комбинация.");

        // Changing visual/language settings must not churn registration.
        if (active == chord && holdMode == pushToTalk) return true;
        if (held) return Fail("Сначала отпустите горячую клавишу.");
        if (active == chord)
        {
            holdMode = pushToTalk; if(chord.IsStandaloneModifier)armed=!platform.IsDown((int)chord.Key);
            return true;
        }

        int? newId = null;
        if (!chord.IsStandaloneModifier)
        {
            int id = nextId;
            nextId = nextId == MaxId ? FirstId : nextId + 1;
            // Register the requested chord first. On conflict the old shortcut survives.
            if (!platform.Register(id, chord))
                return Fail("Комбинация занята или зарезервирована Windows. Предыдущая сохранена.");
            newId = id;
        }
        if (activeId is int previousId && !platform.Unregister(previousId))
        {
            if (newId is int rollbackId) platform.Unregister(rollbackId);
            return Fail("Не удалось заменить предыдущую комбинацию.");
        }
        active = chord;
        activeId = newId;
        holdMode = pushToTalk;
        armed = !chord.IsStandaloneModifier || !platform.IsDown((int)chord.Key);
        return true;
    }

    private bool Fail(string message) { LastError = message; return false; }

    internal bool HandleMessage(int id, uint packed)
    {
        if (disposed || active is not HotkeyChord chord || activeId != id ||
            ((packed & 0xFFFF000F) != chord.MessageValue)) return false;
        if (holdMode)
        {
            // A delayed message for a chord already released must not start recording.
            if (held || !chord.IsDown(platform.IsDown)) return true;
            held = true;
        }
        Pressed?.Invoke();
        return true;
    }

    internal void SetDedicated(bool enabled) { dedicated = enabled; held = false; armed = true; }
    internal void DedicatedEdge(bool down)
    {
        if(disposed || !dedicated || active is not HotkeyChord chord || !chord.IsStandaloneModifier) return;
        if(down && !held) { held = true; Pressed?.Invoke(); }
        else if(!down && held) { held = false; if(holdMode) Released?.Invoke(); }
    }
    internal void Tick()
    {
        if (disposed || dedicated || active is not HotkeyChord chord) return;
        if (held)
        {
            if (!chord.IsDown(platform.IsDown))
            {
                held = false;
                armed = true;
                if (holdMode) Released?.Invoke();
            }
        }
        else if (chord.IsStandaloneModifier)
        {
            bool down = platform.IsDown((int)chord.Key);
            if (!down) armed = true;
            else if (armed)
            {
                armed = false;
                held = true;
                Pressed?.Invoke();
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        held = false;
        if (activeId is int id) platform.Unregister(id);
        activeId = null;
        active = null;
    }
}

internal sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;
    private readonly HwndSource source;
    private readonly DispatcherTimer timer;
    private readonly HotkeyController controller;
    private bool disposed; private DedicatedCtrlKey? dedicatedCtrl; private string setupError = "";

    internal event Action? Pressed;
    internal event Action? Released;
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
        timer.Tick += (_, _) => { controller.Tick(); RefreshTimer(); };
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
        bool useDedicated = modifiers == 0 && vk == 0xA3;
        DedicatedCtrlKey? candidate = null;
        if(useDedicated && dedicatedCtrl == null)
        {
            try { candidate = new DedicatedCtrlKey(source.Dispatcher, controller.DedicatedEdge); }
            catch { setupError = "Right Ctrl could not be reserved."; return false; }
        }
        bool ok = controller.Configure(new(modifiers, vk), pushToTalk);
        if(!ok) { candidate?.Dispose(); return false; }
        if(useDedicated)
        {
            if(dedicatedCtrl == null) { dedicatedCtrl = candidate; controller.SetDedicated(true); }
        }
        else if(dedicatedCtrl != null) { dedicatedCtrl.Dispose(); dedicatedCtrl = null; controller.SetDedicated(false); }
        RefreshTimer();
        return true;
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
        if (controller.ShouldPoll) timer.Start();
        else timer.Stop();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        dedicatedCtrl?.Dispose(); dedicatedCtrl = null; controller.Dispose();
        if (!source.IsDisposed) source.RemoveHook(Hook);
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
    }
}

