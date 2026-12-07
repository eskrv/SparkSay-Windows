namespace SparkSay;

internal static class WindowsUpdateConfiguration
{
    internal static UpdateService Create() => new(new Uri("https://raw.githubusercontent.com/eskrv/SparkSay-Windows/main/windows-appcast.json"),
        Convert.FromBase64String("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEMj2xHj2qMSkEXLmsPAo2ysbx4Osr4Pfc4Wa8swizutKcS6LcdF/tNChqWI1tqypG7F1O2lMPxiApyEb9tFb/ig=="),
        UpdateInstall.CurrentVersion,
        new[] { "raw.githubusercontent.com", "github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com" });
}
