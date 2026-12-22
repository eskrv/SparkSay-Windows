using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using static SparkSay.Checking;

namespace SparkSay;

// The dictation panel: which words it shows, and that nothing it says is lost.
internal static class PanelChecks
{
    private const string Speech = "сегодня мы обсудили план работ на следующую неделю и решили что сначала нужно "
        + "закончить проверку установки а потом перейти к новой странице настроек";
    private const string Trouble = "Не удалось включить микрофон. Проверьте, что он подключён и что Windows разрешает доступ к нему.";

    internal static readonly (string, Action)[] All =
    [
        ("the panel keeps the newest words in view", NewestWords),
        ("the panel says it is processing when it shows only the wave", ProcessingWithoutText),
        ("the panel tells when the microphone is slow to open", SlowMicrophone),
        ("the panel shows a refusal while it is hidden, and a dictation replaces it", Refusal),
        ("the panel wraps a long message", LongMessage),
        ("the panel finds the screen again when its monitor is gone", MonitorGone),
    ];

    private static T Field<T>(DictationOverlay overlay, string name) =>
        (T)typeof(DictationOverlay).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(overlay)!;
    private static OverlayWindow Panel(DictationOverlay overlay) => Field<OverlayWindow>(overlay, "panel");
    private static TextBlock Line(DictationOverlay overlay) => Field<TextBlock>(overlay, "transcript");
    private static Border LineBox(DictationOverlay overlay) => Field<Border>(overlay, "transcriptBox");
    private static Border WaveBox(DictationOverlay overlay) => Field<Border>(overlay, "waveBox");

    private static double Width(TextBlock block, string text) => new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch), block.FontSize, Brushes.Black, 1).Width;
    // The box lies inside the window, so all of it is drawn.
    private static bool Seen(DictationOverlay overlay, FrameworkElement box)
    {
        if (!box.IsVisible)
            return false;
        var bounds = box.TransformToAncestor(Panel(overlay)).TransformBounds(new Rect(box.RenderSize));
        return new Rect(Panel(overlay).RenderSize).Contains(bounds);
    }

    private static void NewestWords()
    {
        using var overlay = new DictationOverlay();
        overlay.Begin(top: false, showText: true, showWave: true);
        for (int end = 20; end <= Speech.Length; end += 7)
            overlay.Update(Speech[..end], .1f);
        overlay.Update(Speech, .1f);
        Wait();
        var line = Line(overlay);
        Require(line.Text.EndsWith("новой странице настроек"), "the line ends with «" + line.Text[^20..] + "»");
        Require(Width(line, line.Text) <= line.ActualWidth + 1,
            $"the line needs {Width(line, line.Text):F0} and has {line.ActualWidth:F0}: its end is cut");
        Require(Width(line, line.Text) > line.ActualWidth * .75, "too little of the speech is shown: " + line.Text);
        overlay.Update(new string('щ', 300), .1f);
        Wait();
        Require(Width(line, line.Text) <= line.ActualWidth + 1, "an endless word is cut at its end");
    }

    private static void ProcessingWithoutText()
    {
        using var overlay = new DictationOverlay();
        overlay.Begin(top: false, showText: false, showWave: true);
        Wait();
        Require(Seen(overlay, WaveBox(overlay)) && !LineBox(overlay).IsVisible, "only the wave is expected while recording");
        overlay.Processing();
        Wait();
        Require(Line(overlay).Text == "Обработка…" && Seen(overlay, LineBox(overlay)), "«Обработка…» lies outside the panel");
        overlay.End("Текст скопирован · Ctrl+V");
        Wait();
        Require(Seen(overlay, LineBox(overlay)) && !WaveBox(overlay).IsVisible, "the closing message is not seen");
    }

    private static void SlowMicrophone()
    {
        using var overlay = new DictationOverlay();
        overlay.Listening();
        overlay.Begin(top: false, showText: true, showWave: true, listening: false);
        var line = Line(overlay);
        Require(line.Text == "Говорите…" && line.Opacity < .8, "«Говорите…» is not dimmed before the microphone is open");
        Wait(350);
        Require(line.Text == "Включаю микрофон…", "after 250 ms the line says «" + line.Text + "»");
        overlay.Update("", 0);
        Require(line.Text == "Включаю микрофон…", "an update without words replaced it with «" + line.Text + "»");
        overlay.Listening();
        Require(line.Text == "Говорите…" && line.Opacity == 1, "an open microphone is shown as «" + line.Text + "»");

        overlay.Begin(top: false, showText: true, showWave: true, listening: false);
        overlay.Listening();
        Wait(350);
        Require(line.Text == "Говорите…" && line.Opacity == 1, "a microphone that opened in time is called slow");

        overlay.Begin(top: false, showText: false, showWave: true, listening: false);
        Wait(350);
        Require(line.Text == "Включаю микрофон…" && Seen(overlay, LineBox(overlay)), "the wave alone does not tell that the microphone is slow");
        overlay.Listening();
        Wait();
        Require(Seen(overlay, WaveBox(overlay)) && !LineBox(overlay).IsVisible, "the wave did not come back");

        overlay.Processing();
        overlay.Listening();
        Require(line.Text == "Обработка…", "a late signal replaced «Обработка…»");
        overlay.End();
        overlay.Listening();
        Require(!Panel(overlay).IsVisible, "a late signal opened the panel");
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    private static void Refusal()
    {
        using var overlay = new DictationOverlay();
        overlay.Notice(top: true, "Скачайте модель в настройках SparkSay.", TimeSpan.FromMilliseconds(500));
        Wait();
        Require(Seen(overlay, LineBox(overlay)), "the refusal is not shown");
        Require(Line(overlay).Text.StartsWith("Скачайте модель") && Line(overlay).Opacity == 1, "the panel says «" + Line(overlay).Text + "»");
        Require(!Panel(overlay).IsActive && GetForegroundWindow() != new WindowInteropHelper(Panel(overlay)).Handle, "the refusal took the focus");
        overlay.Update("слова", .1f);
        Require(Line(overlay).Text.StartsWith("Скачайте модель"), "words replaced the refusal");
        Wait(700);
        Require(!Panel(overlay).IsVisible, "the refusal stays on the screen");

        overlay.Notice(top: false, "Модель ещё скачивается. Подождите немного.", TimeSpan.FromMilliseconds(300));
        overlay.Begin(top: false, showText: true, showWave: true);
        Wait(500);
        Require(Panel(overlay).IsVisible && Line(overlay).Text == "Говорите…" && Seen(overlay, WaveBox(overlay)), "a dictation did not replace the refusal");
        // Refused after the panel was opened for the dictation, as in a password field.
        overlay.Notice(top: false, "Диктовка недоступна в поле пароля.", TimeSpan.FromMilliseconds(300));
        Wait(500);
        Require(!Panel(overlay).IsVisible, "the panel stayed after a refused dictation");
    }

    private static void LongMessage()
    {
        using var overlay = new DictationOverlay();
        overlay.Notice(top: false, "Коротко");
        Wait();
        double single = Line(overlay).ActualHeight;
        overlay.Notice(top: false, Trouble);
        Wait();
        Require(Line(overlay).ActualHeight > single * 1.8, "a long refusal stays on one line");
        Require(Seen(overlay, LineBox(overlay)), $"its second line lies outside the panel: line {Line(overlay).ActualHeight}, box {LineBox(overlay).RenderSize} at {LineBox(overlay).TransformToAncestor(Panel(overlay)).Transform(new Point())}, window {Panel(overlay).RenderSize}");
        overlay.Begin(top: false, showText: true, showWave: true);
        Wait();
        Require(Line(overlay).ActualHeight < single * 1.5, "the next dictation starts with a tall line");
        overlay.End(Trouble);
        Wait();
        Require(Line(overlay).ActualHeight > single * 1.8 && Seen(overlay, LineBox(overlay)), "a long closing message is cut");
        Wait(1700);
        Require(Panel(overlay).IsVisible, "two lines are gone before they can be read");
    }

    private static void MonitorGone()
    {
        using var overlay = new DictationOverlay();
        overlay.Begin(top: false, showText: true, showWave: true);
        Wait();
        typeof(DictationOverlay).GetField("workArea", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(overlay, new ScreenRect(9000, 0, 10920, 1032));
        overlay.End("Текст скопирован · Ctrl+V");
        Wait();
        var corner = Panel(overlay).PointToScreen(new Point());
        Require(OverlayWindow.WorkAreaAt(corner).Contains(corner), $"the panel went to {corner}, where no monitor is");
    }
}
