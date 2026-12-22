using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
namespace SparkSay;

// The light and the dark theme. The colours are in Palette.cs.
public partial class MainWindow
{
    private bool darkTheme = true;
    private readonly string installedVersion;
    private bool DarkChosen => settings.Theme == "dark" || settings.Theme == "system" && SystemDark();
    private static bool SystemDark() => SystemLook.Dark;

    private void ChangeTheme(object s, SelectionChangedEventArgs e) => Change(settings.Theme, Picked(ThemeChoice), theme =>
    {
        settings.Theme = theme;
        settings.DarkTheme = DarkChosen;
        ApplyTheme(DarkChosen);
    }, duringDictation: true);
    private void ApplyTheme(bool dark)
    {
        darkTheme = dark;
        Palette.Apply(Resources, dark);
        TitleBar.Apply(this, dark);
        // One button flips between light and dark; "as in Windows" stays in the settings.
        // The icon shows the theme in use: a moon in the dark one, a sun in the light one.
        ThemeToggleGlyph.Tag = FindResource(dark ? "MoonIcon" : "SunIcon");
        ThemeToggle.ToolTip = dark ? "Тёмная тема. Нажмите, чтобы включить светлую" : "Светлая тема. Нажмите, чтобы включить тёмную";
        AutomationProperties.SetName(ThemeToggle, dark ? "Включить светлую тему" : "Включить тёмную тему");
        // In high contrast the colours are those of Windows, and the button would change nothing.
        ThemeToggle.Visibility = SystemLook.HighContrast ? Visibility.Hidden : Visibility.Visible;
    }
    private void ToggleTheme(object s, RoutedEventArgs e) => ThemeChoice.SelectedIndex = darkTheme ? 1 : 2;
}
