using System.IO;
using System.Text.RegularExpressions;

namespace SparkSay;

// Only aggregate statistics are stored; no audio or transcript enters this file.
internal sealed class DictationStatistics
{
    private static readonly string FilePath = Path.Combine(ModelFiles.Root, "statistics.json");
    private static readonly Regex Words = new(@"[\p{L}\p{M}\p{N}]+(?:['’\-][\p{L}\p{M}\p{N}]+)*",
        RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    public long TotalWords
    {
        get; set;
    }
    public double TotalSeconds
    {
        get; set;
    }
    public long TotalSessions
    {
        get; set;
    }

    // Words per local day ("yyyy-MM-dd"), kept for about a year; feeds the chart and records.
    public SortedDictionary<string, long> Days
    {
        get; set;
    } = new();
    public long LongestWords
    {
        get; set;
    }

    internal const int KeptDays = 400;

    internal double WordsPerMinute => TotalSeconds > 0 ? TotalWords * 60.0 / TotalSeconds : 0;

    internal long WordsOn(DateOnly day) => Days.TryGetValue(Key(day), out var words) ? words : 0;

    internal (DateOnly Day, long Words)? BestDay => Days.Count == 0
        ? null
        : Days.OrderByDescending(d => d.Value).ThenByDescending(d => d.Key).Select(d => (DateOnly.ParseExact(d.Key, "yyyy-MM-dd"), d.Value)).First();

    // Consecutive days with dictation, ending today (or yesterday, if today has none yet).
    internal int Streak(DateOnly today)
    {
        var day = WordsOn(today) > 0 ? today : today.AddDays(-1);
        int streak = 0;
        while (WordsOn(day) > 0)
        {
            streak++;
            day = day.AddDays(-1);
        }
        return streak;
    }

    private static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    internal static DictationStatistics Load() => Load(FilePath);
    internal static DictationStatistics Load(string path)
    {
        var result = LocalJson.Read<DictationStatistics>(path) ?? new DictationStatistics();
        result.TotalWords = Math.Max(0, result.TotalWords);
        result.TotalSeconds = double.IsFinite(result.TotalSeconds)
            ? Math.Clamp(result.TotalSeconds, 0, TimeSpan.MaxValue.TotalSeconds - 1)
            : 0;
        result.TotalSessions = Math.Max(0, result.TotalSessions);
        result.Days = new(result.Days?.Where(d => DateOnly.TryParseExact(d.Key, "yyyy-MM-dd", out _) && d.Value > 0)
            .ToDictionary(d => d.Key, d => d.Value) ?? new());
        result.LongestWords = Math.Max(0, result.LongestWords);
        return result;
    }

    internal void Record(string text, TimeSpan duration) => Record(text, duration, DateOnly.FromDateTime(DateTime.Now));
    internal void Record(string text, TimeSpan duration, DateOnly day)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        var count = Words.Matches(text).Count;
        if (count == 0)
            return;
        TotalWords = TotalWords > long.MaxValue - count ? long.MaxValue : TotalWords + count;
        TotalSeconds = Math.Min(TimeSpan.MaxValue.TotalSeconds - 1, TotalSeconds + Math.Max(0, duration.TotalSeconds));
        if (TotalSessions < long.MaxValue)
            TotalSessions++;
        LongestWords = Math.Max(LongestWords, count);
        Days[Key(day)] = WordsOn(day) + count;
        while (Days.Count > KeptDays)
            Days.Remove(Days.Keys.First());
    }

    internal void Save() => Save(FilePath);
    internal void Save(string path) => LocalJson.Write(path, this);

    internal void Reset()
    {
        TotalWords = 0;
        TotalSeconds = 0;
        TotalSessions = 0;
        Days.Clear();
        LongestWords = 0;
    }
}

internal static class HistorySearch
{
    internal const int MaximumItems = 100;

    internal static IEnumerable<HistoryItem> Filter(IEnumerable<HistoryItem> items, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return items;
        return items.Where(item => item.Text.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    internal static void Add(List<HistoryItem> items, string text, DateTimeOffset timestamp)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        items.Insert(0, new HistoryItem(timestamp, text));
        if (items.Count > MaximumItems)
            items.RemoveRange(MaximumItems, items.Count - MaximumItems);
    }
}

