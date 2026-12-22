using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
namespace SparkSay;

// After a dictation, looks at the same field to see which dictated words the user
// retyped. The field is read only here, compared locally and never stored. It stops
// when CorrectionTiming decides, or when the field is left, cleared (a chat message
// sent), unreadable, or the next dictation starts.
internal sealed class CorrectionWatch
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(400);
    private readonly CancellationTokenSource stop = new();
    private CorrectionWatch()
    {
    }

    internal static CorrectionWatch? Start(DesktopTarget target, TimeSpan window, Action<List<(string From, string To)>> learned)
    {
        if (!target.TryGetResult(out var before, out int from, out int to))
            return null;
        var watch = new CorrectionWatch();
        var dispatcher = Dispatcher.CurrentDispatcher;
        var timing = new CorrectionTiming(window);
        _ = Task.Run(async () =>
        {
            string last = before;
            int away = 0;
            bool judge = false;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!watch.stop.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(Interval, watch.stop.Token);
                }
                catch (OperationCanceledException)
                {
                    judge = timing.Began;
                    break;
                }
                var now = target.ReadText();
                // Gone, or cleared because the message was sent: judge what was there just before.
                if (now == null || now.Length < from || now.Trim().Length == 0)
                {
                    judge = timing.Began;
                    break;
                }
                away = DesktopTarget.ForegroundWindow() == target.Window ? 0 : away + 1;
                var verdict = timing.Observe(before, now, clock.Elapsed);
                if (verdict == CorrectionTiming.Verdict.GiveUp)
                    break;
                last = now;
                if (verdict == CorrectionTiming.Verdict.Judge || away >= 2)
                {
                    judge = timing.Began;
                    break;
                }
            }
            var found = judge ? CorrectionLearner.Find(before, from, to, last) : [];
            DeliveryLog.Write($"learn:checked judged={judge} found={found.Count}");
            if (found.Count > 0)
                _ = dispatcher.BeginInvoke(() => learned(found));
        });
        return watch;
    }

    // The next dictation begins: judge what the field holds now.
    internal void Stop() => stop.Cancel();
}

// A small card over the dictation panel: what was added to the dictionary, an undo
// button and a bar that runs down until the card goes away. Hovering holds it.
internal sealed class CorrectionToast
{
    private static readonly TimeSpan Shown = TimeSpan.FromSeconds(7);
    private readonly OverlayWindow window = new(interactive: true);
    private readonly TextBlock rules = new();
    private readonly ScaleTransform progress = new(1, 1);
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private TimeSpan left;
    private Action? undo;

    internal CorrectionToast()
    {
        var light = new SolidColorBrush(Color.FromRgb(229, 236, 247));
        var muted = new SolidColorBrush(Color.FromRgb(150, 158, 172));
        var accent = new SolidColorBrush(Color.FromRgb(255, 176, 92));
        var caption = new TextBlock { Text = "Добавлено в словарь", Foreground = muted, FontSize = 11.5 };
        rules.Foreground = light;
        rules.FontSize = 13.5;
        rules.FontWeight = FontWeights.SemiBold;
        rules.TextTrimming = TextTrimming.CharacterEllipsis;
        rules.Margin = new Thickness(0, 2, 0, 0);
        // A button also for a screen reader. It never takes the keyboard from the text field.
        var patch = new FrameworkElementFactory(typeof(Border));
        patch.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        patch.SetValue(Border.PaddingProperty, new Thickness(10, 5, 10, 5));
        patch.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        patch.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var undoButton = new Button
        {
            Content = "Отменить",
            Foreground = accent,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Focusable = false,
            Cursor = Cursors.Hand,
            Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Center,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = patch }
        };
        undoButton.MouseEnter += (_, _) => undoButton.Background = new SolidColorBrush(Color.FromArgb(52, 255, 255, 255));
        undoButton.MouseLeave += (_, _) => undoButton.Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
        undoButton.Click += (_, _) =>
        {
            var action = undo;
            Hide();
            action?.Invoke();
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(caption);
        text.Children.Add(rules);
        var row = new DockPanel { Margin = new Thickness(16, 10, 10, 10) };
        DockPanel.SetDock(undoButton, Dock.Right);
        row.Children.Add(undoButton);
        row.Children.Add(text);
        var bar = new Rectangle
        {
            Height = 2.5,
            Fill = accent,
            RenderTransform = progress,
            RenderTransformOrigin = new Point(0, 0.5),
            VerticalAlignment = VerticalAlignment.Bottom,
            Opacity = .85
        };
        var layout = new Grid();
        layout.Children.Add(row);
        layout.Children.Add(bar);
        var card = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(240, 28, 28, 30)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(8),
            Child = layout,
            ClipToBounds = true,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 10,
                ShadowDepth = 1,
                Opacity = .3
            }
        };
        // The bar is clipped to the rounded card.
        card.SizeChanged += (_, _) => layout.Clip = new RectangleGeometry(new Rect(0, 0, layout.ActualWidth, layout.ActualHeight), 13, 13);
        window.Content = card;
        timer.Tick += (_, _) =>
        {
            if (!card.IsMouseOver)
                left -= timer.Interval;
            progress.ScaleX = Math.Clamp(left / Shown, 0, 1);
            if (left <= TimeSpan.Zero)
                Hide();
        };
    }

    internal void Show(IReadOnlyList<(string From, string To)> learned, bool top, Action undo)
    {
        this.undo = undo;
        rules.Text = string.Join(",  ", learned.Select(r => r.From + " → " + r.To));
        left = Shown;
        progress.ScaleX = 1;
        window.ShowOn(OverlayWindow.ForegroundWorkArea(), top, 380, 78);
        timer.Start();
    }

    internal void Hide()
    {
        timer.Stop();
        undo = null;
        window.Hide();
    }
}
