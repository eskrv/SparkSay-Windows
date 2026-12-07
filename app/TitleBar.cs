using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SparkSay;

// The system title bar takes the window's own colour, so it reads as one surface
// with the navigation, in the dark theme as well as the light one.
internal static class TitleBar
{
    private const int UseImmersiveDarkMode = 20, CaptionColor = 35, TextColor = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    internal static void Apply(Window window, bool dark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0)
            return;
        int on = dark ? 1 : 0;
        // Colours are 0x00BBGGRR.
        int caption = dark ? 0x00202020 : 0x00EEEEEE;
        int text = dark ? 0x00FFFFFF : 0x001B1B1B;
        try
        {
            DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref on, sizeof(int));
            DwmSetWindowAttribute(handle, CaptionColor, ref caption, sizeof(int));
            DwmSetWindowAttribute(handle, TextColor, ref text, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }
}
