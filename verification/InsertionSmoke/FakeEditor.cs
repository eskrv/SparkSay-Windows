using System.Globalization;
using System.Windows;

namespace SparkSay;

// A field that behaves like those of real programs, their bad habits included.
internal sealed class FakeEditor(string text, int from, int to) : IEditorField
{
    internal string Field = text;
    // The selection as the editor reports it.
    internal int From = from, To = to;
    // The caret is really this far past the reported one.
    internal int Skew;
    internal string[] Names = [];
    // The editor says that it selects but does not, says that it cannot, or cannot place a bare caret.
    internal bool IgnoresSelect, RefusesSelect, IgnoresCaret;
    // It selects this many characters fewer than asked, or than Shift+Left was pressed.
    internal int SelectsLess, KeyboardSelectsLess;
    internal bool Held, TakesValue, ClipboardFails;
    internal Sent Accepts = Sent.All;
    // How long the field goes on showing what it held before a change, or `Meanwhile`.
    internal TimeSpan Lag;
    internal FieldView? Meanwhile;
    // What typing makes of the field, when not simply the text in place of the selection.
    internal Func<FakeEditor, string, (string Text, int Caret)?>? Typing;
    // Called while a paste is being prepared: time passes there.
    internal Action? Preparing;
    // The user goes to another window, or holds a key down, right after the field has been
    // read this many times from now on.
    internal int GoneAfter = -1, HeldAfter = -1;
    // A key was sent although it would have gone to another window or met the user's own.
    internal bool Blind;
    // Everything done to the field, in order.
    internal readonly List<string> Did = [];
    private string clipboard = "";
    private FieldView before;
    private long changedAt = long.MinValue / 2;

    internal FakeEditor(string text, int caret) : this(text, caret, caret)
    {
    }
    internal FakeEditor(string text) : this(text, text.Length)
    {
    }
    internal DesktopTarget Capture() => new(this, new FieldView(Field, From, To));
    internal string Keys => string.Join(" | ", Did);

    public bool Rich { get; init; }
    public bool Focused { get; set; } = true;
    public FieldView? Read()
    {
        if (!Focused)
            return null;
        if (--GoneAfter == 0)
            Focused = false;
        if (--HeldAfter == 0)
            Held = true;
        return Environment.TickCount64 - changedAt < Lag.TotalMilliseconds ? Meanwhile ?? before : new(Field, From, To);
    }
    public string? Text() => Field;
    public string[] Hints() => Names;
    public int CaretSkew(FieldView view) => Skew;
    private void Change(string text, int from, int to)
    {
        before = new(Field, From, To);
        changedAt = Environment.TickCount64;
        (Field, From, To) = (text, from, to);
        Skew = 0;
    }
    public bool Select(string text, int from, int to)
    {
        if (text != Field)
            throw new InvalidOperationException("Asked to select in a text the field does not hold");
        Did.Add($"select {from}:{to}");
        if (RefusesSelect)
            return false;
        if (!IgnoresSelect && !(IgnoresCaret && from == to))
            Change(Field, from == to ? from : from + SelectsLess, to);
        return true;
    }

    public bool ModifiersHeld => Held;
    private void Key(string what)
    {
        Did.Add(what);
        Blind |= !Focused || Held;
    }
    private void Put(string text)
    {
        if (Typing?.Invoke(this, text) is { } result)
            Change(result.Text, result.Caret, result.Caret);
        else
            Change(Field[..(From + Skew)] + text + Field[(To + Skew)..], From + Skew + text.Length, From + Skew + text.Length);
    }
    public Sent Type(string text)
    {
        Key("type " + text);
        if (Accepts == Sent.All)
            Put(text);
        return Accepts;
    }
    public Sent Erase()
    {
        Key("erase");
        Change(Field[..From] + Field[To..], From, From);
        return Sent.All;
    }
    // One press passes over a whole emoji or an accented letter.
    public Sent ExtendLeft(int characters)
    {
        Key("left " + characters);
        Change(Field, StringInfo.ParseCombiningCharacters(Field[..From])[^(characters - KeyboardSelectsLess)], To);
        return Sent.All;
    }
    public Sent StepRight(int characters)
    {
        Key("right " + characters);
        int at = To;
        // The first press only drops a selection.
        for (int i = From == To ? 0 : 1; i < characters; i++)
            at += StringInfo.GetNextTextElementLength(Field, at);
        Change(Field, at, at);
        return Sent.All;
    }
    public bool AcceptsValue(string current) => TakesValue && Field == current;
    public void SetValue(string text)
    {
        Did.Add("value");
        Change(text, 0, 0);
    }

    public bool PreparePaste(string text)
    {
        clipboard = text;
        Preparing?.Invoke();
        return !ClipboardFails;
    }
    public Sent Paste()
    {
        Key("paste " + clipboard);
        Put(clipboard);
        return Sent.All;
    }
    internal int Finished;
    public void FinishPaste() => Finished++;

    internal bool KnowsPlaces = true, KnowsCaret = true;
    public Point? Caret() => KnowsCaret ? new Point(To, 1) : throw new NotImplementedException();
    public Point? Locate(int at, string word) => KnowsPlaces && Field.AsSpan(at).StartsWith(word) ? new Point(at, 0) : null;
    public string Describe() => "fake";
}

internal static class DeliveryLog
{
    [ThreadStatic] private static List<string>? lines;
    internal static List<string> Lines => lines ??= [];
    internal static void Write(string message) => Lines.Add(message);
}
