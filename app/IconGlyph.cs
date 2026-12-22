using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
namespace SparkSay;

// A sign from the symbol font. A screen reader would read its character code aloud,
// so it is not told about the sign; the control around it has a name.
public sealed class IconGlyph : TextBlock
{
    protected override AutomationPeer OnCreateAutomationPeer() => null!;
}

// The sign at the right end of a text field, such as the magnifier of a search field.
public static class Field
{
    public static readonly DependencyProperty IconProperty =
        DependencyProperty.RegisterAttached("Icon", typeof(string), typeof(Field), new PropertyMetadata(""));
    public static string GetIcon(DependencyObject field) => (string)field.GetValue(IconProperty);
    public static void SetIcon(DependencyObject field, string value) => field.SetValue(IconProperty, value);
}
