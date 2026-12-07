using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
namespace SparkSay;

// Edits one dictionary entry: what to write, and every way it is recognised.
// A borderless card in the application's own colours; variants are chips.
internal sealed class DictionaryEntryWindow : Window
{
    private readonly TextBox replacement = new() { MaxLength = 2000 };
    private readonly WrapPanel chips = new() { Margin = new Thickness(0, 0, 0, 2) };
    private readonly TextBox newVariant = new() { MaxLength = 200 };
    private readonly TextBlock problem = new() { Margin = new Thickness(0, 12, 0, 0), FontSize = 12, Visibility = Visibility.Collapsed };
    private readonly List<string> variants = new();
    internal string Replacement => replacement.Text.Trim();
    internal List<string> Variants { get; private set; } = new();
    internal bool DeleteRequested
    {
        get; private set;
    }

    internal DictionaryEntryWindow(Window owner, string? to, IEnumerable<string> existing)
    {
        Owner = owner;
        Resources.MergedDictionaries.Add(owner.Resources);
        Title = to == null ? "Новая замена" : "Замена";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Width = 500;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = owner.FontFamily;
        FontSize = 13;
        SetResourceReference(ForegroundProperty, "Ink");

        var body = new StackPanel { Margin = new Thickness(26, 22, 26, 22) };

        // Header: title, a line of explanation, and a close button. The card is dragged by it.
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 20), Background = Brushes.Transparent };
        var close = IconButton("", "Закрыть");
        // The press must not reach the header, which would start dragging and take the mouse.
        close.MouseLeftButtonDown += (_, e) => e.Handled = true;
        close.MouseLeftButtonUp += (_, _) => DialogResult = false;
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = Title, FontSize = 18, FontWeight = FontWeights.SemiBold });
        titles.Children.Add(Muted("Как модель слышит слово и как его написать.", 12.5, new Thickness(0, 3, 0, 0)));
        header.Children.Add(titles);
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        };
        body.Children.Add(header);

        body.Children.Add(Caption("Писать как"));
        replacement.SetResourceReference(StyleProperty, "RoundedField");
        replacement.Tag = "Например: SparkSay";
        replacement.Text = to ?? "";
        Field(replacement);
        replacement.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                newVariant.Focus();
                e.Handled = true;
            }
        };
        body.Children.Add(replacement);

        body.Children.Add(Caption("Когда распознано как", 20));
        body.Children.Add(chips);
        newVariant.SetResourceReference(StyleProperty, "RoundedField");
        newVariant.Tag = "Добавьте вариант и нажмите Enter";
        Field(newVariant);
        newVariant.Margin = new Thickness(0, 6, 0, 0);
        newVariant.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                AddTyped();
                e.Handled = true;
            }
            // Backspace in an empty field takes the last chip back for editing.
            else if (e.Key == Key.Back && newVariant.Text.Length == 0 && variants.Count > 0)
            {
                var last = variants[^1];
                Remove(last);
                newVariant.Text = last;
                newVariant.CaretIndex = last.Length;
                e.Handled = true;
            }
        };
        body.Children.Add(newVariant);
        body.Children.Add(Muted("Регистр букв не важен. Нажмите на вариант, чтобы его поправить.", 12, new Thickness(2, 7, 0, 0)));
        problem.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        body.Children.Add(problem);

        var footer = new DockPanel { Margin = new Thickness(0, 24, 0, 0), LastChildFill = false };
        if (to != null)
        {
            var delete = TextButton("Удалить замену");
            ((TextBlock)delete.Child).Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0x4B, 0x3F));
            delete.MouseLeftButtonUp += (_, _) =>
            {
                DeleteRequested = true;
                DialogResult = true;
            };
            DockPanel.SetDock(delete, Dock.Left);
            footer.Children.Add(delete);
        }
        var save = PillButton("Сохранить", primary: true);
        save.MouseLeftButtonUp += (_, _) => Save();
        var cancel = PillButton("Отмена", primary: false);
        cancel.Margin = new Thickness(0, 0, 8, 0);
        cancel.MouseLeftButtonUp += (_, _) => DialogResult = false;
        DockPanel.SetDock(save, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        footer.Children.Add(save);
        footer.Children.Add(cancel);
        body.Children.Add(footer);

        var card = new Border
        {
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(18),
            Child = body,
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Direction = 270, Opacity = .22, Color = Colors.Black }
        };
        card.SetResourceReference(Border.BackgroundProperty, "Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderColor");
        Content = card;

        foreach (var v in existing)
            Add(v);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                e.Handled = true;
            }
        };
        Loaded += (_, _) =>
        {
            if (to == null)
                replacement.Focus();
            else
                newVariant.Focus();
        };
    }

    private static void Field(TextBox box)
    {
        box.FontSize = 14;
        box.Padding = new Thickness(11, 8, 11, 8);
        box.MinHeight = 38;
    }
    private static TextBlock Caption(string text, double top = 0) =>
        new()
        {
            Text = text,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, top, 0, 7)
        };
    private static TextBlock Muted(string text, double size, Thickness margin)
    {
        var t = new TextBlock { Text = text, FontSize = size, Margin = margin, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return t;
    }

    private static Border IconButton(string glyph, string tip)
    {
        // Text colour at reduced strength: visible on the card without drawing the eye.
        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 11.5,
            Opacity = .7,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        var b = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(8),
            Child = icon,
            Cursor = Cursors.Hand,
            ToolTip = tip,
            VerticalAlignment = VerticalAlignment.Top,
            Background = Brushes.Transparent
        };
        b.MouseEnter += (_, _) =>
        {
            b.SetResourceReference(Border.BackgroundProperty, "ButtonFill");
            icon.Opacity = 1;
        };
        b.MouseLeave += (_, _) =>
        {
            b.Background = Brushes.Transparent;
            icon.Opacity = .7;
        };
        return b;
    }
    private static Border TextButton(string text)
    {
        var b = new Border
        {
            Padding = new Thickness(4, 9, 4, 9),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Child = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold }
        };
        b.MouseEnter += (_, _) => b.Opacity = .75;
        b.MouseLeave += (_, _) => b.Opacity = 1;
        return b;
    }
    private static Border PillButton(string text, bool primary)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var b = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 9, 18, 9),
            Cursor = Cursors.Hand,
            Child = label,
            MinWidth = 96
        };
        if (primary)
        {
            b.SetResourceReference(Border.BackgroundProperty, "AccentFill");
            label.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
        }
        else
        {
            b.SetResourceReference(Border.BackgroundProperty, "ButtonFill");
            label.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        }
        b.MouseEnter += (_, _) => b.Opacity = .88;
        b.MouseLeave += (_, _) => b.Opacity = 1;
        return b;
    }

    private void Add(string text)
    {
        if (variants.Contains(text, StringComparer.OrdinalIgnoreCase))
            return;
        variants.Add(text);
        var label = new TextBlock
        {
            Text = text,
            FontSize = 13.5,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.IBeam,
            ToolTip = "Нажмите, чтобы поправить"
        };
        var x = new TextBlock
        {
            Text = "",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 8.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 1, 0, 0),
            Cursor = Cursors.Hand,
            ToolTip = "Убрать вариант"
        };
        x.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(label);
        row.Children.Add(x);
        var chip = new Border
        {
            CornerRadius = new CornerRadius(15),
            Padding = new Thickness(12, 6, 11, 6),
            Margin = new Thickness(0, 0, 6, 6),
            Child = row,
            Tag = text,
            BorderThickness = new Thickness(1)
        };
        chip.SetResourceReference(Border.BackgroundProperty, "NavSelected");
        chip.SetResourceReference(Border.BorderBrushProperty, "NavSelected");
        chip.MouseEnter += (_, _) => chip.SetResourceReference(Border.BorderBrushProperty, "Accent");
        chip.MouseLeave += (_, _) => chip.SetResourceReference(Border.BorderBrushProperty, "NavSelected");
        x.MouseLeftButtonUp += (_, e) =>
        {
            Remove(text);
            e.Handled = true;
        };
        label.MouseLeftButtonUp += (_, _) =>
        {
            // Editing: the chip's text returns to the field; whatever was typed there is kept as a chip.
            AddTyped();
            Remove(text);
            newVariant.Text = text;
            newVariant.Focus();
            newVariant.CaretIndex = text.Length;
        };
        chips.Children.Add(chip);
        problem.Visibility = Visibility.Collapsed;
    }
    private void Remove(string text)
    {
        variants.RemoveAll(v => v.Equals(text, StringComparison.OrdinalIgnoreCase));
        foreach (var chip in chips.Children.OfType<Border>().Where(c => text.Equals(c.Tag as string,
            StringComparison.OrdinalIgnoreCase)).ToList())
            chips.Children.Remove(chip);
    }
    private void AddTyped()
    {
        foreach (var v in Split(newVariant.Text))
            Add(v);
        newVariant.Clear();
    }

    // Pasted lists still work: commas and semicolons separate variants.
    private static IEnumerable<string> Split(string text) =>
        text.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void Save()
    {
        AddTyped();
        if (Replacement.Length == 0)
        {
            Warn("Укажите, как писать.");
            replacement.Focus();
            return;
        }
        if (variants.Count == 0)
        {
            Warn("Добавьте хотя бы один вариант распознавания.");
            newVariant.Focus();
            return;
        }
        Variants = variants.ToList();
        DialogResult = true;
    }
    private void Warn(string text)
    {
        problem.Text = text;
        problem.Visibility = Visibility.Visible;
    }
}
