using System.Windows;
namespace SparkSay;

// The clipboard belongs to one program at a time, and reading it can mean waiting for
// the program that filled it. All work with it happens on a thread of its own and is
// given up when it takes too long, so neither the window nor a dictation can hang on it.
internal static class ClipboardText
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);

    // Runs the action where the clipboard can be used and returns whether it finished.
    // It is told when nobody waits for it any more: from then on it must not change anything.
    internal static bool Run(Action<Func<bool>> action, TimeSpan? limit = null)
    {
        var gate = new object();
        bool expired = false, done = false;
        var thread = new Thread(() =>
        {
            try
            {
                action(() =>
                {
                    lock (gate)
                        return expired;
                });
                done = true;
            }
            catch (Exception ex)
            {
                DeliveryLog.Write("clipboard:error " + ex.GetType().Name);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (thread.Join(limit ?? Limit))
            return done;
        lock (gate)
            expired = true;
        DeliveryLog.Write("clipboard:timeout");
        return false;
    }

    // Leaves the text on the clipboard for the user to paste.
    internal static bool TrySet(string text) => Run(expired =>
    {
        if (!expired())
            Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true);
    });
}
