using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using static SparkSay.Checking;
using static SparkSay.Sight;

namespace SparkSay;

// Size, place, colours and motion.
public partial class MainWindow
{
    private static readonly (string, Action)[] LookChecks =
    [
        ("the window fits the screen when it opens and when it comes back", FitsScreen),
        ("the window fits the screens of small laptops", FitsLaptops),
        ("a long status wraps", LongStatus),
        ("«Как в Windows» follows Windows while SparkSay runs", FollowsWindows),
        ("high contrast uses the colours of Windows", UsesHighContrast),
        ("small text and the edges of fields stand out in both themes", StandsOut),
        ("typed text begins where the hint does", HintAndText),
        ("the insertion demo stands still when animations are off", StillDemo),
    ];

    private static Rect Bounds(Window w) => new(w.Left, w.Top, w.ActualWidth, w.ActualHeight);
    private static void FitsScreen() => InWindow((w, _) =>
    {
        var screen = SystemParameters.WorkArea;
        Require(screen.Contains(Bounds(w)), $"a window too tall for the screen opened at {Bounds(w)} on {screen}");
        w.Hide();
        w.Left = -5000;
        w.Top = -3000;
        w.Reveal();
        Wait(100);
        Require(screen.Contains(Bounds(w)), $"a window left on a screen that is gone came back at {Bounds(w)}");
        w.Left = screen.Left + 40;
        w.Top = screen.Top + 30;
        w.Hide();
        w.Reveal();
        Wait(100);
        Require(w.Left == screen.Left + 40 && w.Top == screen.Top + 30, "a window that fits was moved");
    }, w => w.Height = SystemParameters.WorkArea.Height + 100);

    // 1920 x 1080 at 150, 175 and 200 %, less the taskbar.
    private static void FitsLaptops() => InWindow((w, _) =>
    {
        foreach (var (width, height) in new[] { (1280d, 672d), (1097d, 569d), (960d, 492d) })
        {
            var screen = new Rect(0, 0, width, height);
            typeof(MainWindow).GetMethod("FitTo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.Invoke(w, [screen]);
            Wait(50);
            Require(w.ActualWidth <= width && w.ActualHeight <= height, $"a window of {w.ActualWidth:F0} x {w.ActualHeight:F0} on a screen of {width} x {height}");
            Require(screen.Contains(Bounds(w)), $"the window is at {Bounds(w)} on a screen of {width} x {height}");
        }
        typeof(MainWindow).GetMethod("FitTo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.Invoke(w, [new Rect(0, 0, 2560, 1400)]);
        Require(w.MinWidth == 820 && w.MinHeight == 560, "on a large screen the window can be made too small to use");
    });

    private static void LongStatus() => InWindow((w, _) =>
    {
        const string trouble = "Не удалось включить микрофон. Проверьте, что он подключён и что Windows разрешает доступ к нему.";
        foreach (double width in new[] { 1000d, w.MinWidth })
        {
            w.Width = width;
            w.Status.Text = trouble;
            w.hotkeyWorks = false;
            w.RefreshShortcutHint();
            Wait();
            Require(Unseen(w, "доступ к нему") is null, $"at a width of {width} the status {Unseen(w, "доступ к нему")}");
            Require(Unseen(w, "выберите другое сочетание") is null, $"at a width of {width} the shortcut line {Unseen(w, "выберите другое сочетание")}");
        }
    });

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, string? l);
    // Windows tells every window that its look has changed.
    private void Announce()
    {
        var handle = new WindowInteropHelper(this).Handle;
        SendMessage(handle, 0x001A, IntPtr.Zero, "ImmersiveColorSet");
        SendMessage(handle, 0x031A, IntPtr.Zero, null);
        SendMessage(handle, 0x0015, IntPtr.Zero, null);
        Wait(500);
    }
    private Color Shade(string key) => (TryFindResource(key) as SolidColorBrush)?.Color ?? default;

    private static void FollowsWindows() => InWindow((w, _) =>
    {
        bool dark = SystemDark();
        w.ApplyTheme(!dark);
        w.Announce();
        Require(w.darkTheme == dark, "Windows changed its theme and SparkSay did not");
        SystemLook.Dark = false;
        w.Announce();
        Require(!w.darkTheme && w.Shade("WindowBg") == (Color)ColorConverter.ConvertFromString("#EEEEEE"), "Windows became light and SparkSay did not");
        w.ThemeChoice.SelectedIndex = 2;
        w.Announce();
        Require(w.darkTheme, "a theme chosen by the user gave way to that of Windows");
    });

    private static void UsesHighContrast() => InWindow((w, _) =>
    {
        SystemLook.HighContrast = true;
        w.Announce();
        foreach (var (key, colour) in new[] { ("WindowBg", SystemColors.WindowColor), ("Card", SystemColors.WindowColor), ("Ink", SystemColors.WindowTextColor),
            ("Muted", SystemColors.WindowTextColor), ("BorderColor", SystemColors.WindowTextColor), ("AccentFill", SystemColors.HighlightColor), ("OnAccent", SystemColors.HighlightTextColor) })
            Require(w.Shade(key) == colour, $"{key} is {w.Shade(key)} and Windows asks for {colour}");
        w.ThemeChoice.SelectedIndex = 1;
        Require(w.Shade("WindowBg") == SystemColors.WindowColor, "choosing a theme took the high contrast colours away");
        SystemLook.HighContrast = false;
        w.Announce();
        Require(w.Shade("WindowBg") == (Color)ColorConverter.ConvertFromString("#EEEEEE"), "the colours of high contrast stayed after it was turned off");
    });

    private static double Contrast(Color a, Color b)
    {
        static double Light(Color c)
        {
            static double Part(byte v) => v / 255.0 is var s && s <= .04045 ? s / 12.92 : Math.Pow((s + .055) / 1.055, 2.4);
            return .2126 * Part(c.R) + .7152 * Part(c.G) + .0722 * Part(c.B);
        }
        double x = Light(a), y = Light(b);
        return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }
    private static void StandsOut() => InWindow((w, _) =>
    {
        var weak = new List<string>();
        foreach (bool dark in new[] { true, false })
        {
            w.ApplyTheme(dark);
            void Needs(double least, string key, params string[] on)
            {
                if (w.TryFindResource(key) == null)
                    weak.Add("there is no colour " + key);
                else
                    foreach (var under in on)
                        Compare(least, key, w.Shade(key), under);
            }
            void Compare(double least, string what, Color colour, string under)
            {
                if (Contrast(colour, w.Shade(under)) is var got && got < least)
                    weak.Add($"{(dark ? "dark" : "light")} {what} on {under} {got:F2} of {least}");
            }
            Needs(4.5, "Ink", "WindowBg", "Surface", "Card", "CardHover", "ButtonFill", "ButtonHover", "KeyFill", "NavSelected", "SubtleHover", "SegmentSelected");
            Needs(4.5, "Ink2", "WindowBg", "Surface", "Card", "CardHover");
            Needs(4.5, "Muted", "WindowBg", "Surface", "Card", "CardHover", "ButtonFill", "NavSelected");
            Needs(4.5, "Accent", "Surface", "Card", "ButtonFill");
            Needs(4.5, "Caution", "Surface", "Card");
            Needs(4.5, "OnAccent", "AccentFill", "AccentHover");
            Needs(3, "FieldLine", "ButtonFill", "KeyFill", "Surface", "Card");
            var card = new DictionaryEntryWindow(w, "SparkSay", ["спарк"]);
            card.Show();
            Wait(50);
            Compare(4.5, "«Удалить замену»", ((SolidColorBrush)All<TextBlock>(card).First(t => t.Text == "Удалить замену").Foreground).Color, "Surface");
            card.Close();
        }
        Require(weak.Count == 0, string.Join("; ", weak));
    });

    private static void HintAndText() => InWindow((w, _) =>
    {
        w.Open(w.HistoryPage);
        var field = w.HistoryFilter;
        Require(Math.Abs(field.ActualHeight - 32) < .5, $"the search field is {field.ActualHeight} high and the buttons beside it 32");
        var hint = All<TextBlock>(field).First(t => t.Text == "Поиск");
        double at = hint.TransformToAncestor(field).Transform(new Point(hint.Padding.Left, 0)).X;
        double caret = field.GetRectFromCharacterIndex(0).X;
        Require(Math.Abs(at - caret) <= 1.5, $"the caret is at {caret:F0} and the hint begins at {at:F0}");
    }, Fill);

    private static void StillDemo()
    {
        SystemLook.Reset();
        SystemLook.Animations = false;
        var demo = new InsertionDemo(true, () => ("Fire", .8));
        var window = new Window { Content = demo, SizeToContent = SizeToContent.WidthAndHeight, ShowActivated = false };
        double Time() => (double)typeof(InsertionDemo).GetField("time", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(demo)!;
        try
        {
            window.Show();
            Wait(200);
            double before = Time();
            Wait(300);
            Require(Time() == before, "the picture moves");
            Require(before > 3, "the picture shows an empty field");
            window.Hide();
            SystemLook.Animations = true;
            window.Show();
            Wait(200);
            before = Time();
            Wait(300);
            Require(Time() != before, "the picture stands still although animations are on");
        }
        finally
        {
            window.Close();
            SystemLook.Reset();
        }
    }
}
