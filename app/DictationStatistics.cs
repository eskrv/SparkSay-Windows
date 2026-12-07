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

    internal double WordsPerMinute => TotalSeconds > 0 ? TotalWords * 60.0 / TotalSeconds : 0;

    internal static DictationStatistics Load() => Load(FilePath);
    internal static DictationStatistics Load(string path)
    {
        var result = LocalJson.Read<DictationStatistics>(path) ?? new DictationStatistics();
        result.TotalWords = Math.Max(0, result.TotalWords);
        result.TotalSeconds = double.IsFinite(result.TotalSeconds)
            ? Math.Clamp(result.TotalSeconds, 0, TimeSpan.MaxValue.TotalSeconds - 1)
            : 0;
        result.TotalSessions = Math.Max(0, result.TotalSessions);
        return result;
    }

    internal void Record(string text, TimeSpan duration)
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
    }

    internal void Save() => Save(FilePath);
    internal void Save(string path) => LocalJson.Write(path, this);

    internal void Reset()
    {
        TotalWords = 0;
        TotalSeconds = 0;
        TotalSessions = 0;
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

