using System.Windows;
namespace SparkSay;

// What the user has chosen for all of Windows.
internal static class SystemLook
{
    internal static bool Dark
    {
        get
        {
            try
            {
                return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme",
                    1) is int mode
                    && mode == 0;
            }
            catch
            {
                return false;
            }
        }
    }
    internal static bool HighContrast => SystemParameters.HighContrast;
    internal static bool Animations => SystemParameters.ClientAreaAnimation;
}
