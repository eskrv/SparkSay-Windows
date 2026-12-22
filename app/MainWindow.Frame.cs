using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
namespace SparkSay;

// The window on the screen: its size and place, the look of Windows, the wheel and a new day.
public partial class MainWindow
{
    private const int SettingsChanged = 0x001A, ThemeChanged = 0x031A, ColoursChanged = 0x0015;
    private readonly DispatcherTimer lookTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer dayClock = new() { Interval = TimeSpan.FromMinutes(1) };
    private Size least;

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        least = new Size(MinWidth, MinHeight);
        messageTimer.Tick += (_, _) => MessageExpired();
        lookTimer.Tick += (_, _) =>
        {
            lookTimer.Stop();
            ApplyTheme(DarkChosen);
        };
        dayClock.Tick += (_, _) => FollowDay();
        IsVisibleChanged += (_, _) =>
        {
            dayClock.IsEnabled = IsVisible;
            if (!IsVisible)
                return;
            FollowDay();
            FitScreen();
        };
        StateChanged += (_, _) => FitScreen();
    }
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(HearWindows);
        FitScreen();
    }
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        foreach (var timer in new[] { messageTimer, lookTimer, dayClock })
            timer.Stop();
    }

    // Shown for the first time or again: the screen may be smaller than the window, or gone.
    private void FitScreen()
    {
        if (WindowState == WindowState.Normal && new WindowInteropHelper(this).Handle != 0)
            FitTo(RoomFor(this));
    }
    private void FitTo(Rect room)
    {
        MinWidth = Math.Min(least.Width, room.Width);
        MinHeight = Math.Min(least.Height, room.Height);
        // The part of the title bar that can be seen and dragged.
        var bar = Rect.Intersect(new Rect(Left, Top, Width, 32), room);
        if (Width <= room.Width && Height <= room.Height && bar.Width >= 120 && bar.Height >= 16)
            return;
        Width = Math.Min(Width, room.Width);
        Height = Math.Min(Height, room.Height);
        Left = Math.Clamp(Left, room.Left, room.Right - Width);
        Top = Math.Clamp(Top, room.Top, room.Bottom - Height);
    }
    // The screen a window is on, without the taskbar, in the units of that window.
    internal static Rect RoomFor(Window window)
    {
        var area = OverlayWindow.WorkAreaOf(new WindowInteropHelper(window).Handle);
        var scale = VisualTreeHelper.GetDpi(window);
        return new Rect(area.Left / scale.DpiScaleX, area.Top / scale.DpiScaleY, area.Width / scale.DpiScaleX, area.Height / scale.DpiScaleY);
    }

    // Windows says that its theme, its colours or high contrast changed.
    private nint HearWindows(nint window, int message, nint w, nint l, ref bool handled)
    {
        if (message is SettingsChanged or ThemeChanged or ColoursChanged)
        {
            // Many such messages come together: the look is set once, after the last.
            lookTimer.Stop();
            lookTimer.Start();
        }
        return 0;
    }

    // «Сегодня» and the chart are about another day once midnight has passed.
    private void FollowDay()
    {
        if (shownDay == DateTime.Today)
            return;
        RefreshHistory();
        RefreshStats();
    }

    // The wheel moves the page. A closed list under the pointer would change its choice
    // instead, and nobody would notice.
    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        for (var over = e.OriginalSource as Visual; over != null; over = VisualTreeHelper.GetParent(over) as Visual)
            if (over is ComboBox { IsDropDownOpen: false } && VisualTreeHelper.GetParent(over) is UIElement behind)
            {
                e.Handled = true;
                behind.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
                return;
            }
    }
}
