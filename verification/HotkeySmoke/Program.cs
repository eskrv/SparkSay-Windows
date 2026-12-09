using SparkSay;

static void Require(bool condition, string message)
{
    if (!condition)
        throw new Exception(message);
}
static HotkeyChord Parse(string value)
{
    Require(HotkeyChord.TryParse(value, out var c), "Parse " + value);
    return c;
}
var first = Parse("Ctrl+Shift+Space");
Require(first.Modifiers == 6 && first.Key == 0x20, "default");
Require(Parse("alt + F9").Modifiers == 1, "case whitespace");
Require(Parse("Ctrl+Alt+Shift+F2").Modifiers == 7, "triple");
Require(Parse("win+shift+Z").Modifiers == 12, "win chord");
Require(Parse("RightAlt").IsStandaloneModifier, "right Alt");
foreach (string bad in new[] { "",
    "Ctrl",
    "Space",
    "Ctrl+RightAlt",
    "Ctrl+F12",
    "Control+Ctrl+F9",
    "Unknown+F4",
    "Ctrl+123",
    "Ctrl++A",
    "Alt+Win+LeftShift" })
    Require(!HotkeyChord.TryParse(bad, out _), "invalid " + bad);

var native = new FakePlatform();
using var ctl = new HotkeyController(native);
int press = 0, release = 0;
ctl.Pressed += () => press++;
ctl.Released += () => release++;
Require(ctl.Configure(first, false), "register toggle");
int oldId = native.Active.Single().Key;
Require(!ctl.ShouldPoll, "toggle does not poll");
Require(ctl.HandleMessage(oldId, first.MessageValue), "toggle handled");
Require(press == 1 && release == 0, "toggle event");
Require(ctl.Configure(first, false) && native.RegisterCount == 1, "same options don't reregister");
var other = Parse("Alt+F9");
native.Conflict = true;
Require(!ctl.Configure(other, false) && native.Active.Single().Key == oldId, "conflict preserves old");
Require(ctl.HandleMessage(oldId, first.MessageValue) && press == 2, "old works");
native.Conflict = false;
Require(ctl.Configure(other, true) && native.Active.Count == 1, "switch chord");
var currentId = native.Active.Single().Key;
Require(currentId != oldId, "new message ID");
Require(!ctl.HandleMessage(oldId, first.MessageValue) && !ctl.HandleMessage(currentId, first.MessageValue), "stale messages rejected");
Require(ctl.HandleMessage(currentId, other.MessageValue) && press == 2 && !ctl.ShouldPoll, "released before message ignored");
native.Down.Add(0x12);
native.Down.Add((int)other.Key);
Require(ctl.HandleMessage(currentId, other.MessageValue) && press == 3 && ctl.ShouldPoll, "hold begins");
Require(ctl.HandleMessage(currentId, other.MessageValue) && press == 3, "duplicate hold ignored");
Require(!ctl.Configure(first, true), "busy hold protected");
native.Down.Remove(0x12); // Key remains down but releasing a required modifier stops dictation.
ctl.Tick();
Require(release == 1 && !ctl.ShouldPoll, "release any modifier");
Require(ctl.Configure(first, true), "switch after release");
var controlId = native.Active.Single().Key;
native.Down.Clear();
native.Down.UnionWith(new[] { 0x10, 0x11, 0x20 });
Require(ctl.HandleMessage(controlId, first.MessageValue) && press == 4, "combined hold");
native.Down.Remove(0x20);
ctl.Tick();
Require(release == 2, "release action key");
var right = Parse("RightAlt");
Require(ctl.Configure(right, false), "RightAlt toggle accepted");
native.Down.Clear();
native.Down.Add(0xA5);
native.Polled.Clear();
Require(ctl.Configure(right, true) && native.Active.Count == 0 && ctl.ShouldPoll, "right Alt opt-in");
ctl.Tick();
Require(press == 4, "already-down right Alt does not start");
native.Down.Clear();
ctl.Tick();
native.Down.Add(0xA5);
ctl.Tick();
ctl.Tick();
Require(press == 5, "right Alt rising edge");
native.Down.Clear();
ctl.Tick();
ctl.Tick();
Require(release == 3, "right Alt falling edge");
Require(native.Polled.All(x => x == 0xA5), "only selected modifier polled");
var rightCtrl = Parse("RightCtrl");
Require(rightCtrl.Key == 0xA3 && rightCtrl.IsStandaloneModifier, "right Ctrl parsed distinctly");
Require(ctl.Configure(rightCtrl, true), "right Ctrl hold");
native.Polled.Clear();
native.Down.Add(0xA2);
ctl.Tick();
Require(press == 5, "left Ctrl not trigger");
native.Down.Clear();
ctl.Tick();
native.Down.Add(0xA3);
ctl.Tick();
Require(press == 6, "right Ctrl press");
native.Down.Clear();
ctl.Tick();
Require(release == 4, "right Ctrl release");
Require(native.Polled.All(x => x == 0xA3), "only chosen modifier polled");
Require(ctl.Configure(rightCtrl, false), "right Ctrl toggle");
native.Down.Add(0xA3);
ctl.Tick();
native.Down.Clear();
ctl.Tick();
Require(press == 7 && release == 4, "right Ctrl toggle no release callback");
var f8 = Parse("F8");
Require(f8.Key == 0x77 && f8.Modifiers == 0 && !f8.IsStandaloneModifier, "single function key");
Require(!HotkeyChord.TryParse("F12", out _), "F12 reserved");
Require(ctl.Configure(f8, true), "F8 hold register");
var f8id = native.Active.Single().Key;
native.Down.Clear();
native.Down.Add(0x77);
Require(ctl.HandleMessage(f8id, f8.MessageValue) && press == 8, "F8 press");
native.Down.Clear();
ctl.Tick();
Require(release == 5, "F8 release");
Require(ctl.Configure(rightCtrl, true), "dedicated right Ctrl mode");
ctl.SetDedicated(true);
var prevPress = press;
var prevRelease = release;
ctl.DedicatedEdge(true);
ctl.DedicatedEdge(true);
ctl.Tick();
Require(press == prevPress + 1 && !ctl.ShouldPoll, "one press, no polling");
ctl.DedicatedEdge(false);
ctl.DedicatedEdge(false);
Require(release == prevRelease + 1, "one release");
ctl.SetDedicated(false);
Require(ctl.Configure(first, false) && !ctl.ShouldPoll, "exit polling");
ctl.Dispose();
Require(native.Active.Count == 0 && !ctl.ShouldPoll, "dispose unregisters");
Console.WriteLine("Hotkey parsing, toggle/hold, release, conflicts, right Alt polling and cleanup passed.");

// A standalone modifier must not hijack ordinary shortcuts such as Ctrl+C.
{
    var kb = new FakePlatform();
    long now = 0;
    using var solo = new HotkeyController(kb, () => now);
    int p = 0, r = 0, c = 0;
    solo.Pressed += () => p++;
    solo.Released += () => r++;
    solo.Cancelled += () => c++;
    var leftCtrl = Parse("LeftCtrl");
    Require(solo.Configure(leftCtrl, false), "LeftCtrl toggle");
    kb.Down.Add(0xA2);
    kb.Down.Add(0x11);
    solo.Tick();
    now += 60;
    kb.Down.Add(0x43);
    solo.Tick();
    now += 60;
    kb.Down.Clear();
    solo.Tick();
    Require(p == 0, "toggle: Ctrl+C is not a dictation tap");
    kb.Down.Add(0xA2);
    kb.Down.Add(0x11);
    solo.Tick();
    Require(p == 0, "toggle: a tap waits for the release");
    now += 120;
    kb.Down.Clear();
    solo.Tick();
    Require(p == 1 && r == 0, "toggle: solo tap fires once on release");
    kb.Down.Add(0xA2);
    solo.Tick();
    now += 900;
    solo.Tick();
    kb.Down.Clear();
    solo.Tick();
    Require(p == 1, "toggle: a long hold (Ctrl+wheel, Ctrl+drag) is not a tap");
    kb.Down.Add(0xA0);
    kb.Down.Add(0x10);
    solo.Tick();
    kb.Down.Add(0xA2);
    kb.Down.Add(0x11);
    solo.Tick();
    kb.Down.Clear();
    solo.Tick();
    Require(p == 1, "toggle: modifier pressed as the second key of a chord is ignored");

    Require(solo.Configure(leftCtrl, true), "LeftCtrl hold");
    kb.Down.Add(0xA2);
    kb.Down.Add(0x11);
    solo.Tick();
    Require(p == 2, "hold: starts at once");
    now += 100;
    kb.Down.Add(0x43);
    solo.Tick();
    Require(c == 1 && r == 0, "hold: Ctrl+C cancels the dictation it started");
    kb.Down.Clear();
    solo.Tick();
    Require(r == 0 && p == 2, "hold: no release event after a cancel");
    kb.Down.Add(0xA2);
    kb.Down.Add(0x11);
    solo.Tick();
    Require(p == 3, "hold: next press starts again");
    now += 1500;
    kb.Down.Add(0x43);
    solo.Tick();
    Require(c == 1, "hold: a late key does not cancel a running dictation");
    kb.Down.Clear();
    solo.Tick();
    Require(r == 1, "hold: release ends the dictation");
    kb.Down.Add(0x01);
    solo.Tick();
    kb.Down.Add(0xA2);
    kb.Down.Add(0x11);
    solo.Tick();
    Require(p == 3, "hold: Ctrl+drag does not start");
    kb.Down.Clear();
    solo.Tick();
    Require(kb.ScansWhileUp == 0, "other keys are examined only while the hotkey modifier itself is down");
    Console.WriteLine("Standalone modifier solo tap, chord rejection and hold cancel passed.");
}

// Ctrl+Win: a modifier-only chord, polled, never registered with Windows.
{
    var kb = new FakePlatform();
    long now = 0;
    using var pair = new HotkeyController(kb, () => now);
    int p = 0, r = 0, c = 0;
    pair.Pressed += () => p++;
    pair.Released += () => r++;
    pair.Cancelled += () => c++;
    var ctrlWin = Parse("Ctrl+Win");
    Require(ctrlWin.IsModifierOnly && ctrlWin.Modifiers == 10 && ctrlWin.Key == 0 && ctrlWin.NeedsMenuMask, "Ctrl+Win parsed");
    Require(Parse("win + ctrl") == ctrlWin, "order and case");
    Require(Parse("Ctrl+Shift").IsModifierOnly && !Parse("Ctrl+Shift").NeedsMenuMask, "Ctrl+Shift");
    foreach (string bad in new[] { "Win", "Ctrl+Ctrl", "Win+Win", "Ctrl+Win+Ctrl" })
        Require(!HotkeyChord.TryParse(bad, out _), "invalid " + bad);
    Require(pair.Configure(ctrlWin, true) && kb.Active.Count == 0 && pair.ShouldPoll, "Ctrl+Win hold polls");
    kb.Down.UnionWith(new[] { 0xA2, 0x11 });
    pair.Tick();
    Require(p == 0, "Ctrl alone does not start");
    kb.Down.Add(0x5B);
    pair.Tick();
    Require(p == 1 && kb.Masks == 1, "Ctrl+Win starts and masks Start");
    now += 2000;
    pair.Tick();
    Require(r == 0, "still held");
    kb.Down.Remove(0x5B);
    pair.Tick();
    Require(r == 1, "releasing Win ends");
    kb.Down.Clear();
    pair.Tick();
    kb.Down.UnionWith(new[] { 0x5C, 0xA3, 0x11 });
    pair.Tick();
    Require(p == 2, "right variants work");
    now += 100;
    kb.Down.Add(0x27);
    pair.Tick();
    Require(c == 1, "Ctrl+Win+Right (switch desktop) cancels");
    kb.Down.Clear();
    pair.Tick();
    Require(r == 1, "no release after cancel");
    kb.Down.UnionWith(new[] { 0xA0, 0x10 });
    pair.Tick();
    kb.Down.UnionWith(new[] { 0xA2, 0x11, 0x5B });
    pair.Tick();
    Require(p == 2, "Shift held first: Ctrl+Shift+Win is not the chord");
    kb.Down.Clear();
    pair.Tick();
    Require(pair.Configure(ctrlWin, false), "Ctrl+Win toggle");
    kb.Down.UnionWith(new[] { 0x5B, 0xA2, 0x11 });
    pair.Tick();
    Require(p == 2, "toggle waits for release");
    now += 150;
    kb.Down.Clear();
    pair.Tick();
    Require(p == 3 && r == 1, "toggle tap fires on release");
    Console.WriteLine("Modifier-only chord (Ctrl+Win) hold, tap, cancel and Start mask passed.");
}

// A held Ctrl+Win is hidden from Windows so that dictated text is not taken for shortcuts.
{
    bool others = false;
    var filter = new ModifierChordFilter(Parse("Ctrl+Win"), () => others);
    var inj = new List<(int Vk, bool Up)>();
    ChordVerdict Step(int vk, bool down, long t, out ChordSignal s)
    {
        inj.Clear();
        return filter.Handle(vk, down, t, inj, out s);
    }
    ChordSignal sig;
    Require(Step(0xA2, true, 0, out sig) == ChordVerdict.Pass && sig == ChordSignal.None, "Ctrl alone reaches Windows");
    Require(Step(0xA2, true, 30, out sig) == ChordVerdict.Pass, "Ctrl repeat before the chord passes");
    Require(Step(0x5B, true, 50, out sig) == ChordVerdict.Swallow && sig == ChordSignal.Pressed, "Win completes the chord and is hidden");
    Require(inj.SequenceEqual(new[] { (0xA2, true) }), "Windows is told Ctrl was released; no Start mask needed");
    Require(Step(0xA2, true, 2000, out sig) == ChordVerdict.Swallow
        && Step(0x5B, true, 2000, out sig) == ChordVerdict.Swallow
        && sig == ChordSignal.None,
        "repeats hidden");
    Require(Step(0x41, true, 2100, out sig) == ChordVerdict.Pass && sig == ChordSignal.None, "a late key does not cancel");
    Step(0x41, false, 2150, out _);
    Require(Step(0x5B, false, 2200, out sig) == ChordVerdict.Swallow && sig == ChordSignal.Released, "releasing Win ends the dictation");
    Require(Step(0xA2, true, 2210, out sig) == ChordVerdict.Swallow
        && Step(0xA2, false, 2300, out sig) == ChordVerdict.Swallow
        && sig == ChordSignal.None,
        "the rest of the chord stays hidden until released");
    Require(Step(0xA2, true, 3000, out sig) == ChordVerdict.Pass, "idle again afterwards");
    Step(0xA2, false, 3010, out _);

    Require(Step(0x5B, true, 4000, out sig) == ChordVerdict.Pass, "Win first reaches Windows");
    Require(Step(0xA2, true, 4050, out sig) == ChordVerdict.Swallow && sig == ChordSignal.Pressed, "Ctrl completes the chord");
    Require(inj.SequenceEqual(new[] { (0xE8, false), (0xE8, true), (0x5B, true) }), "Start is masked before Win is released to Windows");
    Require(Step(0x27, true, 4200, out sig) == ChordVerdict.SwallowAndReplay && sig == ChordSignal.Cancelled, "Ctrl+Win+Right cancels");
    Require(inj.SequenceEqual(new[] { (0x5B, false), (0xA2, false) }), "the chord is pressed again before the arrow is replayed");
    Require(Step(0x27, false, 4250, out _) == ChordVerdict.Pass
        && Step(0x5B, false, 4300, out _) == ChordVerdict.Pass
        && Step(0xA2, false, 4350, out _) == ChordVerdict.Pass,
        "after a cancel Windows sees the releases");

    others = true;
    Require(Step(0xA2, true, 5000, out _) == ChordVerdict.Pass
        && Step(0x5B, true, 5010, out sig) == ChordVerdict.Pass
        && sig == ChordSignal.None,
        "with Shift held it is a shortcut, not dictation");
    others = false;
    Require(Step(0x5B, true, 5100, out sig) == ChordVerdict.Pass && sig == ChordSignal.None,
        "a repeat does not start dictation mid-shortcut");
    Step(0x5B, false, 5200, out _);
    Step(0xA2, false, 5200, out _);

    Step(0xA2, true, 6000, out _);
    Step(0x5B, true, 6010, out sig);
    Require(sig == ChordSignal.Pressed && filter.Release() && !filter.Release(), "lock screen releases a held chord once");
    Require(Step(0xA2, true, 7000, out _) == ChordVerdict.Pass, "fresh after release");
    Console.WriteLine("Held Ctrl+Win hiding, Start mask, shortcut cancel and lock release passed.");
}

// A release the hook never saw (the key went up over an elevated window or a UAC
// prompt) must not leave that key counted as held.
{
    // The keys Windows itself reports as down: what it was shown, not what the hook hid.
    var seen = new HashSet<int>();
    var filter = new ModifierChordFilter(Parse("Ctrl+Win"), () => false, seen.Contains);
    var inj = new List<(int Vk, bool Up)>();
    ChordVerdict Step(int vk, bool down, long t, out ChordSignal s)
    {
        inj.Clear();
        var verdict = filter.Handle(vk, down, t, inj, out s);
        foreach (var (key, up) in inj)
        {
            if (up)
                seen.Remove(key);
            else
                seen.Add(key);
        }
        if (verdict != ChordVerdict.Swallow)
        {
            if (down)
                seen.Add(vk);
            else
                seen.Remove(vk);
        }
        return verdict;
    }
    ChordSignal sig;
    Step(0xA2, true, 0, out _);
    seen.Remove(0xA2);
    Require(Step(0x5B, true, 60_000, out sig) == ChordVerdict.Pass && sig == ChordSignal.None,
        "Win alone after an unseen Ctrl release does not start dictation");
    Require(Step(0x5B, false, 60_100, out sig) == ChordVerdict.Pass && sig == ChordSignal.None, "and Windows sees its release");
    Require(Step(0xA3, true, 61_000, out _) == ChordVerdict.Pass && Step(0xA3, false, 61_100, out _) == ChordVerdict.Pass,
        "Ctrl keeps working in other programs");
    Require(Step(0xA2, true, 62_000, out _) == ChordVerdict.Pass
        && Step(0x5B, true, 62_050, out sig) == ChordVerdict.Swallow
        && sig == ChordSignal.Pressed,
        "a real Ctrl+Win still starts dictation");
    Step(0x5B, false, 63_000, out sig);
    Require(sig == ChordSignal.Released, "and ends it");
    Step(0xA2, false, 63_050, out _);

    // After a shortcut cancelled the chord its keys are visible to Windows again.
    Step(0xA2, true, 70_000, out _);
    Step(0x5B, true, 70_050, out _);
    Require(Step(0x27, true, 70_200, out sig) == ChordVerdict.SwallowAndReplay && sig == ChordSignal.Cancelled, "cancelled by a shortcut");
    seen.Clear();
    Step(0xA3, true, 80_000, out _);
    Step(0xA3, false, 80_050, out _);
    Require(Step(0xA2, true, 81_000, out _) == ChordVerdict.Pass
        && Step(0x5B, true, 81_050, out sig) == ChordVerdict.Swallow
        && sig == ChordSignal.Pressed,
        "the chord works again when a cancelled one was released unseen");
    Console.WriteLine("Unseen key releases do not leave the chord half-held.");
}

// A shortcut that could not be registered is not offered as if it worked.
{
    var taken = new FakePlatform { Conflict = true };
    using var none = new HotkeyController(taken);
    var space = Parse("Ctrl+Shift+Space");
    Require(!none.Configure(space, false) && none.LastError.Length > 0 && !none.LastError.Contains("Предыдущая"),
        "a first registration that fails does not claim an earlier shortcut was kept: " + none.LastError);
    taken.Conflict = false;
    Require(none.Configure(Parse("Alt+F9"), false), "another shortcut registers");
    taken.Conflict = true;
    Require(!none.Configure(space, false) && none.LastError.Contains("Предыдущая сохранена"), "a failed change says the earlier shortcut stays");
    Require(GlobalHotkey.Hint("Ctrl+Shift+Space", false, true) == "Нажмите Ctrl+Shift+Space в любом поле", "toggle hint");
    Require(GlobalHotkey.Hint("Ctrl+Win", true, true) == "Удерживайте Ctrl+Win в любом поле", "hold hint");
    var broken = GlobalHotkey.Hint("Ctrl+Shift+Space", false, false);
    Require(broken.Contains("Ctrl+Shift+Space") && broken.Contains("не работает") && !broken.Contains("Нажмите") && broken.Contains("настройках"),
        "a shortcut that is not registered is reported, not offered: " + broken);
    Console.WriteLine("A shortcut that could not be registered is reported on the main page.");
}

// The dictation key pressed while the previous dictation is still being finished
// starts the next one as soon as that work ends, instead of being lost.
{
    var queue = new QueuedPress();
    Require(!queue.Take(), "nothing waits at first");
    queue.Press(hold: true, sinceStop: 50);
    Require(queue.Take() && !queue.Take(), "a held key starts the next dictation once");
    queue.Press(hold: true, sinceStop: 50);
    queue.Release();
    Require(!queue.Take(), "a key released before recording could start begins nothing");
    queue.Press(hold: false, sinceStop: 2000);
    Require(queue.Take(), "a toggle press is kept");
    queue.Press(hold: false, sinceStop: 2000);
    queue.Press(hold: false, sinceStop: 2600);
    Require(!queue.Take(), "a second toggle press takes the first back");
    queue.Press(hold: false, sinceStop: 200);
    Require(!queue.Take(), "a double press of the stop key does not start another dictation");
    Console.WriteLine("A press during finishing is kept for the next dictation.");
}

// The dedicated key hook runs on its own thread and stops when asked.
{
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var reserved = new DedicatedCtrlKey(System.Windows.Threading.Dispatcher.CurrentDispatcher, _ => { });
    reserved.Dispose();
    Require(watch.ElapsedMilliseconds < 1500, "dedicated key hook thread starts and stops promptly");
    Console.WriteLine("Dedicated key hook lifecycle passed.");
}

// Windows removes a keyboard hook that answered too slowly and tells nobody. The hook
// notices that it has not been called for a while and installs itself afresh.
// The key used here (0xE8) is not assigned to anything.
{
    int seen = 0;
    void Tap()
    {
        Native.keybd_event(0xE8, 0, 0, 0);
        Native.keybd_event(0xE8, 0, 2, 0);
        Thread.Sleep(150);
    }
    using var watched = new KeyboardHook("SparkSay check hook",
        (_, data) =>
        {
            if (System.Runtime.InteropServices.Marshal.ReadInt32(data) == 0xE8)
                Interlocked.Increment(ref seen);
            return false;
        },
        silence: 400,
        checkEvery: 100);
    Tap();
    Require(seen == 2, "a hook sees a key go down and up");
    var handle = (nint)typeof(KeyboardHook)
        .GetField("hook", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
        .GetValue(watched)!;
    Require(Native.UnhookWindowsHookEx(handle), "the hook is removed behind its back");
    Tap();
    Require(seen == 2, "a removed hook sees nothing");
    Thread.Sleep(900);
    Tap();
    Require(seen == 4, "a removed hook is installed afresh after a silence");
    // A hook that is alive is replaced too (nothing tells the two cases apart) and loses no key.
    Thread.Sleep(900);
    Tap();
    Require(seen == 6, "a live hook replaced after a silence still sees every key once");
    // Asked for at once when the session is unlocked or the computer wakes.
    Require(Native.UnhookWindowsHookEx((nint)typeof(KeyboardHook)
        .GetField("hook", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
        .GetValue(watched)!), "removed again");
    watched.Refresh();
    Thread.Sleep(100);
    Tap();
    Require(seen == 8, "a refresh installs the hook at once");
    Console.WriteLine("Keyboard hook recovery passed.");
}

// The reserved right Ctrl: which of its events are kept from other programs.
{
    var key = new DedicatedKeyState(armed: true);
    Require(key.Handle(true, false, out var went) && went == true, "a press is kept and starts dictation");
    Require(key.Handle(true, false, out went) && went == null, "a repeated press is kept and starts nothing");
    Require(key.Handle(false, true, out went) && went == false, "the release is kept and stops dictation");
    // If a press ever goes by unseen, other programs saw it: its release must reach them
    // too, or the key would stay down for them.
    Require(!key.Handle(false, true, out went) && went == null, "a release whose press was not seen is passed on");
    Require(key.Handle(true, false, out _) && key.Release() && !key.Release(), "a forced release reports the held key once");
    var held = new DedicatedKeyState(armed: false);
    Require(!held.Handle(true, false, out went) && went == null && !held.Handle(false, true, out went) && went == null,
        "a key already down when reserved is left alone until released");
    Require(held.Handle(true, false, out went) && went == true, "and works from the next press");
    Console.WriteLine("Reserved key events passed.");
}

sealed class FakePlatform : IHotkeyPlatform
{
    public Dictionary<int, HotkeyChord> Active { get; } = new();
    public HashSet<int> Down { get; } = new();
    public List<int> Polled { get; } = new();
    public bool Conflict
    {
        get; set;
    }
    public int RegisterCount
    {
        get; private set;
    }
    public bool Register(int id, HotkeyChord chord)
    {
        RegisterCount++;
        if (Conflict || Active.ContainsValue(chord))
            return false;
        Active.Add(id, chord);
        return true;
    }
    public bool Unregister(int id) => Active.Remove(id);
    public bool IsDown(int vk)
    {
        Polled.Add(vk);
        return Down.Contains(vk);
    }
    public int ScansWhileUp
    {
        get; private set;
    }
    public int Masks
    {
        get; private set;
    }
    public void MaskMenu() => Masks++;
    public bool AnyOtherKeyDown(HotkeyChord chord)
    {
        if (!chord.IsDown(Down.Contains))
            ScansWhileUp++;
        return Down.Any(vk => !chord.Covers(vk));
    }
}

static class Native
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern void keybd_event(byte vk, byte scan, uint flags, nint extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern bool UnhookWindowsHookEx(nint hook);
}
