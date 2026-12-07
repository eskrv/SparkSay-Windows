using System.IO;
using System.Diagnostics;
using System.Windows.Automation;
using SparkSay;
class BrowserSmoke
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    static void Key(byte vk, bool up) => keybd_event(vk, 0, up ? 2u : 0u, UIntPtr.Zero);
    [MTAThread]
    static int Main(string[] args)
    {
        if (!DesktopTarget.TryRebaseInitialAppend("draft  ", 7, 7, "hello", "draft hello", 11, out var rebased) || rebased != "draft ")
            throw new Exception("Boundary normalization recovery failed");
        if (DesktopTarget.TryRebaseInitialAppend("draft!", 6, 6, "hello", "drafthello", 10, out _)
            || DesktopTarget.TryRebaseInitialAppend("draft ", 6, 6, "hello", "drafthellx", 10, out _)
            || DesktopTarget.TryRebaseInitialAppend("draft ", 6, 6, "hello", "drafthello", 9, out _))
            throw new Exception("Boundary recovery accepted ambiguous edit");
        if (DesktopTarget.TryRebaseInitialAppend("draft ", 6, 6, "hello", "drafthello", 10, out _))
            throw new Exception("Do not confirm merged words");
        if (!DesktopTarget.TryConfirmInitialMissingCharacter("draft ", 6, 6, "hello", "draft ello", 10, out var partial)
            || partial != "ello")
            throw new Exception("Initial missing character recovery failed");
        if (DesktopTarget.TryConfirmInitialMissingCharacter("draft ", 6, 6, "hello", "draff ello", 10, out _)
            || DesktopTarget.TryConfirmInitialMissingCharacter("draft ", 6, 6, "hello", "draft elxo", 10, out _))
            throw new Exception("Do not adopt conflicting text");
        if (!DesktopTarget.TryReconcileTrailingSeparator("draft ", 5, 5, " hello", "draft hello", 11, out var baseAfter)
            || baseAfter != "draft")
            throw new Exception("Trailing separator was not reconciled");
        if (DesktopTarget.TryReconcileTrailingSeparator("draft!", 5, 5, " hello", "draft hello", 11, out _)
            || DesktopTarget.TryReconcileTrailingSeparator("draft ", 5, 5, " hello", "draft hellx", 11, out _)
            || DesktopTarget.TryReconcileTrailingSeparator("draft ", 5, 5, " hello", "draft hello", 10, out _))
            throw new Exception("Incorrect trailing separator accepted");
        if (!DesktopTarget.TryReconcileMovedSeparator("draft ", 5, 5, "hello", "draft hello", 11) ||
           DesktopTarget.TryReconcileMovedSeparator("draft ", 5, 5, "hello", "draft hellx", 11) ||
           DesktopTarget.TryReconcileMovedSeparator("draft ", 5, 5, "hello", "draft hello", 10))
            throw new Exception("Moved separator recovery failed");
        Console.WriteLine("Exact initial boundary, moved/trailing separator and missing character recovery: PASS");
        if (!DesktopTarget.IsStructuralEmpty("\u200b\n")
            || !DesktopTarget.IsStructuralEmpty("\r\n")
            || DesktopTarget.IsStructuralEmpty("ab")
            || DesktopTarget.IsStructuralEmpty("  "))
            throw new Exception("Structural empty guard failed");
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
                var multiPattern = (TextPattern)multi.GetCurrentPattern(TextPattern.Pattern);
                var selected = multiPattern.DocumentRange.FindText("without losing words",
                    false,
                    false) ?? throw new Exception("Missing correction range");
                selected.Select();
                Thread.Sleep(100);
                var caretEnd = multiText.Length;
                typeof(DesktopTarget).GetMethod("RestoreCorrectionCaret",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(multiSecond,
                        new object[] { caretEnd - "without losing words".Length, caretEnd });
                Thread.Sleep(100);
                if (multiPattern.GetSelection()[0].GetText(-1).Length != 0 || multiPattern.DocumentRange.GetText(-1) != multiText)
                    throw new Exception("Correction selection not restored");
                Console.WriteLine("Failed correction cleanup: selection collapsed, draft preserved PASS");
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
                var batchWords = longTarget.WordLocations(0).Select(x => x.Word).ToArray();
                if (!batchWords.SequenceEqual(cumulative.Split(' ')))
                    throw new Exception("Batch effect words missing: " + batchWords.Length);
                Console.WriteLine("30 inserted words produce 30 animation destinations: PASS");
                // Simulate a provider that only accepted a prefix of the next native write.
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var type = typeof(DesktopTarget);
                var requested = cumulative + " final words";
                type.GetField("pendingText", flags)!.SetValue(longTarget, requested);
                type.GetField("pendingExpected", flags)!.SetValue(longTarget, requested);
                type.GetField("pendingPlaceholder", flags)!.SetValue(longTarget, false);
                type.GetField("writeUncertain", flags)!.SetValue(longTarget, true);
                if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id
                    || !Automation.Compare(AutomationElement.FocusedElement, longEditor))
                    throw new Exception("Partial recovery focus changed");
                var writer = type.GetNestedType("NativeText", System.Reflection.BindingFlags.NonPublic)!.GetMethod("Send",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                writer.Invoke(null, new object[] { " final" });
                Thread.Sleep(180);
                if (!longTarget.CanRetry() || !longTarget.Apply(requested) || longText.DocumentRange.GetText(-1) != requested)
                    throw new Exception("Partial native write could not be recovered");
                Console.WriteLine("Partial native write recovery: PASS");
                var revised = cumulative + " finally different words after correction";
                if (!longTarget.Apply(revised) || longText.DocumentRange.GetText(-1) != revised)
                    throw new Exception("Late correction failed");
                revised += " and continues";
                if (!longTarget.Apply(revised) || longText.DocumentRange.GetText(-1) != revised)
                    throw new Exception("Stream did not resume after correction");
                Console.WriteLine("Long late correction and continued streaming: PASS");
                // A long write can arrive in multiple delayed chunks. Do not adopt
                // the partial prefix and resend the suffix while the original is in flight.
                var delayed = revised + " " + string.Join(" ", Enumerable.Repeat("delayed", 24));
                type.GetField("pendingText", flags)!.SetValue(longTarget, delayed);
                type.GetField("pendingExpected", flags)!.SetValue(longTarget, delayed);
                type.GetField("pendingLongWrite", flags)!.SetValue(longTarget, true);
                type.GetField("writeUncertain", flags)!.SetValue(longTarget, true);
                var gap = delayed[revised.Length..];
                writer.Invoke(null, new object[] { gap[..20] });
                Thread.Sleep(200);
                if (longTarget.CanRetry() || longTarget.Inserted != revised)
                    throw new Exception("Long pending bytes were prematurely reconciled");
                writer.Invoke(null, new object[] { gap[20..] });
                for (int i = 0; i < 100 && !longTarget.CanRetry(); i++)
                    Thread.Sleep(40);
                if (!longTarget.Apply(delayed, true) || longText.DocumentRange.GetText(-1) != delayed)
                    throw new Exception("Delayed final insertion was not reconciled");
                Console.WriteLine("Delayed long write: no duplicate retry PASS");
                // One paste of a long synthetic transcript into the dedicated test field.
                var pasteText = delayed + " " + string.Join(" ", Enumerable.Repeat("final dictation", 40));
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
                var native = typeof(DesktopTarget).GetNestedType("NativeText", System.Reflection.BindingFlags.NonPublic)!;
                var send = native.GetMethod("Send", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
                Key(0xA2, false);
                try
                {
                    if (AutomationElement.FocusedElement?.Current.ProcessId != child.Id
                        || !Automation.Compare(AutomationElement.FocusedElement, ctrlEditor))
                        throw new Exception("Ctrl test focus changed");
                    send.Invoke(null, new object[] { "test" });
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
            return 1;
        }
        finally
        {
            if (!child.HasExited)
            {
                child.CloseMainWindow();
                child.WaitForExit(4000);
            }
        }
    }
}