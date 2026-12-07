using System.IO;
using System.Text.Json;
namespace SparkSay;

internal sealed record HistoryItem(DateTimeOffset Date, string Text);
internal static class LocalHistory
{
    private static readonly string FilePath = Path.Combine(ModelFiles.Root, "history.json");
    private const long MaximumBytes = 4 * 1024 * 1024;
    private static bool invalid;
    internal static string? Error
    {
        get; private set;
    }
    internal static List<HistoryItem> Load() => Load(FilePath);
    internal static List<HistoryItem> Load(string path)
    {
        invalid = false;
        Error = null;
        try
        {
            if (!File.Exists(path))
                return new();
            var info = new FileInfo(path);
            if (info.Length > MaximumBytes || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Некорректный файл истории");
            using var stream = info.OpenRead();
            var entries = JsonSerializer.Deserialize<List<HistoryItem>>(stream) ?? throw new InvalidDataException("Некорректная история");
            return entries.Where(e => e != null && !string.IsNullOrWhiteSpace(e.Text)).Take(100).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            invalid = true;
            Error = "История не загружена. Исходный файл сохранён.";
            return new();
        }
    }
    internal static void Save(List<HistoryItem> entries) => Save(entries, FilePath);
    internal static void Save(List<HistoryItem> entries, string path)
    {
        if (invalid)
            throw new IOException("История повреждена; очистите журнал, чтобы начать заново.");
        var retained = entries.Take(100).ToList();
        while (retained.Count > 0 && JsonSerializer.SerializeToUtf8Bytes(retained).LongLength > MaximumBytes)
        {
            if (retained.Count == 1)
                throw new IOException("Диктовка слишком велика для журнала. Текст остаётся в поле ввода.");
            retained.RemoveAt(retained.Count - 1);
        }
        LocalJson.Write(path, retained);
    }
    internal static void Clear()
    {
        if (File.Exists(FilePath))
            File.Delete(FilePath);
        invalid = false;
        Error = null;
    }
}
