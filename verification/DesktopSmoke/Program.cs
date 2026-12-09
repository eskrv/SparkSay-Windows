using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Interop;
using SparkSay;
class DesktopSmoke
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--fallback-policy"))
        {
            if (!DesktopTarget.PasteFallback.Eligible(false, false, "", true))
                throw new Exception("No-write case rejected");
            if (DesktopTarget.PasteFallback.Eligible(true, false, "", true)
                || DesktopTarget.PasteFallback.Eligible(false, true, "", true)
                || DesktopTarget.PasteFallback.Eligible(false, false, "already written", true)
                || DesktopTarget.PasteFallback.Eligible(false, false, "", false))
                throw new Exception("Unsafe fallback");
            if (!DesktopTarget.PasteFallback.IsSupported("WoW") || DesktopTarget.PasteFallback.IsSupported("notepad"))
                throw new Exception("Unsupported target accepted");
            Console.WriteLine("Fallback policy: PASS");
            // A browser editor may expose its empty-field hint as text; it vanishes on the first keystroke.
            if (!DesktopTarget.IsVanishedPlaceholder("Сообщение\n", 0, 0, "Привет", "Привет", 6)
                || !DesktopTarget.IsVanishedPlaceholder("Ask anything", 0, 0, "Hi there", "Hi there", 8))
                throw new Exception("Vanished placeholder was not recognized");
            if (DesktopTarget.IsVanishedPlaceholder("Сообщение", 0, 0, "Привет", "ПриветСообщение", 15)
                || DesktopTarget.IsVanishedPlaceholder("Сообщение", 0, 0, "Привет", "Привет", 5)
                || DesktopTarget.IsVanishedPlaceholder("Сообщение", 3, 3, "Привет", "Привет", 6)
                || DesktopTarget.IsVanishedPlaceholder("Сообщение", 0, 0, "Привет", "Привед", 6)
                || DesktopTarget.IsVanishedPlaceholder("", 0, 0, "Привет", "Привет", 6))
                throw new Exception("Existing text was treated as a placeholder");
            Console.WriteLine("Vanished placeholder: PASS");
            // Chrome reports the caret on a new empty line before the line break; it is drawn below the text.
            var dot = new Rect(151, 66, 5, 17);
            if (DesktopTarget.CaretAfterLineBreak("Привет.\n", 7, 7, new Rect(27, 100, 1, 17), dot) != 1
                || DesktopTarget.CaretAfterLineBreak("Привет.\r\n", 7, 7, new Rect(27, 100, 1, 17), dot) != 2)
                throw new Exception("Caret on a new line was not recognized");
            if (DesktopTarget.CaretAfterLineBreak("Привет.\n", 7, 7, new Rect(156, 66, 1, 17), dot) != 0
                || DesktopTarget.CaretAfterLineBreak("Привет.\n\n", 8, 8, new Rect(27, 84, 1, 17), new Rect(155, 66, 1, 17)) != 0
                || DesktopTarget.CaretAfterLineBreak("Привет. ", 7, 7, new Rect(27, 100, 1, 17), dot) != 0
                || DesktopTarget.CaretAfterLineBreak("Привет.\n", 5, 7, new Rect(27, 100, 1, 17), dot) != 0
                || DesktopTarget.CaretAfterLineBreak("Привет.\n", 7, 7, null, dot) != 0
                || DesktopTarget.CaretAfterLineBreak("Привет.\n", 7, 7, new Rect(27, 100, 1, 17), null) != 0)
                throw new Exception("Caret moved past a line break without evidence");
            Console.WriteLine("Caret on a new line: PASS");
            // A new line holding only a space is exposed without its line break until text follows it.
            if (!DesktopTarget.TryReconcileRevealedLineBreak("Привет. ", 8, 8, "Hello", "Привет. \nHello", 14, out var revealed)
                || revealed != "Привет. \n"
                || !DesktopTarget.TryReconcileRevealedLineBreak("Привет.  ", 9, 9, "Hello", "Привет.  \r\nHello", 16, out var revealedCrLf)
                || revealedCrLf != "Привет.  \r\n")
                throw new Exception("Revealed line break was not reconciled");
            if (DesktopTarget.TryReconcileRevealedLineBreak("Привет.", 7, 7, "Hello", "Привет.\nHello", 13, out _)
                || DesktopTarget.TryReconcileRevealedLineBreak("Привет. ", 8, 8, "Hello", "Привет. \nHellx", 14, out _)
                || DesktopTarget.TryReconcileRevealedLineBreak("Привет. ", 8, 8, "Hello", "Привет. \nHello", 13, out _)
                || DesktopTarget.TryReconcileRevealedLineBreak("Привет. ", 8, 8, "Hello", "Привет.\n Hello", 14, out _)
                || DesktopTarget.TryReconcileRevealedLineBreak("Привет. ", 8, 8, "Hello", "Привет. \n\nHello", 15, out _)
                || DesktopTarget.TryReconcileRevealedLineBreak("Привет. ", 5, 8, "Hello", "Приве\nHello", 11, out _))
                throw new Exception("Unrelated change accepted as a revealed line break");
            Console.WriteLine("Revealed line break: PASS");
            // A dictation that continues existing text is separated from it by one space.
            if (DesktopTarget.LeadingSeparator("Привет, как дела?", 17) != " "
                || DesktopTarget.LeadingSeparator("слово", 5) != " "
                || DesktopTarget.LeadingSeparator("(цитата)", 8) != " ")
                throw new Exception("Missing separator after text");
            if (DesktopTarget.LeadingSeparator("", 0) != ""
                || DesktopTarget.LeadingSeparator("abc", 0) != ""
                || DesktopTarget.LeadingSeparator("Привет, ", 8) != ""
                || DesktopTarget.LeadingSeparator("строка\n", 7) != "")
                throw new Exception("Separator at start or after whitespace");
            if (DesktopTarget.LeadingSeparator("github.com/", 11) != ""
                || DesktopTarget.LeadingSeparator("user@", 5) != ""
                || DesktopTarget.LeadingSeparator("(", 1) != ""
                || DesktopTarget.LeadingSeparator("«", 1) != ""
                || DesktopTarget.LeadingSeparator("пол-", 4) != "")
                throw new Exception("Separator after an opening or joining symbol");
            Console.WriteLine("Leading separator: PASS");
            // Turning the written text into the new text: keep, replace or remove our own tail.
            if (DesktopTarget.PlanChange("a b", "a b c") != (3, " c", false))
                throw new Exception("Append plan");
            if (DesktopTarget.PlanChange("one two", "one too") != (5, "oo", true))
                throw new Exception("Correction plan");
            if (DesktopTarget.PlanChange("привет мир как", "привет мир") != (10, "", true))
                throw new Exception("A shorter final must remove the stale tail");
            if (DesktopTarget.PlanChange("a\U0001F600b", "a\U0001F601b") != (1, "\U0001F601b", true))
                throw new Exception("Never split a surrogate pair");
            Console.WriteLine("Change plan: PASS");
            return 0;
        }
        if (args.Contains("--editor"))
        {
            int caret = 7;
            var caretArg = args.FirstOrDefault(a => a.StartsWith("--caret=", StringComparison.Ordinal));
            if (caretArg != null)
                caret = int.Parse(caretArg[8..]);
            var app = new Application();
            var w = new Window { Title = "SparkSay QA — temporary test",
                Width = 600,
                Height = 220,
                WindowStartupLocation = WindowStartupLocation.CenterScreen };
            var box = new TextBox { Text = "prefix suffix", Margin = new Thickness(15), FontSize = 20 };
            AutomationProperties.SetAutomationId(box, "SparkSayQaText");
            var pw = new PasswordBox { Margin = new Thickness(15) };
            AutomationProperties.SetAutomationId(pw, "SparkSayQaPassword");
            var panel = new StackPanel();
            panel.Children.Add(box);
            panel.Children.Add(pw);
            w.Content = panel;
            w.Loaded += (_, _) =>
            {
                box.Focus();
                box.CaretIndex = caret;
            };
            app.Run(w);
            return 0;
        }
        if (args.Contains("--insertion"))
            return Insertion();
        using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--editor") { UseShellExecute = true })!;
        try
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            nint hwnd = 0;
            while (DateTime.UtcNow < until)
            {
                child.Refresh();
                hwnd = child.MainWindowHandle;
                if (hwnd != 0)
                    break;
                Thread.Sleep(100);
            }
            if (hwnd == 0)
                throw new Exception("Test editor unavailable");
            var window = AutomationElement.FromHandle(hwnd);
            var edit = window.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "SparkSayQaText"));
            if (edit == null)
                throw new Exception("Test field not found");
            for (int i = 0; i < 20; i++)
            {
                var f = AutomationElement.FocusedElement;
                if (f != null && f.Current.ProcessId == child.Id && Automation.Compare(f, edit))
                    break;
                Thread.Sleep(100);
            }
            var focused = AutomationElement.FocusedElement;
            if (focused == null || focused.Current.ProcessId != child.Id || !Automation.Compare(focused, edit))
                throw new Exception("Test window did not receive focus; no typing attempted");
            var t = DesktopTarget.Capture() ?? throw new Exception("Capture failed");
            Console.WriteLine("Verified dedicated editable field");
            using var source = new HwndSource(new HwndSourceParameters("SparkSayQAHotkey") { Width = 0, Height = 0, WindowStyle = 0 });
            using var global = new GlobalHotkey(source);
            if (!GlobalHotkey.TryParse("Ctrl+Shift+F10", out var modifiers, out var key) || !global.Configure(modifiers, key, false))
                throw new Exception("OS registration failure: " + global.LastError);
            using var duplicateSource = new HwndSource(new HwndSourceParameters("SparkSayQAConflict") { Width = 0,
                Height = 0,
                WindowStyle = 0 });
            using var duplicate = new GlobalHotkey(duplicateSource);
            if (duplicate.Configure(modifiers, key, false))
                throw new Exception("OS conflict not detected");
            Console.WriteLine("Windows hotkey registration and conflict: PASS");
            int press = 0, release = 0;
            global.Pressed += () => press++;
            global.Released += () => release++;
            if (!global.Configure(modifiers, key, true))
                throw new Exception("Hold configuration failed");
            if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id)
                throw new Exception("QA target lost focus");
            try
            {
                KeyboardInput.Down(0x11);
                KeyboardInput.Down(0x10);
                KeyboardInput.Down(0x79);
                Pump(350);
                if (press != 1)
                    throw new Exception("Actual hold press not received");
                if (!t.CanLiveWithModifiers() || !t.Apply("тест "))
                    throw new Exception("Hold live insertion not verified");
            }
            finally
            {
                KeyboardInput.Up(0x79);
                KeyboardInput.Up(0x10);
                KeyboardInput.Up(0x11);
            }
            Pump(350);
            if (release != 1)
                throw new Exception("Actual hold release not received");
            Console.WriteLine("Actual Windows hotkey down/up and live hold insertion: PASS");
            if (!global.Configure(0, 0xA5, true))
                throw new Exception("Right Alt configuration failed");
            try
            {
                KeyboardInput.Down(0xA5);
                Pump(350);
                if (press != 2)
                    throw new Exception("Right Alt press not received");
            }
            finally
            {
                KeyboardInput.Up(0xA5);
            }
            Pump(350);
            if (release != 2)
                throw new Exception("Right Alt release not received");
            Console.WriteLine("Actual Right Alt hold: PASS");
            if (!global.Configure(0, 0xA3, true))
                throw new Exception("Right Ctrl configuration failed");
            try
            {
                KeyboardInput.Down(0xA3);
                Pump(350);
                if (press != 3)
                    throw new Exception("Right Ctrl press not received");
            }
            finally
            {
                KeyboardInput.Up(0xA3);
            }
            Pump(350);
            if (release != 3)
                throw new Exception("Right Ctrl release not received");
            Console.WriteLine("Actual Right Ctrl hold: PASS");



            if (!t.Apply("тест "))
                throw new Exception("First word insertion not verified");
            if (!t.Apply("тест диктовки "))
                throw new Exception("Second word insertion not verified");
            if (!t.Apply("проверка диктовки "))
                throw new Exception("Correction not verified");
            var val = (ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern);
            if (val.Current.Value != "prefix проверка диктовки suffix")
                throw new Exception("Incorrect resulting text");
            Console.WriteLine("Streaming prefix and correction: PASS");
            var locations = t.WordLocations(0);
            if (locations.Count != 2 || locations[0].Destination == locations[1].Destination)
                throw new Exception("Word destinations not distinct");
            Console.WriteLine("Actual word destinations: PASS");
            using (var overlay = new DictationOverlay())
            {
                overlay.Begin(false, true);
                overlay.Update("тест диктовки", 0.17f);
                Pump(250);
                if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id)
                    throw new Exception("Overlay stole focus");
                if (t.TryCaret(out var point))
                {
                    foreach (var effect in new[] { "Lightning", "Fire", "Ice", "Metal", "Stardust" })
                        overlay.Flight("тест", point, effect, 0.8, 1);
                }
                Pump(600);
                overlay.End();
                Pump(200);
                if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id)
                    throw new Exception("Flight stole focus");
            }
            Console.WriteLine("Live overlay and no-focus behaviour: PASS");
            var password = window.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "SparkSayQaPassword"));
            password.SetFocus();
            Thread.Sleep(200);
            if (!DesktopTarget.SecureFocused() || DesktopTarget.Capture() != null || t.Apply("blocked"))
                throw new Exception("Password/focus guard failed");
            if (val.Current.Value != "prefix проверка диктовки suffix")
                throw new Exception("Changed field after focus change");
            Console.WriteLine("Focus change and secure field guard: PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex.Message);
            return 1;
        }
        finally
        {
            if (!child.HasExited)
            {
                child.CloseMainWindow();
                child.WaitForExit(3000);
            }
        }
    }
    // Text insertion only: types into its own temporary editor and sends no hotkeys.
    // Scenario 1 starts after whitespace, scenario 2 right after a word, scenario 3 pastes,
    // scenario 4 types instead because the clipboard holds more than can be kept,
    // scenario 5 has a key go down between preparing a paste and sending it.
    static int Insertion()
    {
        foreach (int scenario in new[] { 1, 2, 3, 4, 5 })
        {
            int caret = scenario == 2 ? 6 : 7;
            using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!,
                "--editor --caret=" + caret) { UseShellExecute = true })!;
            try
            {
                var until = DateTime.UtcNow.AddSeconds(10);
                nint hwnd = 0;
                while (DateTime.UtcNow < until)
                {
                    child.Refresh();
                    hwnd = child.MainWindowHandle;
                    if (hwnd != 0)
                        break;
                    Thread.Sleep(100);
                }
                if (hwnd == 0)
                    throw new Exception("Test editor unavailable");
                var edit = AutomationElement.FromHandle(hwnd).FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty,
                        "SparkSayQaText")) ?? throw new Exception("Test field not found");
                for (int i = 0; i < 20; i++)
                {
                    var f = AutomationElement.FocusedElement;
                    if (f != null && f.Current.ProcessId == child.Id && Automation.Compare(f, edit))
                        break;
                    Thread.Sleep(100);
                }
                var focused = AutomationElement.FocusedElement;
                if (focused == null || focused.Current.ProcessId != child.Id || !Automation.Compare(focused, edit))
                    throw new Exception("Test window did not receive focus; no typing attempted");
                var t = DesktopTarget.Capture() ?? throw new Exception("Capture failed");
                var val = (ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern);
                void Step(bool ok, string what)
                {
                    if (!ok)
                        throw new Exception("Not applied: " + what + " (field: " + val.Current.Value + ")");
                }
                void Expect(string actual, string wanted, string what)
                {
                    if (actual != wanted)
                        throw new Exception(what + ": expected \"" + wanted + "\", got \"" + actual + "\"");
                }
                if (scenario == 1)
                {
                    Step(t.Apply("тест "), "first word");
                    Step(t.Apply("тест диктовки "), "second word");
                    Step(t.Apply("проверка диктовки "), "correction");
                    Expect(val.Current.Value, "prefix проверка диктовки suffix", "correction");
                    Step(t.Apply("проверка "), "shorter final");
                    Expect(val.Current.Value, "prefix проверка suffix", "stale tail removed");
                    Expect(t.Inserted, "проверка ", "reported text");
                    Console.WriteLine("Append, correction and stale tail removal: PASS");
                }
                else if (scenario == 2)
                {
                    Step(t.Apply("слово"), "word after existing text");
                    Expect(val.Current.Value, "prefix слово suffix", "separator before the dictation");
                    Expect(t.Inserted, "слово", "reported text excludes the separator");
                    var places = t.WordLocations(0);
                    if (places.Count != 1 || places[0].Word != "слово")
                        throw new Exception("Word location with separator");
                    Step(t.Apply("слово два"), "append");
                    Step(t.Apply("слово"), "shorter final");
                    Expect(val.Current.Value, "prefix слово suffix", "tail removed after separator");
                    Console.WriteLine("Leading separator: PASS");
                }
                else if (scenario == 4)
                {
                    // A large image the paste could not give back: it must stay on the clipboard.
                    string? userText = Clipboard.ContainsText() ? Clipboard.GetText() : null;
                    var large = new byte[17 * 1024 * 1024];
                    large[0] = 1;
                    large[^1] = 2;
                    var blob = new DataObject();
                    blob.SetData("PNG", new System.IO.MemoryStream(large));
                    Clipboard.SetDataObject(blob, true);
                    try
                    {
                        Step(t.Apply("набор ", true), "typed finished dictation");
                        Expect(val.Current.Value, "prefix набор suffix", "typed text");
                        if (Clipboard.GetData("PNG") is not System.IO.MemoryStream kept || kept.Length != large.Length)
                            throw new Exception("Large clipboard content was replaced");
                        Console.WriteLine("Large clipboard kept, text typed: PASS");
                    }
                    finally
                    {
                        if (userText != null)
                            Clipboard.SetText(userText);
                        else
                            Clipboard.Clear();
                    }
                }
                else if (scenario == 5)
                {
                    // The clipboard holds text that presses Shift when it is read, which happens
                    // while the paste is being prepared: the key is down before anything is sent.
                    // Nothing reaches the field, so nothing is left in doubt, the clipboard is
                    // the user's again at once, and the next attempt succeeds.
                    string? userText = Clipboard.ContainsText() ? Clipboard.GetText() : null;
                    var own = new PressingText("свой текст", 0x10);
                    var owner = new Thread(() =>
                    {
                        Clipboard.SetDataObject(own, false);
                        System.Windows.Threading.Dispatcher.Run();
                    });
                    owner.SetApartmentState(ApartmentState.STA);
                    owner.IsBackground = true;
                    owner.Start();
                    // Wait until whatever watches the clipboard has finished reading the new content.
                    // Messages are handled meanwhile: this thread owned the clipboard a moment ago
                    // and has to let it go before the new content is in place.
                    for (int i = 0; i < 100 && (i < 15 || Environment.TickCount64 - own.LastRead < 1500); i++)
                        Pump(100);
                    try
                    {
                        own.Armed = true;
                        bool sent = t.Apply("вставка ", true);
                        own.Armed = false;
                        if (!own.Pressed)
                            throw new Exception("The key did not go down while the paste was prepared");
                        if (sent)
                            throw new Exception("A paste was sent with a key held");
                        Expect(val.Current.Value, "prefix suffix", "field after the refused paste");
                        if (t.HasUnconfirmedWrite)
                            throw new Exception("A paste that was never sent is treated as unconfirmed");
                        KeyboardInput.Up(0x10);
                        Thread.Sleep(150);
                        Expect(Clipboard.ContainsText() ? Clipboard.GetText() : "", "свой текст", "clipboard after the refused paste");
                        Step(t.Apply("вставка ", true), "second attempt");
                        Expect(val.Current.Value, "prefix вставка suffix", "text pasted on the second attempt");
                        Expect(Clipboard.ContainsText() ? Clipboard.GetText() : "", "свой текст", "clipboard after the paste");
                        Console.WriteLine("Paste refused before it was sent, then tried again: PASS");
                    }
                    finally
                    {
                        KeyboardInput.Up(0x10);
                        System.Windows.Threading.Dispatcher.FromThread(owner)?.InvokeShutdown();
                        if (userText != null)
                            Clipboard.SetText(userText);
                        else
                            Clipboard.Clear();
                    }
                }
                else
                {
                    string? before = Clipboard.ContainsText() ? Clipboard.GetText() : null;
                    int formats = Clipboard.GetDataObject()?.GetFormats(false).Length ?? 0;
                    Step(t.Apply("вставка ", true), "paste of a finished dictation");
                    Expect(val.Current.Value, "prefix вставка suffix", "pasted text");
                    string? after = Clipboard.ContainsText() ? Clipboard.GetText() : null;
                    if (before != after)
                        throw new Exception("Clipboard text not restored after the paste");
                    if (formats == 0 && (Clipboard.GetDataObject()?.GetFormats(false).Length ?? 0) != 0)
                        throw new Exception("Empty clipboard not restored");
                    Console.WriteLine("Paste and clipboard restore: PASS" + (before == null ? " (clipboard held no text)" : ""));
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("Scenario " + scenario + ": " + ex.Message);
                return 1;
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.CloseMainWindow();
                    child.WaitForExit(3000);
                }
            }
        }
        return 0;
    }
    static void Pump(int milliseconds)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer() { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
    static class KeyboardInput
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        internal static void Down(byte key) => keybd_event(key, 0, 0, UIntPtr.Zero);
        internal static void Up(byte key) => keybd_event(key, 0, 2, UIntPtr.Zero);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        internal static bool IsDown(byte key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    }
    // Clipboard text that presses a key at the moment it is read, once armed.
    sealed class PressingText(string text, byte key) : IDataObject
    {
        internal volatile bool Armed, Pressed;
        private long lastRead;
        internal long LastRead => Interlocked.Read(ref lastRead);
        private object? Read(string format)
        {
            Interlocked.Exchange(ref lastRead, Environment.TickCount64);
            if (format != DataFormats.UnicodeText)
                return null;
            if (Armed && !Pressed)
            {
                KeyboardInput.Down(key);
                for (int i = 0; i < 100 && !KeyboardInput.IsDown(key); i++)
                    Thread.Sleep(5);
                Pressed = true;
            }
            return text;
        }
        public object? GetData(string format) => Read(format);
        public object? GetData(Type format) => format == typeof(string) ? Read(DataFormats.UnicodeText) : null;
        public object? GetData(string format, bool autoConvert) => Read(format);
        public bool GetDataPresent(string format) => format == DataFormats.UnicodeText;
        public bool GetDataPresent(Type format) => format == typeof(string);
        public bool GetDataPresent(string format, bool autoConvert) => format == DataFormats.UnicodeText;
        public string[] GetFormats() => new[] { DataFormats.UnicodeText };
        public string[] GetFormats(bool autoConvert) => GetFormats();
        public void SetData(object data) => throw new NotSupportedException();
        public void SetData(string format, object data) => throw new NotSupportedException();
        public void SetData(Type format, object data) => throw new NotSupportedException();
        public void SetData(string format, object data, bool autoConvert) => throw new NotSupportedException();
    }
}