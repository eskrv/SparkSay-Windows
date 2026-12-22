// The streaming engine on recorded speech: the text of ordinary clips, voices the model writes
// no words for, long silence, the language it reports, stopping it, and a model that does not load.
// Needs the base model in the data folder and the QA clips (*-synthetic-qa.wav,
// mixed-language-qa.wav) next to this project. Neither is in git.
using SparkSay;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

Console.OutputEncoding = Encoding.UTF8;
const int Rate = 16000;
const string Russian = "Это проверка локального распознавания речи. Программа работает без интернета.";
const string English = "This is a test of local speech recognition. The application works without the internet.";
int failures = 0;
void Check(bool condition, string what)
{
    Console.WriteLine((condition ? "PASS  " : "FAIL  ") + what);
    if (!condition)
        failures++;
}

var folder = Path.GetDirectoryName(Path.GetDirectoryName(ThisFile()))!;
var clips = new[] { "russian-synthetic-qa.wav", "english-synthetic-qa.wav", "mixed-language-qa.wav" }
    .Select(name => Path.Combine(folder, name)).ToArray();
if (!ModelFiles.Available || !clips.All(File.Exists))
{
    Console.WriteLine($"FAIL  this check needs {ModelFiles.Asr}, {ModelFiles.Vad} and {string.Join(", ", clips)}");
    return 1;
}
var russian = ReadWave(clips[0]);
var english = ReadWave(clips[1]);
var silence = new float[Rate];

// Ordinary clips keep their text.
var plain = Recognise(russian);
Check(plain.Text == Russian, $"Russian clip: {plain.Text}");
Check(plain.Languages.Count == 0, $"Russian clip reports no other language: [{string.Join(", ", plain.Languages)}]");
var other = Recognise(english);
Check(other.Text == English, $"English clip: {other.Text}");
var mixed = Recognise(ReadWave(clips[2]));
Check(mixed.Text == $"{Russian} {English} {Russian}", $"mixed clip: {mixed.Text}");

// Six voices at once: speech to the voice detector, no words to the model.
var babble = Babble(russian, 90);
var crowd = Recognise(babble);
double early = Longest(crowd.Pushes.Where(p => p.At < 25));
double late = Longest(crowd.Pushes.Where(p => p.At >= 25));
Check(crowd.Text.Length < 20, $"voices without words: \"{crowd.Text}\"");
Check(late <= 2 * early + 100, $"the longest push stays as short as at the start: {early:F0} ms, then {late:F0} ms");
Check(crowd.MostKept <= 35 * Rate, $"held audio stays bounded: {crowd.MostKept / (double)Rate:F0} s");
Check(crowd.FinishMilliseconds <= 2 * early + 100, $"finish stays short: {crowd.FinishMilliseconds:F0} ms");

// Speech after such voices is written whole, and its sentences are not cut.
foreach (var seconds in new[] { 18, 40 })
{
    var after = Recognise([.. babble[..(seconds * Rate)], .. silence, .. russian]);
    Check(after.Text == Russian, $"speech after {seconds} s of voices: {after.Text}");
    Check(after.Commits.All(c => c.TrimEnd().EndsWith('.')), $"its sentences are whole: {string.Join(" | ", after.Commits)}");
}
// A few words, then such voices: the words stay, and the model does not go on guessing.
foreach (var seconds in new[] { 0.9, 2.2 })
{
    var before = Recognise([.. russian[..(int)(seconds * Rate)], .. babble[..(45 * Rate)]]);
    Check(before.Text.StartsWith("Это", StringComparison.Ordinal) && before.Text.Length < 120,
        $"voices after {seconds} s of speech: {before.Text}");
    Check(before.MostKept <= 35 * Rate, $"held audio stays bounded: {before.MostKept / (double)Rate:F0} s");
}

// A long silence is not kept either, and the speech after it is written.
var quiet = Recognise([.. new float[180 * Rate], .. russian]);
Check(quiet.Text == Russian, $"speech after three minutes of silence: {quiet.Text}");
Check(quiet.MostKept <= 35 * Rate, $"held audio stays bounded: {quiet.MostKept / (double)Rate:F0} s");

// Stopping from another thread: minutes of audio in one push end soon.
using (var asr = new TinyAsr("auto"))
{
    var push = Task.Run(() => asr.Push(babble));
    await Task.Delay(1500);
    Check(!push.IsCompleted, "the long push is running");
    var stop = Stopwatch.StartNew();
    asr.Abort();
    asr.Abort();
    var error = await Record(push);
    Check(error is OperationCanceledException && stop.ElapsedMilliseconds < 500,
        $"stopped after {stop.ElapsedMilliseconds} ms: {error?.GetType().Name ?? "no exception"}");
    Check(await Record(Task.Run(() => asr.Push(silence))) is OperationCanceledException, "a later push is refused");
    Check(await Record(Task.Run(asr.Finish)) is OperationCanceledException, "a later finish is refused");
    asr.Dispose();
    asr.Abort();
}
using (var asr = new TinyAsr("auto"))
{
    asr.Push(babble[..(19 * Rate)]);
    var whole = Stopwatch.StartNew();
    asr.Finish();
    double unstopped = whole.Elapsed.TotalMilliseconds;
    using var stopped = new TinyAsr("auto");
    stopped.Push(babble[..(19 * Rate)]);
    var finish = Task.Run(stopped.Finish);
    await Task.Delay((int)(unstopped / 5));
    var stop = Stopwatch.StartNew();
    stopped.Abort();
    var error = await Record(finish);
    Check(error is OperationCanceledException && stop.Elapsed.TotalMilliseconds < unstopped / 2,
        $"a finish of {unstopped:F0} ms stopped after {stop.ElapsedMilliseconds} ms: {error?.GetType().Name ?? "no exception"}");
}
Check(Recognise(russian).Text == Russian, "the next recording is recognised as before");
TinyAsr.ClearCache();

// The engine's own words are English: they go to the journal, and the user reads what to do.
var installed = ModelFiles.Asr;
ModelFiles.Asr = Path.GetTempFileName();
try
{
    File.WriteAllText(ModelFiles.Asr, "not a model");
    var error = await Record(Task.Run(() => new TinyAsr("auto").Dispose()));
    Check(error is InvalidOperationException { Message: "Модель TinyASR не загрузилась. Скачайте её заново в настройках." },
        $"a model that does not load says so: {error?.Message}");
    Check(DeliveryLog.Lines.Any(l => l.StartsWith("recognition:model-load-failed not a tinyasr model", StringComparison.Ordinal)),
        $"the journal has the reason: {string.Join("; ", DeliveryLog.Lines)}");
}
finally
{
    File.Delete(ModelFiles.Asr);
    ModelFiles.Asr = installed;
}
DeliveryLog.Lines.Clear();
var closed = new TinyAsr("auto");
closed.Dispose();
Check(await Record(Task.Run(() => closed.Push(silence))) is InvalidOperationException { Message: "Ошибка распознавания" }
    && DeliveryLog.Lines.Contains("recognition:no-result"), $"no result from the engine is in the journal: {string.Join("; ", DeliveryLog.Lines)}");

Console.WriteLine(failures == 0 ? "All engine checks passed." : $"{failures} engine checks failed.");
return failures == 0 ? 0 : 1;

static string ThisFile([CallerFilePath] string path = "") => path;

// The third longest: once or twice the computer itself may have been busy.
static double Longest(IEnumerable<(double At, double Milliseconds)> pushes) =>
    pushes.Select(p => p.Milliseconds).OrderDescending().ElementAt(2);

static async Task<Exception?> Record(Task task)
{
    try
    {
        await task;
        return null;
    }
    catch (Exception ex)
    {
        return ex;
    }
}

// Pushed in blocks of 80 ms, as the microphone gives them.
static Heard Recognise(float[] audio)
{
    using var asr = new TinyAsr("auto");
    var heard = new Heard();
    var timer = new Stopwatch();
    for (int i = 0; i < audio.Length; i += 1280)
    {
        var block = audio[i..Math.Min(i + 1280, audio.Length)];
        timer.Restart();
        asr.Push(block);
        heard.Pushes.Add((i / (double)Rate, timer.Elapsed.TotalMilliseconds));
        heard.MostKept = Math.Max(heard.MostKept, asr.KeptSamples);
        heard.Read(asr.LastEvents);
    }
    timer.Restart();
    heard.Text = asr.Finish();
    heard.FinishMilliseconds = timer.Elapsed.TotalMilliseconds;
    heard.Read(asr.LastEvents);
    return heard;
}

// Six copies of the speech over each other, without its pauses.
static float[] Babble(float[] speech, int seconds)
{
    var voiced = speech.Chunk(320).Where(c => c.Sum(v => v * v) / c.Length > 1e-4f).SelectMany(c => c).ToArray();
    var result = new float[seconds * Rate];
    for (int i = 0; i < result.Length; i++)
        for (int j = 0; j < 6; j++)
            result[i] += voiced[(i % voiced.Length + j * voiced.Length / 6 + j * 977) % voiced.Length] / 3;
    return result;
}

static float[] ReadWave(string path)
{
    using var reader = new BinaryReader(File.OpenRead(path));
    reader.ReadBytes(12);
    while (true)
    {
        var id = Encoding.ASCII.GetString(reader.ReadBytes(4));
        int size = reader.ReadInt32();
        if (id == "data")
            return reader.ReadBytes(size).Chunk(2).Select(b => BitConverter.ToInt16(b) / 32768f).ToArray();
        reader.BaseStream.Position += size + size % 2;
    }
}

sealed class Heard
{
    internal string Text = "";
    internal readonly List<string> Commits = [];
    internal readonly List<string> Languages = [];
    internal readonly List<(double At, double Milliseconds)> Pushes = [];
    internal double FinishMilliseconds;
    internal int MostKept;
    internal void Read(string events)
    {
        using var json = JsonDocument.Parse(events);
        foreach (var e in json.RootElement.EnumerateArray())
        {
            if (e.GetProperty("type").GetString() == "commit" && e.GetProperty("words").GetArrayLength() > 0)
                Commits.Add(string.Join(" ", e.GetProperty("words").EnumerateArray().Select(w => w.GetProperty("text").GetString())));
            else if (e.GetProperty("type").GetString() == "language")
                Languages.Add(e.GetProperty("lang").GetString()!);
        }
    }
}
