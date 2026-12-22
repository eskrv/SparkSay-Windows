using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static SparkSay.Checking;

namespace SparkSay;

// A person at the keyboard and the mouse. The input goes through WPF's own queue, so focus,
// hit testing, click counts and shortcuts work as they do on a real desktop.
internal sealed class Hand(Window window)
{
    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
    private static int clock = Environment.TickCount;

    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] keys);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] keys);
    // The keys this thread sees as held down; the real keyboard is not touched.
    private static void Holding(IEnumerable<byte> keys, Action act)
    {
        var before = new byte[256];
        GetKeyboardState(before);
        var held = (byte[])before.Clone();
        foreach (var key in keys)
            held[key] = 0x80;
        SetKeyboardState(held);
        try
        {
            act();
        }
        finally
        {
            SetKeyboardState(before);
        }
    }

    internal void Press(Key key, ModifierKeys modifiers = ModifierKeys.None)
    {
        var held = new List<byte>();
        if (modifiers.HasFlag(ModifierKeys.Shift))
            held.AddRange([0x10, 0xA0]);
        if (modifiers.HasFlag(ModifierKeys.Control))
            held.AddRange([0x11, 0xA2]);
        Holding(held, () =>
        {
            // WPF marks the control with the focus only when a key was the last thing used.
            typeof(InputManager).GetProperty(nameof(InputManager.MostRecentInputDevice))!.SetValue(InputManager.Current, Keyboard.PrimaryDevice);
            foreach (var step in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
                // A key that closed its window is let go in the window behind it.
                if ((PresentationSource.FromVisual(window) ?? Keyboard.PrimaryDevice.ActiveSource) is { } source)
                    InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, clock += 10, key) { RoutedEvent = step });
        });
        Wait(20);
    }

    internal static Point Middle(FrameworkElement target) => new(target.ActualWidth / 2, target.ActualHeight / 2);
    // Where a point of an element is in the window, scrolled into view first.
    private Point At(FrameworkElement target, Point inside)
    {
        target.BringIntoView();
        Wait(30);
        return target.TransformToAncestor((Visual)VisualTreeHelper.GetChild(window, 0)).Transform(inside);
    }
    internal void Click(FrameworkElement target) => Click(target, Middle(target));
    internal void Click(FrameworkElement target, Point inside)
    {
        clock += 5000;
        Press(At(target, inside));
        Wait(30);
    }
    // Two quick presses at one place, whatever slides under the pointer in between.
    internal void DoubleClick(FrameworkElement target)
    {
        var at = At(target, Middle(target));
        clock += 5000;
        Press(at);
        Wait(30);
        Press(at);
        Wait(30);
    }
    private void Press(Point at)
    {
        Mouse_("Activate, AbsoluteMove", at);
        Holding([0x01], () => Mouse_("Button1Press", at));
        // A hidden desktop does not let a button capture the mouse, so it misses the release.
        for (var over = Mouse.DirectlyOver as DependencyObject; over is Visual; over = VisualTreeHelper.GetParent(over))
            if (over is ButtonBase { ClickMode: ClickMode.Release, IsEnabled: true } button)
            {
                typeof(ButtonBase).GetMethod("OnClick", Any)!.Invoke(button, null);
                break;
            }
        Mouse_("Button1Release", at);
    }
    internal void Wheel(FrameworkElement over, int delta)
    {
        var at = At(over, Middle(over));
        Mouse_("Activate, AbsoluteMove", at);
        Mouse_("VerticalWheelRotate", at, delta);
        Wait(30);
    }
    private void Mouse_(string actions, Point at, int wheel = 0)
    {
        if (PresentationSource.FromVisual(window) is not { } source)
            return;
        var core = typeof(InputManager).Assembly;
        var report = Activator.CreateInstance(core.GetType("System.Windows.Input.RawMouseInputReport")!, Any, null,
            [InputMode.Foreground, clock += 20, source, Enum.Parse(core.GetType("System.Windows.Input.RawMouseActions")!, actions),
                (int)at.X, (int)at.Y, wheel, IntPtr.Zero], null)!;
        var input = (InputEventArgs)Activator.CreateInstance(core.GetType("System.Windows.Input.InputReportEventArgs")!, Any, null,
            [Mouse.PrimaryDevice, report], null)!;
        input.RoutedEvent = (RoutedEvent)typeof(InputManager).GetField("PreviewInputReportEvent", Any)!.GetValue(null)!;
        InputManager.Current.ProcessInput(input);
    }
}
