using System.Windows;
using System.Windows.Media;
namespace SparkSay;

// Every colour of the window, by the name its XAML uses: in the dark theme, in the light one
// and in a high contrast theme of Windows, which brings its own colours.
internal static class Palette
{
    private static readonly (string Key, string Dark, string Light, Func<Color> HighContrast)[] Colours =
    [
        // Windows 11 colours: the window, a slightly lighter layer for the page, cards on it.
        ("WindowBg", "#202020", "#EEEEEE", Paper),
        ("Surface", "#272727", "#F7F7F7", Paper),
        ("Card", "#2D2D2D", "#FFFFFF", Paper),
        ("CardHover", "#323232", "#FAFAFA", Shade),
        ("CardStroke", "#1C1C1C", "#E5E5E5", Ink),
        ("Divider", "#383838", "#EDEDED", Ink),
        ("Ink", "#FFFFFF", "#1B1B1B", Ink),
        ("Ink2", "#CFCFCF", "#4A4A4A", Ink),
        ("Muted", "#A3A3A3", "#666666", Ink),
        ("Accent", "#7FE0C9", "#0B5E52", Ink),
        ("AccentFill", "#6CD9C0", "#0E6B5E", Marked),
        ("AccentHover", "#62C4AD", "#1A776A", Marked),
        ("OnAccent", "#062A23", "#FFFFFF", OnMarked),
        ("NavSelected", "#2D2D2D", "#E4E4E4", Shade),
        ("NavHover", "#292929", "#E8E8E8", Shade),
        ("ButtonFill", "#373737", "#FBFBFB", Paper),
        ("ButtonHover", "#3C3C3C", "#F5F5F5", Shade),
        ("SubtleHover", "#383838", "#EAEAEA", Shade),
        ("BorderColor", "#434343", "#DEDEDE", Ink),
        // The line under a text field: the one edge that shows where to type.
        ("FieldLine", "#9A9A9A", "#868686", Ink),
        ("SegmentSelected", "#4A4A4A", "#E1E1E1", Marked),
        ("OnSegment", "#FFFFFF", "#1B1B1B", OnMarked),
        ("ThumbFill", "#454545", "#FFFFFF", Paper),
        ("BarFill", "#4A4A4A", "#CFCFCF", Ink),
        ("KeyFill", "#3A3A3A", "#FFFFFF", Paper),
        ("Caution", "#F0C27A", "#8A5A12", Ink),
        ("Danger", "#E8796E", "#C0443A", Ink),
    ];
    private static Color Paper() => SystemColors.WindowColor;
    private static Color Ink() => SystemColors.WindowTextColor;
    private static Color Marked() => SystemColors.HighlightColor;
    private static Color OnMarked() => SystemColors.HighlightTextColor;
    // Under the mouse, with ordinary text on it: Windows has no colour for that.
    private static Color Shade()
    {
        static byte Between(byte paper, byte ink) => (byte)(paper + (ink - paper) / 4);
        Color a = Paper(), b = Ink();
        return Color.FromRgb(Between(a.R, b.R), Between(a.G, b.G), Between(a.B, b.B));
    }

    internal static void Apply(ResourceDictionary resources, bool dark)
    {
        foreach (var entry in Colours)
        {
            var colour = Shown(entry, dark);
            // Windows announces many changes; one that is not about colours redraws nothing.
            if (resources[entry.Key] is SolidColorBrush current && current.Color == colour)
                continue;
            var brush = new SolidColorBrush(colour);
            brush.Freeze();
            resources[entry.Key] = brush;
        }
    }
    internal static Color Colour(string key, bool dark) => Shown(Colours.First(c => c.Key == key), dark);
    private static Color Shown((string Key, string Dark, string Light, Func<Color> HighContrast) entry, bool dark) =>
        SystemLook.HighContrast ? entry.HighContrast() : (Color)ColorConverter.ConvertFromString(dark ? entry.Dark : entry.Light);
}
