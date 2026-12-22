using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static SparkSay.Checking;

namespace SparkSay;

// What a person sees of a window, and what a screen reader says about it.
internal static class Sight
{
    internal static IEnumerable<T> All<T>(DependencyObject node) where T : DependencyObject
    {
        if (node is T found)
            yield return found;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var inside in All<T>(VisualTreeHelper.GetChild(node, i)))
                yield return inside;
    }

    internal static double LineWidth(TextBlock block) => new FormattedText(block.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch), block.FontSize, Brushes.Black, 1).Width;

    // Null when all of the element is on the screen; otherwise what is wrong with it.
    internal static string? Hidden(FrameworkElement element)
    {
        if (!element.IsVisible)
            return "is not shown";
        if (element is TextBlock line && line.ActualHeight < line.FontSize * 2 && LineWidth(line) > line.ActualWidth + 1)
            return $"needs {LineWidth(line):F0} and has {line.ActualWidth:F0}";
        for (var up = VisualTreeHelper.GetParent(element); up is Visual visual; up = VisualTreeHelper.GetParent(up))
        {
            Rect? room = up is ScrollContentPresenter or Window ? new Rect(((UIElement)up).RenderSize)
                : up is FrameworkElement part ? System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(part)?.Bounds : null;
            if (room is not { } seen)
                continue;
            seen.Inflate(1, 1);
            var place = element.TransformToAncestor(visual).TransformBounds(new Rect(element.RenderSize));
            if (!seen.Contains(place))
                return $"reaches {place.Right:F0} x {place.Bottom:F0} where {seen.Right:F0} x {seen.Bottom:F0} is seen";
        }
        return null;
    }
    // The same for the line that holds these words.
    internal static string? Unseen(Window window, string words) =>
        All<TextBlock>(window).Where(t => t.IsVisible).FirstOrDefault(t => t.Text.Contains(words)) is { } line ? Hidden(line) : "is not shown";

    private static (byte[] Points, int Width, int Height) Picture(Window window)
    {
        var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        var drawn = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        drawn.Render(root);
        var points = new byte[drawn.PixelWidth * drawn.PixelHeight * 4];
        drawn.CopyPixels(points, drawn.PixelWidth * 4, 0);
        return (points, drawn.PixelWidth, drawn.PixelHeight);
    }
    // How many points around a control stand out while the keyboard is on it.
    internal static int FocusMark(Window window, FrameworkElement stop)
    {
        var (with, width, height) = Picture(window);
        var around = stop.TransformToAncestor((Visual)VisualTreeHelper.GetChild(window, 0)).TransformBounds(new Rect(stop.RenderSize));
        around.Inflate(5, 5);
        Keyboard.ClearFocus();
        Wait(20);
        var (without, _, _) = Picture(window);
        stop.Focus();
        Wait(20);
        int marked = 0;
        for (int y = Math.Max(0, (int)around.Top); y < Math.Min(height, around.Bottom); y++)
            for (int x = Math.Max(0, (int)around.Left); x < Math.Min(width, around.Right); x++)
                if (Enumerable.Range((y * width + x) * 4, 3).Any(i => Math.Abs(with[i] - without[i]) > 60))
                    marked++;
        return marked;
    }

    internal static string Spoken(UIElement element) => UIElementAutomationPeer.CreatePeerForElement(element)?.GetName() ?? "";
    // Every control a screen reader finds from here down.
    internal static IEnumerable<AutomationPeer> Peers(AutomationPeer peer)
    {
        yield return peer;
        foreach (var child in peer.GetChildren() ?? [])
            foreach (var inside in Peers(child))
                yield return inside;
    }
    // Null when the name makes sense aloud; otherwise the name with its codes spelled out.
    internal static string? Unspeakable(string name) =>
        name.Any(c => c is >= '\uE000' and <= '\uF8FF') || Regex.IsMatch(name, @"\w \{ \w+ = ")
            ? string.Concat(name.Take(60).Select(c => c is >= '\uE000' and <= '\uF8FF' ? $"U+{(int)c:X4}" : c.ToString()))
            : null;
}
