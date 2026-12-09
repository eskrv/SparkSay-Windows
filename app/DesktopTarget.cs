using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows;
namespace SparkSay;

// Writes only the dictation into a verified focused editable selection. A new
// field, password field, external edit or unconfirmed write stops live delivery.
internal sealed class DesktopTarget
{
    private readonly AutomationElement element;
    private readonly nint foreground;
    private string baseline;
    private string expected;
    private int start, end;
    // Until the first write, the editor reports the caret this many characters before
    // its real position (see CaretAfterLineBreak).
    private int reportedSkew;
    private bool hasWritten, writeUncertain;
    private string? pendingText, pendingExpected;
    private bool pendingPlaceholder;
    private bool pendingLongWrite;
    private readonly bool mayExposePlaceholder;
    // `written` is everything this target typed, including the separator in `lead`.
    // `Inserted` is the dictation alone, as the caller knows it.
    private string written = "";
    private readonly string lead;
    internal string Inserted => written.Length > lead.Length ? written[lead.Length..] : "";
    internal bool HasUnconfirmedWrite => writeUncertain;
    internal nint Window => foreground;
    // The field as SparkSay left it, and where the dictation sits in it.
    internal bool TryGetResult(out string text, out int from, out int to)
    {
        text = expected;
        from = to = 0;
        var inserted = Inserted;
        if (!hasWritten || inserted.Length == 0)
            return false;
        int at = start + lead.Length;
        if (at < 0 || at + inserted.Length > expected.Length || string.CompareOrdinal(expected, at, inserted, 0, inserted.Length) != 0)
            at = expected.LastIndexOf(inserted, StringComparison.Ordinal);
        if (at < 0)
            return false;
        from = at;
        to = at + inserted.Length;
        return true;
    }
    // The field's text now, or null once it cannot be read.
    internal string? ReadText()
    {
        try
        {
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var p) || p is not TextPattern t)
                return null;
            var text = t.DocumentRange.GetText(50001);
            return text.Length > 50000 ? null : text;
        }
        catch
        {
            return null;
        }
    }
    private DesktopTarget(AutomationElement e, nint foreground, string original, int start, int end)
    {
        element = e;
        this.foreground = foreground;
        baseline = original;
        expected = original;
        this.start = start;
        this.end = end;
        mayExposePlaceholder = IsRichEditor(e)
            && (original.TrimEnd('\r', '\n') == e.Current.Name
                || original.TrimEnd('\r', '\n') == e.Current.HelpText
                || original.TrimEnd('\r', '\n') == "Send a message"
                || original.TrimEnd('\r',
                    '\n') == "\u041e\u0442\u043f\u0440\u0430\u0432\u0438\u0442\u044c \u0441\u043e\u043e\u0431\u0449\u0435\u043d\u0438\u0435");
        // A placeholder is not real text, so nothing is continued there.
        lead = mayExposePlaceholder ? "" : LeadingSeparator(original, start);
    }
    // One space separates a dictation from the text it continues. Nothing is added at
    // the start, after whitespace, or after an opening or joining symbol.
    internal static string LeadingSeparator(string original, int start)
    {
        if (start <= 0 || start > original.Length)
            return "";
        char previous = original[start - 1];
        if (char.IsLetterOrDigit(previous))
            return " ";
        // A straight quote closes a quotation only when it follows text.
        if (previous is '"' or '\'')
            return start >= 2 && !char.IsWhiteSpace(original[start - 2]) ? " " : "";
        return previous is '.' or ',' or '!' or '?' or ';' or ':' or '\u2026' or ')' or ']' or '}' or '\u00bb' or '\u201d' or '\u2019' or '%'
            ? " "
            : "";
    }
    // What must change in our own range to turn `written` into `text`: how many
    // characters stay, what is typed after them, and whether the old tail goes.
    internal static (int Keep, string Suffix, bool Replace) PlanChange(string written, string text)
    {
        if (text.StartsWith(written, StringComparison.Ordinal))
            return (written.Length, text[written.Length..], false);
        int common = 0;
        while (common < written.Length && common < text.Length && written[common] == text[common])
            common++;
        if (common > 0 && common < written.Length && char.IsLowSurrogate(written[common]))
            common--;
        return (common, text[common..], true);
    }
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    internal static nint ForegroundWindow() => GetForegroundWindow();
    internal static bool SecureFocused()
    {
        try
        {
            return AutomationElement.FocusedElement?.Current.IsPassword == true;
        }
        catch
        {
            return false;
        }
    }
    private static bool Editable(AutomationElement e, TextPattern t)
    {
        if (e.Current.IsPassword || !e.Current.IsEnabled || e.Current.ProcessId == Environment.ProcessId)
            return false;
        if (e.Current.ControlType != ControlType.Edit
            && e.Current.ControlType != ControlType.Document
            && e.Current.ControlType != ControlType.Group)
            return false;
        if (e.TryGetCurrentPattern(ValuePattern.Pattern, out var v) && v is ValuePattern value)
            return !value.Current.IsReadOnly;
        return t.DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is bool readOnly && !readOnly;
    }
    private static bool GetRange(TextPattern t, out int a, out int b)
    {
        a = b = 0;
        var selections = t.GetSelection();
        if (selections.Length != 1)
            return false;
        var before = t.DocumentRange.Clone();
        before.MoveEndpointByRange(TextPatternRangeEndpoint.End, selections[0], TextPatternRangeEndpoint.Start);
        var through = t.DocumentRange.Clone();
        through.MoveEndpointByRange(TextPatternRangeEndpoint.End, selections[0], TextPatternRangeEndpoint.End);
        a = before.GetText(50001).Length;
        b = through.GetText(50001).Length;
        return a >= 0 && b >= a && b <= 50000;
    }
    // Chromium reports a caret on a new empty line (after Shift+Enter) as the position
    // before that line break, but draws it below the previous character. Returns how many
    // characters the real position lies past the reported one: the line break, or 0.
    internal static int CaretAfterLineBreak(string original, int a, int b, Rect? caret, Rect? previous)
    {
        if (a != b || a <= 0 || a >= original.Length || caret is not Rect c || previous is not Rect p
            || c.IsEmpty || p.IsEmpty || p.Height <= 0 || original[a - 1] is '\r' or '\n')
            return 0;
        int lineBreak = original[a] == '\n' ? 1 : original.AsSpan(a).StartsWith("\r\n") ? 2 : 0;
        return lineBreak > 0 && c.Top >= p.Top + p.Height / 2 ? lineBreak : 0;
    }
    private static int CaretAfterLineBreak(TextPattern t, string original, int a, int b)
    {
        try
        {
            if (a != b || a <= 0 || a >= original.Length || original[a] is not ('\n' or '\r'))
                return 0;
            var selection = t.GetSelection();
            if (selection.Length != 1)
                return 0;
            var caret = selection[0].GetBoundingRectangles();
            var previous = selection[0].Clone();
            previous.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1);
            var rects = previous.GetBoundingRectangles();
            return CaretAfterLineBreak(original, a, b,
                caret.Length > 0 ? caret[0] : null,
                rects.Length > 0 ? rects[0] : null);
        }
        catch
        {
            return 0;
        }
    }
    internal static DesktopTarget? Capture()
    {
        try
        {
            var window = ForegroundWindow();
            if (window == 0)
            {
                DeliveryLog.Write("capture:no-window");
                return null;
            }
            var e = AutomationElement.FocusedElement;
            if (e == null
                || e.Current.IsPassword
                || !e.TryGetCurrentPattern(TextPattern.Pattern, out var p)
                || p is not TextPattern t
                || !Editable(e, t))
            {
                DeliveryLog.Write("capture:not-editable");
                return null;
            }
            var original = t.DocumentRange.GetText(50001);
            if (original.Length > 50000 || !GetRange(t, out int a, out int b) || b > original.Length)
            {
                DeliveryLog.Write("capture:invalid-selection");
                return null;
            }
            if (ForegroundWindow() != window || !Automation.Compare(AutomationElement.FocusedElement, e))
            {
                DeliveryLog.Write("capture:focus-changed");
                return null;
            }
            int skew = IsRichEditor(e) ? CaretAfterLineBreak(t, original, a, b) : 0;
            DeliveryLog.Write(skew > 0 ? "capture:ok caret-after-line-break" : "capture:ok");
            return new DesktopTarget(e, window, original, a + skew, b + skew) { reportedSkew = skew };
        }
        catch
        {
            return null;
        }
    }
    // Compatibility route: only an editable UIA focus or a known application
    // for which the user confirmed ordinary paste. Never switch focus to paste.
    internal sealed class PasteFallback
    {
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
        private readonly nint window;
        private readonly AutomationElement? element;
        private readonly uint processId;
        private readonly bool known;
        private PasteFallback(nint w, AutomationElement? e, uint pid, bool known)
        {
            window = w;
            element = e;
            processId = pid;
            this.known = known;
        }
        private static bool EditableValue(AutomationElement e)
        {
            return e.Current.ControlType == ControlType.Edit &&
                e.TryGetCurrentPattern(ValuePattern.Pattern, out var v) &&
                v is ValuePattern value && !value.Current.IsReadOnly;
        }
        internal static PasteFallback? Capture(nint w)
        {
            try
            {
                if (w == 0 || ForegroundWindow() != w)
                    return null;
                GetWindowThreadProcessId(w, out uint pid);
                if (pid == 0 || pid == Environment.ProcessId)
                    return null;
                using var process = System.Diagnostics.Process.GetProcessById((int)pid);
                bool known = IsSupported(process.ProcessName);
                var e = AutomationElement.FocusedElement;
                if (e != null && e.Current.IsPassword)
                    return null;
                if (e != null && e.Current.ProcessId != pid)
                    e = null;
                if (!known && (e == null || !e.Current.IsEnabled || !EditableValue(e)))
                    return null;
                if (ForegroundWindow() != w)
                    return null;
                DeliveryLog.Write(known ? "fallback:capture-known" : "fallback:capture-editable");
                return new PasteFallback(w, e, pid, known);
            }
            catch
            {
                DeliveryLog.Write("fallback:capture-error");
                return null;
            }
        }
        internal static bool IsSupported(string name) =>
            string.Equals(name, "Wow", StringComparison.OrdinalIgnoreCase);
        private bool SameTarget()
        {
            try
            {
                if (ForegroundWindow() != window)
                    return false;
                GetWindowThreadProcessId(window, out uint pid);
                if (pid != processId)
                    return false;
                var focused = AutomationElement.FocusedElement;
                if (focused != null && focused.Current.IsPassword)
                    return false;
                if (focused != null && focused.Current.ProcessId != processId)
                    focused = null;
                if (element == null)
                    return known && focused == null;
                return focused != null && Automation.Compare(focused, element) &&
                    (known || focused.Current.IsEnabled && EditableValue(focused));
            }
            catch
            {
                return false;
            }
        }
        internal static bool Eligible(bool hadVerifiedTarget, bool failed, string delivered, bool hasFallback) => !hadVerifiedTarget
            && !failed
            && delivered.Length == 0
            && hasFallback;
        internal bool TryPaste(string text)
        {
            // One ordinary paste only, no Enter, no retries, no editing previous text.
            if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
            {
                DeliveryLog.Write("fallback:text-invalid");
                return false;
            }
            if (!SameTarget())
            {
                DeliveryLog.Write("fallback:focus-changed");
                return false;
            }
            if (ModifiersHeld())
            {
                DeliveryLog.Write("fallback:modifier-held");
                return false;
            }
            if (!NativeText.PreparePaste(text, out uint sequence))
            {
                DeliveryLog.Write("fallback:clipboard-failed");
                return false;
            }
            if (!SameTarget() || ModifiersHeld())
            {
                DeliveryLog.Write("fallback:pre-paste-aborted");
                return false;
            }
            bool sent = NativeText.Paste(sequence);
            DeliveryLog.Write(sent ? "fallback:paste-requested" : "fallback:paste-rejected");
            return sent;
        }
    }
    private bool Snapshot(out TextPattern? t)
    {
        t = null;
        if (ForegroundWindow() != foreground)
            return false;
        var focused = AutomationElement.FocusedElement;
        if (focused == null
            || !Automation.Compare(focused, element)
            || focused.Current.IsPassword
            || !focused.TryGetCurrentPattern(TextPattern.Pattern, out var p)
            || p is not TextPattern pattern
            || !Editable(focused, pattern))
            return false;
        t = pattern;
        return string.Equals(pattern.DocumentRange.GetText(50001), expected, StringComparison.Ordinal);
    }
    internal IReadOnlyList<(string Word, Point Destination)> WordLocations(int prefixLength)
    {
        var result = new List<(string, Point)>();
        try
        {
            if (!Snapshot(out var t) || t == null || prefixLength < 0 || prefixLength > Inserted.Length)
                return result;
            prefixLength = Math.Min(written.Length, prefixLength + lead.Length); // the caller counts without our separator
            bool hasCaret = TryCaret(out var caret);
            var deadline = Environment.TickCount64 + 100;
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(written[prefixLength..],
                @"\S+").TakeLast(32))
            {
                Point? destination = null;
                if (Environment.TickCount64 < deadline)
                {
                    try
                    {
                        var offset = start + prefixLength + match.Index;
                        var endOffset = offset + match.Length;
                        var range = t.DocumentRange.Clone();
                        range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
                        if ((endOffset == 0
                            || range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, endOffset) == endOffset) &&
                            (offset == 0
                                || range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, offset) == offset) &&
                            Equivalent(range.GetText(-1), match.Value))
                        {
                            var rects = range.GetBoundingRectangles();
                            if (rects.Length > 0)
                            {
                                var rect = rects[^1];
                                destination = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
                            }
                        }
                    }
                    catch { }
                }
                // Missing geometry for one word must not suppress that word
                // or the remaining words. A verified caret is the fallback.
                if (destination is Point point)
                    result.Add((match.Value, point));
                else if (hasCaret)
                    result.Add((match.Value, caret));
            }
        }
        catch { }
        return result;
    }
    internal bool TryCaret(out Point point)
    {
        point = default;
        try
        {
            if (!Snapshot(out var t) || t == null)
                return false;
            var selections = t.GetSelection();
            if (selections.Length != 1)
                return false;
            var rectangles = selections[0].GetBoundingRectangles();
            if (rectangles.Length == 0)
            {
                var previous = selections[0].Clone();
                if (previous.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1) == -1)
                {
                    rectangles = previous.GetBoundingRectangles();
                    if (rectangles.Length > 0)
                    {
                        var r = rectangles[^1];
                        point = new Point(r.Right, r.Y + r.Height / 2);
                        return true;
                    }
                }
                return false;
            }
            point = new Point(rectangles[0].X, rectangles[0].Y + rectangles[0].Height / 2);
            return true;
        }
        catch
        {
            return false;
        }
    }
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    private static bool IsRichEditor(AutomationElement e) => e.Current.ClassName.Contains("ProseMirror", StringComparison.OrdinalIgnoreCase)
        || e.Current.FrameworkId.Equals("Chrome", StringComparison.OrdinalIgnoreCase);
    private static bool PlainNativeEditor(AutomationElement e) => e.Current.ControlType == ControlType.Edit
        && !IsRichEditor(e)
        && (e.Current.FrameworkId is "WPF" or "Win32");
    internal bool CanLiveWithModifiers()
    {
        try
        {
            return PlainNativeEditor(element)
                && Snapshot(out _)
                && element.Current.ControlType == ControlType.Edit
                && element.TryGetCurrentPattern(ValuePattern.Pattern, out var p)
                && p is ValuePattern v
                && !v.Current.IsReadOnly
                && v.Current.Value == expected;
        }
        catch
        {
            return false;
        }
    }
    internal static bool ModifiersHeld() => new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c }.Any(k => (GetAsyncKeyState(k) & 0x8000) != 0);
    internal bool CanRetry()
    {
        try
        {
            if (writeUncertain && !ReconcilePending())
                return false;
            int skew = hasWritten ? 0 : reportedSkew;
            return !writeUncertain && Snapshot(out var t) && t != null && GetRange(t, out int a, out int b)
                && a + skew == start + written.Length && b + skew == (hasWritten ? start + written.Length : end);
        }
        catch
        {
            return false;
        }
    }
    internal bool Apply(string text, bool finalBatch = false)
    {
        bool applied = false;
        try
        {
            applied = ApplyCore(lead + text, finalBatch);
        }
        catch { }
        // A confirmed paste no longer needs the clipboard: give the user's content back.
        finally
        {
            NativeText.FinishPaste(applied);
        }
        return applied;
    }
    private bool ApplyCore(string text, bool finalBatch)
    {
        try
        {
            if (writeUncertain && !ReconcilePending())
            {
                DeliveryLog.Write("apply:previous-write-uncertain");
                return false;
            }
            if (text == written && hasWritten)
                return true;
            int skew = hasWritten ? 0 : reportedSkew;
            if (!Snapshot(out var t)
                || t == null
                || !GetRange(t, out int a, out int b)
                || a + skew != start + written.Length
                || b + skew != (hasWritten ? start + written.Length : end))
            {
                DeliveryLog.Write("apply:selection-or-snapshot-changed");
                return false;
            }
            // For corrections, replace only our own prior range; never rewrite the entire field.
            string suffix = text;
            int writeStart = a, writeEnd = b;
            bool removal = false;
            if (ModifiersHeld() && !CanLiveWithModifiers())
            {
                DeliveryLog.Write("apply:modifier-held");
                return false;
            }
            if (hasWritten)
            {
                var (keep, rest, replace) = PlanChange(written, text);
                suffix = rest;
                if (replace)
                {
                    // A shorter result only removes our own stale tail; the whole dictation is never removed.
                    removal = rest.Length == 0;
                    if (removal && text.Length <= lead.Length)
                        return false;
                    writeStart = start + keep;
                    writeEnd = start + written.Length;
                    DeliveryLog.Write($"apply:correction-chars={writeEnd - writeStart} removal={removal}");
                    if (ModifiersHeld())
                        return false;
                    if (!SelectCorrectionRange(t, writeStart, writeEnd))
                    {
                        DeliveryLog.Write("apply:correction-range-unavailable");
                        return false;
                    }
                    if (!WaitForExactSelection(writeStart, writeEnd, out t) || t == null)
                    {
                        RestoreCorrectionCaret(writeStart, writeEnd);
                        DeliveryLog.Write("apply:correction-selection-failed");
                        return false;
                    }
                }
            }
            if (suffix.Length == 0 && !removal)
                return false;
            var next = baseline[..start] + text + baseline[end..];
            // Chromium exposes an empty contenteditable BR as a single newline that disappears when typing.
            // Accept only the exact expected text or that one placeholder removal on the first insertion.
            bool placeholder = !hasWritten
                && start == end
                && (mayExposePlaceholder || IsRichEditor(element) && IsStructuralEmpty(baseline));
            if (next.Length > 50000)
                return false;
            if (!Snapshot(out t) || t == null || !GetRange(t, out a, out b) || a != writeStart || b != writeEnd)
            {
                if (hasWritten && writeStart != writeEnd)
                    RestoreCorrectionCaret(writeStart, writeEnd);
                DeliveryLog.Write("apply:pre-write-selection-changed");
                return false;
            }
            if (ModifiersHeld())
            {
                if (ForegroundWindow() != foreground
                    || !PlainNativeEditor(element)
                    || !element.TryGetCurrentPattern(ValuePattern.Pattern, out var vp)
                    || vp is not ValuePattern value
                    || value.Current.IsReadOnly
                    || value.Current.Value != expected)
                {
                    // Our own stale tail may be selected for a correction: do not leave it
                    // for the user's next keystroke to overwrite.
                    if (hasWritten && writeStart != writeEnd)
                        RestoreCorrectionCaret(writeStart, writeEnd);
                    return false;
                }
                MarkPending(text, next, placeholder, finalBatch || suffix.Length > 80);
                value.SetValue(next);
                if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var tp)
                    || tp is not TextPattern actual
                    || actual.DocumentRange.GetText(50001) != next)
                    return false;
                expected = next;
                written = text;
                hasWritten = true;
                writeUncertain = false;
                if (Snapshot(out var confirmed) && confirmed != null)
                    SelectRange(confirmed, start + text.Length, start + text.Length);
                return true;
            }
            if (ForegroundWindow() != foreground || ModifiersHeld() || !Automation.Compare(AutomationElement.FocusedElement, element))
            {
                if (hasWritten && writeStart != writeEnd)
                    RestoreCorrectionCaret(writeStart, writeEnd);
                DeliveryLog.Write("apply:pre-write-focus-changed");
                return false;
            }
            bool longWrite = finalBatch || suffix.Length > 80;
            if (removal)
            {
                MarkPending(text, next, placeholder, longWrite);
                // The stale tail is the verified selection; one Backspace removes exactly it.
                if (!NativeText.Backspace())
                {
                    DeliveryLog.Write("apply:removal-not-sent");
                    return false;
                }
            }
            else if (finalBatch)
            {
                // A finalized dictation uses one ordinary paste into the verified field.
                // Do not replay a paste if the editor cannot confirm it.
                // If the user's clipboard cannot be kept, it is left alone and the text is typed.
                bool pasteReady = NativeText.PreparePaste(suffix, out uint clipboardSequence, out bool clipboardKept, restorable: true);
                if (!pasteReady && clipboardKept)
                {
                    DeliveryLog.Write("apply:paste-not-prepared");
                    return false;
                }
                if (!Snapshot(out t) || t == null || !GetRange(t, out a, out b) ||
                    a != writeStart || b != writeEnd || ModifiersHeld())
                {
                    // Nothing was sent. The clipboard goes back to the user at once, so that
                    // another attempt starts from their content and not from our text.
                    NativeText.FinishPaste(true);
                    DeliveryLog.Write("apply:paste-not-sent");
                    return false;
                }
                MarkPending(text, next, placeholder, longWrite);
                if (!(pasteReady ? NativeText.Paste(clipboardSequence) : NativeText.Send(suffix)))
                {
                    DeliveryLog.Write("apply:paste-not-confirmed");
                    return false;
                }
                DeliveryLog.Write(pasteReady ? "apply:paste-sent" : "apply:typed-clipboard-kept");
            }
            else
            {
                MarkPending(text, next, placeholder, longWrite);
                if (!NativeText.Send(suffix))
                {
                    DeliveryLog.Write("apply:send-input-failed");
                    return false;
                }
            }
            // A provider may report an old value briefly; wait only for exact known result.
            var confirmationDeadline = Environment.TickCount64 + (longWrite
                ? Math.Clamp(1800L + suffix.Length * 15L, 4000L, 20000L)
                : 1600L);
            do
            {
                if (ForegroundWindow() != foreground)
                {
                    DeliveryLog.Write("apply:focus-changed-during-confirmation");
                    return false;
                }
                var focused = AutomationElement.FocusedElement;
                if (focused == null || !Automation.Compare(focused, element) || focused.Current.IsPassword)
                    return false;
                if (focused.TryGetCurrentPattern(TextPattern.Pattern, out var p) && p is TextPattern current)
                {
                    var observed = current.DocumentRange.GetText(50001);
                    // Any editor may put the text after a trailing space the caret was reported
                    // before; the field must then hold the original text plus our request exactly.
                    if (!placeholder && !hasWritten &&
                        GetRange(current, out int la, out int lb) && la == lb &&
                        TryReconcileMovedSeparator(baseline, start, end, text, observed, la))
                    {
                        start = end = baseline.Length;
                        expected = observed;
                        written = text;
                        hasWritten = true;
                        writeUncertain = false;
                        pendingText = pendingExpected = null;
                        DeliveryLog.Write("apply:moved-separator-reconciled");
                        return true;
                    }
                    if (!placeholder && IsRichEditor(element) &&
                        GetRange(current, out int sa, out int sb) && sa == sb &&
                        TryReconcileTrailingSeparator(baseline, start, end, text, observed, sa, out var adjustedBaseline))
                    {
                        baseline = adjustedBaseline;
                        expected = observed;
                        written = text;
                        hasWritten = true;
                        writeUncertain = false;
                        pendingText = pendingExpected = null;
                        DeliveryLog.Write("apply:trailing-separator-reconciled");
                        return true;
                    }
                    if (!placeholder && !hasWritten && IsRichEditor(element) &&
                        GetRange(current, out int va, out int vb) && va == vb &&
                        IsVanishedPlaceholder(baseline, start, end, text, observed, va))
                    {
                        baseline = "";
                        start = end = 0;
                        expected = observed;
                        written = text;
                        hasWritten = true;
                        writeUncertain = false;
                        pendingText = pendingExpected = null;
                        DeliveryLog.Write("apply:hidden-placeholder-reconciled");
                        return true;
                    }
                    if (!placeholder && !hasWritten && IsRichEditor(element) &&
                        GetRange(current, out int na, out int nb) && na == nb &&
                        TryReconcileRevealedLineBreak(baseline, start, end, text, observed, na, out var revealed))
                    {
                        AdoptRevealedLineBreak(revealed, observed, text);
                        return true;
                    }
                    if (Equivalent(observed, next)
                        || (placeholder
                            && Equivalent(observed, text)
                            && GetRange(current, out int ca, out int cb)
                            && ca == text.Length
                            && cb == ca))
                    {
                        if (placeholder
                            && Equivalent(observed, text)
                            && GetRange(current, out int pa, out int pb)
                            && pa == text.Length
                            && pb == pa)
                        {
                            baseline = "";
                            start = end = 0;
                        }
                        expected = observed;
                        written = text;
                        hasWritten = true;
                        writeUncertain = false;
                        DeliveryLog.Write("apply:verified");
                        return true;
                    }
                }
                Thread.Sleep(35);
            } while (Environment.TickCount64 < confirmationDeadline);
            DeliveryLog.Write("apply:confirmation-timeout");
            if (!ReconcilePending())
            {
                LogConfirmationShape();
                return false;
            }
            return written == text;
        }
        catch
        {
            return false;
        }
    }
    // From here on the field may hold our text without having confirmed it. The mark is
    // set only when input is about to leave: a write that never left (the paste could not
    // be prepared, a key went down first) leaves nothing to reconcile and nothing in the
    // field, so it can simply be tried again and is not reported as a partial insertion.
    private void MarkPending(string text, string next, bool placeholder, bool longWrite)
    {
        writeUncertain = true;
        pendingText = text;
        pendingExpected = next;
        pendingPlaceholder = placeholder;
        pendingLongWrite = longWrite;
    }
    private bool ReconcilePending()
    {
        if (!writeUncertain)
            return true;
        if (pendingText == null || pendingExpected == null || ForegroundWindow() != foreground)
            return false;
        var focused = AutomationElement.FocusedElement;
        if (focused == null
            || focused.Current.IsPassword
            || !Automation.Compare(focused, element)
            || !focused.TryGetCurrentPattern(TextPattern.Pattern, out var p)
            || p is not TextPattern t
            || !Editable(focused, t))
            return false;
        var observed = t.DocumentRange.GetText(50001);
        if (!pendingPlaceholder && !hasWritten &&
            GetRange(t, out int la, out int lb) && la == lb &&
            TryReconcileMovedSeparator(baseline, start, end, pendingText, observed, la))
        {
            start = end = baseline.Length;
            expected = observed;
            written = pendingText;
            hasWritten = true;
            writeUncertain = false;
            pendingText = pendingExpected = null;
            DeliveryLog.Write("apply:moved-separator-reconciled");
            return true;
        }
        bool removedPlaceholder = pendingPlaceholder
            && Equivalent(observed, pendingText)
            && GetRange(t, out int ca, out int cb)
            && ca == pendingText.Length
            && cb == ca;
        if (!pendingPlaceholder && !hasWritten && IsRichEditor(element) &&
            GetRange(t, out int va, out int vb) && va == vb &&
            IsVanishedPlaceholder(baseline, start, end, pendingText, observed, va))
            removedPlaceholder = true;
        if (!pendingPlaceholder && !hasWritten && IsRichEditor(element) &&
            GetRange(t, out int na, out int nb) && na == nb &&
            TryReconcileRevealedLineBreak(baseline, start, end, pendingText, observed, na, out var revealed))
        {
            AdoptRevealedLineBreak(revealed, observed, pendingText);
            return true;
        }
        if (pendingPlaceholder
            && !hasWritten
            && !removedPlaceholder
            && !Equivalent(observed, pendingExpected)
            && TryConfirmPlaceholderTail(t, observed, pendingText))
            return true;
        if (removedPlaceholder || Equivalent(observed, pendingExpected))
        {
            if (removedPlaceholder)
            {
                baseline = "";
                start = end = 0;
            }
            expected = observed;
            written = pendingText;
            hasWritten = true;
            writeUncertain = false;
            pendingText = pendingExpected = null;
            DeliveryLog.Write("apply:reconciled");
            return true;
        }
        // Rich editors may discard their single trailing structural separator
        // after appending at the caret just before it. The full inserted text
        // must match and the caret must be exactly at its end.
        if (!pendingPlaceholder && IsRichEditor(element) &&
            GetRange(t, out int ea, out int eb) && ea == eb &&
            TryReconcileTrailingSeparator(baseline, start, end, pendingText, observed, ea, out var actualBaseline))
        {
            baseline = actualBaseline;
            expected = observed;
            written = pendingText;
            hasWritten = true;
            writeUncertain = false;
            pendingText = pendingExpected = null;
            DeliveryLog.Write("apply:trailing-separator-reconciled");
            return true;
        }
        // Never resend a partially observed long input: the original input may still be queued.
        if (pendingLongWrite)
            return false;
        // Some rich editors normalize one trailing separator of the existing
        // draft when text is first appended. Accept only an exact, uniquely
        // bounded result with the caret at the end and no changes elsewhere.
        if (!hasWritten && !pendingPlaceholder && IsRichEditor(element) &&
            GetRange(t, out int ra, out int rb) && ra == rb &&
            TryRebaseInitialAppend(baseline, start, end, pendingText, observed, ra, out var rebased))
        {
            baseline = rebased;
            start = end = rebased.Length;
            expected = observed;
            written = pendingText;
            hasWritten = true;
            writeUncertain = false;
            pendingText = pendingExpected = null;
            DeliveryLog.Write("apply:boundary-reconciled");
            return true;
        }
        // If exactly one requested character never appeared on the initial write,
        // adopt only the verified observed text. The next write repairs our own range,
        // not the surrounding draft. Never guess when the surrounding text changed.
        if (!hasWritten && !pendingPlaceholder &&
            GetRange(t, out int ma, out int mb) && ma == mb &&
            TryConfirmInitialMissingCharacter(baseline, start, end, pendingText, observed, ma, out var partialInitial))
        {
            expected = observed;
            written = partialInitial;
            hasWritten = true;
            writeUncertain = false;
            pendingText = pendingExpected = null;
            DeliveryLog.Write("apply:initial-missing-character-reconciled");
            return true;
        }
        // A partial native insert may be confirmed later. Only adopt text that is
        // an exact growing prefix of our requested insertion, with untouched
        // surrounding content and the caret at the verified end.
        var before = pendingPlaceholder ? "" : baseline[..start];
        var after = pendingPlaceholder ? "" : baseline[end..];
        if (observed.Length < before.Length + after.Length
            || !Equivalent(observed[..before.Length], before)
            || !Equivalent(observed[(observed.Length - after.Length)..], after))
            return false;
        var middle = observed.Substring(before.Length, observed.Length - before.Length - after.Length);
        if (middle.Length <= written.Length
            || middle.Length >= pendingText.Length
            || !Equivalent(middle, pendingText[..middle.Length])
            || !Equivalent(middle[..written.Length], written))
            return false;
        if (!GetRange(t, out int a, out int b) || a != before.Length + middle.Length || b != a)
            return false;
        if (pendingPlaceholder)
        {
            baseline = "";
            start = end = 0;
        }
        expected = observed;
        written = pendingText[..middle.Length];
        hasWritten = true;
        writeUncertain = false;
        pendingText = pendingExpected = null;
        DeliveryLog.Write("apply:partial-reconciled");
        return true;
    }
    private void AdoptRevealedLineBreak(string revealed, string observed, string text)
    {
        int lineBreak = revealed.Length - baseline.Length;
        baseline = revealed;
        start += lineBreak;
        end += lineBreak;
        expected = observed;
        written = text;
        hasWritten = true;
        writeUncertain = false;
        pendingText = pendingExpected = null;
        DeliveryLog.Write("apply:revealed-line-break-reconciled");
    }
    private bool TryConfirmPlaceholderTail(TextPattern t, string observed, string text)
    {
        // Chromium/Electron editors can expose a structural terminal line break
        // after removing an accessible placeholder. Accept no other difference.
        if (!IsRichEditor(element) || ForegroundWindow() != foreground || !Automation.Compare(AutomationElement.FocusedElement, element))
            return false;
        string tail = observed.EndsWith("\r\n", StringComparison.Ordinal)
            ? "\r\n"
            : observed.EndsWith("\n", StringComparison.Ordinal) ? "\n" : "";
        if (tail.Length == 0 || !Equivalent(observed, text + tail) || !GetRange(t, out int a, out int b) || a != text.Length || b != a)
            return false;
        baseline = tail;
        start = end = 0;
        expected = observed;
        written = text;
        hasWritten = true;
        writeUncertain = false;
        pendingText = pendingExpected = null;
        DeliveryLog.Write("apply:placeholder-linebreak-reconciled");
        return true;
    }
    private void LogConfirmationShape()
    {
        try
        {
            var f = AutomationElement.FocusedElement;
            if (f == null
                || f.Current.IsPassword
                || ForegroundWindow() != foreground
                || !Automation.Compare(f, element)
                || !f.TryGetCurrentPattern(TextPattern.Pattern, out var p)
                || p is not TextPattern t
                || !Editable(f, t))
                return;
            string observed = t.DocumentRange.GetText(50001);
            bool range = GetRange(t, out int a, out int b);
            int common = 0;
            var want = pendingExpected ?? "";
            while (common < observed.Length && common < want.Length && Equivalent(observed[common].ToString(), want[common].ToString()))
                common++;
            // Character kinds around the first difference (a letter, d digit, _ space, ~ nbsp,
            // n line feed, r carriage return, p punctuation, ? other); the text itself is not logged.
            static string Kinds(string s, int from, int to)
            {
                var sb = new System.Text.StringBuilder();
                for (int i = Math.Max(0, from); i < Math.Min(s.Length, to); i++)
                    sb.Append(s[i] switch
                    {
                        ' ' => '_', ' ' => '~', '\n' => 'n', '\r' => 'r',
                        var c when char.IsLetter(c) => 'a',
                        var c when char.IsDigit(c) => 'd',
                        var c when char.IsPunctuation(c) || char.IsSymbol(c) => 'p',
                        _ => '?'
                    });
                return sb.ToString();
            }
            DeliveryLog.Write($"apply:shape-kinds from={Math.Max(0, common - 4)} observed={Kinds(observed, common - 4, common + 6)} expected={Kinds(want, common - 4, common + 6)} original-end={Kinds(baseline, baseline.Length - 4, baseline.Length)} requested={Kinds(pendingText ?? "", 0, 6)}");
            DeliveryLog.Write($"apply:shape-diff first={common} baseline-end-space={baseline.Length > 0 && char.IsWhiteSpace(baseline[^1])} expected-end-space={want.Length > 0 && char.IsWhiteSpace(want[^1])} requested-start-space={pendingText?.Length > 0 && char.IsWhiteSpace(pendingText[0])}");
            DeliveryLog.Write($"apply:shape original={baseline.Length} expected={pendingExpected?.Length ?? 0} observed={observed.Length} requested={pendingText?.Length ?? 0} inserted={written.Length} placeholder={pendingPlaceholder} structuralEmpty={IsStructuralEmpty(baseline)} caret={(range ? a : -1)}:{(range ? b : -1)} terminalLf={observed.EndsWith("\n")} exactRequested={pendingText != null && Equivalent(observed.TrimEnd('\r', '\n'), pendingText)}");
            // Where the dictation was placed and what kind of editor holds it; no text is logged.
            DeliveryLog.Write($"apply:shape-target start={start} end={end} rich={IsRichEditor(element)} framework={f.Current.FrameworkId} class={f.Current.ClassName} appended-at-end={pendingText != null && Equivalent(observed, baseline + pendingText)} double-space={observed.Replace(' ', ' ').Contains("  ")}");
        }
        catch { }
    }
    internal static bool TryRebaseInitialAppend(string original, int a, int b, string requested, string actual, int caret, out string rebased)
    {
        rebased = "";
        if (a != b || b != original.Length || original.Length == 0 || requested.Length == 0 || caret != actual.Length)
            return false;
        if (original[^1] is not (' ' or '\u00a0' or '\n' or '\r'))
            return false;
        var prefix = original[..^1];
        if ((prefix.Length == 0 || !char.IsWhiteSpace(prefix[^1])) && !char.IsWhiteSpace(requested[0]))
            return false;
        if (!Equivalent(actual, prefix + requested))
            return false;
        rebased = actual[..prefix.Length];
        return true;
    }
    internal static bool TryConfirmInitialMissingCharacter(string original, int a, int b, string requested, string actual, int caret, out string inserted)
    {
        inserted = "";
        if (a != b
            || a < 0
            || b > original.Length
            || requested.Length < 2
            || actual.Length != original.Length + requested.Length - 1
            || caret != a + requested.Length - 1)
            return false;
        if (!Equivalent(actual[..a], original[..a]) || !Equivalent(actual[caret..], original[b..]))
            return false;
        var middle = actual[a..caret];
        int difference = 0;
        while (difference < middle.Length && Equivalent(middle[difference].ToString(), requested[difference].ToString()))
            difference++;
        if (char.IsSurrogate(requested[difference]) || !Equivalent(middle, requested.Remove(difference, 1)))
            return false;
        inserted = middle;
        return true;
    }
    internal static bool TryReconcileMovedSeparator(string original, int a, int b, string requested, string actual, int caret)
    {
        return original.Length > 0 && a == b && b == original.Length - 1 &&
            char.IsWhiteSpace(original[^1]) && requested.Length > 0 &&
            caret == actual.Length && Equivalent(actual, original + requested);
    }
    internal static bool TryReconcileTrailingSeparator(string original, int a, int b, string requested, string actual, int caret, out string actualBaseline)
    {
        actualBaseline = "";
        if (a < 0 || b < a || b != original.Length - 1 || requested.Length == 0 || caret != a + requested.Length || caret != actual.Length)
            return false;
        if (original[^1] is not (' ' or '\u00a0' or '\r' or '\n'))
            return false;
        if (!Equivalent(actual, original[..a] + requested))
            return false;
        actualBaseline = original[..^1];
        return true;
    }
    // Typing at the very start of a field can make only an accessible hint disappear:
    // real draft text would remain after the inserted text.
    internal static bool IsVanishedPlaceholder(string original, int a, int b, string requested, string actual, int caret)
    {
        return original.Length > 0 && a == 0 && b == 0 && requested.Length > 0 &&
            caret == requested.Length && Equivalent(actual, requested);
    }
    // Chromium exposes a new line that holds only spaces without its line break, and shows
    // the break once text is typed there. Accept only that one break, right at the caret.
    internal static bool TryReconcileRevealedLineBreak(string original, int a, int b, string requested, string actual, int caret, out string revealed)
    {
        revealed = "";
        if (a != b || a <= 0 || a > original.Length || requested.Length == 0 || original[a - 1] is not (' ' or ' '))
            return false;
        foreach (var lineBreak in new[] { "\n", "\r\n" })
        {
            if (caret == a + lineBreak.Length + requested.Length
                && Equivalent(actual, original[..a] + lineBreak + requested + original[b..]))
            {
                revealed = original[..a] + lineBreak + original[b..];
                return true;
            }
        }
        return false;
    }
    internal static bool IsStructuralEmpty(string value) => value.Length <= 8
        && value.All(c => c is '\r' or '\n' or '\u200b' or '\ufeff' or '\u2060');
    private static bool Equivalent(string actual, string expected) => actual.Replace('\u00a0', ' ') == expected.Replace('\u00a0', ' ');
    private bool WaitForExactSelection(int a, int b, out TextPattern? confirmed)
    {
        confirmed = null;
        int seenA = -1, seenB = -1;
        long deadline = Environment.TickCount64 + 600;
        do
        {
            if (!Snapshot(out var current) || current == null)
                return false;
            if (GetRange(current, out seenA, out seenB) && seenA == a && seenB == b)
            {
                confirmed = current;
                return true;
            }
            Thread.Sleep(25);
        } while (Environment.TickCount64 < deadline);
        DeliveryLog.Write($"apply:selection-shape wanted={a}:{b} observed={seenA}:{seenB}");
        return false;
    }
    private bool SelectCorrectionRange(TextPattern t, int a, int b)
    {
        var selections = t.GetSelection();
        if (selections.Length != 1 || !GetRange(t, out int ca, out int cb) || ca != b || cb != b)
            return false;
        var range = selections[0].Clone();
        if (range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, a - b) != a - b)
            return false;
        var before = t.DocumentRange.Clone();
        before.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        if (before.GetText(50001).Length != a || !Equivalent(range.GetText(50001), expected[a..b]))
            return false;
        range.Select();
        return true;
    }
    private void RestoreCorrectionCaret(int a, int b)
    {
        try
        {
            // Only collapse the selection we just attempted, in the unchanged
            // focused draft. Never modify text or follow a changed focus.
            if (!Snapshot(out var t) || t == null || !GetRange(t, out int ca, out int cb)
                || ca == cb || cb != b || Math.Abs(ca - a) > 1)
                return;
            var selection = t.GetSelection();
            if (selection.Length != 1)
                return;
            var caret = selection[0].Clone();
            caret.MoveEndpointByRange(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.End);
            caret.Select();
            DeliveryLog.Write("apply:correction-selection-restored");
        }
        catch { }
    }
    private static bool SelectRange(TextPattern t, int a, int b)
    {
        var doc = t.DocumentRange;
        var range = doc.Clone();
        range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        if (b != 0 && range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, b) != b)
            return false;
        if (a != 0 && range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, a) != a)
            return false;
        // UIA's Character unit is not always UTF-16; verify both endpoints before selecting.
        var before = doc.Clone();
        before.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        var through = doc.Clone();
        through.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.End);
        if (before.GetText(50001).Length != a || through.GetText(50001).Length != b)
            return false;
        range.Select();
        return true;
    }
    private static class NativeText
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            internal uint Type;
            internal INPUTUNION Union;
        }
        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] internal KEYBDINPUT Keyboard;
            [FieldOffset(0)] internal MOUSEINPUT Mouse;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            internal ushort Vk, Scan;
            internal uint Flags, Time;
            internal UIntPtr Extra;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            internal int X, Y;
            internal uint MouseData, Flags, Time;
            internal UIntPtr Extra;
        }
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int cbSize);
        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
        private static readonly object ClipboardGate = new();
        private static System.Windows.DataObject? savedClipboard;
        private static uint savedSequence;
        // Common formats are kept; Windows derives the plain-text and bitmap variants from them.
        // "Preferred DropEffect" keeps a cut in Explorer a cut.
        private static readonly string[] KeptFormats = { "UnicodeText",
            "HTML Format",
            "Rich Text Format",
            "FileDrop",
            "Preferred DropEffect",
            "DeviceIndependentBitmap",
            "PNG" };
        private const long SnapshotBudget = 16 * 1024 * 1024;
        private static void OnClipboardThread(Action action)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch { }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            thread.Join();
        }
        // A copy of what the user had on the clipboard, or null when it cannot be kept faithfully.
        private static System.Windows.DataObject? Snapshot()
        {
            var current = System.Windows.Clipboard.GetDataObject();
            var copy = new System.Windows.DataObject();
            if (current == null)
                return copy;
            var available = current.GetFormats(false);
            if (available.Length == 0)
                return copy;
            long budget = SnapshotBudget;
            int kept = 0;
            foreach (var format in KeptFormats)
            {
                if (!available.Contains(format))
                    continue;
                try
                {
                    switch (current.GetData(format, false))
                    {
                        case string text:
                            budget -= text.Length * 2L;
                            if (budget < 0)
                                return null;
                            copy.SetData(format, text);
                            kept++;
                            break;
                        case string[] files:
                            copy.SetData(format, files);
                            kept++;
                            break;
                        case System.IO.MemoryStream stream:
                            budget -= stream.Length;
                            if (budget < 0)
                                return null;
                            copy.SetData(format, new System.IO.MemoryStream(stream.ToArray()));
                            kept++;
                            break;
                    }
                }
                catch { }
            }
            return kept > 0 ? copy : null;
        }
        // `restorable` marks a transient paste into a verified field: the previous
        // clipboard is remembered for FinishPaste. `clipboardKept` is false when that
        // content (a large screenshot, say) cannot be kept: the clipboard is then left
        // untouched, and the caller types the text instead.
        // Our text stays out of clipboard history and cloud sync either way.
        internal static bool PreparePaste(string text, out uint sequence, bool restorable = false) => PreparePaste(text,
            out sequence,
            out _,
            restorable);
        internal static bool PreparePaste(string text, out uint sequence, out bool clipboardKept, bool restorable)
        {
            uint prepared = 0;
            System.Windows.DataObject? previous = null;
            bool kept = true;
            OnClipboardThread(() =>
            {
                if (restorable)
                {
                    try
                    {
                        previous = Snapshot();
                    }
                    catch
                    {
                        previous = null;
                    }
                    if (previous == null)
                    {
                        kept = false;
                        return;
                    }
                }
                var data = new System.Windows.DataObject();
                data.SetData(System.Windows.DataFormats.UnicodeText, text);
                foreach (var format in new[] { "ExcludeClipboardContentFromMonitorProcessing",
                    "CanIncludeInClipboardHistory",
                    "CanUploadToCloudClipboard" })
                    data.SetData(format, new System.IO.MemoryStream(new byte[4]));
                System.Windows.Clipboard.SetDataObject(data, true);
                prepared = GetClipboardSequenceNumber();
            });
            lock (ClipboardGate)
            {
                savedClipboard = prepared != 0 ? previous : null;
                savedSequence = prepared;
            }
            sequence = prepared;
            clipboardKept = kept;
            return prepared != 0;
        }
        // After a confirmed paste the user's own clipboard content returns, unless
        // something else has replaced our text in the meantime.
        internal static void FinishPaste(bool applied)
        {
            System.Windows.DataObject? previous;
            uint sequence;
            lock (ClipboardGate)
            {
                previous = savedClipboard;
                sequence = savedSequence;
                savedClipboard = null;
                savedSequence = 0;
            }
            if (!applied || previous == null || sequence == 0)
                return;
            OnClipboardThread(() =>
            {
                if (GetClipboardSequenceNumber() != sequence)
                    return;
                if (previous.GetFormats(false).Length == 0)
                    System.Windows.Clipboard.Clear();
                else
                    System.Windows.Clipboard.SetDataObject(previous, true);
                DeliveryLog.Write("apply:clipboard-restored");
            });
        }
        internal static bool Backspace()
        {
            var inputs = new INPUT[2];
            for (int i = 0; i < inputs.Length; i++)
                inputs[i] = new INPUT
                {
                    Type = 1,
                    Union = new INPUTUNION { Keyboard = new KEYBDINPUT { Vk = 0x08, Flags = i == 1 ? 2u : 0u } }
                };
            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
        }
        internal static bool Paste(uint sequence)
        {
            if (GetClipboardSequenceNumber() != sequence)
                return false;
            var inputs = new INPUT[4];
            ushort[] keys = { 0x11, 0x56, 0x56, 0x11 };
            for (int i = 0; i < inputs.Length; i++)
                inputs[i] = new INPUT
                {
                    Type = 1,
                    Union = new INPUTUNION { Keyboard = new KEYBDINPUT { Vk = keys[i], Flags = i >= 2 ? 2u : 0u } }
                };
            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
        }
        internal static bool Send(string text)
        {
            if (text.Length > 50000)
                return false;
            var inputs = new INPUT[text.Length * 2];
            for (int i = 0; i < text.Length; i++)
            {
                inputs[i * 2] = new INPUT { Type = 1, Union = new INPUTUNION { Keyboard = new KEYBDINPUT { Scan = text[i], Flags = 4 } } };
                inputs[i * 2 + 1] = new INPUT
                {
                    Type = 1,
                    Union = new INPUTUNION { Keyboard = new KEYBDINPUT { Scan = text[i], Flags = 6 } }
                };
            }
            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
        }
    }
}
