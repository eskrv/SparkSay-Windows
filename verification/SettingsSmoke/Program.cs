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
    Require(!settings.Unread && settings.LearnCorrections && settings.AutoUpdateCheck,
        "a first run without a file keeps the normal defaults");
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
    var elsewhere = Path.Combine(folder, "language.json");
    foreach (var (saved, language) in new[] { ("en", "en"), ("xx", ""), ("RU", "") })
    {
        File.WriteAllText(elsewhere, $$"""{"Language":"{{saved}}","EffectOpacity":0.4}""");
        var chosen = UserSettings.Load(elsewhere);
        Require(chosen.Language == language && chosen.EffectOpacity == 0.4,
            $"a saved language that is not offered gives way to the default, and nothing else does: {saved}");
    }
    Require(settings.ApplyDictionary("Спарк Сей, Котёнок, кот. красный кот") == "SparkSay, Котёнок, cat. red cat",
        "Whole-word, case-insensitive, longest rule, nonrecursive");
    File.WriteAllText(preferences, "{");
    var damaged = UserSettings.Load(preferences);
    Require(damaged.Language == "", "Corrupt settings fallback");
    Require(damaged.Damaged && !damaged.Unread, "damaged settings say so: the window tells the user");
    Require(!damaged.KeepHistory && !damaged.LearnCorrections && !damaged.AutoUpdateCheck,
        "a damaged preferences file is not a first run");
    Require(File.ReadAllText(preferences + ".bad") == "{", "Corrupt settings kept beside the defaults");
    // A second damaged file does not replace the copy of the first one.
    File.WriteAllText(preferences, "{{");
    UserSettings.Load(preferences);
    Require(File.ReadAllText(preferences + ".bad") == "{" && Directory.GetFiles(folder, "settings.json*.bad").Any(f => File.ReadAllText(f) == "{{"),
        "each damaged settings file is kept");
    File.WriteAllText(preferences, "null");
    Require(!UserSettings.Load(preferences).KeepHistory, "a null settings file must not enable history");
    {
        // Settings that could not be read (another program holds the file) are not
        // replaced by defaults: nothing is written until a start reads them.
        var held = Path.Combine(folder, "held.json");
        new UserSettings
        {
            Hotkey = "Alt+F9",
            Dictionary = [new("гитхаб", "GitHub")],
            KeepHistory = false,
            LearnCorrections = false,
            AutoUpdateCheck = false
        }.Save(held);
        var original = File.ReadAllText(held);
        UserSettings blind;
        using (new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            blind = UserSettings.Load(held);
        Require(blind.Unread && blind.Hotkey == "Ctrl+Shift+Space", "a held settings file loads as defaults and says so");
        Require(!blind.KeepHistory, "a locked settings file must not enable the journal");
        Require(!blind.LearnCorrections && !blind.AutoUpdateCheck,
            "a locked settings file must not enable learning or automatic update checks");
        bool refused = false;
        try
        {
            blind.Save(held);
        }
        catch (IOException)
        {
            refused = true;
        }
        Require(refused && File.ReadAllText(held) == original, "defaults are not written over settings that could not be read");
        var next = UserSettings.Load(held);
        Require(!next.Unread && next.Hotkey == "Alt+F9" && next.Dictionary.Count == 1, "the next start reads them");
        Require(!next.KeepHistory && !next.LearnCorrections && !next.AutoUpdateCheck,
            "the original choices survive a restart after a read failure");
        next.KeepHistory = next.LearnCorrections = next.AutoUpdateCheck = true;
        next.EffectOpacity = 0.5;
        next.Save(held);
        Require(UserSettings.Load(held).EffectOpacity == 0.5, "and saving works again");

        // A file held only for a moment (an antivirus scan, a backup) is read on a retry.
        var hold = new FileStream(held, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var release = Task.Run(async () =>
        {
            await Task.Delay(300);
            hold.Dispose();
        });
        var patient = UserSettings.Load(held);
        release.Wait();
        Require(!patient.Unread && patient.Hotkey == "Alt+F9", "a briefly held file is read on a retry");
        Require(patient.KeepHistory && patient.LearnCorrections && patient.AutoUpdateCheck,
            "a successful retry honours the user's enabled settings");

        var counted = Path.Combine(folder, "held-stats.json");
        var before = new DictationStatistics();
        before.Record("раз два", TimeSpan.FromSeconds(1));
        before.Save(counted);
        DictationStatistics empty;
        using (new FileStream(counted, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            empty = DictationStatistics.Load(counted);
        empty.Record("три", TimeSpan.FromSeconds(1));
        refused = false;
        try
        {
            empty.Save(counted);
        }
        catch (IOException)
        {
            refused = true;
        }
        Require(refused && DictationStatistics.Load(counted).TotalWords == 2, "statistics that could not be read are not replaced");

        // A file too large to be settings is set aside like a damaged one.
        var huge = Path.Combine(folder, "huge.json");
        File.WriteAllText(huge, new string(' ', 4 * 1024 * 1024) + "{}");
        var fresh = UserSettings.Load(huge);
        Require(!fresh.Unread && new FileInfo(huge + ".bad").Length == new FileInfo(huge).Length, "an oversized file is kept beside the defaults");
        Require(!fresh.KeepHistory && !fresh.LearnCorrections && !fresh.AutoUpdateCheck,
            "an oversized settings file cannot opt the user back in");
        fresh.Save(huge);
        Require(new FileInfo(huge).Length < 4096, "and then replaced");
    }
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
        // Ordinary edits are not recognition errors: a short word, or a word from the same
        // alphabet that is only somewhat alike, must not become a rule for every dictation.
        string Taught(string said, string corrected) => string.Join("; ",
            CorrectionLearner.Find(said, 0, said.Length, corrected).Select(x => x.From + "→" + x.To));
        foreach (var (from, to) in new[] { ("мы", "вы"), ("это", "эта"), ("не", "ни"), ("дом", "дым"), ("за", "на"), ("дела", "дело"), ("кошка", "ложка") })
            Require(Taught($"завтра {from} будет", $"завтра {to} будет") == "", $"{from} → {to} is an ordinary edit: " + Taught($"завтра {from} будет", $"завтра {to} будет"));
        Require(Taught("пишу на яве код", "пишу на Java код") == "яве→Java", "a short word in another alphabet is learned: " + Taught("пишу на яве код", "пишу на Java код"));
        Require(Taught("ставлю кубернетис снова", "ставлю кубернетес снова") == "кубернетис→кубернетес", "a close spelling is noticed");
        Require(Taught("Кубернетис снова", "Кубернетес снова") == "кубернетис→кубернетес", "the capital of a sentence start is not part of the rule");
        Require(Taught("еду в петербурк завтра", "еду в Петербург завтра") == "петербурк→Петербург", "a capital the user typed is kept");

        // Another alphabet teaches at once; the same alphabet needs the same fix twice.
        var memory = new CorrectionMemory();
        List<(string From, string To)> name = [("спарк", "Spark")], spelling = [("кубернетис", "кубернетес")];
        Require(memory.Confirm(name).Count == 1, "a name in another alphabet becomes a rule at once");
        Require(memory.Confirm(spelling).Count == 0 && memory.Confirm(spelling).Count == 1, "a spelling becomes a rule when fixed the same way twice");
        memory.Reject(name);
        Require(memory.Confirm(name).Count == 0 && memory.Confirm(name).Count == 0, "a rule the user took back is not offered again");
    }
    {
        // Taking a learned rule back leaves later changes to the dictionary alone.
        var words = new UserSettings { Dictionary = [new("спарк", "Старое"), new("кот", "cat")] };
        var change = words.Learn([("спарк", "Spark"), ("гитхаб", "GitHub"), ("кот", "cat")]);
        Require(change.Added.Count == 2 && words.ApplyDictionary("спарк гитхаб кот") == "Spark GitHub cat", "learned rules apply");
        words.Dictionary.Add(new("вижуал", "Visual"));
        words.Dictionary.RemoveAll(r => r.From == "кот");
        words.Unlearn(change);
        Require(words.ApplyDictionary("спарк гитхаб кот вижуал") == "Старое гитхаб кот Visual", "undo: " + words.ApplyDictionary("спарк гитхаб кот вижуал"));
        // A rule edited since then belongs to the user.
        change = words.Learn([("гитхаб", "GitHub")]);
        words.Dictionary = words.Dictionary.Select(r => r.From == "гитхаб" ? new ReplacementRule("гитхаб", "GitHub Inc") : r).ToList();
        words.Unlearn(change);
        Require(words.ApplyDictionary("гитхаб") == "GitHub Inc", "an edited rule survives the undo");
        words.Dictionary = [new("кубернетис", "кубернетес", Learned: true), new("энпиэм", "npm")];
        Require(words.ApplyDictionary("Кубернетис и кубернетис. Энпиэм") == "Кубернетес и кубернетес. npm",
            "a learned rule follows the capital of the sentence, a typed one is used as written: " + words.ApplyDictionary("Кубернетис и кубернетис. Энпиэм"));
        // An empty replacement removes the word together with the space before it.
        words.Dictionary = [new("короче", ""), new("ну", "")];
        Require(words.ApplyDictionary("привет короче как дела") == "привет как дела", "removed word: [" + words.ApplyDictionary("привет короче как дела") + "]");
        Require(words.ApplyDictionary("короче привет, ну, как дела короче.") == "привет, как дела.", "removed at the edges: [" + words.ApplyDictionary("короче привет, ну, как дела короче.") + "]");
    }
    {
        // When a correction counts: it must begin within the window, then settle.
        const string field = "я пишу в вижуал студио";
        TimeSpan S(double s) => TimeSpan.FromSeconds(s);
        var late = new CorrectionTiming(S(5));
        Require(late.Observe(field, field, S(1)) == CorrectionTiming.Verdict.Wait, "unchanged field waits");
        Require(late.Observe(field, field, S(5.4)) == CorrectionTiming.Verdict.GiveUp, "no edit within the window: give up");
        var later = new CorrectionTiming(S(5));
        later.Observe(field, field, S(4));
        Require(later.Observe(field, "я пишу в Visual Studio", S(9)) == CorrectionTiming.Verdict.GiveUp && !later.Began,
            "an edit begun after the window is a rewording");
        var fix = new CorrectionTiming(S(5));
        Require(fix.Observe(field, "я пишу в Vi вижуал студио", S(3)) == CorrectionTiming.Verdict.Wait, "edit begun in time");
        Require(fix.Observe(field, "я пишу в Visual Studio", S(6.5)) == CorrectionTiming.Verdict.Wait, "still typing after the window");
        Require(fix.Observe(field, "я пишу в Visual Studio", S(7.6)) == CorrectionTiming.Verdict.Wait, "settling");
        Require(fix.Observe(field, "я пишу в Visual Studio", S(8.6)) == CorrectionTiming.Verdict.Judge && fix.Began, "judged once the field is still");
        Require(UserSettings.Load(Path.Combine(folder, "none.json")).CorrectionWindowSeconds == 5, "default correction window");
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
    {
        var today = new DateOnly(2030, 1, 15);
        stats.Record("раз два три", TimeSpan.FromSeconds(3), today.AddDays(-1));
        stats.Record("четыре пять", TimeSpan.FromSeconds(2), today);
        stats.Record("шесть", TimeSpan.FromSeconds(1), today);
        stats.Record("семь", TimeSpan.FromSeconds(1), today.AddDays(-5));
        stats.Save(statistics);
        stats = DictationStatistics.Load(statistics);
        Require(stats.WordsOn(today) == 3 && stats.WordsOn(today.AddDays(-1)) == 3 && stats.WordsOn(today.AddDays(-2)) == 0, "words per day: " + string.Join(",", stats.Days.Select(d => d.Key + "=" + d.Value)));
        Require(stats.Streak(today) == 2 && stats.Streak(today.AddDays(1)) == 2 && stats.Streak(today.AddDays(2)) == 0, "streak");
        Require(stats.LongestWords == 3 && stats.BestDay?.Day == today, "records: " + stats.BestDay);
        for (int i = 0; i < DictationStatistics.KeptDays + 10; i++)
            stats.Record("слово", TimeSpan.FromSeconds(1), today.AddDays(-1000 + i));
        Require(stats.Days.Count == DictationStatistics.KeptDays && stats.WordsOn(today) == 3, "oldest days dropped first");
    }
    stats.Reset();
    Require(stats.TotalWords == 0 && stats.TotalSessions == 0 && stats.TotalSeconds == 0 && stats.Days.Count == 0 && stats.LongestWords == 0, "Reset");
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
    {
        // A journal another program holds for a moment is not a damaged journal.
        LocalHistory.Save([new(DateTimeOffset.UtcNow, "раньше")], journal);
        using (new FileStream(journal, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Require(LocalHistory.Load(journal).Count == 0 && LocalHistory.Error != null && !LocalHistory.Damaged,
                "a held journal is reported as unread, not as damaged");
        // Phrases dictated meanwhile join what the file holds once it can be read.
        List<HistoryItem> current = [new(DateTimeOffset.UtcNow, "сейчас")];
        LocalHistory.Save(current, journal);
        Require(current.Select(i => i.Text).SequenceEqual(["сейчас", "раньше"]) && LocalHistory.Error == null, "the unread phrases are kept: " + string.Join(",", current.Select(i => i.Text)));
        Require(LocalHistory.Load(journal).Count == 2, "and written together");
        var hold = new FileStream(journal, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var release = Task.Run(async () =>
        {
            await Task.Delay(300);
            hold.Dispose();
        });
        Require(LocalHistory.Load(journal).Count == 2 && LocalHistory.Error == null, "a briefly held journal is read on a retry");
        release.Wait();
        File.WriteAllText(journal, "{");
        LocalHistory.Load(journal);
        Require(LocalHistory.Damaged, "a journal that cannot be understood is damaged");
        bool refused = false;
        try
        {
            LocalHistory.Save(current, journal);
        }
        catch (IOException)
        {
            refused = true;
        }
        Require(refused && File.ReadAllText(journal) == "{", "a damaged journal is not written over");
        File.WriteAllText(journal, "[]");
        LocalHistory.Load(journal);
    }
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
    // A slider being dragged changes its value dozens of times: one write, after it rests.
    var delay = new SaveDelay(400);
    Require(!delay.Due(0), "nothing to write before any change");
    delay.Changed(0);
    delay.Changed(100);
    delay.Changed(350);
    Require(!delay.Due(700), "no write while the value is still changing");
    Require(delay.Due(750) && !delay.Due(2000), "one write after the changes stop");
    delay.Changed(3000);
    Require(delay.Take() && !delay.Take() && !delay.Due(9000), "a waiting change is written when the program leaves");
    // Downloading the base model, with the network replaced by a prepared answer:
    // a slow connection finishes however long it takes, only silence ends the download.
    {
        byte[] model = new byte[4000];
        new Random(7).NextBytes(model);
        using var packed = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(packed, System.IO.Compression.CompressionLevel.Fastest, true))
            gzip.Write(model);
        byte[] compressed = packed.ToArray();
        string Hex(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        var fetched = Path.Combine(folder, "fetched.bin");
        var patience = TimeSpan.FromMilliseconds(400);
        using var slow = new HttpClient(new Trickle(compressed, pieces: 4, pauseMs: 250, stallAfter: -1));
        await ModelFiles.Fetch(slow, fetched, "model.gz", Hex(compressed), Hex(model), 100_000, patience, default);
        Require(File.ReadAllBytes(fetched).SequenceEqual(model), "a slow model download that keeps arriving finishes");
        File.Delete(fetched);
        using var silent = new HttpClient(new Trickle(compressed, pieces: 4, pauseMs: 0, stallAfter: 2));
        var stalled = ModelFiles.Fetch(silent, fetched, "model.gz", Hex(compressed), Hex(model), 100_000, patience, default);
        Require(await Task.WhenAny(stalled, Task.Delay(5000)) == stalled && stalled.IsCanceled && !File.Exists(fetched),
            "a model download that stops arriving is given up");
    }
    // Errors: SparkSay's own say in Russian what to do; those of .NET are in English.
    {
        foreach (var own in new[] { "Журнал занят другой программой.", "Скачайте модель TinyASR" })
        {
            Require(Failure.Text(new IOException(own)) == own, "an error of SparkSay's own is shown as it is");
            Require(Failure.Text(new InvalidOperationException(own, new TimeoutException())) == own
                && Failure.Text(new AggregateException(new InvalidOperationException(own))) == own, "so it is with a cause or inside another error");
        }
        static IOException Windows(int code) => new("The process cannot access the file 'C:\\x.json'.", unchecked((int)0x80070000) | code);
        var foreign = new Exception[]
        {
            new HttpRequestException("Этот хост неизвестен. (example.com:443)", new System.Net.Sockets.SocketException(11001)),
            new HttpRequestException(HttpRequestError.Unknown, "Response status code does not indicate success", null, System.Net.HttpStatusCode.NotFound),
            new HttpIOException(HttpRequestError.ResponseEnded),
            new IOException("Unable to read data from the transport connection", new System.Net.Sockets.SocketException(10054)),
            new TaskCanceledException(),
            new UnauthorizedAccessException("Access to the path 'C:\\x.json' is denied."),
            Windows(32),
            Windows(33),
            Windows(39),
            Windows(112),
            new OutOfMemoryException(),
            new DllNotFoundException("Unable to load DLL 'tinyasr.dll' or one of its dependencies"),
            new TypeInitializationException("Native", new DllNotFoundException())
        };
        foreach (var error in foreign)
        {
            var told = Failure.Text(error);
            Require(!told.Replace("SparkSay", "").Any(char.IsAsciiLetter) && !told.StartsWith("Неожиданная", StringComparison.Ordinal),
                $"a usual error is told in Russian: {error.GetType().Name} \"{told}\"");
        }
        Require(Failure.Text(foreign[0]) == Failure.Text(foreign[2]) && Failure.Text(foreign[1]).Contains("404"),
            "a server that answers with an error is not a lost connection");
        Require(Failure.Text(Windows(32)) != Failure.Text(Windows(112)), "a busy file is not a full disk");
        Require(Failure.Text(new InvalidOperationException("Sequence contains no elements")) == "Неожиданная ошибка: Sequence contains no elements",
            "anything else is shown as unexpected");
    }
    // Starting at sign-in: a Task Scheduler task of the user's own, under a test name, and
    // registry keys of the test's own, so the real autostart is not touched.
    {
        var id = Guid.NewGuid().ToString("N");
        var keys = @"Software\SparkSay-test-" + id;
        var login = new LoginLaunch("SparkSay test " + id, keys + @"\Run", keys + @"\Approved");
        var versions = Path.Combine(folder, "Versions");
        var running = Path.Combine(folder, "Program Files & more", "SparkSay.exe");
        var older = Path.Combine(versions, "1.0.0", "SparkSay.exe");
        var own = Path.Combine(folder, "Source", "SparkSay.exe");
        foreach (var file in new[] { running, older, own })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "");
        }
        void WriteEntry(string target)
        {
            using var run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(keys + @"\Run");
            run.SetValue("SparkSay", LoginLaunch.Command(target));
        }
        try
        {
            login.Set(running);
            var task = login.ReadTask();
            Require(task is { Enabled: true, Arguments: "--background" } && task.Command == running && login.RunEntry() == null,
                "turning it on registers an enabled sign-in task for this copy, with no Run entry");
            var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
            Require(task!.Xml.Contains("<LogonTrigger>") && task.Xml.Contains("<UserId>" + sid + "</UserId>")
                && task.Xml.Contains("<Priority>4</Priority>") && task.Xml.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>")
                && task.Xml.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>")
                && !task.Xml.Contains("<StopIfGoingOnBatteries>true"),
                "the task starts at this user's sign-in, at normal priority, without a time limit, on battery too");

            login.Set(older);
            login.Refresh(running, versions);
            Require(login.ReadTask()?.Command == running, "a task pointing at an older installed version moves to the running copy");
            dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
            scheduler.Connect();
            login.Set(Path.Combine(folder, "removed", "SparkSay.exe"));
            scheduler.GetFolder("\\").GetTask(login.TaskName).Enabled = false;
            login.Refresh(running, versions);
            Require(login.ReadTask() is { Enabled: false } moved && moved.Command == running,
                "a task pointing at a removed copy moves to the running one and stays turned off if it was");

            login.Set(own);
            login.Refresh(running, versions);
            Require(login.ReadTask()?.Command == own, "a task pointing at another existing copy outside the versions folder is kept");

            login.DeleteTask();
            WriteEntry(own);
            login.Refresh(running, versions);
            Require(login.ReadTask() is { Enabled: true } kept && kept.Command == own && login.RunEntry() == null,
                "a Run entry from an earlier version becomes a task for the same copy, and the entry is removed");

            login.DeleteTask();
            WriteEntry(older);
            login.Refresh(running, versions);
            Require(login.ReadTask()?.Command == running && login.RunEntry() == null,
                "a Run entry pointing at an older version becomes a task for the running copy");

            login.DeleteTask();
            WriteEntry(older);
            using (var approved = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(keys + @"\Approved"))
                approved.SetValue("SparkSay", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            login.Refresh(running, versions);
            Require(login.ReadTask() == null && login.RunEntry() == LoginLaunch.Command(running),
                "an entry turned off in Task Manager stays an entry, still moved to the running copy");

            login.Set(running);
            using (var approved = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(keys + @"\Approved"))
                Require(login.RunEntry() == null && approved?.GetValue("SparkSay") == null && login.ReadTask() != null,
                    "turning it on again replaces the entry and its Task Manager switch with the task");

            login.Set(null);
            login.Refresh(running, versions);
            Require(login.ReadTask() == null && login.RunEntry() == null, "turning it off removes the task, and nothing comes back");
        }
        finally
        {
            login.DeleteTask();
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(keys, throwOnMissingSubKey: false);
        }
    }
    Console.WriteLine("Settings, dictionary, statistics and history tests passed.");
}
finally
{
    File.Delete(preferences);
    File.Delete(statistics);
    Directory.Delete(folder, true);
}

// Answers any request with a body that arrives in pieces, with a pause before each,
// and may stop arriving for good after some of them.
sealed class Trickle(byte[] data, int pieces, int pauseMs, int stallAfter) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation) =>
        Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StreamContent(new Body(data, pieces, pauseMs, stallAfter))
        });
    private sealed class Body(byte[] data, int pieces, int pauseMs, int stallAfter) : Stream
    {
        private int position, sent;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => position;
            set => throw new NotSupportedException();
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellation = default)
        {
            if (sent == stallAfter)
                await Task.Delay(Timeout.Infinite, cancellation);
            if (position == data.Length)
                return 0;
            if (pauseMs > 0)
                await Task.Delay(pauseMs, cancellation);
            int count = Math.Min(Math.Min(buffer.Length, (data.Length + pieces - 1) / pieces), data.Length - position);
            data.AsSpan(position, count).CopyTo(buffer.Span);
            position += count;
            sent++;
            return count;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellation) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellation).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, default).GetAwaiter().GetResult();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
