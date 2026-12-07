using System.Text.Json;
using SparkSay;

// Plays a dictation through the real transcript and live-delivery code, word by word,
// and checks that text reaches the field while the user is still speaking, in every
// configuration that has broken before: no dictionary, one-word and phrase rules.
int failures = 0;
void Require(bool condition, string message)
{
    Console.WriteLine((condition ? "PASS " : "FAIL ") + message);
    if (!condition)
        failures++;
}

const string speech = "привет это пример диктовки про спарк и вижуал студио и ещё немного текста в конце";
Scenario("no dictionary", []);
Scenario("one-word rule", [new("спарк", "Spark")]);
Scenario("phrase rule", [new("вижуал студио", "Visual Studio")]);
Scenario("several rules", [new("спарк", "Spark"), new("вижуал студио", "Visual Studio"), new("Вижуал-студио", "Visual Studio")]);
Scenario("rule at the very end", [new("в конце", "в финале")]);
Console.WriteLine(failures == 0 ? "Streaming delivery tests passed." : $"{failures} streaming delivery check(s) failed.");
return failures == 0 ? 0 : 1;

void Scenario(string name, List<ReplacementRule> rules)
{
    var settings = new UserSettings { Dictionary = rules };
    long clock = 0;
    var transcript = new Transcript(() => clock);
    var live = new LiveDelivery();
    string field = "";
    var writes = new List<(long At, string Text)>();
    var words = speech.Split(' ');
    const int wordGap = 320, step = 40;
    long speechEnds = words.Length * wordGap;

    void Offer()
    {
        var stable = string.Join(" ", transcript.Stable);
        if (live.Next(settings, field, stable, transcript.Final, clock) is not { } next)
            return;
        // The field accepts the write, as a working editor does.
        field = next.Text;
        live.Confirmed(next.Raw);
        writes.Add((clock, field));
    }
    // The recogniser repeats the growing hypothesis; a sentence is committed every 6 words.
    int committedWords = 0;
    for (clock = 0; clock <= speechEnds + 1500; clock += step)
    {
        int heard = (int)Math.Min(words.Length, clock / wordGap);
        if (clock <= speechEnds)
        {
            if (heard - committedWords >= 6)
            {
                transcript.Consume(Event("commit", words[committedWords..(committedWords + 6)]));
                committedWords += 6;
            }
            transcript.Consume(Event("partial", words[committedWords..heard]));
        }
        else if (committedWords < words.Length)
        {
            transcript.Consume(Event("commit", words[committedWords..]));
            committedWords = words.Length;
        }
        Offer();
    }

    var expected = settings.ApplyDictionary(speech);
    var during = writes.Where(w => w.At < speechEnds).ToList();
    Require(during.Count >= 5, $"{name}: text reaches the field while speaking ({during.Count} writes before the end)");
    Require(during.Count > 0 && during[0].At < speechEnds / 3,
        $"{name}: the first words arrive early (at {(during.Count > 0 ? during[0].At : -1)} ms of {speechEnds})");
    Require(writes.Zip(writes.Skip(1)).All(p => p.Second.Text.StartsWith(p.First.Text, StringComparison.Ordinal)),
        $"{name}: every write only appends");
    Require(field == expected, $"{name}: the field ends with the full text \"{field}\"");
    foreach (var rule in rules)
        Require(!during.Any(w => w.Text.Contains(rule.From, StringComparison.OrdinalIgnoreCase)
            && !expected.Contains(rule.From, StringComparison.OrdinalIgnoreCase)),
            $"{name}: \"{rule.From}\" never appears unreplaced");
}

static string Event(string type, string[] words) =>
    JsonSerializer.Serialize(new[] { new { type, open = words.Select(text => new { text }), words = words.Select(text => new { text }) } });
