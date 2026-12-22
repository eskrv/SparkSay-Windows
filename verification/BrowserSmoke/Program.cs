using System.IO;
using System.Diagnostics;
using System.Windows.Automation;
using SparkSay;
// Types into a page of its own in Chrome: BrowserSmoke <folder with qa.html> [--paste-only].
class BrowserSmoke
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    static void Key(byte vk, bool up) => keybd_event(vk, 0, up ? 2u : 0u, UIntPtr.Zero);
    [MTAThread]
    static int Main(string[] args)
    {
        var root = Path.GetFullPath(args[0]);
        var chrome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Google",
            "Chrome",
            "Application",
            "chrome.exe");
        string profile = Path.Combine(root, "profile-" + Guid.NewGuid().ToString("N"));
        using var child = Process.Start(new ProcessStartInfo(chrome) { UseShellExecute = false,
            ArgumentList = { "--no-first-run",
                "--no-default-browser-check",
                "--user-data-dir=" + profile,
                "--app=" + new Uri(Path.Combine(root, "qa.html")).AbsoluteUri } })!;
        try
        {
            AutomationElement? window = null;
            for (int i = 0; i < 100; i++)
            {
                child.Refresh();
                if (child.MainWindowHandle != 0)
                {
                    window = AutomationElement.FromHandle(child.MainWindowHandle);
                    break;
                }
                Thread.Sleep(100);
            }
            if (window == null)
                throw new Exception("QA browser window not found");
            if (!args.Contains("--paste-only"))
            {
                AutomationElement? text = null;
                for (int i = 0; i < 40; i++)
                {
                    text = window.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.NameProperty, "SparkSay QA textarea"));
                    if (text != null)
                        break;
                    Thread.Sleep(250);
                }
                if (text == null)
                    throw new Exception("QA textarea not found");
                text.SetFocus();
                Thread.Sleep(200);
                var focus = AutomationElement.FocusedElement;
                if (focus == null || !Automation.Compare(focus, text) || focus.Current.ProcessId != child.Id)
                    throw new Exception("Browser QA focus not verified; no input");
                var t = DesktopTarget.Capture();
                if (t == null)
                    throw new Exception("Chrome textarea not supported by current adapter");
                if (!t.Apply("тест ") || !t.Apply("тест диктовки "))
                    throw new Exception("Chrome textarea insertion unverified");
                Console.WriteLine("Chrome textarea streaming: PASS");
                var rich = window.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty, "SparkSay QA contenteditable"));
                if (rich != null)
                {
                    rich.SetFocus();
                    Thread.Sleep(200);
                    var f = AutomationElement.FocusedElement;
                    if (f != null && Automation.Compare(f, rich) && f.Current.ProcessId == child.Id)
                    {
                        Console.WriteLine("QA rich: " + f.Current.ControlType.ProgrammaticName + " " + string.Join(",",
                            f.GetSupportedPatterns().Select(x => x.ProgrammaticName)));
                        if (f.TryGetCurrentPattern(TextPattern.Pattern, out var raw) && raw is TextPattern tx)
                            Console.WriteLine("QA readonly=" + tx.DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute) + " selection=" + tx.GetSelection().Length);
                        var r = DesktopTarget.Capture();
                        if (r == null)
                            Console.WriteLine("Chrome contenteditable: clipboard fallback");
                        else
                        {
                            var success = r.Apply(" тест");
                            Console.WriteLine("Chrome contenteditable: " + (success ? "PASS" : "unverified; clipboard fallback"));
                            if (f.TryGetCurrentPattern(TextPattern.Pattern, out var rr) && rr is TextPattern tf)
                                Console.WriteLine("QA result codepoints=" + string.Join(",",
                                    tf.DocumentRange.GetText(-1).Select(ch => (int)ch)));
                        }
                    }
                }
                foreach (var name in new[] { "SparkSay QA nested editor", "SparkSay QA empty editor", "SparkSay QA placeholder editor" })
                {
                    var editor = window.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.NameProperty, name)) ?? throw new Exception("Missing " + name);
                    editor.SetFocus();
                    Thread.Sleep(250);
                    var current = AutomationElement.FocusedElement;
                    if (current == null || current.Current.ProcessId != child.Id || !Automation.Compare(current, editor))
                        throw new Exception("Focus not verified: " + name);
                    var target = DesktopTarget.Capture() ?? throw new Exception("Cannot capture " + name);
                    var dbg = (TextPattern)editor.GetCurrentPattern(TextPattern.Pattern);
                    Console.WriteLine(name + " initial=" + string.Join(",", dbg.DocumentRange.GetText(-1).Select(ch => (int)ch)));
                    if (name.Contains("placeholder") && target.CanLiveWithModifiers())
                        throw new Exception("Rich editor must not use SetValue");
                    if (!target.CanRetry())
                        throw new Exception("Initial selection mismatch " + name);
                    foreach (var word in new[] { "Test", "Test phrase", "Final phrase" })
                    {
                        bool ok = target.Apply(word);
                        Console.WriteLine(name + " apply " + word + "=" + ok + " current=" + string.Join(",",
                            dbg.DocumentRange.GetText(-1).Select(ch => (int)ch)));
                        if (!ok)
                            throw new Exception("Rich stream/correction failed: " + name);
                    }
                    var tx = (TextPattern)editor.GetCurrentPattern(TextPattern.Pattern);
                    var doc = tx.DocumentRange.GetText(-1);
                    if (!doc.Contains("Final phrase") || doc.Contains("Test phrase"))
                        throw new Exception("Incorrect editor content");
                    // Simulate a user editing the inserted content in our dedicated test field only.
                    var range = tx.DocumentRange.FindText("Final phrase",
                        false,
                        false) ?? throw new Exception("Cannot locate inserted content");
                    range.Select();
                    Thread.Sleep(70);
                    if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id
                        || !Automation.Compare(AutomationElement.FocusedElement, editor))
                        throw new Exception("Focus changed; not editing");
                    Key(0x2e, false);
                    Key(0x2e, true);
                    Thread.Sleep(200);
                    if (tx.DocumentRange.GetText(-1).Contains("Final phrase"))
                        throw new Exception("Inserted text cannot be edited");
                    if (target.CanRetry() || target.Apply("blocked"))
                        throw new Exception("External edits must invalidate captured target");
                    Console.WriteLine(name + ": stream, correction, actual editability, external-change guard PASS");
                }
                var multi = window.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty,
                        "SparkSay QA multiline editor")) ?? throw new Exception("Missing multiline editor");
                multi.SetFocus();
                Thread.Sleep(200);
                if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id
                    || !Automation.Compare(AutomationElement.FocusedElement, multi))
                    throw new Exception("Multiline focus not verified");
                var multiFirst = DesktopTarget.Capture() ?? throw new Exception("Multiline capture failed");
                if (!multiFirst.Apply("First line"))
                    throw new Exception("First line failed");
                if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id
                    || !Automation.Compare(AutomationElement.FocusedElement, multi))
                    throw new Exception("Multiline focus changed");
                Key(0x10, false);
                Key(0x0d, false);
                Key(0x0d, true);
                Key(0x10, true);
                Thread.Sleep(250);
                var multiSecond = DesktopTarget.Capture() ?? throw new Exception("Second line capture failed");
                foreach (var part in new[] { "Second line",
                    "Second line keeps streaming",
                    "Second line keeps streaming without losing words" })
                    if (!multiSecond.Apply(part))
                        throw new Exception("Second line failed: " + part);
                var multiText = ((TextPattern)multi.GetCurrentPattern(TextPattern.Pattern)).DocumentRange.GetText(-1);
                if (!multiText.Contains("First line") || !multiText.Contains("Second line keeps streaming without losing words"))
                    throw new Exception("Multiline text lost");
                Console.WriteLine("Shift+Enter followed by new streaming dictation: PASS");
                var stubborn = window.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty,
                        "SparkSay QA stubborn editor")) ?? throw new Exception("Missing stubborn editor");
                stubborn.SetFocus();
                Thread.Sleep(200);
                if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id
                    || !Automation.Compare(AutomationElement.FocusedElement, stubborn))
                    throw new Exception("Stubborn editor focus not verified");
                var stubbornTarget = DesktopTarget.Capture() ?? throw new Exception("Stubborn editor capture failed");
                foreach (var part in new[] { "one two three", "one too three", "one too four", "one too four five" })
                    if (!stubbornTarget.Apply(part))
                        throw new Exception("An editor that selects only from the keyboard failed: " + part);
                if (((TextPattern)stubborn.GetCurrentPattern(TextPattern.Pattern)).DocumentRange.GetText(-1).TrimEnd('\n') != "one too four five"
                    || !DeliveryLog.Lines.Contains("apply:selects-by-keyboard"))
                    throw new Exception("The stubborn editor was not corrected from the keyboard");
                Console.WriteLine("Correction with the keyboard where the editor ignores a selection: PASS");
                var longEditor = window.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty,
                        "SparkSay QA long editor")) ?? throw new Exception("Missing long editor");
                longEditor.SetFocus();
                Thread.Sleep(200);
                if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id
                    || !Automation.Compare(AutomationElement.FocusedElement, longEditor))
                    throw new Exception("Long editor focus not verified");
                var longTarget = DesktopTarget.Capture() ?? throw new Exception("Long editor capture failed");
                var cumulative = "";
                for (int i = 1; i <= 30; i++)
                {
                    cumulative += (i == 1 ? "" : " ") + "word" + i;
                    if (!longTarget.Apply(cumulative))
                    {
                        if (!longTarget.CanRetry() || !longTarget.Apply(cumulative))
                            throw new Exception("Failed long insertion " + i);
                    }
                }
                var longText = (TextPattern)longEditor.GetCurrentPattern(TextPattern.Pattern);
                if (longText.DocumentRange.GetText(-1) != cumulative)
                    throw new Exception("Lost or duplicated text");
                Console.WriteLine("30 consecutive live insertions; exact final content: PASS");
                var batchWords = longTarget.WordLocations(System.Text.RegularExpressions.Regex.Matches(cumulative, @"\S+")
                    .Select(m => (m.Index, m.Length))).Select(x => x.Word).ToArray();
                if (!batchWords.SequenceEqual(cumulative.Split(' ')))
                    throw new Exception("Batch effect words missing: " + batchWords.Length);
                Console.WriteLine("30 inserted words produce 30 animation destinations: PASS");
                var middle = cumulative.Replace("word15", "another");
                if (!longTarget.Apply(middle) || longText.DocumentRange.GetText(-1) != middle
                    || !longTarget.Apply(cumulative) || longText.DocumentRange.GetText(-1) != cumulative)
                    throw new Exception("Change in the middle failed");
                Console.WriteLine("Change in the middle and back: PASS");
                var revised = cumulative + " finally different words after correction";
                if (!longTarget.Apply(revised) || longText.DocumentRange.GetText(-1) != revised)
                    throw new Exception("Late correction failed");
                revised += " and continues";
                if (!longTarget.Apply(revised) || longText.DocumentRange.GetText(-1) != revised)
                    throw new Exception("Stream did not resume after correction");
                Console.WriteLine("Long late correction and continued streaming: PASS");
                // One paste of a long synthetic transcript into the dedicated test field.
                var pasteText = revised + " " + string.Join(" ", Enumerable.Repeat("final dictation", 40));
                if (!longTarget.Apply(pasteText, true) || longText.DocumentRange.GetText(-1) != pasteText)
                    throw new Exception("Whole-text paste failed");
                Console.WriteLine("Whole-text paste exact and no duplicate: PASS");
                var ctrlEditor = window.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty,
                        "SparkSay QA ctrl editor")) ?? throw new Exception("Missing ctrl test");
                ctrlEditor.SetFocus();
                Thread.Sleep(180);
                if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id
                    || !Automation.Compare(AutomationElement.FocusedElement, ctrlEditor))
                    throw new Exception("Ctrl test focus not verified");
                Key(0xA2, false);
                try
                {
                    if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id
                        || !Automation.Compare(AutomationElement.FocusedElement, ctrlEditor))
                        throw new Exception("Ctrl test focus changed");
                    NativeInput.Type("test");
                    Thread.Sleep(180);
                }
                finally
                {
                    Key(0xA2, true);
                }
                var ctrlText = (TextPattern)ctrlEditor.GetCurrentPattern(TextPattern.Pattern);
                Console.WriteLine("Native Unicode while Ctrl held: " + (ctrlText.DocumentRange.GetText(-1) == "test" ? "PASS" : "FAIL"));
            }
            if (!args.Contains("--paste-only"))
                return 0;
            // Clipboard paste proof: whole test value is synthetic. Never inspect the prior data object.
            AutomationElement? pasteEditor = null;
            for (int i = 0; i < 40 && pasteEditor == null; i++)
            {
                pasteEditor = window.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.NameProperty, "SparkSay QA paste editor"));
                Thread.Sleep(150);
            }
            if (pasteEditor == null)
                throw new Exception("Missing paste test");
            pasteEditor.SetFocus();
            Thread.Sleep(180);
            if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id
                || !Automation.Compare(AutomationElement.FocusedElement, pasteEditor))
                throw new Exception("Paste test focus not verified");
            bool pasteOk = false;
            Exception? pasteError = null;
            var clipThread = new Thread(() =>
            {
                System.Windows.IDataObject? old = null;
                uint prior = 0;
                try
                {
                    old = System.Windows.Clipboard.GetDataObject();
                    var temp = new System.Windows.DataObject();
                    temp.SetData(System.Windows.DataFormats.UnicodeText, "test phrase");
                    temp.SetData("CanIncludeInClipboardHistory", 0);
                    temp.SetData("CanUploadToCloudClipboard", 0);
                    System.Windows.Clipboard.SetDataObject(temp, true);
                    prior = GetClipboardSequenceNumber();
                    Key(0xA2, false);
                    try
                    {
                        if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id
                            || !Automation.Compare(AutomationElement.FocusedElement, pasteEditor))
                            throw new Exception("Paste test focus changed");
                        Key(0x56, false);
                        Key(0x56, true);
                        Thread.Sleep(220);
                    }
                    finally
                    {
                        Key(0xA2, true);
                    }
                    var pattern = (TextPattern)pasteEditor.GetCurrentPattern(TextPattern.Pattern);
                    pasteOk = pattern.DocumentRange.GetText(-1) == "test phrase";
                }
                catch (Exception ex)
                {
                    pasteError = ex;
                }
                finally
                {
                    if (prior != 0 && GetClipboardSequenceNumber() == prior)
                    {
                        if (old != null)
                            System.Windows.Clipboard.SetDataObject(old, true);
                        else
                            System.Windows.Clipboard.Clear();
                    }
                }
            });
            clipThread.SetApartmentState(ApartmentState.STA);
            clipThread.Start();
            clipThread.Join();
            if (pasteError != null)
                throw pasteError;
            Console.WriteLine("Native paste while Ctrl held: " + (pasteOk ? "PASS" : "FAIL"));
            if (!pasteOk)
                throw new Exception("Paste failed");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex.Message);
            Console.WriteLine(string.Join("\n", DeliveryLog.Lines.TakeLast(40)));
            return 1;
        }
        finally
        {
            if (!child.HasExited)
            {
                child.CloseMainWindow();
                child.WaitForExit(4000);
            }
            // The profile was made for this run only.
            for (int i = 0; i < 20 && Directory.Exists(profile); i++)
                try
                {
                    Directory.Delete(profile, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(250);
                }
        }
    }
}