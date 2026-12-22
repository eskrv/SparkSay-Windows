using System.Globalization;
using System.Windows;
namespace SparkSay;

// What must change in a text: the first `Keep` characters stay, the next `Remove` are
// replaced with `Insert`, and the last `Tail` stay as well.
internal readonly record struct TextChange(int Keep, int Remove, string Insert, int Tail)
{
    internal bool Appends => Remove == 0 && Tail == 0;
}

// The text of a field without the dictation, which takes the place of what lies between
// Start and End.
internal readonly record struct Surroundings(string Text, int Start, int End)
{
    internal string With(string dictation) => Text[..Start] + dictation + Text[End..];
}

// Rules about the text of a field.
internal static class FieldText
{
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

    // An unchanged end shorter than this is typed again with the rest: that is quicker than
    // changing the middle and taking the caret back to the end.
    private const int ShortTail = 16;

    // The smallest change that turns `written` into `text`; with toEnd, everything after the
    // first difference.
    internal static TextChange PlanChange(string written, string text, bool toEnd = false)
    {
        int shorter = Math.Min(written.Length, text.Length), keep = 0, tail = 0;
        while (keep < shorter && written[keep] == text[keep])
            keep++;
        while (Divides(written, keep) || Divides(text, keep))
            keep--;
        while (!toEnd && tail < shorter - keep && written[^(tail + 1)] == text[^(tail + 1)])
            tail++;
        while (Divides(written, written.Length - tail) || Divides(text, text.Length - tail))
            tail--;
        if (tail < ShortTail)
            tail = 0;
        return new(keep, written.Length - keep - tail, text[keep..(text.Length - tail)], tail);
    }
    // The position lies inside an emoji or between a letter and its accent.
    private static bool Divides(string text, int at) => at > 0 && at < text.Length
        && Array.BinarySearch(StringInfo.ParseCombiningCharacters(text), at) < 0;

    // Browser editors keep an ordinary space at the end of a line as a non-breaking one.
    internal static bool Equivalent(string actual, string expected) => actual.Length == expected.Length
        && actual.Replace('\u00a0', ' ') == expected.Replace('\u00a0', ' ');

    // The same letter, whatever the editor's typography made of it: it may write a capital,
    // curly quotes or a longer dash where plain ones were typed.
    internal static bool SameLetter(char actual, char requested) => Plain(actual) == Plain(requested);
    private static char Plain(char c) => c switch
    {
        '\u00a0' => ' ',
        '\u201c' or '\u201d' or '\u201e' or '\u00ab' or '\u00bb' => '"',
        '\u2018' or '\u2019' => '\'',
        '\u2013' or '\u2014' => '-',
        _ => char.ToLowerInvariant(c)
    };

    internal static bool IsStructuralEmpty(string value) => value.Length <= 8
        && value.All(c => c is '\r' or '\n' or '\u200b' or '\ufeff' or '\u2060');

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

    // What editors are known to make of the text around a dictation when they take it in: a
    // name for the log, and the surroundings the dictation then stands in. The first one is
    // the ordinary case. Nothing else counts as an arrival.
    //   first: nothing has been written before, so `around` is what the user had there;
    //   hint: that may have been only the hint of an empty field;
    //   late: the editor has had all the time it needs.
    internal static IEnumerable<(string Name, Surroundings Around)> Arrivals(Surroundings around, string dictation,
        bool rich, bool first, bool hint, bool late)
    {
        var (text, start, end) = around;
        yield return ("verified", around);
        if (hint)
        {
            yield return ("verified hint-gone", new("", 0, 0));
            if (!rich)
                yield break;
            // A line break of the editor's own can remain after the hint is gone.
            yield return ("placeholder-linebreak-reconciled", new("\n", 0, 0));
            yield return ("placeholder-linebreak-reconciled", new("\r\n", 0, 0));
            yield break;
        }
        if (text.Length == 0)
            yield break;
        bool caret = start == end, beforeLast = end == text.Length - 1;
        bool separator = text[^1] is ' ' or '\u00a0' or '\r' or '\n';
        // The caret was reported before a trailing space, but the text went after it.
        if (first && caret && beforeLast && char.IsWhiteSpace(text[^1]))
            yield return ("moved-separator-reconciled", new(text, text.Length, text.Length));
        if (!rich)
            yield break;
        // The single trailing separator goes when text is added just before it.
        if (beforeLast && separator)
            yield return ("trailing-separator-reconciled", new(text[..^1], start, end));
        if (!first || !caret)
            yield break;
        // Typing at the very start can make only a hint disappear: real text would remain
        // after what was typed.
        if (start == 0)
            yield return ("hidden-placeholder-reconciled", new("", 0, 0));
        // Chromium shows a new line that holds only spaces without its line break until text
        // is typed there.
        else if (text[start - 1] is ' ' or '\u00a0')
            foreach (var lineBreak in new[] { "\n", "\r\n" })
                yield return ("revealed-line-break-reconciled", new(text.Insert(start, lineBreak), start + lineBreak.Length, start + lineBreak.Length));
        // One trailing separator of the draft goes when text is added after it, unless that
        // would join two words.
        if (late && separator && end == text.Length
            && (char.IsWhiteSpace(dictation[0]) || text.Length > 1 && char.IsWhiteSpace(text[^2])))
            yield return ("boundary-reconciled", new(text[..^1], end - 1, end - 1));
    }

    // Exactly one character of the dictation never appeared; `arrived` is what did.
    internal static bool MissingCharacter(Surroundings around, string dictation, string actual, int caret, out string arrived)
    {
        arrived = "";
        int length = dictation.Length - 1, at = around.Start;
        if (length < 1 || caret != at + length || actual.Length != around.With("").Length + length)
            return false;
        var shown = actual.Substring(at, length);
        int missing = 0;
        while (missing < length && Equivalent(shown[missing].ToString(), dictation[missing].ToString()))
            missing++;
        if (char.IsSurrogate(dictation[missing]) || !Equivalent(actual, around.With(dictation.Remove(missing, 1))))
            return false;
        arrived = shown;
        return true;
    }
}
