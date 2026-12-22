using System.Windows;
using System.Windows.Controls;
namespace SparkSay;

// The statistics page.
public partial class MainWindow
{
    private void RefreshStats()
    {
        var ru = Russian;
        StatWords.Text = stats.TotalWords.ToString("N0", ru);
        StatWordsLabel.Text = Plural(stats.TotalWords, "слово надиктовано", "слова надиктовано", "слов надиктовано");
        StatSessions.Text = stats.TotalSessions.ToString("N0", ru);
        StatSessionsLabel.Text = Plural(stats.TotalSessions, "диктовка", "диктовки", "диктовок");
        Statistics.Text = ShortDuration(stats.TotalSeconds);
        StatSpeed.Text = Math.Round(stats.WordsPerMinute).ToString("N0", ru);
        RenderChart();
        // Typing is counted at 40 words a minute, an ordinary speed for most people.
        double typing = stats.TotalWords / 40.0 * 60;
        TypingTime.Text = Duration(typing);
        DictationTime.Text = Duration(stats.TotalSeconds);
        double share = typing > 0 ? Math.Clamp(stats.TotalSeconds / typing, 0, 1) : 0;
        DictationShare.Width = new GridLength(share, GridUnitType.Star);
        DictationRest.Width = new GridLength(1 - share, GridUnitType.Star);
        SavedNote.Text = stats.TotalWords == 0
            ? "Здесь появится, сколько времени сэкономила диктовка."
            : typing > stats.TotalSeconds
                ? $"Диктовка сэкономила около {Duration(typing - stats.TotalSeconds)} по сравнению с набором 40 слов в минуту."
                : "Пока набор на клавиатуре со скоростью 40 слов в минуту был бы не медленнее.";
        RecordDay.Text = stats.BestDay is { } best
            ? $"{best.Words.ToString("N0", ru)} {Plural(best.Words, "слово", "слова", "слов")}, {best.Day.ToString("d MMMM", ru)}"
            : "—";
        RecordLongest.Text = stats.LongestWords > 0
            ? $"{stats.LongestWords.ToString("N0", ru)} {Plural(stats.LongestWords, "слово", "слова", "слов")}"
            : "—";
        int streak = stats.Streak(DateOnly.FromDateTime(DateTime.Now));
        RecordStreak.Text = streak > 0 ? $"{streak} {Plural(streak, "день", "дня", "дней")}" : "—";
    }
    internal static string Plural(long n, string one, string few, string many)
    {
        long tens = n % 100, units = n % 10;
        return tens is >= 11 and <= 14 ? many : units == 1 ? one : units is >= 2 and <= 4 ? few : many;
    }
    private static string Duration(double seconds)
    {
        var d = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return d.TotalHours >= 1
            ? $"{(long)d.TotalHours} ч {d.Minutes} мин"
            : d.TotalMinutes >= 1 ? $"{d.Minutes} мин {d.Seconds} с" : $"{d.Seconds} с";
    }
    // For the large figures: the largest unit only, so the number stays on one line.
    private static string ShortDuration(double seconds)
    {
        var d = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return d.TotalHours >= 1 ? $"{d.TotalHours:0.#} ч" : d.TotalMinutes >= 1 ? $"{(int)d.TotalMinutes} мин" : $"{d.Seconds} с";
    }
    private void ChartRangeChanged(object s, RoutedEventArgs e)
    {
        if (loaded)
            RenderChart();
    }
    // Words per day as columns, today in the accent colour, with a light grid and labels on the left.
    private void RenderChart()
    {
        int count = ChartWeek.IsChecked == true ? 7 : 30;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var days = Enumerable.Range(0, count).Select(i => today.AddDays(i - count + 1)).ToList();
        var words = days.Select(stats.WordsOn).ToList();
        long total = words.Sum();
        int active = words.Count(w => w > 0);
        var ru = Russian;
        ChartSummary.Text = total == 0
            ? $"За {count} дней диктовок не было."
            : $"За {count} дней: {total.ToString("N0", ru)} {Plural(total, "слово", "слова", "слов")}, в среднем {(total / active).ToString("N0", ru)} в день, когда вы диктовали.";
        long top = Math.Max(10, words.Max());
        // A round top for the scale: 1, 2 or 5 times a power of ten.
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(top)));
        long scale = (long)(new[] { 1, 2, 2.5, 5, 10 }.Select(m => m * magnitude).First(v => v >= top));
        ChartBars.Children.Clear();
        ChartBars.ColumnDefinitions.Clear();
        ChartLabels.Children.Clear();
        ChartLabels.ColumnDefinitions.Clear();
        ChartGrid.Children.Clear();
        ChartAxis.Children.Clear();
        foreach (var fraction in new[] { 0.0, 0.5, 1.0 })
        {
            var line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, fraction * 150) };
            line.SetResourceReference(Border.BackgroundProperty, "Divider");
            ChartGrid.Children.Add(line);
            // The scale takes the width of its longest number.
            var label = Caption(((long)(scale * fraction)).ToString("N0", ru), "Muted");
            label.TextWrapping = TextWrapping.NoWrap;
            label.HorizontalAlignment = HorizontalAlignment.Right;
            label.VerticalAlignment = VerticalAlignment.Top;
            label.Margin = new Thickness(0, 150 - fraction * 150, 0, 0);
            ChartAxis.Children.Add(label);
        }
        for (int i = 0; i < count; i++)
        {
            ChartBars.ColumnDefinitions.Add(new ColumnDefinition());
            ChartLabels.ColumnDefinitions.Add(new ColumnDefinition());
            var bar = new Border
            {
                Height = words[i] == 0 ? 0 : Math.Max(3, 150.0 * words[i] / scale),
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(2, 2, 0, 0),
                Margin = new Thickness(count == 7 ? 14 : 2, 0, count == 7 ? 14 : 2, 0)
            };
            bar.SetResourceReference(Border.BackgroundProperty, days[i] == today ? "AccentFill" : "BarFill");
            // The whole column answers the mouse, so short bars are easy to point at.
            var column = new Grid
            {
                Background = System.Windows.Media.Brushes.Transparent,
                ToolTip = $"{days[i].ToString("d MMMM", ru)}: {words[i].ToString("N0", ru)} {Plural(words[i], "слово", "слова", "слов")}"
            };
            ToolTipService.SetInitialShowDelay(column, 100);
            column.Children.Add(bar);
            Grid.SetColumn(column, i);
            ChartBars.Children.Add(column);
            bool labelled = count == 7 || i % 5 == (count - 1) % 5;
            if (!labelled)
                continue;
            var text = Caption(count == 7 ? days[i].ToString("ddd", ru) : days[i].ToString("d.MM", ru), days[i] == today ? "Accent" : "Muted");
            text.TextAlignment = TextAlignment.Center;
            text.TextWrapping = TextWrapping.NoWrap;
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.Margin = new Thickness(-24, 0, -24, 0);
            Grid.SetColumn(text, i);
            ChartLabels.Children.Add(text);
        }
    }
    private void ResetStats(object s, RoutedEventArgs e)
    {
        if (MessageBox.Show("Сбросить статистику? Журнал останется.", "SparkSay", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        try
        {
            // The file first: if it cannot be written, the page goes on showing what is in it.
            new DictationStatistics().Save();
            stats.Reset();
            RefreshStats();
        }
        catch (Exception ex)
        {
            ShowMessage("Не сброшено. " + Failure.Text(ex));
        }
    }
}
