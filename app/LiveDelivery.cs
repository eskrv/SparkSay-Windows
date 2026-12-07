namespace SparkSay;

// Decides what the field should hold while the user is still speaking.
// Without a dictionary the recognised words go in as they become stable. With one,
// the decision follows the recognised words and the field gets them with the
// replacements applied; trailing words that may start a longer rule wait.
internal sealed class LiveDelivery
{
    private readonly LiveRevisionPolicy revision = new();
    // The recognised text behind the last confirmed delivery (dictionary case).
    internal string Raw { get; private set; } = "";
    internal void Reset()
    {
        revision.Reset();
        Raw = "";
    }

    // What to write now, or null to wait. `delivered` is what the field already holds.
    internal (string Raw, string Text)? Next(UserSettings settings, string delivered, string stable, string committed, long now)
    {
        if (settings.Dictionary.Count == 0)
        {
            var next = revision.Next(delivered, stable, committed, now);
            return next == null ? null : (next, next);
        }
        var raw = revision.Next(Raw, stable, committed, now);
        if (raw == null)
            return null;
        raw = settings.WithoutPartialRule(raw);
        if (raw.Length == 0 || raw == Raw)
            return null;
        return (raw, settings.ApplyDictionary(raw));
    }

    // Called once the field is known to hold the text made from `raw`.
    internal void Confirmed(string raw) => Raw = raw;
}
