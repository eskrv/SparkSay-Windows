using System.Windows;
using System.Windows.Automation;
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
    private readonly WrapPanel chips = new();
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

        // Header: title, a line of explanation, and a close button. The card is dragged by it.
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 20), Background = Brushes.Transparent };
        var close = Pressable("PillClose", Glyph("", 11.5), () => DialogResult = false);
        close.ToolTip = "Закрыть";
        close.VerticalAlignment = VerticalAlignment.Top;
        AutomationProperties.SetName(close, "Закрыть");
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

        replacement.Text = to ?? "";
        Field(replacement, "Писать как", "Например: SparkSay");
        replacement.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                newVariant.Focus();
                e.Handled = true;
            }
        };

        // Tab stops at the variants once; the arrows go from one to the next.
        KeyboardNavigation.SetTabNavigation(chips, KeyboardNavigationMode.Once);
        KeyboardNavigation.SetDirectionalNavigation(chips, KeyboardNavigationMode.Contained);
        Field(newVariant, "Когда распознано как", "Добавьте вариант и нажмите Enter");
        newVariant.Margin = new Thickness(0, 8, 0, 0);
        newVariant.KeyDown += (_, e) =>
        {
            // With nothing typed, Enter goes on to the button that saves.
            if (e.Key == Key.Enter && newVariant.Text.Trim().Length > 0)
            {
                AddTyped();
                e.Handled = true;
            }
            // Backspace in an empty field takes the last chip back for editing.
            else if (e.Key == Key.Back && newVariant.Text.Length == 0 && variants.Count > 0)
            {
                Edit(variants[^1]);
                e.Handled = true;
            }
        };
        problem.SetResourceReference(TextBlock.ForegroundProperty, "Accent");

        var footer = new DockPanel { Margin = new Thickness(0, 24, 0, 0), LastChildFill = false };
        var save = Pressable("PrimaryPill", "Сохранить", Save);
        save.IsDefault = true;
        // Esc and a press both close the card with nothing changed.
        var cancel = Pressable("Pill", "Отмена", () => { });
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(save, Dock.Right);
        DockPanel.SetDock(cancel, Dock.Right);
        footer.Children.Add(save);
        footer.Children.Add(cancel);
        if (to != null)
        {
            var delete = Pressable("Subtle", "Удалить замену", () =>
            {
                DeleteRequested = true;
                DialogResult = true;
            });
            delete.FontWeight = FontWeights.SemiBold;
            delete.Padding = new Thickness(10, 9, 10, 9);
            // The words stand in line with those above; the fill under the mouse reaches out a little.
            delete.Margin = new Thickness(-6, 0, 0, 0);
            delete.SetResourceReference(ForegroundProperty, "Danger");
            DockPanel.SetDock(delete, Dock.Left);
            footer.Children.Add(delete);
        }

        // Only the variants scroll when there are more of them than the screen has room for.
        var body = new Grid { Margin = new Thickness(26, 22, 26, 22) };
        var room = new ScrollViewer { Content = chips, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        foreach (var part in new UIElement[] { header, Caption("Писать как"), replacement, Caption("Когда распознано как", 20), room, newVariant,
            Muted("Регистр букв не важен. Нажмите на вариант, чтобы его поправить.", 12, new Thickness(2, 7, 0, 0)), problem, footer })
        {
            body.RowDefinitions.Add(new RowDefinition { Height = part == room ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetRow(part, body.Children.Count);
            body.Children.Add(part);
        }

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
            // Held down, Enter would add a variant and close the card in one go.
            if (e.Key == Key.Enter && e.IsRepeat)
                e.Handled = true;
            else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                Save();
            }
        };
        // The card grows with the variants, never beyond the screen.
        var screen = MainWindow.RoomFor(owner);
        MaxHeight = screen.Height;
        SizeChanged += (_, _) =>
        {
            if (Top + ActualHeight > screen.Bottom)
                Top = Math.Max(screen.Top, screen.Bottom - ActualHeight);
        };
        Loaded += (_, _) => (to == null ? replacement : newVariant).Focus();
    }

    private static void Field(TextBox box, string name, string hint)
    {
        box.SetResourceReference(StyleProperty, "RoundedField");
        box.Tag = hint;
        box.FontSize = 14;
        box.Padding = new Thickness(11, 8, 11, 8);
        box.MinHeight = 38;
        AutomationProperties.SetName(box, name);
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
    private static IconGlyph Glyph(string sign, double size) => new() { Text = sign, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = size };
    private static Button Pressable(string style, object content, Action act)
    {
        var button = new Button { Content = content };
        button.SetResourceReference(StyleProperty, style);
        button.Click += (_, e) =>
        {
            // A press of the ✕ inside a variant is not a press of the variant.
            e.Handled = true;
            act();
        };
        return button;
    }

    private void Add(string text)
    {
        if (variants.Contains(text, StringComparer.OrdinalIgnoreCase))
            return;
        variants.Add(text);
        var remove = Pressable("VariantRemove", Glyph("", 8.5), () => Remove(text));
        remove.ToolTip = "Убрать вариант";
        AutomationProperties.SetName(remove, "Убрать вариант");
        DockPanel.SetDock(remove, Dock.Right);
        var row = new DockPanel();
        row.Children.Add(remove);
        row.Children.Add(new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var chip = Pressable("Variant", row, () => Edit(text));
        chip.Tag = text;
        chip.ToolTip = text + "\nНажмите, чтобы поправить";
        AutomationProperties.SetName(chip, text);
        AutomationProperties.SetHelpText(chip, "Enter — поправить, Delete — убрать");
        chip.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Delete or Key.Back))
                return;
            e.Handled = true;
            int place = chips.Children.IndexOf(chip);
            Remove(text);
            if (chips.Children.Count == 0)
                newVariant.Focus();
            else
                chips.Children[Math.Min(place, chips.Children.Count - 1)].Focus();
        };
        chips.Children.Add(chip);
        problem.Visibility = Visibility.Collapsed;
    }
    private void Remove(string text)
    {
        variants.RemoveAll(v => v.Equals(text, StringComparison.OrdinalIgnoreCase));
        foreach (var chip in chips.Children.OfType<Button>().Where(c => text.Equals(c.Tag as string,
            StringComparison.OrdinalIgnoreCase)).ToList())
            chips.Children.Remove(chip);
    }
    // The chip's text returns to the field; whatever was typed there is kept as a chip.
    private void Edit(string text)
    {
        AddTyped();
        Remove(text);
        newVariant.Text = text;
        newVariant.Focus();
        newVariant.CaretIndex = text.Length;
    }
    private void AddTyped()
    {
        foreach (var v in Split(newVariant.Text))
            Add(v);
        newVariant.Clear();
        chips.Children.OfType<Button>().LastOrDefault()?.BringIntoView();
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
