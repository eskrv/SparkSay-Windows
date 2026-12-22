using System.Windows;

namespace SparkSay;

// Starting at sign-in, without touching the user's own task.
internal sealed class LoginLaunch
{
    internal static string? Failure { get; set; }
    internal static LoginLaunch Current { get; } = new();
    internal void Set(string? executable)
    {
        if (Failure != null)
            throw new InvalidOperationException(Failure);
    }
    internal void Refresh(string executable, string versionsFolder) { }
}

// How Windows looks: set by the checks instead of the user's own Windows.
internal static class SystemLook
{
    internal static bool Dark { get; set; } = true;
    internal static bool HighContrast { get; set; }
    internal static bool Animations { get; set; } = true;
    internal static void Reset()
    {
        Dark = Animations = true;
        HighContrast = false;
    }
}

// Takes every shortcut and registers none in Windows.
internal sealed class QuietHotkeys : IHotkeyPlatform
{
    public bool Register(int id, HotkeyChord chord) => true;
    public bool Unregister(int id) => true;
    public bool IsDown(int vk) => false;
    public bool AnyOtherKeyDown(HotkeyChord chord) => false;
    public void MaskMenu() { }
}
