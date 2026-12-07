using System.IO.Packaging;
using System.Windows.Media;

namespace SparkSay;

// Fonts shipped inside the app (Fonts/, SIL Open Font License). Onest sets the
// interface, the recording panel and the flying words; Literata sets page titles
// and large figures. Segoe UI stands in if a font cannot be read.
internal static class AppFonts
{
    private static readonly Uri Base = MakeBase();

    internal static readonly FontFamily Text = Family("Onest");
    internal static readonly FontFamily Display = Family("Literata");

    private static Uri MakeBase()
    {
        // Registers the pack:// scheme when no WPF Application has done so yet
        // (checks and tools that draw the effects without one).
        _ = PackUriHelper.UriSchemePack;
        return new Uri("pack://application:,,,/" + typeof(AppFonts).Assembly.GetName().Name + ";component/");
    }

    private static FontFamily Family(string name) => new(Base, "./Fonts/#" + name + ", Segoe UI");

    // Text with icon glyphs from the system symbol font as fallback.
    internal static FontFamily TextWithIcons { get; } = new(Base, "./Fonts/#Onest, Segoe Fluent Icons, Segoe MDL2 Assets");
}
