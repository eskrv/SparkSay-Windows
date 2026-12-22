namespace SparkSay;

// Keeps what the insertion reports, away from the journal of the installed SparkSay.
internal static class DeliveryLog
{
    internal static readonly List<string> Lines = [];
    internal static void Write(string message)
    {
        lock (Lines)
            Lines.Add(message);
    }
}
