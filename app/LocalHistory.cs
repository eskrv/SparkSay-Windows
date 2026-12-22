using System.IO;
using System.Text.Json;
namespace SparkSay;

internal sealed record HistoryItem(DateTimeOffset Date, string Text);
internal static class LocalHistory
{
    private static readonly string FilePath = Path.Combine(ModelFiles.Root, "history.json");
    private const long MaximumBytes = 4 * 1024 * 1024;
    private const int Kept = 100;
    // A file held by another program is usually free again within moments.
    private const int ReadAttempts = 5, RetryMilliseconds = 200;
    // The file is there but another program holds it. Its phrases are read and joined
    // with the new ones at the next save, so nothing is lost and nothing is written over.
    private static bool unread;
    // The file was read and is not a journal. It stays as it is until the user clears the journal.
    internal static bool Damaged
    {
        get; private set;
    }
    internal static string? Error
    {
        get; private set;
    }
    internal static List<HistoryItem> Load() => Load(FilePath);
    internal static List<HistoryItem> Load(string path)
    {
        unread = Damaged = false;
        Error = null;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return Read(path);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                Damaged = true;
                Error = "Журнал повреждён и не загружен. Исходный файл сохранён. Чтобы начать новый, очистите журнал.";
                return new();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt < ReadAttempts)
                {
                    Thread.Sleep(RetryMilliseconds);
                    continue;
                }
                unread = true;
                Error = "Журнал занят другой программой. Прежние фразы появятся, когда файл освободится.";
                return new();
            }
        }
    }
    private static List<HistoryItem> Read(string path)
    {
        if (!File.Exists(path))
            return new();
        var info = new FileInfo(path);
        if (info.Length > MaximumBytes || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Некорректный файл истории");
        using var stream = info.OpenRead();
        var entries = JsonSerializer.Deserialize<List<HistoryItem>>(stream) ?? throw new InvalidDataException("Некорректная история");
        return entries.Where(e => e != null && !string.IsNullOrWhiteSpace(e.Text)).Take(Kept).ToList();
    }
    internal static void Save(List<HistoryItem> entries) => Save(entries, FilePath);
    internal static void Save(List<HistoryItem> entries, string path)
    {
        if (Damaged)
            throw new IOException("Журнал повреждён; очистите его, чтобы начать заново.");
        if (unread)
        {
            List<HistoryItem> earlier;
            try
            {
                earlier = Read(path);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                Load(path);
                throw new IOException(Error);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException(Error, ex);
            }
            entries.AddRange(earlier);
            if (entries.Count > Kept)
                entries.RemoveRange(Kept, entries.Count - Kept);
            unread = false;
            Error = null;
        }
        var retained = entries.Take(Kept).ToList();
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
        unread = Damaged = false;
        Error = null;
    }
}
