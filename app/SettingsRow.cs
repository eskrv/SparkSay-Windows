using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SparkSay;

// One line of a settings card: a name with a short explanation under it and the
// control on the right. The look is set by the styles in Styles/Cards.xaml.
public sealed class SettingsRow : ContentControl
{
    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(object), typeof(SettingsRow));
    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(object), typeof(SettingsRow));

    public object? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }
    public object? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    // For a screen reader a control is called by the name of its line; a button has words
    // of its own, and the name of the line says what they are about.
    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        var name = Header as string ?? Parts(Header).OfType<TextBlock>().FirstOrDefault()?.Text ?? "";
        foreach (var control in Parts(Content).Concat(Parts(Description)).OfType<Control>())
            if (control is ComboBox or CheckBox or Slider or TextBox)
            {
                if (AutomationProperties.GetName(control).Length == 0)
                    AutomationProperties.SetName(control, name);
            }
            else if (control is ButtonBase && AutomationProperties.GetHelpText(control).Length == 0)
                AutomationProperties.SetHelpText(control, name);
    }
    private static IEnumerable<object> Parts(object? node)
    {
        if (node == null)
            yield break;
        yield return node;
        if (node is DependencyObject parent)
            foreach (var child in LogicalTreeHelper.GetChildren(parent))
                foreach (var part in Parts(child))
                    yield return part;
    }
}
