using Microsoft.Win32;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SparkSay;

// Learned: added from a correction the user made after a dictation, not typed in by hand.
internal sealed record ReplacementRule(string From, string To, bool Learned = false);
// One replacement with every way it was recognised, as the dictionary page lists it.
internal sealed record DictionaryGroup(string To, List<string> Variants, bool Learned = false)
{
    public string Sources => string.Join(",  ", Variants);
    public string LearnedMark => Learned ? "Visible" : "Collapsed";
    internal static List<DictionaryGroup> From(IEnumerable<ReplacementRule> rules) =>
        rules.GroupBy(r => r.To, StringComparer.Ordinal).Select(g => new DictionaryGroup(g.Key, g.Select(r => r.From).ToList(), g.Any(r => r.Learned))).ToList();
}

internal sealed class UserSettings
{
    private static readonly string FilePath = Path.Combine(ModelFiles.Root, "settings.json");
    private static readonly string[] SupportedEffects = ["Lightning", "Fire", "Ice", "Metal", "Stardust", "None"];

    public string Language { get; set; } = "";
    public string ModelId { get; set; } = "tinyasr";
    public bool KeepHistory { get; set; } = true;
    public string Hotkey { get; set; } = "Ctrl+Shift+Space";
    public bool PushToTalk
    {
        get; set;
    }
    public bool InsertAfterDictation
    {
        get; set;
    }
    public bool OverlayAtTop
    {
        get; set;
    }
    public bool ShowTranscript { get; set; } = true;
    public bool ShowWave { get; set; } = true;
    public string Effect { get; set; } = "Lightning";
    public double EffectOpacity { get; set; } = 0.8;
    public double EffectScale { get; set; } = 1.0;
    public bool LaunchAtLogin
    {
        get; set;
    }
    public bool ShowTaskbar { get; set; } = true;
    // Look for a newer version at start. Only the signed version file is fetched; nothing is sent.
    public bool AutoUpdateCheck { get; set; } = true;
    // After a dictation, a word the user retypes in the same field becomes a dictionary rule.
    public bool LearnCorrections { get; set; } = true;
    // Seconds after a dictation in which a correction must begin to be learned.
    public int CorrectionWindowSeconds { get; set; } = 5;
    // After a dictation the panel briefly lists the dictionary replacements it made.
    public bool ShowReplacements
    {
        get; set;
    }
    public bool DarkTheme { get; set; } = true;
    public string Theme { get; set; } = "system";
    public List<ReplacementRule> Dictionary { get; set; } = new();
    // The settings file exists but could not be read: these are defaults, not the user's choices.
    internal bool Unread
    {
        get; private set;
    }

    internal static UserSettings Load() => Load(FilePath);
    internal static UserSettings Load(string path)
    {
        var settings = LocalJson.Read<UserSettings>(path, out bool unreadable) ?? new UserSettings();
        settings.Unread = unreadable;
        settings.Normalize();
        return settings;
    }

    internal void Save() => Save(FilePath);
    internal void Save(string path)
    {
        Normalize();
        LocalJson.Write(path, this);
    }

    private void Normalize()
    {
        if (Theme is not ("system" or "light" or "dark"))
            Theme = "system";
        if (Language is not ("" or "ru" or "en" or "uk"))
            Language = "";
        if (CorrectionWindowSeconds is < 1 or > 60)
            CorrectionWindowSeconds = 5;
        if (string.IsNullOrWhiteSpace(ModelId))
            ModelId = "tinyasr";
        if (string.IsNullOrWhiteSpace(Hotkey))
            Hotkey = "Ctrl+Shift+Space";
        if (!SupportedEffects.Contains(Effect, StringComparer.OrdinalIgnoreCase))
            Effect = "Lightning";
        else
            Effect = SupportedEffects.First(e => string.Equals(e, Effect, StringComparison.OrdinalIgnoreCase));
        EffectOpacity = double.IsFinite(EffectOpacity) ? Math.Clamp(EffectOpacity, 0, 1) : 0.8;
        EffectScale = double.IsFinite(EffectScale) ? Math.Clamp(EffectScale, 0.25, 2) : 1.0;
        Dictionary = (Dictionary ?? [])
            .Where(r => r != null && !string.IsNullOrWhiteSpace(r.From) && r.To != null)
            .Select(r => new ReplacementRule(Plain(r.From).Trim(), Plain(r.To), r.Learned))
            .Where(r => r.From.Length <= 200 && r.To.Length <= 2000)
            .DistinctBy(r => r.From, StringComparer.OrdinalIgnoreCase)
            .Take(250)
            .ToList();
    }

    // Typed text must not carry Tab, Enter or other control keys: in a chat a line break
    // in a replacement would send the message early. Each one becomes a space.
    private static string Plain(string text) => text.Any(char.IsControl)
        ? new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray())
        : text;

    internal string ApplyDictionary(string text, List<(string From, string To)>? applied = null)
    {
        if (string.IsNullOrWhiteSpace(text) || Dictionary is not { Count: > 0 })
            return text;
        // Match complete words/phrases, favor longer rules, substitute once (not recursively).
        var rules = Dictionary
            .Where(r => r != null && !string.IsNullOrWhiteSpace(r.From) && r.To != null)
            .DistinctBy(r => r.From, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(r => r.From.Length)
            .Take(250)
            .ToArray();
        if (rules.Length == 0)
            return text;
        var bySource = rules.ToDictionary(r => r.From, r => r.To, StringComparer.OrdinalIgnoreCase);
        var alternatives = string.Join("|", rules.Select(r => Regex.Escape(r.From)));
        try
        {
            return Regex.Replace(text, @"(?<![\p{L}\p{M}\p{N}_])(?:" + alternatives + @")(?![\p{L}\p{M}\p{N}_])",
                m =>
                {
                    if (!bySource.TryGetValue(m.Value, out var replacement))
                        return m.Value;
                    var plain = Plain(replacement);
                    if (applied != null && !applied.Any(a => string.Equals(a.From, m.Value, StringComparison.OrdinalIgnoreCase)))
                        applied.Add((m.Value, plain));
                    return plain;
                },
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
        }
        catch (RegexMatchTimeoutException)
        {
            return text;
        }
    }

    // While words stream, the last words may still grow into a longer dictionary phrase
    // ("вижуал" before "студио" for "вижуал студио"). They are held back until the next word
    // shows whether the phrase completes, so typed text does not have to be corrected.
    internal string WithoutPartialRule(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || Dictionary is not { Count: > 0 })
            return text;
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var phrases = Dictionary
            .Where(r => r != null && !string.IsNullOrWhiteSpace(r.From))
            .Select(r => r.From.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length > 1)
            .ToArray();
        for (int k = Math.Min(words.Length, phrases.Select(p => p.Length - 1).DefaultIfEmpty(0).Max()); k > 0; k--)
        {
            var tail = words[^k..];
            if (phrases.Any(p => p.Length > k && p.Take(k).SequenceEqual(tail, StringComparer.OrdinalIgnoreCase)))
                return string.Join(" ", words[..^k]);
        }
        return text;
    }

    // After an update SparkSay runs from a new version folder, and older folders are
    // removed. A login entry left pointing at a removed or older copy is moved to the
    // running one. A missing entry is not recreated: the user may have removed it.
    internal void RefreshLaunchAtLogin()
    {
        if (!LaunchAtLogin || UpdateInstall.LaunchPath is not { } executable)
            return;
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        using var run = Registry.CurrentUser.OpenSubKey(key, writable: true);
        if (run?.GetValue("SparkSay") is not string registered)
            return;
        var expected = "\"" + executable + "\" --background";
        if (string.Equals(registered, expected, StringComparison.OrdinalIgnoreCase))
            return;
        var target = registered.StartsWith('"') && registered.IndexOf('"', 1) is int end and > 1 ? registered[1..end] : registered;
        var versions = Path.GetFullPath(Path.Combine(ModelFiles.Root, "Versions")) + Path.DirectorySeparatorChar;
        bool stale;
        try
        {
            stale = !File.Exists(target) || Path.GetFullPath(target).StartsWith(versions, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            stale = true;
        }
        if (stale)
            run.SetValue("SparkSay", expected, RegistryValueKind.String);
    }
    // Invoke only after an explicit change in the application's settings.
    internal void SetLaunchAtLogin(bool enabled)
    {
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        using var run = Registry.CurrentUser.CreateSubKey(key, writable: true);
        if (enabled)
        {
            var executable = UpdateInstall.LaunchPath ?? throw new InvalidOperationException("Executable path unavailable.");
            run.SetValue("SparkSay", "\"" + executable + "\" --background", RegistryValueKind.String);
        }
        else
        {
            run.DeleteValue("SparkSay", throwOnMissingValue: false);
        }
        LaunchAtLogin = enabled;
        Save();
    }
}

internal static class LocalJson
{
    private const long MaximumFileBytes = 4 * 1024 * 1024;

    // A file held by another program (an antivirus scan, a backup) is usually free again
    // within moments, so reading is tried a few times before giving up.
    private const int ReadAttempts = 5, RetryMilliseconds = 200;
    // Files that exist but could not be read. Their content is unknown, so they are not
    // written over: a save made from defaults would erase the user's settings and dictionary.
    private static readonly HashSet<string> unread = new(StringComparer.OrdinalIgnoreCase);

    internal static T? Read<T>(string path) where T : class => Read<T>(path, out _);
    // Null with unreadable set: the file is there, but its content could not be read.
    internal static T? Read<T>(string path, out bool unreadable) where T : class
    {
        unreadable = false;
        var full = Path.GetFullPath(path);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var info = new FileInfo(full);
                T? value = null;
                if (info.Exists)
                {
                    // Too large to be one of SparkSay's files: handled like a damaged one.
                    if (info.Length > MaximumFileBytes)
                        throw new JsonException();
                    using var file = info.OpenRead();
                    value = JsonSerializer.Deserialize<T>(file);
                }
                lock (unread)
                    unread.Remove(full);
                return value;
            }
            catch (JsonException)
            {
                // The next save replaces a damaged or oversized file with defaults; keep a copy
                // so dictionary rules and other values can still be recovered by hand.
                try
                {
                    File.Copy(full, full + ".bad", overwrite: true);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                lock (unread)
                    unread.Remove(full);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == ReadAttempts)
                    break;
                Thread.Sleep(RetryMilliseconds);
            }
        }
        unreadable = true;
        lock (unread)
            unread.Add(full);
        return null;
    }

    internal static void Write<T>(string path, T value)
    {
        lock (unread)
            if (unread.Contains(Path.GetFullPath(path)))
                throw new IOException("Файл " + Path.GetFileName(path) + " не удалось прочитать, поэтому он не перезаписан. Перезапустите SparkSay.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}


// A value that changes many times in a row (a slider being dragged) is written to disk
// once, after the changes stop, instead of once for every step.
internal sealed class SaveDelay(long quiet = 400)
{
    private long? last;
    internal void Changed(long now) => last = now;
    // True once, when nothing has changed for the quiet time: write now.
    internal bool Due(long now)
    {
        if (last is not long at || now - at < quiet)
            return false;
        last = null;
        return true;
    }
    // Before the program leaves: true when a change is still waiting to be written.
    internal bool Take()
    {
        bool waiting = last != null;
        last = null;
        return waiting;
    }
}
