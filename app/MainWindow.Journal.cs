using System.Windows;
using System.Windows.Controls;
namespace SparkSay;

// The journal of dictated phrases.
public partial class MainWindow
{
    // The day the lists below were made on: «Сегодня» and «Вчера» are true only until midnight.
    private DateTime shownDay;
    // The journal lists phrases by day, newest first; the dictation page shows the last three.
    private void RefreshHistory()
    {
        var items = HistorySearch.Filter(history, HistoryFilter.Text).ToList();
        var today = shownDay = DateTime.Today;
        HistoryList.ItemsSource = items
            .GroupBy(i => i.Date.ToLocalTime().Date)
            .Select(g => new HistoryDay(DayTitle(g.Key, today), g.Select(i => new HistoryRow(i, i.Date.ToLocalTime().ToString("HH:mm"))).ToList()))
            .ToList();
        RecentList.ItemsSource = history.Take(3)
            .Select(i => new HistoryRow(i, i.Date.ToLocalTime().Date == today
                ? i.Date.ToLocalTime().ToString("HH:mm")
                : i.Date.ToLocalTime().ToString("d MMM", Russian)))
            .ToList();
        RecentSection.Visibility = history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryCount.Text = items.Count > 0 && !string.IsNullOrWhiteSpace(HistoryFilter.Text) ? "Найдено: " + items.Count : "";
        HistoryCount.Visibility = HistoryCount.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryFilter.Visibility = history.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        ClearHistoryButton.IsEnabled = history.Count > 0 || LocalHistory.Error != null;
        HistoryError.Text = LocalHistory.Error ?? "";
        HistoryError.Visibility = LocalHistory.Error == null ? Visibility.Collapsed : Visibility.Visible;
        EmptyHistory.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool searching = history.Count > 0;
        EmptyHistoryTitle.Text = searching ? "Ничего не найдено" : "Журнал пуст";
        EmptyHistoryText.Text = searching
            ? "Попробуйте другое слово."
            : $"Здесь появятся ваши диктовки. Нажмите {settings.Hotkey} в любом поле.";
    }
    private void HistoryPageShown(object s, DependencyPropertyChangedEventArgs e)
    {
        if (HistoryPage.IsVisible)
            RefreshHistory();
    }
    private static readonly System.Globalization.CultureInfo Russian = new("ru-RU");
    private static string DayTitle(DateTime day, DateTime today) =>
        day == today ? "Сегодня"
        : day == today.AddDays(-1) ? "Вчера"
        : day.ToString(day.Year == today.Year ? "d MMMM" : "d MMMM yyyy", Russian);
    private void JournalEnabledChanged(object s, RoutedEventArgs e) =>
        Change(settings.KeepHistory, JournalEnabled.IsChecked == true, v => settings.KeepHistory = v, duringDictation: true);
    private void FilterHistory(object s, TextChangedEventArgs e)
    {
        if (loaded)
            RefreshHistory();
    }

    private void CopyHistory(object s, RoutedEventArgs e)
    {
        if ((s as FrameworkElement)?.DataContext is HistoryRow row)
            CopyText(row.Item.Text);
    }

    private void DeleteHistory(object s, RoutedEventArgs e)
    {
        if ((s as FrameworkElement)?.DataContext is HistoryRow { Item: var item }
            && !PressedAgain()
            && ChangeHistory("Не удалено.", () => history.Remove(item)))
            ShowMessage("Фраза удалена.", () => PutBack(item));
    }
    // Only the deleted phrase comes back, to its place by time: newer ones may have come since.
    private Task PutBack(HistoryItem item)
    {
        ChangeHistory("Не возвращено.", () =>
        {
            int place = history.FindIndex(i => i.Date <= item.Date);
            history.Insert(place < 0 ? history.Count : place, item);
            if (history.Count > HistorySearch.MaximumItems)
                history.RemoveAt(history.Count - 1);
        });
        return Task.CompletedTask;
    }
    // Changes the journal and writes it down. If it cannot be written, it stays as it was.
    private bool ChangeHistory(string otherwise, Action change)
    {
        var before = history.ToList();
        change();
        Exception? trouble = null;
        try
        {
            LocalHistory.Save(history);
        }
        catch (Exception ex)
        {
            trouble = ex;
            history.Clear();
            history.AddRange(before);
        }
        KeepPlace(HistoryPage.IsVisible ? HistoryList : RecentList, RefreshHistory);
        if (trouble != null)
            ShowMessage(otherwise + " " + Failure.Text(trouble));
        return trouble == null;
    }
    private void ClearHistory(object s, RoutedEventArgs e)
    {
        if (MessageBox.Show("Очистить журнал? Все сохранённые фразы будут удалены.", "SparkSay", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        HideMessage();
        try
        {
            LocalHistory.Clear();
            history.Clear();
            RefreshHistory();
        }
        catch (Exception ex)
        {
            ShowMessage("Не удалено. " + Failure.Text(ex));
        }
    }
}
