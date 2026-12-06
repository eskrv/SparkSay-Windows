using SparkSay;

var folder = Path.Combine(Path.GetTempPath(), "SparkSay-settings-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var preferences = Path.Combine(folder, "settings.json");
var statistics = Path.Combine(folder, "stats.json");
try
{
    void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
    var settings = UserSettings.Load(preferences);
    Require(settings.Effect == "Lightning" && !settings.LaunchAtLogin && settings.KeepHistory && !settings.InsertAfterDictation, "Defaults");
    settings.Language = "ru"; settings.InsertAfterDictation = true;
    settings.EffectOpacity = 0.4;
    settings.Dictionary = [
        new("спарк сей", "SparkSay"),
        new("кот", "cat"),
        new("cat", "feline"),
        new("красный кот", "red cat")
    ];
    settings.Save(preferences);
    settings = UserSettings.Load(preferences);
    Require(settings.Language == "ru" && settings.EffectOpacity == 0.4 && settings.InsertAfterDictation, "Roundtrip");
    Require(settings.ApplyDictionary("Спарк Сей, Котёнок, кот. красный кот") == "SparkSay, Котёнок, cat. red cat", "Whole-word, case-insensitive, longest rule, nonrecursive");
    File.WriteAllText(preferences, "{");
    Require(UserSettings.Load(preferences).Language == "", "Corrupt settings fallback");
    Require(File.ReadAllText(preferences + ".bad") == "{", "Corrupt settings kept beside the defaults");
    settings.Dictionary = [new("новая строка", "\n"), new("таб", "a\tb")];
    Require(settings.ApplyDictionary("раз новая строка два таб") == "раз   два a b", "Control characters in replacements become spaces");
    var stats = DictationStatistics.Load(statistics);
    stats.Record("Привет, мир!", TimeSpan.FromSeconds(2));
    stats.Record("    ", TimeSpan.FromSeconds(10));
    stats.Save(statistics);
    stats = DictationStatistics.Load(statistics);
    Require(stats.TotalWords == 2 && stats.TotalSessions == 1 && stats.TotalSeconds == 2 && stats.WordsPerMinute == 60, "Statistics roundtrip");
    stats.Reset();
    Require(stats.TotalWords == 0 && stats.TotalSessions == 0 && stats.TotalSeconds == 0, "Reset");
    var history = new List<HistoryItem>();
    for (int i=0; i<105; ++i) HistorySearch.Add(history, $"Привет {i}", DateTimeOffset.UtcNow);
    Require(history.Count == 100 && history[0].Text == "Привет 104" && history[^1].Text == "Привет 5", "History cap");
    Require(HistorySearch.Filter(history, "ПРИВЕТ 104").Count() == 1, "History search");
    var journal=Path.Combine(folder,"history.json");
    File.WriteAllText(journal,"null"); Require(LocalHistory.Load(journal).Count==0 && LocalHistory.Error!=null,"invalid journal recovery");
    Require(File.ReadAllText(journal)=="null","corrupt original preserved");
    File.WriteAllText(journal,"[]"); LocalHistory.Load(journal);
    var big=Enumerable.Range(0,100).Select(i=>new HistoryItem(DateTimeOffset.UtcNow,new string('я',20000)+i)).ToList();
    LocalHistory.Save(big,journal);
    Require(new FileInfo(journal).Length<=4*1024*1024,"journal byte cap");
    var restored=LocalHistory.Load(journal);Require(restored.Count>0 && restored[0].Text==big[0].Text && LocalHistory.Error==null,"retain latest history");
    File.Delete(journal);
    Console.WriteLine("Settings, dictionary, statistics and history tests passed.");
}
finally
{
    File.Delete(preferences);
    File.Delete(statistics);
    Directory.Delete(folder, true);
}

