using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
namespace SparkSay;

// The text of a field and its selection; both ends are -1 when there is no single selection.
internal readonly record struct FieldView(string Text, int From, int To)
{
    internal bool HasCaret => From >= 0 && From == To;
    internal bool Selects(int from, int to) => From == from && To == to;
}

// A field of another program as DesktopTarget needs it: what it shows and what can be done
// to it. Any member can throw, because the program can close at any moment.
internal interface IEditorField
{
    // An editor inside a web page or a program built like one, with the habits of FieldText.
    bool Rich { get; }
    // The keyboard is still in this field, in the window where the dictation began, and the
    // field does not hide what is typed.
    bool Focused { get; }
    // Null when the field has lost the keyboard or can no longer be typed into.
    FieldView? Read();
    // The text alone, whether or not the field has the keyboard.
    string? Text();
    // What the field may show while it is empty.
    string[] Hints();
    // How far the real caret lies past the reported one (see FieldText.CaretAfterLineBreak).
    int CaretSkew(FieldView view);
    // Asks the editor to select a part of the text it is known to hold. False: it cannot.
    // Some editors say yes and do nothing, so the caller looks at the selection afterwards.
    bool Select(string text, int from, int to);

    bool ModifiersHeld { get; }
    Sent Type(string text);
    // Backspace: removes the selection.
    Sent Erase();
    // Shift+Left and Right.
    Sent ExtendLeft(int characters);
    Sent StepRight(int characters);
    // A plain field that takes its whole value at once, so keys being held do no harm.
    bool AcceptsValue(string current);
    void SetValue(string text);

    // See ClipboardPaste.
    bool PreparePaste(string text);
    Sent Paste();
    void FinishPaste();

    // Places on the screen, for the effects; null when the editor does not tell.
    Point? Caret();
    Point? Locate(int at, string word);
    // The kind of the editor, for the log.
    string Describe();
}

// A field reached through UI Automation and ordinary keyboard input.
internal sealed class AutomationField : IEditorField
{
    // Longer fields are not followed word by word: every step reads the whole text.
    internal const int Limit = 50_000;
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    private readonly AutomationElement element;
    internal nint Window { get; }
    public bool Rich { get; }
    private AutomationField(AutomationElement element, nint window)
    {
        this.element = element;
        Window = window;
        Rich = element.Current.ClassName.Contains("ProseMirror", StringComparison.OrdinalIgnoreCase)
            || element.Current.FrameworkId.Equals("Chrome", StringComparison.OrdinalIgnoreCase);
    }
    internal static nint ForegroundWindow() => GetForegroundWindow();

    // The field that has the keyboard now, or null when words cannot be written into it.
    internal static AutomationField? Capture(out FieldView view)
    {
        view = default;
        var window = GetForegroundWindow();
        if (window == 0)
            return Refuse("no-window");
        var focused = AutomationElement.FocusedElement;
        if (focused == null || focused.Current.IsPassword || TextOf(focused) is not { } text || !Editable(focused, text))
            return Refuse("not-editable");
        view = View(text);
        if (view.Text.Length > Limit)
            return Refuse("too-long");
        if (view.From < 0 || view.To > view.Text.Length)
            return Refuse("invalid-selection");
        var field = new AutomationField(focused, window);
        return field.Focused ? field : Refuse("focus-changed");
    }
    private static AutomationField? Refuse(string reason)
    {
        DeliveryLog.Write("capture:" + reason);
        return null;
    }

    internal static TextPattern? TextOf(AutomationElement e) => e.TryGetCurrentPattern(TextPattern.Pattern, out var p) ? p as TextPattern : null;
    internal static bool Editable(AutomationElement e, TextPattern t)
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
    private static FieldView View(TextPattern t)
    {
        var text = t.DocumentRange.GetText(Limit + 1);
        return Selection(t, out int from, out int to) ? new(text, from, to) : new(text, -1, -1);
    }
    private static bool Selection(TextPattern t, out int from, out int to)
    {
        from = to = -1;
        var selections = t.GetSelection();
        if (selections.Length != 1)
            return false;
        var before = t.DocumentRange.Clone();
        before.MoveEndpointByRange(TextPatternRangeEndpoint.End, selections[0], TextPatternRangeEndpoint.Start);
        var through = t.DocumentRange.Clone();
        through.MoveEndpointByRange(TextPatternRangeEndpoint.End, selections[0], TextPatternRangeEndpoint.End);
        int a = before.GetText(Limit + 1).Length, b = through.GetText(Limit + 1).Length;
        if (b < a || b > Limit)
            return false;
        (from, to) = (a, b);
        return true;
    }

    private AutomationElement? Here()
    {
        if (GetForegroundWindow() != Window)
            return null;
        var focused = AutomationElement.FocusedElement;
        return focused != null && Automation.Compare(focused, element) && !focused.Current.IsPassword ? focused : null;
    }
    public bool Focused => Here() != null;
    public FieldView? Read() => Here() is { } here && TextOf(here) is { } text && Editable(here, text) ? View(text) : null;
    public string? Text()
    {
        var text = TextOf(element)?.DocumentRange.GetText(Limit + 1);
        return text?.Length > Limit ? null : text;
    }
    public string[] Hints() => [element.Current.Name, element.Current.HelpText];

    public int CaretSkew(FieldView view)
    {
        int at = view.From;
        if (!view.HasCaret || at <= 0 || at >= view.Text.Length || view.Text[at] is not ('\n' or '\r'))
            return 0;
        try
        {
            if (TextOf(element)?.GetSelection() is not [var caret])
                return 0;
            var drawn = caret.GetBoundingRectangles();
            var previous = caret.Clone();
            previous.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1);
            var before = previous.GetBoundingRectangles();
            return FieldText.CaretAfterLineBreak(view.Text, at, at,
                drawn.Length > 0 ? drawn[0] : null,
                before.Length > 0 ? before[0] : null);
        }
        catch (Exception ex)
        {
            // An editor that does not tell where its text is drawn is taken at its word.
            DeliveryLog.Write("capture:no-caret-place " + ex.GetType().Name);
            return 0;
        }
    }

    public bool Select(string text, int from, int to)
    {
        if (Here() is not { } here || TextOf(here) is not { } t || t.GetSelection() is not [var selection]
            || !Selection(t, out _, out int caret))
            return false;
        // Counted from the caret, which is near: what lies further back in the document may
        // hold things that do not count as one character each.
        var range = selection.Clone();
        range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
        if (!Move(range, TextPatternRangeEndpoint.End, to - caret))
            return false;
        range.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
        if (!Move(range, TextPatternRangeEndpoint.Start, from - to))
            return false;
        // A character of UI Automation is not always one of ours: look at what was found.
        var before = t.DocumentRange.Clone();
        before.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        if (before.GetText(Limit + 1).Length != from || !FieldText.Equivalent(range.GetText(Limit + 1), text[from..to]))
            return false;
        range.Select();
        return true;
    }
    private static bool Move(TextPatternRange range, TextPatternRangeEndpoint end, int characters) =>
        characters == 0 || range.MoveEndpointByUnit(end, TextUnit.Character, characters) == characters;

    public bool ModifiersHeld => NativeInput.ModifiersHeld();
    public Sent Type(string text) => NativeInput.Type(text);
    public Sent Erase() => NativeInput.Press(NativeInput.Backspace);
    public Sent ExtendLeft(int characters) => NativeInput.Press(NativeInput.Left, characters, NativeInput.Shift);
    public Sent StepRight(int characters) => NativeInput.Press(NativeInput.Right, characters);
    private ValuePattern? Value() => !Rich
        && element.Current.ControlType == ControlType.Edit
        && element.Current.FrameworkId is "WPF" or "Win32"
        && element.TryGetCurrentPattern(ValuePattern.Pattern, out var p) ? p as ValuePattern : null;
    public bool AcceptsValue(string current) => Value() is { } value && !value.Current.IsReadOnly && value.Current.Value == current;
    public void SetValue(string text) => Value()?.SetValue(text);

    public bool PreparePaste(string text) => ClipboardPaste.Prepare(text, restorable: true);
    public Sent Paste() => ClipboardPaste.Paste();
    public void FinishPaste() => ClipboardPaste.Finish();

    public Point? Caret()
    {
        if (TextOf(element)?.GetSelection() is not [var caret])
            return null;
        var drawn = caret.GetBoundingRectangles();
        if (drawn.Length > 0)
            return new Point(drawn[0].X, drawn[0].Y + drawn[0].Height / 2);
        // In some editors a caret has no place of its own, but the character before it has.
        var previous = caret.Clone();
        if (previous.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1) != -1)
            return null;
        var before = previous.GetBoundingRectangles();
        return before.Length > 0 ? new Point(before[^1].Right, before[^1].Y + before[^1].Height / 2) : null;
    }
    public Point? Locate(int at, string word)
    {
        if (TextOf(element) is not { } t)
            return null;
        var range = t.DocumentRange.Clone();
        range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        if (!Move(range, TextPatternRangeEndpoint.End, at + word.Length) || !Move(range, TextPatternRangeEndpoint.Start, at)
            || !FieldText.Equivalent(range.GetText(-1), word))
            return null;
        var drawn = range.GetBoundingRectangles();
        return drawn.Length > 0 ? new Point(drawn[^1].X + drawn[^1].Width / 2, drawn[^1].Y + drawn[^1].Height / 2) : null;
    }
    public string Describe() => $"rich={Rich} framework={element.Current.FrameworkId} class={element.Current.ClassName}";
}
