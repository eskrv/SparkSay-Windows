using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SparkSay;

// The system title bar takes the window's own colour, so it reads as one surface
// with the navigation, in the dark theme as well as the light one.
internal static class TitleBar
{
    private const int UseImmersiveDarkMode = 20, CaptionColor = 35, TextColor = 36;
    private const int SystemColour = -1;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    internal static void Apply(Window window, bool dark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0)
            return;
        int on = dark ? 1 : 0;
        int caption = Colour("WindowBg", dark), text = Colour("Ink", dark);
        try
        {
            DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref on, sizeof(int));
            DwmSetWindowAttribute(handle, CaptionColor, ref caption, sizeof(int));
            DwmSetWindowAttribute(handle, TextColor, ref text, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    // 0x00BBGGRR. In high contrast Windows draws the bar in the colours of its theme.
    private static int Colour(string key, bool dark)
    {
        if (SystemLook.HighContrast)
            return SystemColour;
        var colour = Palette.Colour(key, dark);
        return colour.R | colour.G << 8 | colour.B << 16;
    }
}
