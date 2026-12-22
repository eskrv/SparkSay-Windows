using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace SparkSay;

// A looping miniature of a dictation: a text field above, the dictation panel below
// with its wave and the words heard so far. Streaming sends each word from the panel
// into the field with the chosen effect; whole-text inserts everything at the end.
// Drawn in the theme's colours, animated only while visible. When animations are turned
// off in Windows, it is a still picture of the moment all words have been heard.
internal sealed class InsertionDemo : FrameworkElement
{
    private static readonly string[] Words = ["Привет,", "это", "пример", "диктовки"];
    private const double Cycle = 7.2, ListenFrom = .4, FirstWord = .9, WordGap = .75, ListenTo = 3.9, ProcessTo = 4.7, Still = 3.85;
    private const double FlightTime = .46, FieldHeight = 32, PanelTop = 78, PanelHeight = 30, PanelWidth = 240, PanelTextLeft = 52;
    private static readonly Brush PanelFill = Frozen(new SolidColorBrush(Color.FromArgb(242, 28, 28, 30)));
    private static readonly Brush PanelInk = Frozen(new SolidColorBrush(Color.FromRgb(229, 236, 247)));
    private static readonly Typeface Face = new("Segoe UI");
    private readonly bool streaming;
    private readonly Func<(string Effect, double Opacity)> effect;
    private readonly System.Diagnostics.Stopwatch clock = new();
    private readonly WordEffects.Sample?[] flights = new WordEffects.Sample?[Words.Length];
    private int round = -1;
    private double time;

    internal InsertionDemo(bool streaming, Func<(string Effect, double Opacity)> effect)
    {
        this.streaming = streaming;
        this.effect = effect;
        Width = 286;
        Height = PanelTop + PanelHeight + 4;
        IsVisibleChanged += (_, _) =>
        {
            round = -1;
            if (IsVisible && SystemLook.Animations)
            {
                clock.Restart();
                CompositionTarget.Rendering += Frame;
            }
            else if (IsVisible)
                Draw(Still);
            else
            {
                CompositionTarget.Rendering -= Frame;
                clock.Stop();
            }
        };
    }

    private void Frame(object? s, EventArgs e) => Draw(clock.Elapsed.TotalSeconds);

    // Shows the scene at a moment of the loop; every loop takes new flight paths.
    internal void Draw(double seconds)
    {
        int now = (int)(seconds / Cycle);
        if (now != round)
        {
            round = now;
            Plan();
        }
        time = seconds % Cycle;
        InvalidateVisual();
    }

    private static double Heard(int i) => FirstWord + i * WordGap;
    private static double Departs(int i) => Heard(i) + .12;
    private double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;
    private FormattedText Text(string text, double size, Brush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, brush, Dpi);
    private Rect Panel => new((Width - PanelWidth) / 2, PanelTop, PanelWidth, PanelHeight);

    // Where each word sits: in the panel's line and in the field's line.
    private Point InPanel(int i) => WordCentre(i, Panel.X + PanelTextLeft, PanelTop + PanelHeight / 2, 11.5);
    private Point InField(int i) => WordCentre(i, 11, FieldHeight / 2, 12.5);
    private Point WordCentre(int i, double left, double y, double size)
    {
        double before = i == 0 ? 0 : Text(string.Join(" ", Words.Take(i)) + " ", size, Brushes.Black).WidthIncludingTrailingWhitespace;
        return new Point(left + before + Text(Words[i], size, Brushes.Black).Width / 2, y);
    }

    private void Plan()
    {
        var (name, opacity) = effect();
        for (int i = 0; i < Words.Length; i++)
            flights[i] = streaming
                ? WordEffects.Sample.Create(name, InPanel(i), InField(i), Words[i], FlightTime, opacity, .55, 3 + i + round * 5)
                : null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;
        var ink = Res("Ink", Brushes.Black);
        double t = time;

        // The text field and what has arrived in it. Without an effect a word arrives as it is heard.
        var pen = new Pen(Res("BorderColor", Brushes.Gray), 1);
        dc.DrawRoundedRectangle(Res("Surface", Brushes.White), pen, new Rect(.5, .5, Width - 1, FieldHeight - 1), 8, 8);
        int landed = !streaming ? (t >= ProcessTo ? Words.Length : 0)
            : Enumerable.Range(0, Words.Length).Count(i => t >= (flights[i] == null ? Departs(i) : Departs(i) + FlightTime));
        double caretX = 11;
        if (landed > 0)
        {
            var line = Text(string.Join(" ", Words.Take(landed)), 12.5, ink);
            dc.DrawText(line, new Point(11, (FieldHeight - line.Height) / 2));
            caretX += line.Width + 1;
        }
        if (t * 2.2 % 2 < 1.3)
            dc.DrawRectangle(Res("Accent", Brushes.Teal), null, new Rect(caretX, FieldHeight / 2 - 7, 1.2, 14));

        // The dictation panel: the wave and the words heard so far, then processing.
        bool listening = t >= ListenFrom && t < ListenTo, processing = !streaming && t >= ListenTo && t < ProcessTo;
        if (listening || processing)
        {
            var panel = Panel;
            dc.DrawRoundedRectangle(PanelFill, null, panel, PanelHeight / 2, PanelHeight / 2);
            if (processing)
            {
                var note = Text("Обработка…", 11.5, PanelInk);
                dc.DrawText(note, new Point(panel.X + (panel.Width - note.Width) / 2, panel.Y + (panel.Height - note.Height) / 2));
            }
            else
            {
                for (int i = 0; i < 7; i++)
                {
                    double h = 3 + 10 * Math.Abs(Math.Sin(t * 7.3 + i * .9)) * (.55 + .45 * Math.Sin(t * 2.1 + i));
                    dc.DrawRoundedRectangle(PanelInk,
                        null,
                        new Rect(panel.X + 14 + i * 4.6, panel.Y + (panel.Height - h) / 2, 2.4, h),
                        1.2,
                        1.2);
                }
                int heard = Enumerable.Range(0, Words.Length).Count(i => t >= Heard(i));
                if (heard > 0)
                {
                    var words = Text(string.Join(" ", Words.Take(heard)), 11.5, PanelInk);
                    dc.DrawText(words, new Point(panel.X + PanelTextLeft, panel.Y + (panel.Height - words.Height) / 2));
                }
            }
        }

        // Words on their way from the panel to the field.
        for (int i = 0; i < Words.Length; i++)
            flights[i]?.Paint(dc, t - Departs(i));
    }

    private static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    // The tooltip for the insertion mode: both modes, one under the other.
    internal static object Explanation(Func<(string Effect, double Opacity)> effect)
    {
        var panel = new StackPanel { Margin = new Thickness(2, 2, 2, 4) };
        void Mode(string title, string note, bool stream, double top)
        {
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 1) });
            var hint = new TextBlock { Text = note, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            panel.Children.Add(hint);
            panel.Children.Add(new InsertionDemo(stream, effect) { HorizontalAlignment = HorizontalAlignment.Left });
        }
        Mode("Потоковый", "Слова летят из панели в поле, пока вы говорите.", true, 0);
        Mode("Целиком", "Панель показывает, что слышит, а текст вставляется одним куском в конце.", false, 16);
        return panel;
    }
}
