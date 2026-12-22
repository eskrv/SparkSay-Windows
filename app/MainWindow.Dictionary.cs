using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace SparkSay;

// The dictionary page and rules learned from corrections.
public partial class MainWindow
{
    // The list shows one entry per replacement with every way it is recognised;
    // the settings keep one rule per variant. Entries are edited in a small window.
    private void RefreshDictionary()
    {
        var all = DictionaryGroup.From(settings.Dictionary);
        var query = DictionaryFilter.Text.Trim();
        var groups = query.Length == 0
            ? all
            : all.Where(g => g.To.Contains(query, StringComparison.OrdinalIgnoreCase)
                || g.Variants.Any(v => v.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
        ReplacementList.ItemsSource = null;
        ReplacementList.ItemsSource = groups;
        DictionaryCount.Text = $"{all.Count} {Plural(all.Count, "замена", "замены", "замен")}"
            + (all.Count == settings.Dictionary.Count ? "" : $", {settings.Dictionary.Count} {Plural(settings.Dictionary.Count, "вариант", "варианта", "вариантов")} распознавания");
        NoDictionaryMatch.Visibility = groups.Count == 0 && all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LearnedLegend.Visibility = all.Any(g => g.Learned) ? Visibility.Visible : Visibility.Hidden;
        ClearDictionaryButton.IsEnabled = settings.Dictionary.Count > 0;
        DictionaryContent.Visibility = settings.Dictionary.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyDictionary.Visibility = settings.Dictionary.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void CorrectionWindowChanged(object s, SelectionChangedEventArgs e) =>
        Change(settings.CorrectionWindowSeconds.ToString(), Picked(CorrectionWindowChoice),
            v => settings.CorrectionWindowSeconds = int.Parse(v), duringDictation: true);
    private void FilterDictionary(object s, TextChangedEventArgs e)
    {
        if (loaded)
            RefreshDictionary();
    }
    // A row's own buttons act on that row; double-click acts on the selected one.
    private DictionaryGroup? TargetGroup(object s) =>
        (s as FrameworkElement)?.DataContext as DictionaryGroup ?? ReplacementList.SelectedItem as DictionaryGroup;
    private void NewReplacement(object s, RoutedEventArgs e) => OpenEntry(null);
    private void EditReplacement(object s, RoutedEventArgs e)
    {
        if (TargetGroup(s) is { } g)
            OpenEntry(g);
    }
    private void EditSelected(object s, MouseButtonEventArgs e)
    {
        // A double click on a button of the line belongs to that button.
        for (var over = e.OriginalSource as Visual; over != null; over = VisualTreeHelper.GetParent(over) as Visual)
            if (over is Button)
                return;
        EditReplacement(s, e);
    }
    private async void OpenEntry(DictionaryGroup? entry)
    {
        var editor = new DictionaryEntryWindow(this, entry?.To, entry?.Variants ?? new List<string>());
        if (editor.ShowDialog() != true)
            return;
        // A dictation can start while this window is open. Its text must follow one set of
        // rules from the first word to the last, so the change waits until it is over.
        await WhenIdle();
        var previousTo = entry?.To;
        if (editor.DeleteRequested)
        {
            RemoveReplacement(previousTo!);
            return;
        }
        // The entry's own variants are replaced; a variant taken from another entry moves here.
        var kept = settings.Dictionary.Where(r => !editor.Variants.Contains(r.From, StringComparer.OrdinalIgnoreCase)
            && (previousTo == null || r.To != previousTo)).ToList();
        if (kept.Count + editor.Variants.Count > UserSettings.MaximumRules)
        {
            MessageBox.Show($"Достигнут лимит: {UserSettings.MaximumRules} вариантов.", "SparkSay");
            return;
        }
        ChangeDictionary("Не сохранено.", () => settings.Dictionary = [.. kept, .. editor.Variants.Select(v => new ReplacementRule(v, editor.Replacement))]);
    }
    // Changes the rules and writes them down. If they cannot be written, they stay as they were.
    private bool ChangeDictionary(string otherwise, Action change)
    {
        var before = settings.Dictionary.ToList();
        change();
        Exception? trouble = null;
        try
        {
            settings.Save();
        }
        catch (Exception ex)
        {
            trouble = ex;
            settings.Dictionary = before;
        }
        KeepPlace(ReplacementList, RefreshDictionary);
        if (trouble != null)
            ShowMessage(otherwise + " " + Failure.Text(trouble));
        return trouble == null;
    }
    private async void ClearDictionary(object s, RoutedEventArgs e)
    {
        if (RefusedNow()
            || settings.Dictionary.Count == 0
            || MessageBox.Show("Удалить все правила?", "SparkSay", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        await WhenIdle();
        HideMessage();
        ChangeDictionary("Не удалено.", settings.Dictionary.Clear);
    }
    private void DeleteReplacement(object s, RoutedEventArgs e)
    {
        if (TargetGroup(s) is { } g && !PressedAgain() && !RefusedNow())
            RemoveReplacement(g.To);
    }
    private void RemoveReplacement(string to)
    {
        var removed = settings.Dictionary.Select((rule, place) => (place, rule)).Where(r => r.rule.To == to).ToList();
        if (ChangeDictionary("Не удалено.", () => settings.Dictionary.RemoveAll(r => r.To == to)))
            ShowMessage($"Замена на «{Brief(to)}» удалена.", () => PutBack(removed));
    }
    // Only the deleted rules come back, each to its place: the dictionary may have changed since.
    private async Task PutBack(List<(int Place, ReplacementRule Rule)> removed)
    {
        await WhenIdle();
        var missing = removed.Where(r => !settings.Dictionary.Any(d => d.From.Equals(r.Rule.From, StringComparison.OrdinalIgnoreCase))).ToList();
        if (settings.Dictionary.Count + missing.Count > UserSettings.MaximumRules)
        {
            ShowMessage($"Не возвращено. Достигнут лимит: {UserSettings.MaximumRules} вариантов.");
            return;
        }
        ChangeDictionary("Не возвращено.", () =>
        {
            foreach (var (place, rule) in missing)
                settings.Dictionary.Insert(Math.Min(place, settings.Dictionary.Count), rule);
        });
    }
    private static string Brief(string text) => text.Length <= 40 ? text : text[..40].TrimEnd() + "…";

    private long lastDeletion;
    // The second press of a double click, or a key held down, would delete the next line:
    // it has moved to the place of the deleted one.
    private bool PressedAgain()
    {
        long since = Environment.TickCount64 - lastDeletion;
        lastDeletion = Environment.TickCount64;
        return since < System.Windows.Forms.SystemInformation.DoubleClickTime;
    }
    // A list that is filled anew loses the keyboard. Someone who works without the mouse goes
    // on from the same place of it, not from the top of the window.
    private void KeepPlace(ItemsControl list, Action refresh)
    {
        int place = InputManager.Current.MostRecentInputDevice is KeyboardDevice
            ? Buttons(list).ToList().IndexOf((Keyboard.FocusedElement as Button)!)
            : -1;
        refresh();
        if (place < 0)
            return;
        UpdateLayout();
        if (Buttons(list).ToList() is { Count: > 0 } buttons && list.IsVisible)
            buttons[Math.Min(place, buttons.Count - 1)].Focus();
        else
            FocusPage();
    }
    private static IEnumerable<Button> Buttons(DependencyObject part)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(part); i++)
        {
            var child = VisualTreeHelper.GetChild(part, i);
            if (child is Button button)
                yield return button;
            else
                foreach (var inside in Buttons(child))
                    yield return inside;
        }
    }

    // One setting, shown as a checkbox in the dictionary and as a choice in the settings.
    private void ShowReplacementsChanged(object s, RoutedEventArgs e) => SetShowReplacements(ShowReplacementsToggle.IsChecked == true);
    private void ReplacementsChoiceChanged(object s, SelectionChangedEventArgs e) => SetShowReplacements(ReplacementsChoice.SelectedIndex == 1);
    private void SetShowReplacements(bool show) => Change(settings.ShowReplacements, show, v =>
    {
        settings.ShowReplacements = v;
        ShowReplacementsToggle.IsChecked = v;
        ReplacementsChoice.SelectedIndex = v ? 1 : 0;
    }, duringDictation: true);
    private void LearnToggleChanged(object s, RoutedEventArgs e)
    {
        Change(settings.LearnCorrections, LearnToggle.IsChecked == true, v => settings.LearnCorrections = v, duringDictation: true);
        if (loaded && !settings.LearnCorrections)
            StopWatching();
    }

    private List<(string From, string To)>? pendingLearned;
    private CorrectionToast? correctionToast;
    private readonly CorrectionMemory corrections = new();
    // Words retyped after a dictation join the dictionary; the card offers to take them back.
    private void Learned(List<(string From, string To)> found)
    {
        if (!settings.LearnCorrections)
            return;
        // A fix made right before the next dictation is added once that dictation ends.
        if (Dictating)
        {
            pendingLearned = found;
            return;
        }
        var change = settings.Learn(corrections.Confirm(found));
        if (change.Added.Count == 0)
            return;
        try
        {
            settings.Save();
        }
        catch (Exception ex)
        {
            settings.Unlearn(change);
            DeliveryLog.Write("learn:save-failed " + ex.GetType().Name);
            return;
        }
        RefreshDictionary();
        DeliveryLog.Write($"learn:added rules={change.Added.Count}");
        correctionToast ??= new CorrectionToast();
        correctionToast.Show(change.Added, settings.OverlayAtTop, async () =>
        {
            corrections.Reject(change.Added);
            await WhenIdle();
            settings.Unlearn(change);
            try
            {
                settings.Save();
            }
            catch (Exception ex)
            {
                DeliveryLog.Write("learn:undo-save-failed " + ex.GetType().Name);
            }
            RefreshDictionary();
            DeliveryLog.Write("learn:undone");
        });
    }
}
