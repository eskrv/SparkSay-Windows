using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
namespace SparkSay;

// One ordinary paste at the end of a dictation, for fields that cannot be followed word by
// word: programs that tell nothing about their field and are known to accept a paste, plain
// fields without text access, and documents too long to be read at every step.
internal sealed class PasteFallback
{
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    private readonly nint window;
    private readonly AutomationElement? element;
    private readonly uint processId;
    private readonly bool known;
    private PasteFallback(nint window, AutomationElement? element, uint processId, bool known)
    {
        this.window = window;
        this.element = element;
        this.processId = processId;
        this.known = known;
    }
    // Programs for which an ordinary paste was confirmed to work.
    internal static bool IsSupported(string program) => string.Equals(program, "Wow", StringComparison.OrdinalIgnoreCase);
    // Never a blind paste after any attempted or uncertain write.
    internal static bool Eligible(bool hadVerifiedTarget, bool failed, string delivered) =>
        !hadVerifiedTarget && !failed && delivered.Length == 0;

    private static bool Accepts(AutomationElement e) => e.Current.IsEnabled && (PlainField(e) || LongDocument(e));
    private static bool PlainField(AutomationElement e) => e.Current.ControlType == ControlType.Edit
        && e.TryGetCurrentPattern(ValuePattern.Pattern, out var v)
        && v is ValuePattern value && !value.Current.IsReadOnly;
    private static bool LongDocument(AutomationElement e) => AutomationField.TextOf(e) is { } text
        && AutomationField.Editable(e, text)
        && text.DocumentRange.GetText(AutomationField.Limit + 1).Length > AutomationField.Limit;

    internal static PasteFallback? Capture(nint window)
    {
        try
        {
            if (window == 0 || AutomationField.ForegroundWindow() != window)
                return null;
            GetWindowThreadProcessId(window, out uint pid);
            if (pid == 0 || pid == Environment.ProcessId)
                return null;
            using var process = Process.GetProcessById((int)pid);
            bool known = IsSupported(process.ProcessName);
            var focused = AutomationElement.FocusedElement;
            if (focused != null && focused.Current.IsPassword)
                return null;
            if (focused != null && focused.Current.ProcessId != pid)
                focused = null;
            if (!known && (focused == null || !Accepts(focused)))
                return null;
            if (AutomationField.ForegroundWindow() != window)
                return null;
            DeliveryLog.Write(known ? "fallback:capture-known" : "fallback:capture-editable");
            return new PasteFallback(window, focused, pid, known);
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("fallback:capture-error " + ex.GetType().Name);
            return null;
        }
    }
    private bool SameTarget()
    {
        if (AutomationField.ForegroundWindow() != window)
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
        return focused != null && Automation.Compare(focused, element) && (known || Accepts(focused));
    }
    // The space between the text before the caret and the dictation, when the field can tell.
    private string Separator()
    {
        if (element == null || AutomationField.TextOf(element)?.GetSelection() is not [var selection])
            return "";
        var before = selection.Clone();
        before.MoveEndpointByRange(TextPatternRangeEndpoint.End, before, TextPatternRangeEndpoint.Start);
        before.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -2);
        var text = before.GetText(2);
        return FieldText.LeadingSeparator(text, text.Length);
    }

    // One paste only: no Enter, no retries, no editing of what is already there.
    internal bool TryPaste(string text)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
                return Refuse("text-invalid");
            if (!SameTarget())
                return Refuse("focus-changed");
            if (NativeInput.ModifiersHeld())
                return Refuse("modifier-held");
            // The field does not confirm the paste, so the text stays on the clipboard.
            if (!ClipboardPaste.Prepare(Separator() + text, restorable: false))
                return Refuse("clipboard-failed");
            if (!SameTarget() || NativeInput.ModifiersHeld())
                return Refuse("pre-paste-aborted");
            if (ClipboardPaste.Paste() != Sent.All)
                return Refuse("paste-rejected");
            DeliveryLog.Write("fallback:paste-requested");
            return true;
        }
        catch (Exception ex)
        {
            return Refuse("error " + ex.GetType().Name);
        }
    }
    private static bool Refuse(string reason)
    {
        DeliveryLog.Write("fallback:" + reason);
        return false;
    }
}
