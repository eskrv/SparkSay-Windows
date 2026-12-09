using SparkSay;
using System.Text.Json;
static void Check(bool condition, string error)
{
    if (!condition)
        throw new Exception(error);
}
static string Event(string type, params string[] words) => JsonSerializer.Serialize(new[] { new { type, open = words.Select(text => new { text }), words = words.Select(text => new { text }) } });
long clock = 0;
var transcript = new Transcript(() => clock);
transcript.Consume(Event("partial", "one", "two"));
for (int i = 0; i < 25; i++) Check(transcript.Stable.Count == 0, "Getter must not accelerate confirmation");
clock = 199;
transcript.Consume("[]");
Check(transcript.Stable.Count == 0, "Do not confirm before interval");
clock = 200;
Check(transcript.Stable.SequenceEqual(new[] { "one", "two" }), "Unchanged full-context words can flow without a new event");
transcript.Consume(Event("partial", "one", "two", "three"));
Check(transcript.Stable.SequenceEqual(new[] { "one", "two" }), "New word waits independently");
clock = 400;
Check(transcript.Stable.SequenceEqual(new[] { "one", "two", "three" }), "New word ready after 200ms");
transcript.Consume(Event("partial", "won", "two", "three"));
Check(transcript.Stable.Count == 0, "Revision clears confirmations");
transcript.Consume(Event("commit", "one", "two"));
Check(transcript.Final == "one two", "Commit exact");
transcript.Consume(Event("partial", "three", "four"));
Check(transcript.Stable.SequenceEqual(new[] { "one", "two" }), "New partial does not alter committed words");
transcript.Consume("[{\"type\":\"partial\",\"open\":[],\"tail\":[{\"text\":\"three\"},{\"text\":\"four\"}]}]");
clock = 750;
Check(transcript.Stable.SequenceEqual(new[] { "one", "two", "three" }), "Raw tail holds its last unfinished word");
Check(TranscriptDelivery.Next("one two", "won two three", "") == null, "Uncommitted revision must not rewrite text");
Check(TranscriptDelivery.Next("one two", "one two three", "") == "one two three", "Append continues live");
Check(TranscriptDelivery.Next("one two", "one too three", "one too three") == "one too three", "Committed correction allowed");
Check(TranscriptDelivery.Next("one", "ones two", "") == null, "Do not replace a word with an unstable hypothesis");
Console.WriteLine("Streaming transcript regressions passed");
var revision = new LiveRevisionPolicy();
Check(revision.Next("one two", "won two three", "", 0) == null, "Wait for sustained revision");
Check(revision.Next("one two", "won two three four", "", 449) == null, "No premature correction");
Check(revision.Next("one two", "won two three four five", "", 450) == "won two three four five",
    "Resume stream without waiting for committed sentence");
Check(revision.Next("one two", "won two three", "", 1000) == null, "New revision");
Check(revision.Next("one two", "one too three", "", 1700) == null, "Changed correction resets age");
Check(revision.Next("one two", "one two three", "", 1750) == "one two three", "Ordinary append immediately");
Console.WriteLine("Bounded revision regressions passed");

revision.Reset();
Check(revision.Next("one two three four", "won two three four five", "", 2000) == "one two three four five",
    "Unique unchanged tail allows immediate append without selection");
revision.Reset();
Check(revision.Next("one two three four", "won too tree fore five", "", 3000) == null, "Wait for large ambiguous revision");
Check(revision.Next("one two three four", "won too tree fore five six", "", 3899) == null, "No premature large revision");
Check(revision.Next("one two three four", "won too tree fore five six", "", 3900) == "won too tree fore five six",
    "Bounded fallback prevents indefinite stall");
Check(revision.Next("one two three four",
    "won two three four five six",
    "won two three four five six",
    4010) == "one two three four five six",
    "Keep streaming across earlier committed change");
Check(revision.Next("one two three four", "one two three four five", "", 4020) == "one two three four five", "Append still immediate");
Console.WriteLine("Anchor and bounded correction regressions passed");

// Clipboard recovery must not duplicate text that already reached the field.
Check(TranscriptDelivery.Recovery("", "Привет, как дела?") == ("Привет, как дела?", RecoveryKind.Full),
    "Nothing delivered: copy everything");
Check(TranscriptDelivery.Recovery("Привет, как", "Привет, как дела?") == (" дела?", RecoveryKind.Remainder),
    "Delivered prefix: copy only the remainder");
Check(TranscriptDelivery.Recovery("привет как", "Привет, как дела?") == ("Привет, как дела?", RecoveryKind.Replace),
    "Diverged field: copy the full text and say so");
Check(TranscriptDelivery.Recovery("привет мир как", "привет мир") == ("привет мир", RecoveryKind.Replace),
    "Field holds extra words: copy the full text and say so");
Console.WriteLine("Clipboard recovery plan passed");

// A final text that was refused (keys of the shortcut still down, the editor not ready)
// is given to the field again, whether it is streamed or inserted whole: the insertion
// mode is not part of the decision.
Check(TranscriptDelivery.RetryFinal(0, hasTarget: true, complete: false, failed: false)
    && TranscriptDelivery.RetryFinal(2, hasTarget: true, complete: false, failed: false),
    "A refused final text is tried again");
Check(!TranscriptDelivery.RetryFinal(3, hasTarget: true, complete: false, failed: false), "Three more attempts at most");
Check(!TranscriptDelivery.RetryFinal(0, hasTarget: true, complete: true, failed: false), "A delivered text is not sent again");
Check(!TranscriptDelivery.RetryFinal(0, hasTarget: true, complete: false, failed: true), "A failed delivery is not repeated");
Check(!TranscriptDelivery.RetryFinal(0, hasTarget: false, complete: false, failed: false), "No field, no attempt");
Console.WriteLine("Final delivery retries passed");
