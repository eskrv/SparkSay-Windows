using SparkSay;
using System.Security.Cryptography;
using System.IO;
using System.Net.Http;
using System.Text;
static void Check(bool condition, string what)
{
    if (!condition)
        throw new Exception(what);
}
Check(AdditionalModels.Catalog.Count == 5, "five catalog models");
Check(AdditionalModels.Catalog.Sum(x => x.Artifacts.Count) == 9, "exact nine artifacts");
Check(AdditionalModels.Catalog.All(x => x.Artifacts.All(a => a.Source.Scheme == "https" && a.Sha256.Length == 64 && a.SizeBytes > 0)),
    "pinned HTTPS artifacts");
Check(AdditionalModels.Find("parakeet-tdt-0.6b-v3-int8")!.SizeBytes == 670576784, "Parakeet exact size");
Check(!BatchRecognizer.HasSignal(new float[320]), "silent PCM");
Check(BatchRecognizer.HasSignal(new float[] { 0, .001f }), "speech signal");
var pcm = new float[31 * 16000];
Array.Fill(pcm, 0.01f);
Array.Clear(pcm, 28 * 16000, 640);
var length = BatchRecognizer.SegmentLength(pcm, 0, 30 * 16000);
Check(length >= 28 * 16000 && length < 29 * 16000, "quiet segmentation");
var temp = Path.Combine(Path.GetTempPath(), "sparksay-model-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    var bytes = new byte[] { 1, 2, 3, 4 };
    var path = Path.Combine(temp, "fixture");
    File.WriteAllBytes(path, bytes);
    var artifact = new BatchArtifact("fixture",
        new Uri("https://example.invalid/fixture"),
        bytes.Length,
        Convert.ToHexString(SHA256.HashData(bytes)));
    AdditionalModels.VerifyArtifact(path, artifact);
    File.WriteAllBytes(path, new byte[] { 1, 2, 3, 5 });
    try
    {
        AdditionalModels.VerifyArtifact(path, artifact);
        throw new Exception("wrong hash accepted");
    }
    catch (InvalidDataException) { }
    var incomplete = AdditionalModels.Find("whisper-tiny")!;
    var incompleteDir = Path.Combine(temp, incomplete.Id);
    Directory.CreateDirectory(incompleteDir);
    File.WriteAllText(Path.Combine(incompleteDir, "ggml-tiny.bin"), "fixture");
    Check(AdditionalModels.IsDamaged(incomplete, temp) && !AdditionalModels.IsInstalled(incomplete, temp),
        "incomplete model repair status");
    AdditionalModels.Remove(incomplete, temp);
    Check(!Directory.Exists(incompleteDir), "incomplete model removed");
    var owned = Path.Combine(temp, ".download-" + Guid.NewGuid().ToString("N"));
    var unrelated = Path.Combine(temp, ".download-not-a-uuid");
    Directory.CreateDirectory(owned);
    Directory.CreateDirectory(unrelated);
    AdditionalModels.RecoverInterruptedWork(temp);
    Check(!Directory.Exists(owned) && Directory.Exists(unrelated), "staging recovery only owns UUID paths");
    Directory.Delete(unrelated);
    Console.WriteLine("PASS catalog parity, exact sizes, hash verification, silence, quiet segmentation, repair status and cleanup");
    // A verified model file is not hashed again until it changes.
    var trusted = Path.Combine(temp, "trusted-fixture");
    File.WriteAllBytes(trusted, bytes);
    Check(!VerifiedFiles.IsCurrent(trusted), "unverified file is not trusted");
    VerifiedFiles.Remember(trusted);
    Check(VerifiedFiles.IsCurrent(trusted), "verified file is trusted while unchanged");
    File.WriteAllBytes(trusted, new byte[] { 9, 9, 9, 9, 9 });
    Check(!VerifiedFiles.IsCurrent(trusted), "changed file must be verified again");
    VerifiedFiles.Remember(trusted);
    VerifiedFiles.Forget(temp);
    Check(!VerifiedFiles.IsCurrent(trusted), "removal forgets the folder");
    // Long recordings need time proportional to their length to decode.
    Check(BatchRecognizer.FinishLimit(TimeSpan.Zero) >= TimeSpan.FromMinutes(2)
        && BatchRecognizer.FinishLimit(TimeSpan.FromMinutes(15)) >= TimeSpan.FromMinutes(45),
        "decode limit grows with the recording");
    Console.WriteLine("PASS verification cache and decode limit");
    // A model that passed its checks and still does not load (not enough memory, say), and a
    // missing whisper.cpp: the library's own messages are English and say nothing the user could
    // act on. A process looks for whisper.cpp once, so the check without it runs in its own.
    bool noLibrary = args.FirstOrDefault() == "--no-library";
    if (noLibrary)
        Whisper.net.LibraryLoader.RuntimeOptions.RuntimeLibraryOrder = [];
    var tiny = AdditionalModels.Find("whisper-tiny")!;
    var weights = Path.Combine(temp, tiny.Id, tiny.Artifacts[0].FileName);
    Directory.CreateDirectory(Path.GetDirectoryName(weights)!);
    using (var empty = File.Create(weights))
        empty.SetLength(tiny.SizeBytes);
    VerifiedFiles.Remember(weights);
    try
    {
        using var broken = new BatchRecognizer(tiny, "ru", temp);
        throw new Exception("a model that cannot be loaded was accepted");
    }
    catch (Exception ex)
    {
        Check(Failure.Text(ex) == (noLibrary
            ? "Не найдена часть SparkSay, которая распознаёт речь. Скачайте SparkSay заново."
            : "Модель «Whisper Tiny» не загрузилась. Закройте лишние программы или выберите другую модель."),
            "what cannot be loaded is named: " + ex);
    }
    AdditionalModels.Remove(tiny, temp);
    if (noLibrary)
        return;
    using (var other = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--no-library") { UseShellExecute = false })!)
    {
        other.WaitForExit();
        Check(other.ExitCode == 0, "a missing whisper.cpp is reported");
    }
    Console.WriteLine("PASS a model or a library that cannot be loaded is reported in words");
    // "Auto" chooses only between the languages offered in the settings, whatever else the model
    // takes the speech for. The stand-in writes the name of the language it was told to use.
    var spoken = new float[3 * 16000];
    for (int i = 0; i < spoken.Length; i++)
        spoken[i] = i % 100 < 50 ? .1f : -.1f;
    foreach (var (language, heard, expected) in new[]
    {
        ("", new[] { "de", "en", "ru" }, "en"),
        ("", new[] { "de", "ru", "en" }, "ru"),
        ("en", new[] { "de", "ru", "en" }, "en"),
        ("ru", new[] { "de", "en", "ru" }, "ru"),
    })
    {
        Directory.CreateDirectory(Path.GetDirectoryName(weights)!);
        StandInWhisper.Write(weights, tiny.SizeBytes, heard);
        VerifiedFiles.Remember(weights);
        using (var recognizer = new BatchRecognizer(tiny, language, temp))
        {
            recognizer.Push(spoken);
            var written = await recognizer.FinishAsync();
            Check(written == expected,
                $"language \"{language}\", heard {string.Join(" > ", heard)}: \"{written}\" instead of \"{expected}\"");
        }
        BatchRecognizer.ClearCache();
        AdditionalModels.Remove(tiny, temp);
    }
    Console.WriteLine("PASS automatic choice between the offered languages only");
    var russianArg = args.FirstOrDefault(a => a.StartsWith("--ru=", StringComparison.Ordinal));
    var modelIds = args.Where(a => !a.StartsWith("--ru=", StringComparison.Ordinal)).ToArray();
    if (modelIds.Length > 0)
    {
        using var client = new HttpClient();
        var wave = russianArg != null
            ? File.ReadAllBytes(russianArg[5..])
            : await client.GetByteArrayAsync("https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/resolve/ed5d745623472f97cfc2e6c2916ee248798fc5a8/test_wavs/en.wav");
        if (russianArg == null)
            Check(wave.Length == 184608
                && Convert.ToHexString(SHA256.HashData(wave)).Equals("148b936b43ce7c546a866e64da059f0458aee2d65e617f16e9d94f06e8d99ed6",
                    StringComparison.OrdinalIgnoreCase),
                "official speech fixture hash");
        using var reader = new BinaryReader(new MemoryStream(wave));
        Check(Encoding.ASCII.GetString(reader.ReadBytes(4)) == "RIFF", "wave RIFF");
        reader.ReadUInt32();
        Check(Encoding.ASCII.GetString(reader.ReadBytes(4)) == "WAVE", "wave header");
        float[] speech = [];
        int sampleRate = 0;
        while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
        {
            var chunk = Encoding.ASCII.GetString(reader.ReadBytes(4));
            int size = reader.ReadInt32();
            long next = reader.BaseStream.Position + size + (size & 1);
            if (chunk == "fmt ")
            {
                Check(reader.ReadInt16() == 1, "PCM");
                Check(reader.ReadInt16() == 1, "mono");
                sampleRate = reader.ReadInt32();
                Check(sampleRate >= 8000 && sampleRate <= 48000, "sample rate");
                reader.ReadInt32();
                reader.ReadInt16();
                Check(reader.ReadInt16() == 16, "PCM16");
            }
            else if (chunk == "data")
            {
                speech = new float[size / 2];
                for (int i = 0; i < speech.Length; i++)
                    speech[i] = reader.ReadInt16() / 32768f;
            }
            reader.BaseStream.Position = next;
        }
        if (sampleRate != 16000)
        {
            var resampled = new float[(int)((long)speech.Length * 16000 / sampleRate)];
            for (int i = 0; i < resampled.Length; i++)
            {
                double source = (double)i * sampleRate / 16000;
                int j = Math.Min((int)source, speech.Length - 1);
                int k = Math.Min(j + 1, speech.Length - 1);
                double f = source - j;
                resampled[i] = (float)(speech[j] * (1 - f) + speech[k] * f);
            }
            speech = resampled;
        }
        Check(speech.Length > 16000, "speech length");
        foreach (var id in modelIds)
        {
            var model = AdditionalModels.Find(id) ?? throw new Exception("Unknown model");
            Console.WriteLine("Download: " + model.Title);
            await AdditionalModels.DownloadAsync(model, null, CancellationToken.None, temp);
            Check(AdditionalModels.IsInstalled(model, temp), "installed");
            using (var engine = new BatchRecognizer(model, russianArg == null ? "en" : "ru", temp))
            {
                engine.Push(speech);
                var recognized = await engine.FinishAsync();
                Check(!string.IsNullOrWhiteSpace(recognized), "actual speech recognized");
                if (russianArg != null)
                {
                    var lower = recognized.ToLowerInvariant();
                    Check(new[] { "провер", "локальн", "распознав", "реч", "программ", "работ", "интернет" }.Count(lower.Contains) >= 3,
                        "Russian fixture recognizable");
                }
                Console.WriteLine("PASS SPEECH: " + model.Title + " => " + recognized);
            }
            AdditionalModels.Remove(model, temp);
            Check(!AdditionalModels.IsInstalled(model, temp), "removal");
        }
    }
}
finally
{
    if (Path.GetFileName(temp).StartsWith("sparksay-model-test-", StringComparison.Ordinal))
        Directory.Delete(temp, true);
}
