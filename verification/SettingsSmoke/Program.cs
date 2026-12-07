using SparkSay;

var folder = Path.Combine(Path.GetTempPath(), "SparkSay-settings-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var preferences = Path.Combine(folder, "settings.json");
var statistics = Path.Combine(folder, "stats.json");
try
{
    void Require(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
    var settings = UserSettings.Load(preferences);
    Require(settings.Effect == "Lightning" && !settings.LaunchAtLogin && settings.KeepHistory && !settings.InsertAfterDictation,
        "Defaults");
    settings.Language = "ru";
    settings.InsertAfterDictation = true;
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
    Require(settings.ApplyDictionary("Спарк Сей, Котёнок, кот. красный кот") == "SparkSay, Котёнок, cat. red cat",
        "Whole-word, case-insensitive, longest rule, nonrecursive");
    File.WriteAllText(preferences, "{");
    Require(UserSettings.Load(preferences).Language == "", "Corrupt settings fallback");
    Require(File.ReadAllText(preferences + ".bad") == "{", "Corrupt settings kept beside the defaults");
    settings.Dictionary = [new("новая строка", "\n"), new("таб", "a\tb")];
    Require(settings.ApplyDictionary("раз новая строка два таб") == "раз   два a b", "Control characters in replacements become spaces");
    settings.Dictionary = [new("вижуал студио", "Visual studio"), new("спарк", "Spark"), new("один два три", "123")];
    Require(settings.WithoutPartialRule("это вижуал") == "это", "a word that may start a phrase waits");
    Require(settings.WithoutPartialRule("это Вижуал студио") == "это Вижуал студио", "a completed phrase is delivered");
    Require(settings.WithoutPartialRule("это вижуал и") == "это вижуал и", "an abandoned phrase is delivered");
    Require(settings.WithoutPartialRule("раз один два") == "раз", "two words of a three-word phrase wait");
    Require(settings.WithoutPartialRule("вижуал,") == "вижуал,", "punctuation ends a phrase");
    Require(settings.WithoutPartialRule("спарк") == "спарк", "single-word rules never wait");
    Require(settings.ApplyDictionary(settings.WithoutPartialRule("это вижуал студио и спарк")) == "это Visual studio и Spark",
        "live text gets the replacements");
    {
        // The field before: earlier text, then the dictation.
        const string lead = "Привет! ", said = "я пишу в вижуал студио про гитхаб и кота";
        string before = lead + said;
        int s = lead.Length, e = before.Length;
        string Learn(string after) => string.Join("; ", CorrectionLearner.Find(before, s, e, after).Select(x => x.From + "→" + x.To));
        Require(Learn(lead + "я пишу в Visual Studio про гитхаб и кота") == "вижуал студио→Visual Studio",
            "phrase correction: " + Learn(lead + "я пишу в Visual Studio про гитхаб и кота"));
        Require(Learn(lead + "я пишу в вижуал студио про GitHub и кота") == "гитхаб→GitHub", "single word");
        Require(Learn(lead + "я пишу в Visual студио про GitHub и кота") == "вижуал→Visual; гитхаб→GitHub", "two separate fixes");
        Require(Learn(lead + "я пишу в вижуал студио про гитхаб и кота.") == "", "punctuation teaches nothing");
        Require(Learn(lead + "Я пишу в вижуал студио про гитхаб и кота") == "", "letter case teaches nothing");
        Require(Learn(lead + "я пишу в вижуал студио про гитхаб и собаку") == "", "a different word is not a recognition error");
        Require(Learn(lead + "я пишу в вижуал студио про гитхаб и кота, а ещё про погоду") == "", "added text teaches nothing");
        Require(Learn("Пока! " + said) == "", "edits outside the dictation are ignored");
        Require(Learn(lead + "я пишу в вижуал студио про гитха и кота") == "", "a word still being typed teaches nothing");
        Require(Learn(lead + "совсем другой текст") == "", "a rewrite teaches nothing");
        Require(Learn(lead + "я пишу в вижуал студио про гитхаб и кота") == "", "unchanged");
        Require(Learn("") == "", "field cleared (message sent)");
    }
    {
        var groups = DictionaryGroup.From([new("вижуал студио",
            "Visual Studio"), new("спарк", "Spark"), new("Вижуал-студио", "Visual Studio")]);
        Require(groups.Count == 2
            && groups[0].To == "Visual Studio"
            && groups[0].Sources == "вижуал студио,  Вижуал-студио"
            && groups[1].Variants.Single() == "спарк",
            "variants grouped under one replacement");
    }
    {
        var applied = new List<(string From, string To)>();
        settings.Dictionary = [new("вижуал студио", "Visual Studio"), new("спарк", "Spark")];
        Require(settings.ApplyDictionary("Вижуал студио и спарк, спарк", applied) == "Visual Studio и Spark, Spark"
            && applied.Count == 2
            && applied[0] == ("Вижуал студио", "Visual Studio"),
            "applied replacements are reported once each");
    }
    var stats = DictationStatistics.Load(statistics);
    stats.Record("Привет, мир!", TimeSpan.FromSeconds(2));
    stats.Record("    ", TimeSpan.FromSeconds(10));
    stats.Save(statistics);
    stats = DictationStatistics.Load(statistics);
    Require(stats.TotalWords == 2 && stats.TotalSessions == 1 && stats.TotalSeconds == 2 && stats.WordsPerMinute == 60,
        "Statistics roundtrip");
    stats.Reset();
    Require(stats.TotalWords == 0 && stats.TotalSessions == 0 && stats.TotalSeconds == 0, "Reset");
    var history = new List<HistoryItem>();
    for (int i = 0; i < 105; ++i)
        HistorySearch.Add(history, $"Привет {i}", DateTimeOffset.UtcNow);
    Require(history.Count == 100 && history[0].Text == "Привет 104" && history[^1].Text == "Привет 5", "History cap");
    Require(HistorySearch.Filter(history, "ПРИВЕТ 104").Count() == 1, "History search");
    var journal = Path.Combine(folder, "history.json");
    File.WriteAllText(journal, "null");
    Require(LocalHistory.Load(journal).Count == 0 && LocalHistory.Error != null, "invalid journal recovery");
    Require(File.ReadAllText(journal) == "null", "corrupt original preserved");
    File.WriteAllText(journal, "[]");
    LocalHistory.Load(journal);
    var big = Enumerable.Range(0, 100).Select(i => new HistoryItem(DateTimeOffset.UtcNow, new string('я', 20000) + i)).ToList();
    LocalHistory.Save(big, journal);
    Require(new FileInfo(journal).Length <= 4 * 1024 * 1024, "journal byte cap");
    var restored = LocalHistory.Load(journal);
    Require(restored.Count > 0 && restored[0].Text == big[0].Text && LocalHistory.Error == null, "retain latest history");
    File.Delete(journal);
    // The bundled base model: a wrong file is never copied; a good one fills the data folder.
    var bundle = Path.Combine(folder, "bundle");
    var data = Path.Combine(folder, "data", "Models");
    Directory.CreateDirectory(bundle);
    var asrTarget = Path.Combine(data, "en-ru-uk.tzf");
    var vadTarget = Path.Combine(data, "silero_vad.onnx");
    File.WriteAllText(Path.Combine(bundle, "en-ru-uk.tzf"), "not a model");
    File.WriteAllText(Path.Combine(bundle, "silero_vad.onnx"), "not a model");
    ModelFiles.InstallBundled(bundle, asrTarget, vadTarget, false);
    Require(!File.Exists(asrTarget) && !File.Exists(vadTarget), "bundled model with a wrong hash is ignored");
    if (File.Exists(ModelFiles.Asr) && File.Exists(ModelFiles.Vad))
    {
        File.Copy(ModelFiles.Asr, Path.Combine(bundle, "en-ru-uk.tzf"), true);
        File.Copy(ModelFiles.Vad, Path.Combine(bundle, "silero_vad.onnx"), true);
        ModelFiles.InstallBundled(bundle, asrTarget, vadTarget, false);
        Require(new FileInfo(asrTarget).Length == new FileInfo(ModelFiles.Asr).Length && File.Exists(vadTarget), "bundled model installed");
        File.WriteAllText(asrTarget, "damaged");
        ModelFiles.InstallBundled(bundle, asrTarget, vadTarget, false);
        Require(File.ReadAllText(asrTarget) == "damaged", "an existing file is kept without repair");
        ModelFiles.InstallBundled(bundle, asrTarget, vadTarget, true);
        Require(new FileInfo(asrTarget).Length == new FileInfo(ModelFiles.Asr).Length, "repair restores a damaged file");
        Require(Directory.GetFiles(data).Length == 2, "no temporary files left");
    }
    else
        Console.WriteLine("Base model not downloaded here: bundled install checked only for wrong files.");
    Console.WriteLine("Settings, dictionary, statistics and history tests passed.");
}
finally
{
    File.Delete(preferences);
    File.Delete(statistics);
    Directory.Delete(folder, true);
}

