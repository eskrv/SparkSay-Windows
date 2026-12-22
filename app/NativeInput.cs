using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
namespace SparkSay;

// How much of the input Windows took. After None the field certainly got nothing.
internal enum Sent
{
    None, Part, All
}

// Ordinary keyboard input for whatever has the keyboard. Checking that this is the right
// field is up to the caller.
internal static class NativeInput
{
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        internal uint Type;
        internal INPUTUNION Union;
    }
    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)] internal KEYBDINPUT Keyboard;
        [FieldOffset(0)] internal MOUSEINPUT Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        internal ushort Vk, Scan;
        internal uint Flags, Time;
        internal UIntPtr Extra;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        internal int X, Y;
        internal uint MouseData, Flags, Time;
        internal UIntPtr Extra;
    }
    private const uint Extended = 1, Up = 2, Unicode = 4;
    internal const ushort Backspace = 0x08, Shift = 0x10, Ctrl = 0x11, Left = 0x25, Right = 0x27, V = 0x56;
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int cbSize);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    // Shift, Ctrl, Alt or Win is down: typed text would turn into shortcuts.
    internal static bool ModifiersHeld() => new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c }.Any(k => (GetAsyncKeyState(k) & 0x8000) != 0);

    private static INPUT Key(ushort vk, ushort scan, uint flags) => new()
    {
        Type = 1,
        Union = new INPUTUNION { Keyboard = new KEYBDINPUT { Vk = vk, Scan = scan, Flags = flags } }
    };
    // One call, so that no key the user presses can come in between.
    private static Sent Send(INPUT[] inputs)
    {
        uint taken = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        return taken == inputs.Length ? Sent.All : taken == 0 ? Sent.None : Sent.Part;
    }
    internal static Sent Type(string text)
    {
        var inputs = new INPUT[text.Length * 2];
        for (int i = 0; i < text.Length; i++)
        {
            inputs[i * 2] = Key(0, text[i], Unicode);
            inputs[i * 2 + 1] = Key(0, text[i], Unicode | Up);
        }
        return Send(inputs);
    }
    // Presses a key this many times, with another one held meanwhile if asked.
    internal static Sent Press(ushort key, int times = 1, ushort hold = 0)
    {
        // Without the flag an arrow is the one on the number pad, where Shift means something else.
        uint flags = key is Left or Right ? Extended : 0;
        var inputs = new List<INPUT>();
        if (hold != 0)
            inputs.Add(Key(hold, 0, 0));
        for (int i = 0; i < times; i++)
        {
            inputs.Add(Key(key, 0, flags));
            inputs.Add(Key(key, 0, flags | Up));
        }
        if (hold != 0)
            inputs.Add(Key(hold, 0, Up));
        return Send(inputs.ToArray());
    }
}

// One paste through the clipboard, after which the user gets their own content back.
internal static class ClipboardPaste
{
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    private static readonly object Gate = new();
    private static DataObject? saved;
    // The clipboard as it was right after our text was put there; 0 when there is none.
    private static uint sequence;
    // Common formats are kept; Windows derives the plain-text and bitmap variants from them.
    // "Preferred DropEffect" keeps a cut in Explorer a cut.
    private static readonly string[] KeptFormats = { "UnicodeText",
        "HTML Format",
        "Rich Text Format",
        "FileDrop",
        "Preferred DropEffect",
        "DeviceIndependentBitmap",
        "PNG" };
    private const long Budget = 16 * 1024 * 1024;

    // A copy of what the user had on the clipboard, or null when it cannot be kept faithfully.
    private static DataObject? Copy()
    {
        var current = Clipboard.GetDataObject();
        var copy = new DataObject();
        if (current == null)
            return copy;
        var available = current.GetFormats(false);
        if (available.Length == 0)
            return copy;
        long budget = Budget;
        int kept = 0;
        foreach (var format in KeptFormats)
        {
            if (!available.Contains(format))
                continue;
            try
            {
                switch (current.GetData(format, false))
                {
                    case string text:
                        budget -= text.Length * 2L;
                        if (budget < 0)
                            return null;
                        copy.SetData(format, text);
                        kept++;
                        break;
                    case string[] files:
                        copy.SetData(format, files);
                        kept++;
                        break;
                    case MemoryStream stream:
                        budget -= stream.Length;
                        if (budget < 0)
                            return null;
                        copy.SetData(format, new MemoryStream(stream.ToArray()));
                        kept++;
                        break;
                }
            }
            catch (Exception ex) when (ex is ExternalException or OutOfMemoryException or NotSupportedException)
            {
                /* the program that owns this format did not deliver it: the others may do */
            }
        }
        return kept > 0 ? copy : null;
    }
    private static void Restore(DataObject content)
    {
        if (content.GetFormats(false).Length == 0)
            Clipboard.Clear();
        else
            Clipboard.SetDataObject(content, true);
    }

    // Puts the text on the clipboard. With `restorable` the user's content is remembered for
    // Finish; when it cannot be kept (a large screenshot, say) the clipboard is left alone.
    // False: there is nothing to paste, the caller types the text instead.
    // Our text stays out of clipboard history and cloud sync either way.
    internal static bool Prepare(string text, bool restorable)
    {
        DataObject? previous = null;
        uint placed = 0;
        bool finished = ClipboardText.Run(expired =>
        {
            if (restorable && (previous = Copy()) == null)
            {
                DeliveryLog.Write("clipboard:content-cannot-be-kept");
                return;
            }
            if (expired())
                return;
            var data = new DataObject();
            data.SetData(DataFormats.UnicodeText, text);
            foreach (var format in new[] { "ExcludeClipboardContentFromMonitorProcessing",
                "CanIncludeInClipboardHistory",
                "CanUploadToCloudClipboard" })
                data.SetData(format, new MemoryStream(new byte[4]));
            Clipboard.SetDataObject(data, true);
            placed = GetClipboardSequenceNumber();
            // Nobody waited for it: the text was typed meanwhile and must not stay here.
            if (expired() && previous != null)
                Restore(previous);
        });
        lock (Gate)
        {
            sequence = finished ? placed : 0;
            saved = finished && placed != 0 ? previous : null;
            return sequence != 0;
        }
    }
    // Only while our text is still the one on the clipboard.
    internal static Sent Paste()
    {
        lock (Gate)
            if (sequence == 0 || GetClipboardSequenceNumber() != sequence)
                return Sent.None;
        return NativeInput.Press(NativeInput.V, hold: NativeInput.Ctrl);
    }
    // The text has arrived: the user's own content returns, unless something else has
    // replaced ours in the meantime. Until this is called ours stays there to be pasted.
    internal static void Finish()
    {
        DataObject? previous;
        uint ours;
        lock (Gate)
        {
            (previous, ours) = (saved, sequence);
            (saved, sequence) = (null, 0);
        }
        if (previous == null || ours == 0)
            return;
        ClipboardText.Run(expired =>
        {
            if (expired() || GetClipboardSequenceNumber() != ours)
                return;
            Restore(previous);
            DeliveryLog.Write("apply:clipboard-restored");
        });
    }
}
