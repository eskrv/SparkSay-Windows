using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Automation;
namespace SparkSay;

// Writes a dictation into one field of another program, and only there. A write starts from
// a field that is exactly as SparkSay left it and ends when the field shows the new text.
// Once the field has been edited by somebody else, has lost the keyboard or has not
// confirmed a write, nothing more is written into it.
internal sealed class DesktopTarget
{
    // Input the field has not shown yet. Text is what was asked for and Result how our part
    // of the field should look once Change has been typed.
    private sealed record Request(string Text, string Result, TextChange Change, bool Hint, bool Long);

    private readonly IEditorField editor;
    // The field without the dictation. Until the first write, what the user has selected
    // there is to be replaced; afterwards only our own text is ever touched.
    private Surroundings around;
    // Until the first write, the editor reports the caret this many characters before its
    // real position (see FieldText.CaretAfterLineBreak).
    private int reportedSkew;
    // What the field held then may be only a hint that vanishes with the first character.
    private bool hinted;
    // One space, when the dictation continues existing text.
    private string lead = "";
    // The whole field as SparkSay last saw it.
    private string expected = "";
    // Our part of it, `lead` included: as asked for and as the field shows it. The lengths
    // are always equal; an editor may have written capitals or curly quotes of its own.
    private string asked = "", written = "";
    private bool hasWritten;
    private Request? pending;
    // This editor says that it selects but does not.
    private bool selectsByKeyboard;
    // Characters that came out wrong and were typed again, by their place in our text. One
    // that comes out the same the second time is the editor's own choice.
    private readonly Dictionary<int, char> misprints = new();
    private bool repair;

    internal DesktopTarget(IEditorField editor, FieldView view)
    {
        this.editor = editor;
        StartFrom(view);
    }
    private void StartFrom(FieldView view)
    {
        expected = view.Text;
        reportedSkew = editor.Rich ? editor.CaretSkew(view) : 0;
        around = new(view.Text, view.From + reportedSkew, view.To + reportedSkew);
        var shown = view.Text.TrimEnd('\r', '\n');
        hinted = editor.Rich && (editor.Hints().Contains(shown) || shown is "Send a message" or "Отправить сообщение");
        // A hint is not real text, so nothing is continued there.
        lead = hinted ? "" : FieldText.LeadingSeparator(view.Text, around.Start);
    }

    internal static nint ForegroundWindow() => AutomationField.ForegroundWindow();
    internal static bool ModifiersHeld() => NativeInput.ModifiersHeld();
    internal static bool SecureFocused()
    {
        try
        {
            return AutomationElement.FocusedElement?.Current.IsPassword == true;
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("focus:error " + ex.GetType().Name);
            return false;
        }
    }
    internal static DesktopTarget? Capture()
    {
        try
        {
            if (AutomationField.Capture(out var view) is not { } field)
                return null;
            var target = new DesktopTarget(field, view);
            DeliveryLog.Write(target.reportedSkew > 0 ? "capture:ok caret-after-line-break" : "capture:ok");
            return target;
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("capture:error " + ex.GetType().Name);
            return null;
        }
    }

    // The dictation as the field is known to hold it.
    internal string Inserted => asked.Length > lead.Length ? asked[lead.Length..] : "";
    internal bool HasUnconfirmedWrite => pending != null;
    internal nint Window => (editor as AutomationField)?.Window ?? 0;
    private int Start => around.Start;
    private int End => around.Start + written.Length;
    // The field as SparkSay left it, and where the dictation sits in it.
    internal bool TryGetResult(out string text, out int from, out int to)
    {
        (text, from, to) = (expected, Start + lead.Length, End);
        return hasWritten && to > from;
    }
    // The field's text now, or null once it cannot be read.
    internal string? ReadText()
    {
        try
        {
            return editor.Text();
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("read:error " + ex.GetType().Name);
            return null;
        }
    }

    // Where these words of the dictation are on the screen, for the effects. A word whose
    // place the editor does not tell flies to the caret.
    internal List<(string Word, Point Destination)> WordLocations(IEnumerable<(int At, int Length)> words)
    {
        // Nothing depends on the places, so an editor that fails to tell them does no harm.
        static Point? Ask(Func<Point?> place)
        {
            try
            {
                return place();
            }
            catch (Exception)
            {
                return null;
            }
        }
        var result = new List<(string, Point)>();
        try
        {
            if (editor.Read()?.Text != expected)
                return result;
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("effects:error " + ex.GetType().Name);
            return result;
        }
        var caret = Ask(editor.Caret);
        long deadline = Environment.TickCount64 + 100;
        foreach (var (at, length) in words.TakeLast(32))
        {
            int from = lead.Length + at;
            if (from + length > written.Length)
                continue;
            var word = written.Substring(from, length);
            var place = Environment.TickCount64 < deadline ? Ask(() => editor.Locate(Start + from, word)) : null;
            if ((place ?? caret) is { } point)
                result.Add((word, point));
        }
        return result;
    }

    private bool Shows(int from, int to) => editor.Read() is { } view && view.Text == expected && view.Selects(from, to);
    // The field is as SparkSay left it, with the caret where the next words go.
    private bool Untouched() => hasWritten ? Shows(End, End) : Shows(around.Start - reportedSkew, around.End - reportedSkew);
    internal bool CanLiveWithModifiers()
    {
        try
        {
            return editor.AcceptsValue(expected) && editor.Read()?.Text == expected;
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("field:error " + ex.GetType().Name);
            return false;
        }
    }
    // Another attempt can succeed: nothing is in doubt and the field can be written into.
    internal bool CanRetry()
    {
        try
        {
            return Reconcile() && (Untouched() || !hasWritten && editor.Read() is { From: >= 0 });
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("field:error " + ex.GetType().Name);
            return false;
        }
    }

    // Makes our part of the field read `text`; with finalBatch the change is pasted at once.
    // True only when the field shows it.
    internal bool Apply(string text, bool finalBatch = false)
    {
        bool applied = false;
        try
        {
            // A character that came out wrong is put right at once.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                repair = false;
                applied = Write(text, finalBatch);
                SettlePaste();
                if (!repair)
                    break;
            }
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("apply:error " + ex.GetType().Name);
            SettlePaste();
        }
        return applied;
    }
    // The user's own clipboard content returns, unless our text may still be needed there.
    private void SettlePaste()
    {
        if (pending == null)
            editor.FinishPaste();
    }
    private static bool Refuse(string reason)
    {
        DeliveryLog.Write("apply:" + reason);
        return false;
    }
    private bool Write(string dictation, bool finalBatch)
    {
        if (!Reconcile())
            return Refuse("previous-write-uncertain");
        if (hasWritten && asked == lead + dictation)
            return true;
        if (dictation.Length == 0)
            return Refuse("nothing-to-write");
        // Before the first word a changed field is no danger, because nothing of ours is in
        // it: the dictation starts from what it holds now.
        if (!Untouched() && !StartAgain())
            return Refuse("selection-or-snapshot-changed");
        var text = lead + dictation;
        if (around.Text.Length - (around.End - around.Start) + text.Length > AutomationField.Limit)
            return Refuse("field-too-long");

        // The first write replaces what the user had selected; the others only our own text.
        var change = hasWritten ? FieldText.PlanChange(asked, text) : new TextChange(0, 0, text, 0);
        int from = around.Start - reportedSkew, to = around.End - reportedSkew;
        if (hasWritten)
        {
            if (!change.Appends)
            {
                // Neither selecting nor typing over the selection works with a key held down.
                if (editor.ModifiersHeld)
                    return Refuse("modifier-held");
                DeliveryLog.Write($"apply:correction-chars={change.Remove} tail={change.Tail} removal={change.Insert.Length == 0}");
                if (!SelectOwn(ref change, text))
                    return Refuse("correction-selection-failed");
            }
            from = Start + change.Keep;
            to = from + change.Remove;
        }
        var request = new Request(text, written[..change.Keep] + change.Insert + written[(written.Length - change.Tail)..], change,
            // Chromium exposes an empty editor as a single line break that disappears when typing.
            Hint: !hasWritten && around.Start == around.End && (hinted || editor.Rich && FieldText.IsStructuralEmpty(around.Text)),
            Long: finalBatch || change.Insert.Length > 80);
        return editor.ModifiersHeld ? WriteValue(request, from, to) : WriteKeys(request, from, to, finalBatch);
    }
    private bool StartAgain()
    {
        if (hasWritten || editor.Read() is not { } view
            || view.From < 0 || view.To > view.Text.Length || view.Text.Length > AutomationField.Limit)
            return false;
        StartFrom(view);
        DeliveryLog.Write("apply:field-changed-before-first-write");
        return true;
    }
    // A key of the shortcut is still down, so typing would trigger shortcuts.
    private bool WriteValue(Request request, int from, int to)
    {
        if (!CanLiveWithModifiers())
        {
            Unselect(from, to);
            return Refuse("modifier-held");
        }
        var whole = around.With(request.Result);
        pending = request;
        editor.SetValue(whole);
        if (editor.Read()?.Text != whole)
            return Refuse("value-not-confirmed");
        Adopt("value-set", whole, Start, request.Text);
        editor.Select(expected, End, End);
        return true;
    }
    private bool WriteKeys(Request request, int from, int to, bool finalBatch)
    {
        var insert = request.Change.Insert;
        // Without the clipboard (in use, or holding what cannot be kept) the text is typed.
        bool paste = finalBatch && insert.Length > 0 && editor.PreparePaste(insert);
        // All of this takes time, and the user goes on using the computer.
        if (finalBatch && !Shows(from, to) || !MayPress())
        {
            Unselect(from, to);
            return Refuse("not-sent");
        }
        // From here on the field may hold our text without having shown it.
        pending = request;
        var sent = insert.Length == 0 ? editor.Erase() : paste ? editor.Paste() : editor.Type(insert);
        if (sent != Sent.All)
        {
            if (sent == Sent.None)
            {
                pending = null;
                Unselect(from, to);
            }
            return Refuse("input-refused " + sent);
        }
        if (finalBatch)
            DeliveryLog.Write(paste ? "apply:paste-sent" : "apply:typed-clipboard-kept");
        // The editor may show the old text for a while.
        long deadline = Environment.TickCount64 + (request.Long ? Math.Clamp(1800L + insert.Length * 15L, 4000L, 20000L) : 1600L);
        string? last = null;
        do
        {
            if (!editor.Focused)
                return Refuse("focus-changed-during-confirmation");
            if (editor.Read() is { } view)
            {
                if (Recognise(view, settled: view.Text == last, late: false))
                    return asked == request.Text;
                last = view.Text;
            }
            Thread.Sleep(35);
        } while (Environment.TickCount64 < deadline);
        DeliveryLog.Write("apply:confirmation-timeout");
        if (Reconcile())
            return asked == request.Text;
        LogShape();
        return false;
    }

    // The field is known again: it holds `observed`, and our text in it, which starts at `at`,
    // stands for `text`.
    private bool Adopt(string how, string observed, int at, string text)
    {
        int tail = pending?.Change.Tail ?? 0;
        around = new(observed.Remove(at, text.Length), at, at);
        expected = observed;
        asked = text;
        written = observed.Substring(at, text.Length);
        hasWritten = true;
        pending = null;
        DeliveryLog.Write("apply:" + how);
        if (tail > 0 && !CaretToEnd(End - tail, End - tail))
            DeliveryLog.Write("apply:caret-not-at-end");
        return true;
    }
    // Whether the field shows what was asked for, allowing only for the known habits of
    // editors. `settled`: it has shown the same text twice; `late`: it will not change any more.
    private bool Recognise(FieldView view, bool settled, bool late)
    {
        var (text, result, change, hint, _) = pending!;
        int typed = change.Keep + change.Insert.Length;
        var arrivals = FieldText.Arrivals(around, result, editor.Rich, first: !hasWritten, hint, late).ToList();
        foreach (var (name, place) in arrivals)
        {
            // Only the ordinary case is certain without the caret at the end of what was typed.
            if (!FieldText.Equivalent(view.Text, place.With(result))
                || place != around && !view.Selects(place.Start + typed, place.Start + typed))
                continue;
            misprints.Clear();
            return Adopt(name, view.Text, place.Start, text);
        }
        return settled && arrivals.Any(a => RecogniseMisprint(view, a.Around));
    }
    // All of the text has arrived, but it does not read as it was typed. A few characters
    // come out wrong in some programs (a WPF field can take the last character of a batch
    // for an earlier one) and are typed again; capitals and quotes are the editor's business.
    private bool RecogniseMisprint(FieldView view, Surroundings place)
    {
        var (text, result, change, _, _) = pending!;
        var (observed, whole) = (view.Text, place.With(result));
        int typedFrom = place.Start + change.Keep, typedTo = typedFrom + change.Insert.Length;
        if (observed.Length != whole.Length || !view.Selects(typedTo, typedTo))
            return false;
        var own = text.ToCharArray();
        var wrong = new List<int>();
        for (int i = 0; i < whole.Length; i++)
        {
            if (FieldText.SameLetter(observed[i], whole[i]))
                continue;
            // Something else has changed as well: that was not this write.
            if (i < typedFrom || i >= typedTo)
                return false;
            wrong.Add(i - place.Start);
            own[i - place.Start] = observed[i];
        }
        if (wrong.Count > 1 + change.Insert.Length / 10)
            return false;
        if (wrong.All(i => misprints.TryGetValue(i, out char before) && before == own[i]))
            return Adopt(wrong.Count == 0 ? "verified typography" : "verified editor-insists", observed, place.Start, text);
        foreach (int i in wrong)
            misprints[i] = own[i];
        repair = true;
        return Adopt("misprints=" + wrong.Count, observed, place.Start, new string(own));
    }
    // A write that was not seen in time can still have arrived, whole or in part. True when
    // the field is known again.
    private bool Reconcile()
    {
        if (pending == null)
            return true;
        if (editor.Read() is not { } view)
            return false;
        if (Recognise(view, settled: true, late: true))
            return true;
        // The rest of a long input may still be on its way: it must not be sent again.
        if (pending.Long || pending.Change.Tail > 0 || !view.HasCaret)
            return false;
        var place = pending.Hint ? new Surroundings("", 0, 0) : around;
        // The next write puts the character back.
        if (!hasWritten && FieldText.MissingCharacter(place, pending.Text, view.Text, view.From, out var arrived))
            return Adopt("initial-missing-character-reconciled", view.Text, place.Start, arrived);
        // Only a beginning of what was typed, with nothing changed around it.
        int length = view.From - place.Start;
        return length > pending.Change.Keep && length < pending.Result.Length
            && FieldText.Equivalent(view.Text, place.With(pending.Result[..length]))
            && Adopt("partial-reconciled", view.Text, place.Start, pending.Text[..length]);
    }

    // Selects what the change replaces. Where the editor ignores the request to select, the
    // keyboard does it, always up to the end of our text, where the caret is.
    private bool SelectOwn(ref TextChange change, string text)
    {
        if (!selectsByKeyboard)
        {
            int from = Start + change.Keep, to = from + change.Remove;
            if (editor.Select(expected, from, to) && WaitForSelection(from, to))
                return true;
            Unselect(from, to);
        }
        change = FieldText.PlanChange(asked, text, toEnd: true);
        int steps = Steps(written[change.Keep..]);
        if (!Shows(End, End) || !MayPress())
            return false;
        if (editor.ExtendLeft(steps) == Sent.All && WaitForSelection(Start + change.Keep, End, steps))
        {
            if (!selectsByKeyboard)
                DeliveryLog.Write("apply:selects-by-keyboard");
            selectsByKeyboard = true;
            return true;
        }
        if (editor.Read() is { } view && view.To == End && view.From < End && view.From >= Start)
            CaretToEnd(view.From, End);
        return false;
    }
    // A key goes to whatever window is in front, and together with the keys the user holds
    // down it means something else: this is asked right before every one.
    private bool MayPress() => editor.Focused && !editor.ModifiersHeld;
    // How many presses of an arrow key pass over the text.
    private static int Steps(string text) => new StringInfo(text).LengthInTextElements;
    private bool WaitForSelection(int from, int to, int presses = 0)
    {
        FieldView? seen;
        long deadline = Environment.TickCount64 + 600 + presses * 10L;
        do
        {
            seen = editor.Read();
            if (seen?.Text != expected)
                return Refuse("text-changed-while-selecting");
            if (seen.Value.Selects(from, to))
                return true;
            Thread.Sleep(25);
        } while (Environment.TickCount64 < deadline);
        return Refuse($"selection-shape wanted={from}:{to} observed={seen?.From}:{seen?.To}");
    }
    // Drops the selection that was made for a change which is not going to happen, so that
    // the user's next key does not replace it.
    private void Unselect(int from, int to)
    {
        if (hasWritten && from != End && !Shows(End, End) && CaretToEnd(from, to))
            DeliveryLog.Write("apply:correction-selection-restored");
    }
    // Takes the caret to the end of our text, where the next words go, from the place where
    // SparkSay has left it, give or take a character. Anywhere else the user has put it.
    private bool CaretToEnd(int from, int to)
    {
        if (editor.Read() is not { } left || left.Text != expected
            || Math.Abs(left.From - from) > 1 || Math.Abs(left.To - to) > 1)
            return false;
        if (!selectsByKeyboard && editor.Select(expected, End, End) && WaitForSelection(End, End))
            return true;
        if (editor.Read() is not { } view || view.Text != expected || view.To > End || !MayPress())
            return false;
        // The first press only drops a selection.
        int steps = Steps(expected[view.To..End]) + (view.HasCaret ? 0 : 1);
        return editor.StepRight(steps) == Sent.All && WaitForSelection(End, End, steps);
    }

    // What an unconfirmed write looks like in the field. The text itself is never logged.
    private void LogShape()
    {
        if (pending == null || editor.Read() is not { } view)
            return;
        var (observed, want, text) = (view.Text, around.With(pending.Result), pending.Text);
        int common = 0;
        while (common < observed.Length && common < want.Length && FieldText.SameLetter(observed[common], want[common]))
            common++;
        // Character kinds around the first difference: a letter, d digit, _ space, ~ non-breaking
        // space, n line feed, r carriage return, p punctuation, ? other.
        static string Kinds(string s, int from, int to)
        {
            var kinds = new StringBuilder();
            for (int i = Math.Max(0, from); i < Math.Min(s.Length, to); i++)
                kinds.Append(s[i] switch
                {
                    ' ' => '_', '\u00a0' => '~', '\n' => 'n', '\r' => 'r',
                    var c when char.IsLetter(c) => 'a',
                    var c when char.IsDigit(c) => 'd',
                    var c when char.IsPunctuation(c) || char.IsSymbol(c) => 'p',
                    _ => '?'
                });
            return kinds.ToString();
        }
        DeliveryLog.Write($"apply:shape-kinds from={Math.Max(0, common - 4)} observed={Kinds(observed, common - 4, common + 6)} expected={Kinds(want, common - 4, common + 6)} original-end={Kinds(around.Text, around.Text.Length - 4, around.Text.Length)} requested={Kinds(text, 0, 6)}");
        DeliveryLog.Write($"apply:shape first={common} original={around.Text.Length} expected={want.Length} observed={observed.Length} requested={text.Length} inserted={written.Length} hint={pending.Hint} caret={view.From}:{view.To}");
        DeliveryLog.Write($"apply:shape-target start={around.Start} end={around.End} {editor.Describe()} appended-at-end={FieldText.Equivalent(observed, around.Text + text)}");
    }
}
