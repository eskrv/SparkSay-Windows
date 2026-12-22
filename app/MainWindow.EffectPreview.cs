using System.Windows;
using System.Windows.Controls;
namespace SparkSay;

// The "show" button for word effects.
public partial class MainWindow
{
    // A demonstration of the chosen effect: the dictation panel appears and a short
    // phrase flies, word by word, into the preview line, as it would into a text field.
    // It uses the choices on screen, so an effect can be tried before it is saved.
    private static readonly string[] DemoWords = { "Слова", "оживают", "прямо", "на", "экране" };
    private const int DemoLead = 350, DemoGap = 330, DemoFlight = 480, DemoRest = 700;
    private readonly System.Windows.Threading.DispatcherTimer demoClock = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private bool demoRunning;
    private int demoWord;
    private long demoStarted;
    private string demoEffect = "";
    private void PreviewEffect(object s, RoutedEventArgs e)
    {
        if (demoRunning || RefusedNow())
            return;
        demoEffect = Picked(EffectChoice);
        EffectPreviewText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        if (demoEffect == "None")
        {
            EffectPreviewText.Text = "Эффект отключён: выберите его в списке выше.";
            return;
        }
        if (!SystemLook.Animations)
        {
            EffectPreviewText.Text = "Анимации отключены в параметрах Windows.";
            return;
        }
        demoRunning = true;
        demoWord = 0;
        demoStarted = Environment.TickCount64;
        EffectPreviewButton.IsEnabled = false;
        EffectPreviewText.Text = "";
        EffectPreviewText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        overlay.Begin(PositionChoice.SelectedIndex == 1, IndicatorChoice.SelectedIndex != 0, IndicatorChoice.SelectedIndex != 1);
        demoClock.Start();
    }
    private void DemoTick()
    {
        // A real dictation takes the panel over at once.
        if (Dictating)
        {
            StopDemo(!PanelInUse);
            return;
        }
        long t = Environment.TickCount64 - demoStarted;
        // The meter moves as if someone were speaking; the panel shows the words heard so far.
        int heard = t < DemoLead - 200 ? 0 : (int)Math.Min(DemoWords.Length, (t - (DemoLead - 200)) / DemoGap + 1);
        overlay.Update(string.Join(" ", DemoWords.Take(heard)), (float)(.11 + .08 * Math.Sin(t / 90.0) + .05 * Math.Sin(t / 37.0)));
        while (demoWord < DemoWords.Length && t >= DemoLead + demoWord * DemoGap)
        {
            if (DemoDestination(demoWord) is Point destination)
                overlay.Flight(DemoWords[demoWord], destination, demoEffect, OpacitySlider.Value, ScaleSlider.Value);
            demoWord++;
        }
        // A word appears in the line when its flight arrives.
        int landed = t < DemoLead + DemoFlight ? 0 : (int)Math.Min(DemoWords.Length, (t - DemoLead - DemoFlight) / DemoGap + 1);
        string shown = string.Join(" ", DemoWords.Take(landed));
        if (EffectPreviewText.Text != shown)
            EffectPreviewText.Text = shown;
        if (t > DemoLead + (DemoWords.Length - 1) * DemoGap + DemoFlight + DemoRest)
            StopDemo(true);
    }
    private void StopDemo(bool closePanel)
    {
        demoClock.Stop();
        demoRunning = false;
        EffectPreviewButton.IsEnabled = true;
        if (closePanel)
            overlay.End();
    }
    // Where the middle of a word will sit in the preview line, in screen pixels.
    private Point? DemoDestination(int index)
    {
        try
        {
            double dip = System.Windows.Media.VisualTreeHelper.GetDpi(EffectPreviewText).PixelsPerDip;
            var face = new System.Windows.Media.Typeface(EffectPreviewText.FontFamily,
                EffectPreviewText.FontStyle,
                EffectPreviewText.FontWeight,
                EffectPreviewText.FontStretch);
            double Width(string text) => new System.Windows.Media.FormattedText(text,
                System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                face,
                EffectPreviewText.FontSize,
                System.Windows.Media.Brushes.Black,
                dip).WidthIncludingTrailingWhitespace;
            double x = Width(string.Concat(DemoWords.Take(index).Select(word => word + " "))) + Width(DemoWords[index]) / 2;
            return EffectPreviewText.PointToScreen(new Point(Math.Min(x, Math.Max(1, EffectPreviewText.ActualWidth - 4)),
                Math.Max(1, EffectPreviewText.ActualHeight / 2)));
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
