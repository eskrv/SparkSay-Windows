using System.Text.Json;
using System.Text.RegularExpressions;
namespace SparkSay;

internal sealed class Transcript
{
    private readonly List<string> committed = new();
    private List<string> partial = new();
    private List<long> firstSeen = new();
    private int openCount;
    private readonly Func<long> now;
    internal Transcript(Func<long>? clock = null) => now = clock ?? (() => Environment.TickCount64);
    internal string? DetectedLanguage
    {
        get; private set;
    }
    internal string Final => string.Join(" ", committed).Trim();
    internal string Preview => string.Join(" ", committed.Concat(partial));
    internal IReadOnlyList<string> Stable
    {
        get
        {
            long instant = now();
            int count = 0;
            for (int i = 0; i < partial.Count; i++)
            {
                // The last raw streaming word can still be incomplete. Full-context words
                // are eligible after a short unchanged interval, without waiting for another event.
                if (i == partial.Count - 1 && i >= openCount)
                    break;
                long delay = i < openCount ? 200 : 350;
                if (instant - firstSeen[i] < delay)
                    break;
                count++;
            }
            return committed.Concat(partial.Take(count)).ToList();
        }
    }

    internal void Consume(string json)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var e in document.RootElement.EnumerateArray())
        {
            switch (e.GetProperty("type").GetString())
            {
                case "language":
                    if (e.TryGetProperty("lang", out var lang) && lang.GetString() is "ru" or "en")
                        DetectedLanguage = lang.GetString();
                    break;
                case "commit":
                    committed.AddRange(Words(e, "words"));
                    partial.Clear();
                    firstSeen.Clear();
                    openCount = 0;
                    break;
                case "partial":
                    var open = Words(e, "open").ToList();
                    var next = open.Concat(Words(e, "tail")).ToList();
                    var ages = new List<long>(next.Count);
                    bool same = true;
                    long instant = now();
                    for (int i = 0; i < next.Count; i++)
                    {
                        same = same && i < partial.Count && partial[i] == next[i];
                        ages.Add(same ? firstSeen[i] : instant);
                    }
                    partial = next;
                    firstSeen = ages;
                    openCount = open.Count;
                    break;
            }
        }
    }
    private static IEnumerable<string> Words(JsonElement e, string key) => e.TryGetProperty(key, out var a)
        && a.ValueKind == JsonValueKind.Array
      ? a.EnumerateArray().Select(w => w.GetProperty("text").GetString() ?? "").Where(w => w.Length > 0).ToArray() : Array.Empty<string>();
}
internal enum RecoveryKind
{
    Full, Remainder, Replace
}
internal static class TranscriptDelivery
{
    // What to put on the clipboard when the final text could not be written.
    // Text that already reached the field must not be offered for pasting again.
    internal static (string Text, RecoveryKind Kind) Recovery(string delivered, string final)
    {
        if (delivered.Length == 0)
            return (final, RecoveryKind.Full);
        if (final.Length > delivered.Length && final.StartsWith(delivered, StringComparison.Ordinal))
            return (final[delivered.Length..], RecoveryKind.Remainder);
        return (final, RecoveryKind.Replace);
    }
    // The final text was given to the field and refused without anything going wrong
    // (keys of the shortcut still down, the editor not ready): it is given again, up to
    // FinalRetries times, in either insertion mode. An attempt whose input may already
    // be on its way only waits for it to show up; the text is never sent twice.
    internal const int FinalRetries = 3;
    internal static bool RetryFinal(int attempt, bool hasTarget, bool complete, bool failed) =>
        attempt < FinalRetries && hasTarget && !complete && !failed;
    // The words of `text` that were not in `previous`: where each begins and how long it is.
    // A word that only gained a comma or a capital letter is not a new one.
    internal static List<(int At, int Length)> NewWords(string previous, string text)
    {
        static List<(int At, int Length, string Letters)> Words(string s) => Regex.Matches(s, @"\S+")
            .Select(m => (m.Index, m.Length, string.Concat(m.Value.Where(char.IsLetterOrDigit)).ToLowerInvariant())).ToList();
        var before = Words(previous);
        var now = Words(text);
        int same = 0, end = 0, shorter = Math.Min(before.Count, now.Count);
        while (same < shorter && before[same].Letters == now[same].Letters)
            same++;
        while (end < shorter - same && before[^(end + 1)].Letters == now[^(end + 1)].Letters)
            end++;
        // Between them, the longest run of words both have in the same order.
        int rows = before.Count - same - end, columns = now.Count - same - end;
        var common = new int[rows + 1, columns + 1];
        for (int i = rows - 1; i >= 0; i--)
            for (int j = columns - 1; j >= 0; j--)
                common[i, j] = before[same + i].Letters == now[same + j].Letters
                    ? common[i + 1, j + 1] + 1
                    : Math.Max(common[i + 1, j], common[i, j + 1]);
        var added = new List<(int, int)>();
        for (int i = 0, j = 0; j < columns;)
        {
            if (i < rows && before[same + i].Letters == now[same + j].Letters)
                (i, j) = (i + 1, j + 1);
            else if (i < rows && common[i + 1, j] >= common[i, j + 1])
                i++;
            else
                added.Add((now[same + j].At, now[same + j++].Length));
        }
        return added;
    }
    internal static string? Next(string delivered, string stable, string committed)
    {
        // Hypotheses may only append whole words. Corrections wait for a committed segment.
        if (stable.Length > delivered.Length && (delivered.Length == 0 || stable.StartsWith(delivered + " ", StringComparison.Ordinal)))
            return stable;
        if (committed.Length == 0 || committed == delivered)
            return null;
        if (committed.Split(' ',
            StringSplitOptions.RemoveEmptyEntries).Length >= delivered.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length)
            return committed;
        return null;
    }
}

internal sealed class LiveRevisionPolicy
{
    private string pending = "";
    private long since;
    internal void Reset()
    {
        pending = "";
        since = 0;
    }
    internal string? Next(string delivered, string stable, string committed, long now)
    {
        var previous = delivered.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var next = stable.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // If an earlier word changed, a unique unchanged two-word anchor at the
        // visible end lets new speech flow without selecting the earlier phrase.
        // The finished dictation still replaces the whole text with the final transcript.
        if (previous.Length >= 3 && next.Length > previous.Length &&
            !next.Take(previous.Length).SequenceEqual(previous))
        {
            int match = -1, matches = 0;
            for (int i = 0; i + 1 < next.Length; i++)
                if (next[i] == previous[^2] && next[i + 1] == previous[^1])
                {
                    match = i;
                    matches++;
                }
            if (matches == 1 && match == previous.Length - 2 && match + 2 < next.Length)
            {
                Reset();
                return delivered + " " + string.Join(" ", next.Skip(match + 2));
            }
        }
        var direct = TranscriptDelivery.Next(delivered, stable, committed);
        if (direct != null)
        {
            Reset();
            return direct;
        }
        // A revised prefix must remain unchanged and there must be new speech beyond it.
        if (previous.Length == 0 || next.Length <= previous.Length || next.Take(previous.Length).SequenceEqual(previous))
        {
            Reset();
            return null;
        }
        int common = 0;
        while (common < previous.Length && previous[common] == next[common])
            common++;
        // Give long speculative changes more time, but never stall the stream indefinitely.
        // Final/committed corrections are still delivered exactly.
        int wait = previous.Length - common > 2 ? 900 : 450;
        var prefix = string.Join(" ", next.Take(previous.Length));
        if (pending != prefix)
        {
            pending = prefix;
            since = now;
            return null;
        }
        if (now - since < wait)
            return null;
        Reset();
        return stable;
    }
}
