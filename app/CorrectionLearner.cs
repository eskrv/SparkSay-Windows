using System.Text;
namespace SparkSay;

// Finds words the user retyped inside text SparkSay has just inserted: "спарк" corrected
// to "Spark" becomes a dictionary rule. Only short, similar-sounding replacements count;
// rewriting a sentence, adding text or fixing punctuation and letter case teaches nothing.
// A rule changes every later dictation, so a fix within one alphabet has to be closer: most
// of those are ordinary edits ("дом" to "дым"), not words the model misheard.
internal static class CorrectionLearner
{
    private const int MaxWords = 3;
    private const double MaxDistance = 0.6, MaxDistanceSameAlphabet = 0.25;
    private const int MinLetters = 3, MinLettersSameAlphabet = 5;

    // `before` is the field as SparkSay left it, with the dictation at [start, end).
    internal static List<(string From, string To)> Find(string before, int start, int end, string after)
    {
        var found = new List<(string, string)>();
        if (before == after || start < 0 || end > before.Length || start >= end)
            return found;
        int prefix = 0, limit = Math.Min(before.Length, after.Length);
        while (prefix < limit && before[prefix] == after[prefix])
            prefix++;
        int suffix = 0;
        while (suffix < limit - prefix && before[^(suffix + 1)] == after[^(suffix + 1)])
            suffix++;
        // Whole words: widen over letters shared by both texts.
        while (prefix > 0 && IsWord(before[prefix - 1]))
            prefix--;
        while (suffix > 0 && IsWord(before[^suffix]))
            suffix--;
        int beforeEnd = before.Length - suffix, afterEnd = after.Length - suffix;
        if (prefix < start || beforeEnd > end || beforeEnd - prefix > 2000 || afterEnd - prefix > 2000)
            return found;
        var old = Words(before[prefix..beforeEnd]);
        var now = Words(after[prefix..afterEnd]);
        foreach (var (removed, added) in Hunks(old, now))
        {
            if (removed.Count is 0 or > MaxWords || added.Count == 0 || added.Count > MaxWords + 1)
                continue;
            string from = Trim(string.Join(" ", removed)), to = Trim(string.Join(" ", added));
            if (from.Length == 0 || to.Length == 0 || !from.Any(char.IsLetter) || !to.Any(char.IsLetter))
                continue;
            if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
                continue;
            // A word cut short or extended is an edit still being typed, not a misheard word.
            if (from.StartsWith(to, StringComparison.OrdinalIgnoreCase) || to.StartsWith(from, StringComparison.OrdinalIgnoreCase))
                continue;
            bool same = SameAlphabet(from, to);
            if (from.Length > 60 || to.Length > 60
                || from.Count(char.IsLetter) < (same ? MinLettersSameAlphabet : MinLetters)
                || Distance(Sound(from), Sound(to)) > (same ? MaxDistanceSameAlphabet : MaxDistance))
                continue;
            // The capital of a sentence start belongs to the sentence, not to the word.
            if (same && char.IsUpper(from[0]) && char.IsUpper(to[0]) && !to.Skip(1).Any(char.IsUpper))
                to = char.ToLowerInvariant(to[0]) + to[1..];
            found.Add((from.ToLowerInvariant(), to));
        }
        return found;
    }

    internal static bool SameAlphabet(string a, string b) => a.Any(IsCyrillic) == b.Any(IsCyrillic);
    private static bool IsCyrillic(char c) => c is >= '\u0400' and <= '\u052F';

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '-' or '\'' or '_';
    private static List<string> Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
    private static string Trim(string text) => text.Trim().Trim('.', ',', '!', '?', ';', ':', '"', '\'', '«', '»', '(', ')', '…').Trim();

    // Runs of removed and added words between the words both texts share.
    private static IEnumerable<(List<string> Removed, List<string> Added)> Hunks(List<string> a, List<string> b)
    {
        var lcs = new int[a.Count + 1, b.Count + 1];
        for (int i = a.Count - 1; i >= 0; i--)
            for (int j = b.Count - 1; j >= 0; j--)
                lcs[i, j] = Same(a[i], b[j]) ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        int x = 0, y = 0;
        var removed = new List<string>();
        var added = new List<string>();
        while (x < a.Count || y < b.Count)
        {
            if (x < a.Count && y < b.Count && Same(a[x], b[y]))
            {
                if (removed.Count + added.Count > 0)
                {
                    yield return (removed, added);
                    removed = new();
                    added = new();
                }
                x++;
                y++;
            }
            else if (y < b.Count && (x == a.Count || lcs[x, y + 1] >= lcs[x + 1, y]))
                added.Add(b[y++]);
            else
                removed.Add(a[x++]);
        }
        if (removed.Count + added.Count > 0)
            yield return (removed, added);
    }
    private static bool Same(string a, string b) => string.Equals(Trim(a), Trim(b), StringComparison.OrdinalIgnoreCase);

    // A rough spelling of how a word sounds, so that "спарк" and "Spark" compare as close.
    internal static string Sound(string text)
    {
        var sb = new StringBuilder();
        foreach (char raw in text.ToLowerInvariant())
        {
            string s = raw switch
            {
                'а' => "a",
                'б' => "b",
                'в' => "v",
                'г' => "g",
                'д' => "d",
                'е' or 'ё' or 'э' => "e",
                'ж' => "zh",
                'з' => "z",
                'и' or 'й' or 'ы' or 'і' or 'ї' => "i",
                'к' => "k",
                'л' => "l",
                'м' => "m",
                'н' => "n",
                'о' => "o",
                'п' => "p",
                'р' => "r",
                'с' => "s",
                'т' => "t",
                'у' => "u",
                'ф' => "f",
                'х' => "h",
                'ц' => "ts",
                'ч' => "ch",
                'ш' or 'щ' => "sh",
                'ю' => "iu",
                'я' => "ia",
                'є' => "e",
                'ґ' => "g",
                'ь' or 'ъ' => "",
                'c' or 'q' => "k",
                'w' => "v",
                'y' => "i",
                'x' => "ks",
                'j' => "zh",
                _ => char.IsLetterOrDigit(raw) ? raw.ToString() : ""
            };
            sb.Append(s);
        }
        return sb.ToString();
    }

    // Edit distance relative to the longer spelling: 0 is identical, 1 unrelated.
    internal static double Distance(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0)
            return 1;
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }
        return (double)row[b.Length] / Math.Max(a.Length, b.Length);
    }
}

// Which corrections become rules. A name written in another alphabet ("спарк" to "Spark")
// is hardly ever an ordinary edit and counts at once. A spelling within one alphabet counts
// when the user has fixed it the same way twice. Kept in memory only, never written to disk.
internal sealed class CorrectionMemory
{
    private const int Kept = 200;
    private readonly List<(string From, string To)> seen = new(), rejected = new();

    internal List<(string From, string To)> Confirm(IEnumerable<(string From, string To)> found)
    {
        var ready = new List<(string From, string To)>();
        foreach (var fix in found)
        {
            if (rejected.Contains(fix))
                continue;
            if (CorrectionLearner.SameAlphabet(fix.From, fix.To) && !seen.Remove(fix))
            {
                Keep(seen, fix);
                continue;
            }
            ready.Add(fix);
        }
        return ready;
    }
    // The user took these rules back: they are not offered again.
    internal void Reject(IEnumerable<(string From, string To)> rules)
    {
        foreach (var rule in rules)
            Keep(rejected, rule);
    }
    private static void Keep(List<(string From, string To)> list, (string From, string To) fix)
    {
        list.Add(fix);
        if (list.Count > Kept)
            list.RemoveAt(0);
    }
}

// When a correction counts. A misheard word is fixed right away: an edit must begin
// within the window after the dictation, or nothing is learned (a later edit is a
// rewording, not a recognition error). Once an edit has begun, the watch waits until
// the field stays still for a moment and judges that text; later edits are ignored.
internal sealed class CorrectionTiming(TimeSpan window)
{
    internal static readonly TimeSpan Settle = TimeSpan.FromSeconds(2), Lifetime = TimeSpan.FromMinutes(2);
    private TimeSpan? changedAt;
    private string? last;

    internal enum Verdict { Wait, Judge, GiveUp }

    // `text` is the field at `elapsed` since the dictation was inserted.
    internal Verdict Observe(string before, string text, TimeSpan elapsed)
    {
        if (text != (last ?? before))
        {
            if (changedAt == null && elapsed > window)
                return Verdict.GiveUp;
            changedAt = elapsed;
            last = text;
        }
        if (changedAt == null)
            return elapsed > window ? Verdict.GiveUp : Verdict.Wait;
        if (elapsed - changedAt >= Settle || elapsed >= Lifetime)
            return Verdict.Judge;
        return Verdict.Wait;
    }

    // The edit was cut short (field left, message sent, next dictation): judge only if one began.
    internal bool Began => changedAt != null;
}
