using SparkSay;

static void Require(bool condition, string message)
{
    if (!condition) throw new Exception(message);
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
foreach (string bad in new[] {"", "Ctrl", "Space", "Ctrl+RightAlt", "Ctrl+F12", "Control+Ctrl+F9", "Unknown+F4", "Ctrl+123", "Ctrl++A", "Alt+Win+LeftShift"})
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
native.Down.Clear();native.Down.UnionWith(new[]{0x10,0x11,0x20});
Require(ctl.HandleMessage(controlId, first.MessageValue) && press == 4, "combined hold");
native.Down.Remove(0x20);ctl.Tick();
Require(release == 2, "release action key");
var right = Parse("RightAlt");
Require(ctl.Configure(right, false), "RightAlt toggle accepted");
native.Down.Clear();native.Down.Add(0xA5);
native.Polled.Clear();
Require(ctl.Configure(right, true) && native.Active.Count == 0 && ctl.ShouldPoll, "right Alt opt-in");
ctl.Tick();
Require(press == 4, "already-down right Alt does not start");
native.Down.Clear();ctl.Tick();
native.Down.Add(0xA5);ctl.Tick();ctl.Tick();
Require(press == 5, "right Alt rising edge");
native.Down.Clear();ctl.Tick();ctl.Tick();
Require(release == 3, "right Alt falling edge");
Require(native.Polled.All(x=>x == 0xA5), "only selected modifier polled");
var rightCtrl=Parse("RightCtrl");
Require(rightCtrl.Key==0xA3&&rightCtrl.IsStandaloneModifier,"right Ctrl parsed distinctly");
Require(ctl.Configure(rightCtrl,true),"right Ctrl hold");
native.Polled.Clear();native.Down.Add(0xA2);ctl.Tick();Require(press==5,"left Ctrl not trigger");native.Down.Clear();ctl.Tick();
native.Down.Add(0xA3);ctl.Tick();Require(press==6,"right Ctrl press");native.Down.Clear();ctl.Tick();Require(release==4,"right Ctrl release");
Require(native.Polled.All(x=>x==0xA3),"only chosen modifier polled");
Require(ctl.Configure(rightCtrl,false),"right Ctrl toggle");
native.Down.Add(0xA3);ctl.Tick();native.Down.Clear();ctl.Tick();Require(press==7&&release==4,"right Ctrl toggle no release callback");
var f8=Parse("F8");
Require(f8.Key==0x77&&f8.Modifiers==0&&!f8.IsStandaloneModifier,"single function key");
Require(!HotkeyChord.TryParse("F12",out _),"F12 reserved");
Require(ctl.Configure(f8,true),"F8 hold register");
var f8id=native.Active.Single().Key;
native.Down.Clear();native.Down.Add(0x77);
Require(ctl.HandleMessage(f8id,f8.MessageValue)&&press==8,"F8 press");
native.Down.Clear();ctl.Tick();Require(release==5,"F8 release");
Require(ctl.Configure(rightCtrl,true),"dedicated right Ctrl mode");
ctl.SetDedicated(true);
var prevPress=press;var prevRelease=release;
ctl.DedicatedEdge(true);ctl.DedicatedEdge(true);ctl.Tick();
Require(press==prevPress+1&&!ctl.ShouldPoll,"one press, no polling");
ctl.DedicatedEdge(false);ctl.DedicatedEdge(false);
Require(release==prevRelease+1,"one release");
ctl.SetDedicated(false);
Require(ctl.Configure(first, false) && !ctl.ShouldPoll, "exit polling");
ctl.Dispose();
Require(native.Active.Count == 0 && !ctl.ShouldPoll, "dispose unregisters");
Console.WriteLine("Hotkey parsing, toggle/hold, release, conflicts, right Alt polling and cleanup passed.");

// A standalone modifier must not hijack ordinary shortcuts such as Ctrl+C.
{
    var kb = new FakePlatform(); long now = 0;
    using var solo = new HotkeyController(kb, () => now);
    int p = 0, r = 0, c = 0; solo.Pressed += () => p++; solo.Released += () => r++; solo.Cancelled += () => c++;
    var leftCtrl = Parse("LeftCtrl");
    Require(solo.Configure(leftCtrl, false), "LeftCtrl toggle");
    kb.Down.Add(0xA2); kb.Down.Add(0x11); solo.Tick(); now += 60;
    kb.Down.Add(0x43); solo.Tick(); now += 60;
    kb.Down.Clear(); solo.Tick();
    Require(p == 0, "toggle: Ctrl+C is not a dictation tap");
    kb.Down.Add(0xA2); kb.Down.Add(0x11); solo.Tick(); Require(p == 0, "toggle: a tap waits for the release"); now += 120;
    kb.Down.Clear(); solo.Tick();
    Require(p == 1 && r == 0, "toggle: solo tap fires once on release");
    kb.Down.Add(0xA2); solo.Tick(); now += 900; solo.Tick(); kb.Down.Clear(); solo.Tick();
    Require(p == 1, "toggle: a long hold (Ctrl+wheel, Ctrl+drag) is not a tap");
    kb.Down.Add(0xA0); kb.Down.Add(0x10); solo.Tick(); kb.Down.Add(0xA2); kb.Down.Add(0x11); solo.Tick(); kb.Down.Clear(); solo.Tick();
    Require(p == 1, "toggle: modifier pressed as the second key of a chord is ignored");

    Require(solo.Configure(leftCtrl, true), "LeftCtrl hold");
    kb.Down.Add(0xA2); kb.Down.Add(0x11); solo.Tick(); Require(p == 2, "hold: starts at once"); now += 100;
    kb.Down.Add(0x43); solo.Tick();
    Require(c == 1 && r == 0, "hold: Ctrl+C cancels the dictation it started");
    kb.Down.Clear(); solo.Tick(); Require(r == 0 && p == 2, "hold: no release event after a cancel");
    kb.Down.Add(0xA2); kb.Down.Add(0x11); solo.Tick(); Require(p == 3, "hold: next press starts again"); now += 1500;
    kb.Down.Add(0x43); solo.Tick(); Require(c == 1, "hold: a late key does not cancel a running dictation");
    kb.Down.Clear(); solo.Tick(); Require(r == 1, "hold: release ends the dictation");
    kb.Down.Add(0x01); solo.Tick(); kb.Down.Add(0xA2); kb.Down.Add(0x11); solo.Tick(); Require(p == 3, "hold: Ctrl+drag does not start"); kb.Down.Clear(); solo.Tick();
    Require(kb.ScansWhileUp == 0, "other keys are examined only while the hotkey modifier itself is down");
    Console.WriteLine("Standalone modifier solo tap, chord rejection and hold cancel passed.");
}

// Ctrl+Win: a modifier-only chord, polled, never registered with Windows.
{
    var kb = new FakePlatform(); long now = 0;
    using var pair = new HotkeyController(kb, () => now);
    int p = 0, r = 0, c = 0; pair.Pressed += () => p++; pair.Released += () => r++; pair.Cancelled += () => c++;
    var ctrlWin = Parse("Ctrl+Win");
    Require(ctrlWin.IsModifierOnly && ctrlWin.Modifiers == 10 && ctrlWin.Key == 0 && ctrlWin.NeedsMenuMask, "Ctrl+Win parsed");
    Require(Parse("win + ctrl") == ctrlWin, "order and case");
    Require(Parse("Ctrl+Shift").IsModifierOnly && !Parse("Ctrl+Shift").NeedsMenuMask, "Ctrl+Shift");
    foreach (string bad in new[] {"Win", "Ctrl+Ctrl", "Win+Win", "Ctrl+Win+Ctrl"})
        Require(!HotkeyChord.TryParse(bad, out _), "invalid " + bad);
    Require(pair.Configure(ctrlWin, true) && kb.Active.Count == 0 && pair.ShouldPoll, "Ctrl+Win hold polls");
    kb.Down.UnionWith(new[] {0xA2, 0x11}); pair.Tick(); Require(p == 0, "Ctrl alone does not start");
    kb.Down.Add(0x5B); pair.Tick(); Require(p == 1 && kb.Masks == 1, "Ctrl+Win starts and masks Start");
    now += 2000; pair.Tick(); Require(r == 0, "still held");
    kb.Down.Remove(0x5B); pair.Tick(); Require(r == 1, "releasing Win ends");
    kb.Down.Clear(); pair.Tick();
    kb.Down.UnionWith(new[] {0x5C, 0xA3, 0x11}); pair.Tick(); Require(p == 2, "right variants work");
    now += 100; kb.Down.Add(0x27); pair.Tick(); Require(c == 1, "Ctrl+Win+Right (switch desktop) cancels");
    kb.Down.Clear(); pair.Tick(); Require(r == 1, "no release after cancel");
    kb.Down.UnionWith(new[] {0xA0, 0x10}); pair.Tick(); kb.Down.UnionWith(new[] {0xA2, 0x11, 0x5B}); pair.Tick();
    Require(p == 2, "Shift held first: Ctrl+Shift+Win is not the chord");
    kb.Down.Clear(); pair.Tick();
    Require(pair.Configure(ctrlWin, false), "Ctrl+Win toggle");
    kb.Down.UnionWith(new[] {0x5B, 0xA2, 0x11}); pair.Tick(); Require(p == 2, "toggle waits for release"); now += 150;
    kb.Down.Clear(); pair.Tick(); Require(p == 3 && r == 1, "toggle tap fires on release");
    Console.WriteLine("Modifier-only chord (Ctrl+Win) hold, tap, cancel and Start mask passed.");
}

// The dedicated key hook runs on its own thread and stops when asked.
{
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var reserved = new DedicatedCtrlKey(System.Windows.Threading.Dispatcher.CurrentDispatcher, _ => { });
    reserved.Dispose();
    Require(watch.ElapsedMilliseconds < 1500, "dedicated key hook thread starts and stops promptly");
    Console.WriteLine("Dedicated key hook lifecycle passed.");
}

sealed class FakePlatform : IHotkeyPlatform
{
    public Dictionary<int, HotkeyChord> Active {get;} = new();
    public HashSet<int> Down {get;} = new();
    public List<int> Polled {get;} = new();
    public bool Conflict {get;set;}
    public int RegisterCount {get;private set;}
    public bool Register(int id, HotkeyChord chord) {
        RegisterCount++;
        if (Conflict || Active.ContainsValue(chord)) return false;
        Active.Add(id, chord); return true;
    }
    public bool Unregister(int id) => Active.Remove(id);
    public bool IsDown(int vk) { Polled.Add(vk);return Down.Contains(vk); }
    public int ScansWhileUp {get;private set;}
    public int Masks {get;private set;}
    public void MaskMenu() => Masks++;
    public bool AnyOtherKeyDown(HotkeyChord chord) {
        if (!chord.IsDown(Down.Contains)) ScansWhileUp++;
        return Down.Any(vk => !chord.Covers(vk));
    }
}

