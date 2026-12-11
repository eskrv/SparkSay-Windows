using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Diagnostics;
using System.Runtime.InteropServices;
namespace SparkSay;

public partial class MainWindow : Window
{
    private readonly List<HistoryItem> history;
    private readonly UserSettings settings;
    private readonly DictationStatistics stats;
    private readonly DictationOverlay overlay = new();
    private GlobalHotkey? hotkey;
    private System.Windows.Forms.NotifyIcon? tray;
    private bool exitRequested;
    private Recording? recording;
    private DesktopTarget? target;
    private DesktopTarget.PasteFallback? fallbackTarget;
    private nint originalWindow;
    private bool busy, global, stopPending, cancelRequested, deliveryFailed, loaded;
    // finishing: End is at work. A press of the dictation key in that time waits in queued.
    private bool finishing, hotkeyWorks = true;
    private long finishingSince;
    private readonly QueuedPress queued = new();
    private Task deliveryTask = Task.CompletedTask;
    private long nextLiveAttempt;
    private string lastPreview = "", delivered = "", latestStable = "", latestCommitted = "";
    private long previewChangedAt;
    private sealed record PreviewFrame(Recording Source, string Text, string Stable, string Committed, float Level);
    private PreviewFrame? pendingPreview;
    private readonly System.Windows.Threading.DispatcherTimer previewTimer = new() { Interval = TimeSpan.FromMilliseconds(45) };
    private readonly Stopwatch elapsed = new();
    private readonly LiveDelivery live = new();
    public MainWindow() : this(false) { }
    internal MainWindow(bool verification)
    {
        history = verification ? new() : LocalHistory.Load();
        settings = verification ? new() : UserSettings.Load();
        stats = verification ? new() : DictationStatistics.Load();
        InitializeComponent();
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "-";
        installedVersion = version;
        SidebarVersion.Text = "SparkSay " + version;
        InstalledVersion.Text = "\u0423\u0441\u0442\u0430\u043d\u043e\u0432\u043b\u0435\u043d\u0430 \u0432\u0435\u0440\u0441\u0438\u044f " + version;
        RefreshHistory();
        RefreshModel();
        RefreshStats();
        ThemeChoice.SelectedIndex = settings.Theme == "dark" ? 2 : settings.Theme == "light" ? 1 : 0;
        SourceInitialized += (_, _) => TitleBar.Apply(this, darkTheme);
        ApplyTheme(settings.Theme == "dark" || settings.Theme == "system" && SystemDark());
        Navigate(DictationPage);
        HotkeyText.Text = settings.Hotkey;
        InsertionChoice.SelectedIndex = settings.InsertAfterDictation ? 1 : 0;
        RefreshInsertionDescription();
        ShowSavedSettings();
        ShowInTaskbar = settings.ShowTaskbar;
        RefreshDictionary();
        InsertionInfo.ToolTip = new ToolTip { Content = InsertionDemo.Explanation(() => (settings.Effect, settings.EffectOpacity)) };
        loaded = true;
        if (!verification)
        {
            // Task Scheduler can take a moment to answer: the window does not wait for it.
            _ = Task.Run(() =>
            {
                try
                {
                    settings.RefreshLaunchAtLogin();
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException
                    or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
            });
        }
        RefreshShortcutHint();
        // Defaults stand in for settings that could not be read; they are not saved over the file.
        if (settings.Unread)
            Status.Text = "Настройки не прочитаны. Перезапустите SparkSay.";
        previewTimer.Tick += (_, _) => DrainPreview();
        demoClock.Tick += (_, _) => DemoTick();
        if (verification)
        {
            Closed += (_, _) => overlay.Dispose();
            return;
        }
        previewTimer.Start();
        // A newer version is looked for a few seconds after start, when nothing else is loading.
        Loaded += async (_, _) =>
        {
            await Task.Delay(4000);
            await LookForUpdate();
        };
        updateTimer.Tick += async (_, _) => await LookForUpdate();
        updateTimer.Start();
        SourceInitialized += (_, _) =>
        {
            hotkey = new GlobalHotkey((HwndSource)PresentationSource.FromVisual(this)!);
            hotkey.Pressed += () =>
            {
                DeliveryLog.Write("hotkey:pressed");
                if (HotkeyText.IsKeyboardFocusWithin)
                    return;
                if (settings.PushToTalk)
                {
                    if (recording == null && !busy)
                        _ = Begin(true);
                    // The previous dictation is still being stopped or delivered: the
                    // press must not be lost, or the user speaks into nothing.
                    else if (finishing || busy && recording != null)
                        queued.Press(hold: true, Environment.TickCount64 - finishingSince);
                }
                else
                    _ = Toggle(true);
            };
            hotkey.Released += () =>
            {
                DeliveryLog.Write("hotkey:released");
                queued.Release();
                if (!global)
                    return;
                if (busy)
                {
                    stopPending = true;
                    recording?.RequestStop();
                }
                else if (recording != null)
                    _ = End();
            };
            // The dictation key was only part of a shortcut (Ctrl+C, Ctrl+click): stop and leave no text behind.
            hotkey.Cancelled += () =>
            {
                DeliveryLog.Write("hotkey:cancelled");
                queued.Release();
                if (!global)
                    return;
                cancelRequested = true;
                if (busy)
                {
                    stopPending = true;
                    recording?.RequestStop();
                }
                else if (recording != null)
                    _ = End();
            };
            if (!ConfigureHotkey())
                TrayNotice(ShortcutHint.Text);
            if (settings.Unread)
                TrayNotice("Настройки не прочитаны: файл занят или недоступен. Перезапустите SparkSay.");
        };
        tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            Text = "SparkSay",
            Visible = true
        };
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Открыть SparkSay", null, (_, _) => Dispatcher.Invoke(() =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }));
        menu.Items.Add("Выход", null, (_, _) => Dispatcher.Invoke(() =>
        {
            exitRequested = true;
            Close();
        }));
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(() =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        });
        tray.BalloonTipClicked += (_, _) => Dispatcher.Invoke(() =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        });
        Loaded += (_, _) =>
        {
            if (Environment.GetCommandLineArgs().Contains("--background"))
                Hide();
        };
        Closing += (_, e) =>
        {
            if (busy || recording != null)
            {
                e.Cancel = true;
                exitRequested = false;
                Status.Text = "Сначала завершите диктовку или загрузку.";
            }
            else if (!exitRequested)
            {
                e.Cancel = true;
                Hide();
            }
        };
        sliderTimer.Tick += (_, _) =>
        {
            if (sliderSave.Due(Environment.TickCount64))
                SaveSliders();
        };
        Closed += (_, _) =>
        {
            // A slider moved a moment before leaving is still written.
            if (sliderSave.Take())
                SaveSliders();
            sliderTimer.Stop();
            previewTimer.Stop();
            TinyAsr.ClearCache();
            BatchRecognizer.ClearCache();
            hotkey?.Dispose();
            overlay.Dispose();
            if (tray != null)
            {
                tray.Visible = false;
                tray.Dispose();
            }
        };
        foreach (var box in Choices(this))
            FitChoice(box);
    }
    private static IEnumerable<ComboBox> Choices(DependencyObject node)
    {
        if (node is ComboBox box)
            yield return box;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var found in Choices(child))
                yield return found;
    }
    // A drop-down is as wide as its longest choice, so short lists stay short and
    // the width does not jump when the choice changes.
    private static void FitChoice(ComboBox box)
    {
        var face = new System.Windows.Media.Typeface(box.FontFamily, box.FontStyle, box.FontWeight, box.FontStretch);
        double widest = 0;
        foreach (var item in box.Items)
        {
            var text = (item as ComboBoxItem)?.Content?.ToString() ?? item?.ToString() ?? "";
            var shape = new System.Windows.Media.FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                face, box.FontSize, System.Windows.Media.Brushes.Black, 1.0);
            widest = Math.Max(widest, shape.WidthIncludingTrailingWhitespace);
        }
        // Text inset 12, chevron column 34, and a little air.
        box.Width = Math.Max(112, Math.Ceiling(widest) + 58);
    }
    private void Navigate(FrameworkElement page)
    {
        foreach (var p in new FrameworkElement[] { DictationPage, HistoryPage, ModelsPage, SettingsPage, DictionaryPage, StatsPage })
            p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
        // The open page is marked by the navigation style (a fill and an accent bar).
        foreach (var (button, p) in new (Button, FrameworkElement)[] { (NavDictation, DictationPage),
            (NavHistory, HistoryPage),
            (NavSettings, SettingsPage),
            (NavDictionary, DictionaryPage),
            (NavStats, StatsPage) })
            button.Tag = p == page ? "selected" : null;
        (page as ScrollViewer)?.ScrollToTop();
    }
    private void ShowDictation(object s, RoutedEventArgs e) => Navigate(DictationPage);
    private void ShowHistory(object s, RoutedEventArgs e) => Navigate(HistoryPage);
    private void ShowStats(object s, RoutedEventArgs e)
    {
        RefreshStats();
        Navigate(StatsPage);
    }
    private void ShowModels(object s, RoutedEventArgs e)
    {
        Navigate(SettingsPage);
        ModelSection.IsExpanded = true;
        ModelSection.BringIntoView();
    }
    private void ShowSettings(object s, RoutedEventArgs e) => Navigate(SettingsPage);
    private void ShowDictionary(object s, RoutedEventArgs e) => Navigate(DictionaryPage);
    private void RefreshModel()
    {
        if (RecognitionLanguage.Items[0] is ComboBoxItem auto)
            auto.Content = settings.ModelId == "tinyasr" ? "Авто (русский и английский)" : "Авто";
        FitChoice(RecognitionLanguage);
        ModelStatus.Text = ModelFiles.Damaged
            ? "Повреждена"
            : ModelFiles.Available ? (settings.ModelId == "tinyasr" ? "" : "Скачана") : "Не скачана";
        var active = AdditionalModels.Find(settings.ModelId);
        ActiveModel.Text = active == null
            ? "TinyASR. Текст появляется во время речи"
            : active.Title + ". Текст появляется после окончания речи";
        RecognitionLanguage.IsEnabled = active?.Engine is not (BatchEngine.GigaAM or BatchEngine.Parakeet);
        var installed = ModelFiles.Available && !ModelFiles.Damaged;
        DownloadButton.Content = ModelFiles.Damaged ? "Восстановить" : "Скачать";
        DownloadButton.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        TinyDelete.Visibility = installed && settings.ModelId != "tinyasr" ? Visibility.Visible : Visibility.Collapsed;
        TinyUse.Visibility = installed && settings.ModelId != "tinyasr" ? Visibility.Visible : Visibility.Collapsed;
        TinySelected.Text = installed && settings.ModelId == "tinyasr" ? "  Используется" : "";
        TinySelected.FontFamily = AppFonts.TextWithIcons;
        TinyMetadata.Text = (installed
            ? $"{(new FileInfo(ModelFiles.Asr).Length + new FileInfo(ModelFiles.Vad).Length) / 1_000_000d:F0} МБ на диске"
            : "Около 40 МБ на диске") + ", 0,1–0,4 ГБ памяти. Русский, английский, украинский. Текст во время речи";
        RenderModelCatalog();
    }
    private CancellationTokenSource? modelDownload;
    private TextBlock Caption(string text, string brush = "Ink2")
    {
        var t = new TextBlock { Text = text, FontSize = 12, LineHeight = 16, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }
    private void RenderModelCatalog()
    {
        if (OtherModelsPanel == null)
            return;
        OtherModelsPanel.Children.Clear();
        // Only TinyASR is checked with SparkSay; the other models are offered as they are.
        var note = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Margin = new Thickness(16, 0, 16, 0),
            Padding = new Thickness(0, 12, 0, 12),
            Child = Caption("Работа следующих моделей с SparkSay не проверена: распознавание может быть медленнее, хуже или не работать вовсе. Для повседневной диктовки рекомендуем TinyASR.", "Caution")
        };
        note.SetResourceReference(Border.BorderBrushProperty, "Divider");
        OtherModelsPanel.Children.Add(note);
        string? group = null;
        foreach (var spec in AdditionalModels.Catalog.OrderBy(s => s.Engine == BatchEngine.Whisper ? 0 : 1))
        {
            var title = spec.Engine == BatchEngine.Whisper ? "Whisper" : "Другие";
            if (title != group)
            {
                group = title;
                var heading = new TextBlock
                {
                    Text = title,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12,
                    Margin = new Thickness(16, 14, 16, 6)
                };
                heading.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
                OtherModelsPanel.Children.Add(heading);
            }
            var installed = AdditionalModels.IsInstalled(spec);
            var selected = installed && settings.ModelId == spec.Id;
            var description = Caption($"{spec.SizeBytes / 1_000_000:N0} МБ на диске, {spec.RamEstimate} памяти. {spec.Detail}");
            description.ToolTip = spec.RecommendedFor;
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var row = new SettingsRow
            {
                Style = (Style)FindResource("InnerRow"),
                Header = spec.Title,
                Description = description,
                Content = actions
            };
            if (selected)
            {
                var label = new TextBlock
                {
                    Text = "  Используется",
                    VerticalAlignment = VerticalAlignment.Center,
                    FontFamily = AppFonts.TextWithIcons
                };
                label.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                actions.Children.Add(label);
            }
            else
            {
                var button = new Button { Content = installed ? "Использовать" : "Скачать", IsEnabled = !busy };
                button.Click += async (_, _) =>
                {
                    if (installed)
                    {
                        SelectModel(spec.Id);
                        return;
                    }
                    await DownloadAdditional(spec);
                };
                actions.Children.Add(button);
                if (installed)
                {
                    var remove = new Button { Content = "Удалить…", IsEnabled = !busy, Margin = new Thickness(4, 0, 0, 0), Style = (Style)FindResource("Subtle") };
                    remove.Click += (_, _) =>
                    {
                        if (busy
                            || recording != null
                            || MessageBox.Show("Удалить скачанную модель? Её можно скачать повторно.",
                                "SparkSay",
                                MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                            return;
                        try
                        {
                            AdditionalModels.Remove(spec);
                            RefreshModel();
                        }
                        catch (Exception ex)
                        {
                            ModelStatus.Text = ex.Message;
                        }
                    };
                    actions.Children.Add(remove);
                }
            }
            OtherModelsPanel.Children.Add(row);
        }
    }
    private void SelectModel(string id)
    {
        if (busy || recording != null)
            return;
        if (id == "tinyasr" ? !ModelFiles.Available : AdditionalModels.Find(id) is not { } spec || !AdditionalModels.IsInstalled(spec))
            return;
        TinyAsr.ClearCache();
        BatchRecognizer.ClearCache();
        settings.ModelId = id;
        settings.Save();
        RefreshModel();
    }
    private void SelectTiny(object s, RoutedEventArgs e) => SelectModel("tinyasr");
    private async Task DownloadAdditional(BatchModelSpec spec)
    {
        if (updateBusy || busy || recording != null)
            return;
        busy = true;
        modelDownload = new();
        CancelModelButton.Visibility = Visibility.Visible;
        ModelStatus.Text = "Загрузка " + spec.Title + "…";
        try
        {
            await AdditionalModels.DownloadAsync(spec,
                new Progress<double>(p => ModelStatus.Text = $"{spec.Title} · {p:P0}"),
                modelDownload.Token);
            ModelStatus.Text = "Загрузка завершена";
        }
        catch (OperationCanceledException)
        {
            ModelStatus.Text = "Загрузка отменена";
        }
        catch (Exception ex)
        {
            ModelStatus.Text = ex.Message;
        }
        finally
        {
            busy = false;
            modelDownload.Dispose();
            modelDownload = null;
            CancelModelButton.Visibility = Visibility.Collapsed;
            RenderModelCatalog();
        }
    }
    private void CancelModel(object s, RoutedEventArgs e) => modelDownload?.Cancel();

    // The journal lists phrases by day, newest first; the dictation page shows the last three.
    private void RefreshHistory()
    {
        var items = HistorySearch.Filter(history, HistoryFilter.Text).ToList();
        var today = DateTime.Today;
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
    private static readonly System.Globalization.CultureInfo Russian = new("ru-RU");
    private static string DayTitle(DateTime day, DateTime today) =>
        day == today ? "Сегодня"
        : day == today.AddDays(-1) ? "Вчера"
        : day.ToString(day.Year == today.Year ? "d MMMM" : "d MMMM yyyy", Russian);
    private void JournalEnabledChanged(object s, RoutedEventArgs e)
    {
        if (!loaded)
            return;
        settings.KeepHistory = JournalEnabled.IsChecked == true;
        KeepHistory.IsChecked = settings.KeepHistory;
        settings.Save();
    }
    private void FilterHistory(object s, TextChangedEventArgs e)
    {
        if (loaded)
            RefreshHistory();
    }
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
    private void ChartRangeChanged(object s, RoutedEventArgs e) => RenderChart();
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
            var label = Caption(((long)(scale * fraction)).ToString("N0", ru), "Muted");
            label.TextAlignment = TextAlignment.Right;
            label.Width = 36;
            Canvas.SetTop(label, 150 - fraction * 150 - 9);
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
        if (MessageBox.Show("Сбросить статистику? Журнал останется.", "SparkSay", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            stats.Reset();
            stats.Save();
            RefreshStats();
        }
    }
    private void ChangeTheme(object s, SelectionChangedEventArgs e)
    {
        if (!loaded)
            return;
        settings.Theme = ThemeChoice.SelectedIndex == 2 ? "dark" : ThemeChoice.SelectedIndex == 1 ? "light" : "system";
        settings.DarkTheme = settings.Theme == "dark" || settings.Theme == "system" && SystemDark();
        ApplyTheme(settings.DarkTheme);
        settings.Save();
    }
    private static bool SystemDark()
    {
        try
        {
            return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                1) is int mode
                && mode == 0;
        }
        catch
        {
            return false;
        }
    }
    // Windows 11 colours: the window, a slightly lighter layer for the page, cards on it.
    private static readonly (string Key, string Dark, string Light)[] Palette =
    [
        ("WindowBg", "#202020", "#EEEEEE"),
        ("Sidebar", "#202020", "#EEEEEE"),
        ("Surface", "#272727", "#F7F7F7"),
        ("Card", "#2D2D2D", "#FFFFFF"),
        ("CardHover", "#323232", "#FAFAFA"),
        ("CardStroke", "#1C1C1C", "#E5E5E5"),
        ("Divider", "#383838", "#EDEDED"),
        ("Ink", "#FFFFFF", "#1B1B1B"),
        ("Ink2", "#CFCFCF", "#4A4A4A"),
        ("Muted", "#9A9A9A", "#737373"),
        ("Accent", "#7FE0C9", "#0B5E52"),
        ("AccentFill", "#6CD9C0", "#0E6B5E"),
        ("AccentHover", "#62C4AD", "#1A776A"),
        ("OnAccent", "#062A23", "#FFFFFF"),
        ("NavSelected", "#2D2D2D", "#E4E4E4"),
        ("NavHover", "#292929", "#E8E8E8"),
        ("ButtonFill", "#373737", "#FBFBFB"),
        ("ButtonHover", "#3C3C3C", "#F5F5F5"),
        ("SubtleHover", "#383838", "#EAEAEA"),
        ("BorderColor", "#434343", "#DEDEDE"),
        ("SegmentSelected", "#4A4A4A", "#E1E1E1"),
        ("ThumbFill", "#454545", "#FFFFFF"),
        ("BarFill", "#4A4A4A", "#CFCFCF"),
        ("KeyFill", "#3A3A3A", "#FFFFFF"),
        ("Caution", "#F0C27A", "#8A5A12"),
    ];
    private bool darkTheme = true;
    private readonly string installedVersion;
    private void ApplyTheme(bool dark)
    {
        darkTheme = dark;
        foreach (var (key, darkColor, lightColor) in Palette)
        {
            var brush = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(dark ? darkColor : lightColor));
            brush.Freeze();
            Resources[key] = brush;
        }
        TitleBar.Apply(this, dark);
        // One button flips between light and dark; "as in Windows" stays in the settings.
        // The icon shows the theme in use: a moon in the dark one, a sun in the light one.
        ThemeToggleGlyph.Tag = FindResource(dark ? "MoonIcon" : "SunIcon");
        ThemeToggle.ToolTip = dark ? "Тёмная тема. Нажмите, чтобы включить светлую" : "Светлая тема. Нажмите, чтобы включить тёмную";
    }
    private void ToggleTheme(object s, RoutedEventArgs e) => ThemeChoice.SelectedIndex = darkTheme ? 1 : 2;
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
        LearnToggle.IsChecked = settings.LearnCorrections;
        CorrectionWindowChoice.SelectedIndex = Math.Max(0, Array.IndexOf(CorrectionWindows, settings.CorrectionWindowSeconds));
        ShowReplacementsToggle.IsChecked = settings.ShowReplacements;
        ReplacementsChoice.SelectedIndex = settings.ShowReplacements ? 1 : 0;
    }
    private static readonly int[] CorrectionWindows = [3, 5, 10, 20];
    private void CorrectionWindowChanged(object s, SelectionChangedEventArgs e)
    {
        if (!loaded || CorrectionWindowChoice.SelectedIndex < 0)
            return;
        settings.CorrectionWindowSeconds = CorrectionWindows[CorrectionWindowChoice.SelectedIndex];
        settings.Save();
    }
    private void FilterDictionary(object s, TextChangedEventArgs e)
    {
        if (loaded)
            RefreshDictionary();
    }
    // A row's own buttons act on that row; double-click and keys act on the selected one.
    private DictionaryGroup? TargetGroup(object s) =>
        (s as FrameworkElement)?.DataContext as DictionaryGroup ?? ReplacementList.SelectedItem as DictionaryGroup;
    private void NewReplacement(object s, RoutedEventArgs e) => OpenEntry(null);
    private void EditReplacement(object s, RoutedEventArgs e)
    {
        if (TargetGroup(s) is { } g)
            OpenEntry(g);
    }
    private void OpenEntry(DictionaryGroup? entry)
    {
        if (busy || recording != null)
        {
            Status.Text = "Сначала завершите диктовку.";
            return;
        }
        var editor = new DictionaryEntryWindow(this, entry?.To, entry?.Variants ?? new List<string>());
        if (editor.ShowDialog() != true)
            return;
        var previousTo = entry?.To;
        if (editor.DeleteRequested)
        {
            settings.Dictionary.RemoveAll(r => r.To == previousTo);
        }
        else
        {
            // The entry's own variants are replaced; a variant taken from another entry moves here.
            var kept = settings.Dictionary.Where(r => !editor.Variants.Contains(r.From, StringComparer.OrdinalIgnoreCase)
                && (previousTo == null || r.To != previousTo)).ToList();
            if (kept.Count + editor.Variants.Count > 250)
            {
                MessageBox.Show("Достигнут лимит: 250 вариантов.", "SparkSay");
                return;
            }
            settings.Dictionary = kept;
            settings.Dictionary.AddRange(editor.Variants.Select(v => new ReplacementRule(v, editor.Replacement)));
        }
        settings.Save();
        RefreshDictionary();
    }
    private void ClearDictionary(object s, RoutedEventArgs e)
    {
        if (busy
            || recording != null
            || settings.Dictionary.Count == 0
            || MessageBox.Show("Удалить все правила?", "SparkSay", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        settings.Dictionary.Clear();
        settings.Save();
        RefreshDictionary();
    }
    private void DeleteReplacement(object s, RoutedEventArgs e)
    {
        if (busy || recording != null)
            return;
        if (TargetGroup(s) is { } g)
        {
            settings.Dictionary.RemoveAll(r => r.To == g.To);
            settings.Save();
            RefreshDictionary();
        }
    }
    // One setting, shown as a checkbox in the dictionary and as a choice in the settings.
    private void ShowReplacementsChanged(object s, RoutedEventArgs e)
    {
        if (!loaded)
            return;
        SetShowReplacements(ShowReplacementsToggle.IsChecked == true);
    }
    private void ReplacementsChoiceChanged(object s, SelectionChangedEventArgs e)
    {
        if (!loaded || ReplacementsChoice == null)
            return;
        SetShowReplacements(ReplacementsChoice.SelectedIndex == 1);
    }
    private void SetShowReplacements(bool show)
    {
        if (settings.ShowReplacements == show)
            return;
        settings.ShowReplacements = show;
        ShowReplacementsToggle.IsChecked = show;
        ReplacementsChoice.SelectedIndex = show ? 1 : 0;
        settings.Save();
    }
    private void LearnToggleChanged(object s, RoutedEventArgs e)
    {
        if (!loaded)
            return;
        settings.LearnCorrections = LearnToggle.IsChecked == true;
        settings.Save();
        if (!settings.LearnCorrections)
            correctionWatch?.Stop();
    }

    private List<(string From, string To)>? pendingLearned;
    private CorrectionWatch? correctionWatch;
    private CorrectionToast? correctionToast;
    // Words retyped after a dictation join the dictionary; the card offers to take them back.
    private void Learned(List<(string From, string To)> found)
    {
        if (!settings.LearnCorrections)
            return;
        // A fix made right before the next dictation is added once that dictation ends.
        if (busy || recording != null)
        {
            pendingLearned = found;
            return;
        }
        var previous = settings.Dictionary.ToList();
        var added = new List<(string From, string To)>();
        foreach (var (from, to) in found)
        {
            if (settings.Dictionary.Any(r => r.From.Equals(from, StringComparison.OrdinalIgnoreCase) && r.To == to))
                continue;
            if (settings.Dictionary.Count >= 250)
                break;
            settings.Dictionary.RemoveAll(r => r.From.Equals(from, StringComparison.OrdinalIgnoreCase));
            settings.Dictionary.Add(new(from, to, Learned: true));
            added.Add((from, to));
        }
        if (added.Count == 0)
            return;
        try
        {
            settings.Save();
        }
        catch
        {
            settings.Dictionary = previous;
            return;
        }
        RefreshDictionary();
        DeliveryLog.Write($"learn:added rules={added.Count}");
        correctionToast ??= new CorrectionToast();
        correctionToast.Show(added, settings.OverlayAtTop, () =>
        {
            settings.Dictionary = previous;
            try
            {
                settings.Save();
            }
            catch { }
            RefreshDictionary();
            DeliveryLog.Write("learn:undone");
        });
    }
    private void RecognitionLanguageChanged(object s, SelectionChangedEventArgs e)
    {
        if (!loaded)
            return;
        if (recording != null || busy && modelDownload == null)
        {
            ShowSavedSettings();
            HotkeyStatus.Text = "Сначала завершите диктовку.";
            return;
        }
        settings.Language = (RecognitionLanguage.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        settings.Save();
    }
    // A slider being dragged reports dozens of values. The effect uses each at once, but the
    // settings file is written once, when the slider has rested; nothing else is touched.
    private readonly SaveDelay sliderSave = new();
    private readonly System.Windows.Threading.DispatcherTimer sliderTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private void EffectSliderChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!loaded)
            return;
        // During a dictation the change is refused like any other setting.
        if (recording != null || busy && modelDownload == null)
        {
            SaveSettings(s, e);
            return;
        }
        settings.EffectOpacity = OpacitySlider.Value;
        settings.EffectScale = ScaleSlider.Value;
        sliderSave.Changed(Environment.TickCount64);
        sliderTimer.Start();
    }
    private void SaveSliders()
    {
        sliderTimer.Stop();
        try
        {
            settings.Save();
        }
        catch (Exception ex)
        {
            HotkeyStatus.Text = ex.Message;
        }
    }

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
        if (demoRunning || busy || recording != null)
            return;
        demoEffect = (EffectChoice.SelectedItem as ComboBoxItem)?.Tag as string ?? "Lightning";
        EffectPreviewText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        if (demoEffect == "None")
        {
            EffectPreviewText.Text = "Эффект отключён: выберите его в списке выше.";
            return;
        }
        if (!SystemParameters.ClientAreaAnimation)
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
        if (busy || recording != null)
        {
            StopDemo(!global);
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
    private void RefreshInsertionDescription()
    {
        if (InsertionDescription != null)
            InsertionDescription.Text = settings.InsertAfterDictation
                ? "Текст вставляется одним куском после окончания записи"
                : "Слова появляются по мере речи";
    }
    private void InsertionModeChanged(object s, SelectionChangedEventArgs e)
    {
        if (!loaded || InsertionChoice == null)
            return;
        if (busy || recording != null)
        {
            InsertionChoice.SelectedIndex = settings.InsertAfterDictation ? 1 : 0;
            return;
        }
        settings.InsertAfterDictation = InsertionChoice.SelectedIndex == 1;
        RefreshInsertionDescription();
        settings.Save();
    }
    private void IndicatorChanged(object s, SelectionChangedEventArgs e)
    {
        if (!loaded)
            return;
        TopPanel.IsChecked = PositionChoice.SelectedIndex == 1;
        ShowWave.IsChecked = IndicatorChoice.SelectedIndex != 1;
        ShowPreview.IsChecked = IndicatorChoice.SelectedIndex != 0;
        SaveSettings(s, e);
    }
    // The saved values, shown in the controls SaveSettings reads.
    private void ShowSavedSettings()
    {
        bool wasLoaded = loaded;
        loaded = false;
        try
        {
            RecognitionLanguage.SelectedIndex = Array.IndexOf(new[] { "", "ru", "en", "uk" }, settings.Language);
            KeepHistory.IsChecked = settings.KeepHistory;
            JournalEnabled.IsChecked = settings.KeepHistory;
            HoldMode.IsChecked = settings.PushToTalk;
            ToggleMode.IsChecked = !settings.PushToTalk;
            TopPanel.IsChecked = settings.OverlayAtTop;
            ShowPreview.IsChecked = settings.ShowTranscript;
            ShowWave.IsChecked = settings.ShowWave;
            IndicatorChoice.SelectedIndex = settings.ShowWave && settings.ShowTranscript ? 2 : settings.ShowTranscript ? 1 : 0;
            PositionChoice.SelectedIndex = settings.OverlayAtTop ? 1 : 0;
            TaskbarToggle.IsChecked = settings.ShowTaskbar;
            LoginToggle.IsChecked = settings.LaunchAtLogin;
            AutoUpdateToggle.IsChecked = settings.AutoUpdateCheck;
            EffectChoice.SelectedIndex = Array.IndexOf(new[] { "Lightning", "Fire", "Ice", "Metal", "Stardust", "None" }, settings.Effect);
            OpacitySlider.Value = settings.EffectOpacity;
            ScaleSlider.Value = settings.EffectScale;
        }
        finally
        {
            loaded = wasLoaded;
        }
    }
    private void SaveSettings(object s, RoutedEventArgs e)
    {
        if (!loaded)
            return;
        // A model download does not stop settings from being saved. While a dictation starts,
        // runs or finishes, the change is refused and the controls show the saved values again,
        // instead of looking changed and being lost.
        if (recording != null || busy && modelDownload == null)
        {
            ShowSavedSettings();
            HotkeyStatus.Text = "Сначала завершите диктовку.";
            return;
        }
        settings.Language = (RecognitionLanguage.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        settings.KeepHistory = KeepHistory.IsChecked == true;
        var previousHold = settings.PushToTalk;
        settings.PushToTalk = HoldMode.IsChecked == true;
        HoldMode.IsChecked = settings.PushToTalk;
        if (!ConfigureHotkey())
        {
            settings.PushToTalk = previousHold;
            HoldMode.IsChecked = previousHold;
        }
        settings.OverlayAtTop = TopPanel.IsChecked == true;
        settings.ShowTranscript = ShowPreview.IsChecked == true;
        settings.ShowWave = ShowWave.IsChecked == true;
        settings.Effect = (EffectChoice.SelectedItem as ComboBoxItem)?.Tag as string ?? "Lightning";
        settings.EffectOpacity = OpacitySlider.Value;
        settings.EffectScale = ScaleSlider.Value;
        settings.ShowTaskbar = TaskbarToggle.IsChecked == true;
        ShowInTaskbar = settings.ShowTaskbar;
        settings.AutoUpdateCheck = AutoUpdateToggle.IsChecked == true;
        try
        {
            if (settings.LaunchAtLogin != (LoginToggle.IsChecked == true))
                settings.SetLaunchAtLogin(LoginToggle.IsChecked == true);
            settings.Save();
        }
        catch (Exception ex)
        {
            HotkeyStatus.Text = ex.Message;
        }
    }
    private bool changingHold;
    private void ToggleModeClicked(object sender, RoutedEventArgs e)
    {
        if (HoldMode.IsChecked == true)
            HoldMode.IsChecked = false;
    }
    private void HoldModeChanged(object sender, RoutedEventArgs e)
    {
        if (!loaded || changingHold)
            return;
        var previous = settings.PushToTalk;
        var desired = HoldMode.IsChecked == true;
        if (previous == desired)
            return;
        changingHold = true;
        try
        {
            if (busy || recording != null)
            {
                HoldMode.IsChecked = previous;
                HotkeyStatus.Text = "Сначала завершите диктовку.";
                return;
            }
            settings.PushToTalk = desired;
            if (!ConfigureHotkey())
            {
                settings.PushToTalk = previous;
                HoldMode.IsChecked = previous;
                return;
            }
            settings.Save();
            HotkeyStatus.Text = (desired ? "Режим удержания сохранён." : "Режим переключателя сохранён.") + HoldStreamingNote();
            RefreshShortcutHint();
        }
        catch (Exception ex)
        {
            settings.PushToTalk = previous;
            HoldMode.IsChecked = previous;
            ConfigureHotkey();
            HotkeyStatus.Text = ex.Message;
        }
        finally
        {
            ToggleMode.IsChecked = !settings.PushToTalk;
            changingHold = false;
        }
    }
    private void StartHotkeyCapture(object s, RoutedEventArgs e)
    {
        HotkeyText.Focus();
        HotkeyStatus.Text = "Нажмите нужное сочетание. Esc — отмена.";
    }
    private void UsePreset(object s, RoutedEventArgs e)
    {
        if (busy || recording != null || s is not Button b || b.Tag is not string candidate)
            return;
        if (candidate == "RightAlt"
            && MessageBox.Show("Правая Alt также может работать как AltGr. Системное действие сохранится. Использовать её для диктовки?",
                "SparkSay",
                MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        TryChangeShortcut(candidate, HoldMode.IsChecked == true);
    }
    // Modifiers pressed during capture with no other key: one gives a standalone
    // key (LeftCtrl), two or more give a modifier-only chord (Ctrl+Win).
    private Key? modifierCandidate;
    private ModifierKeys modifierCombo;
    private static ModifierKeys ModifierOf(Key key) => key switch
    {
        Key.LeftCtrl or Key.RightCtrl => ModifierKeys.Control,
        Key.LeftAlt or Key.RightAlt => ModifierKeys.Alt,
        Key.LeftShift or Key.RightShift => ModifierKeys.Shift,
        Key.LWin or Key.RWin => ModifierKeys.Windows,
        _ => ModifierKeys.None
    };
    private static string ChordName(ModifierKeys m, string? key)
    {
        var names = new List<string>();
        if (m.HasFlag(ModifierKeys.Control))
            names.Add("Ctrl");
        if (m.HasFlag(ModifierKeys.Alt))
            names.Add("Alt");
        if (m.HasFlag(ModifierKeys.Shift))
            names.Add("Shift");
        if (m.HasFlag(ModifierKeys.Windows))
            names.Add("Win");
        if (key != null)
            names.Add(key);
        return string.Join("+", names);
    }
    private void CaptureShortcut(object s, KeyEventArgs e)
    {
        if (busy || recording != null)
            return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            modifierCandidate = null;
            NavSettings.Focus();
            HotkeyStatus.Text = "";
            return;
        }
        if (ModifierOf(key) is var flag && flag != ModifierKeys.None)
        {
            if (!e.IsRepeat)
            {
                if (modifierCombo == ModifierKeys.None)
                    modifierCandidate = key;
                modifierCombo |= flag;
                if (modifierCombo.HasFlag(ModifierKeys.Windows))
                    GlobalHotkey.SendMenuMask();
            }
            return;
        }
        modifierCandidate = null;
        modifierCombo = ModifierKeys.None;
        if (Keyboard.Modifiers == ModifierKeys.None && key is >= Key.F1 and <= Key.F11)
        {
            TryChangeShortcut(key.ToString(), HoldMode.IsChecked == true);
            return;
        }
        var m = Keyboard.Modifiers;
        if (m == ModifierKeys.None)
        {
            HotkeyStatus.Text = "Нажмите модификатор или сочетание.";
            return;
        }
        TryChangeShortcut(ChordName(m, key.ToString()), HoldMode.IsChecked == true);
    }
    private void CaptureShortcutReleased(object s, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (modifierCombo == ModifierKeys.None || (modifierCombo & ModifierOf(key)) == 0)
            return;
        e.Handled = true;
        var combo = modifierCombo;
        var single = modifierCandidate;
        modifierCandidate = null;
        modifierCombo = ModifierKeys.None;
        if (combo != ModifierOf(single ?? Key.None))
        {
            TryChangeShortcut(ChordName(combo, null), HoldMode.IsChecked == true);
            return;
        }
        if (single is Key.LWin or Key.RWin)
        {
            HotkeyStatus.Text = "Win отдельно занята Windows. Добавьте к ней Ctrl, Alt или Shift.";
            return;
        }
        TryChangeShortcut(single!.Value.ToString(), HoldMode.IsChecked == true);
    }
    private void CancelCapture(object s, KeyboardFocusChangedEventArgs e)
    {
        modifierCandidate = null;
        modifierCombo = ModifierKeys.None;
    }
    private void TryChangeShortcut(string candidate, bool hold)
    {
        if (hotkey == null || !GlobalHotkey.TryParse(candidate, out var mods, out var vk))
        {
            HotkeyStatus.Text = "Некорректное сочетание.";
            return;
        }
        if (!hotkey.Configure(mods, vk, hold))
        {
            HotkeyStatus.Text = hotkey.LastError;
            return;
        }
        settings.Hotkey = candidate;
        settings.PushToTalk = hold;
        hotkeyWorks = true;
        HotkeyText.Text = candidate;
        HoldMode.IsChecked = hold;
        ToggleMode.IsChecked = !hold;
        settings.Save();
        HotkeyStatus.Text = "Сочетание сохранено." + HoldStreamingNote();
        RefreshShortcutHint();
        NavSettings.Focus();
    }
    // While a modifier is physically held, typed characters would be taken for shortcuts,
    // so live words wait for the release. The dedicated right Ctrl and F-keys have no such limit.
    private string HoldStreamingNote() => settings.PushToTalk
        && GlobalHotkey.TryParse(settings.Hotkey, out var mods, out var vk)
        && (mods != 0 && vk != 0 || vk is >= 0xA0 and <= 0xA5 && vk != 0xA3)
        ? " С этой клавишей в браузерах слова появятся после отпускания. Для потокового ввода при удержании выберите правый Ctrl, Ctrl + Win или F-клавишу." : "";
    private bool ConfigureHotkey()
    {
        if (hotkey == null || !GlobalHotkey.TryParse(settings.Hotkey, out var mods, out var vk))
        {
            HotkeyStatus.Text = "Некорректное сочетание.";
            hotkeyWorks = false;
            RefreshShortcutHint();
            return false;
        }
        bool ok = hotkey.Configure(mods, vk, settings.PushToTalk);
        HotkeyStatus.Text = ok ? "" : hotkey.LastError;
        hotkeyWorks = ok;
        RefreshShortcutHint();
        return ok;
    }
    // Started at sign-in SparkSay has no window on screen, so a problem that keeps
    // dictation from working is said from the tray icon.
    private void TrayNotice(string text)
    {
        if (tray != null && Environment.GetCommandLineArgs().Contains("--background"))
            tray.ShowBalloonTip(10000, "SparkSay", text, System.Windows.Forms.ToolTipIcon.Warning);
    }
    private void RefreshShortcutHint()
    {
        ShortcutHint.Text = GlobalHotkey.Hint(settings.Hotkey, settings.PushToTalk, hotkeyWorks);
        ShortcutHint.SetResourceReference(TextBlock.ForegroundProperty, hotkeyWorks ? "Ink2" : "Caution");
        PressDescription.Text = settings.PushToTalk
            ? "Запись идёт, пока клавиша нажата"
            : "Нажмите один раз, чтобы начать, и ещё раз, чтобы закончить";
        if (HotkeyPresets != null)
            foreach (Button b in HotkeyPresets.Children)
            {
                bool selected = string.Equals(b.Tag as string, settings.Hotkey, StringComparison.OrdinalIgnoreCase);
                b.SetResourceReference(Control.BorderBrushProperty, selected ? "AccentFill" : "BorderColor");
                b.SetResourceReference(Control.ForegroundProperty, selected ? "Accent" : "Ink");
                b.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            }
    }
    private async void DownloadModel(object s, RoutedEventArgs e)
    {
        if (updateBusy || busy || recording != null)
            return;
        busy = true;
        modelDownload = new();
        CancelModelButton.Visibility = Visibility.Visible;
        DownloadButton.IsEnabled = false;
        ModelStatus.Text = "Загрузка и проверка…";
        try
        {
            TinyAsr.ClearCache();
            await ModelFiles.DownloadAsync(modelDownload.Token);
            RefreshModel();
        }
        catch (OperationCanceledException)
        {
            ModelStatus.Text = "Загрузка отменена или истекло время ожидания";
        }
        catch (Exception ex)
        {
            ModelStatus.Text = ex.Message;
        }
        finally
        {
            busy = false;
            modelDownload.Dispose();
            modelDownload = null;
            CancelModelButton.Visibility = Visibility.Collapsed;
            DownloadButton.IsEnabled = true;
        }
    }
    private void DeleteModel(object s, RoutedEventArgs e)
    {
        if (busy || recording != null)
            return;
        try
        {
            TinyAsr.ClearCache();
            File.Delete(ModelFiles.Asr);
            File.Delete(ModelFiles.Vad);
            RefreshModel();
        }
        catch (Exception ex)
        {
            ModelStatus.Text = ex.Message;
        }
    }
    private async void ToggleRecording(object s, RoutedEventArgs e) => await Toggle(false);
    private async Task Toggle(bool system)
    {
        if (busy)
        {
            // While the previous dictation is being finished, a press asks for the next one.
            if (system && finishing)
                queued.Press(hold: false, Environment.TickCount64 - finishingSince);
            else if (global && system)
            {
                stopPending = true;
                recording?.RequestStop();
            }
            return;
        }
        if (recording == null)
            await Begin(system);
        else
            await End();
    }
    private async Task Begin(bool system)
    {
        if (updateBusy)
            return;
        correctionWatch?.Stop();
        correctionWatch = null;
        correctionToast?.Hide();
        if (settings.ModelId == "tinyasr"
            ? !ModelFiles.Available
            : AdditionalModels.Find(settings.ModelId) is not { } selected || !AdditionalModels.IsInstalled(selected))
        {
            Status.Text = "Скачайте выбранную модель.";
            return;
        }
        busy = true;
        global = system;
        stopPending = false;
        cancelRequested = false;
        deliveryFailed = false;
        nextLiveAttempt = 0;
        delivered = "";
        lastPreview = "";
        latestStable = "";
        latestCommitted = "";
        live.Reset();
        previewChangedAt = Environment.TickCount64;
        originalWindow = system ? DesktopTarget.ForegroundWindow() : 0;
        target = null;
        fallbackTarget = null;
        RecordButton.IsEnabled = false;
        try
        {
            // The effect preview may have left its panel up for this dictation to take over.
            if (system && await SecureFocusedAsync())
            {
                Status.Text = "Диктовка недоступна в поле пароля.";
                global = false;
                overlay.End();
                return;
            }
            Result.Clear();
            Status.Text = "Загрузка модели…";
            if (system)
                overlay.Begin(settings.OverlayAtTop, settings.ShowTranscript, settings.ShowWave);
            var captureTask = system ? Task.Run(() =>
            {
                var verified = DesktopTarget.ForegroundWindow() == originalWindow ? DesktopTarget.Capture() : null;
                return (Verified: verified, Fallback: verified == null ? DesktopTarget.PasteFallback.Capture(originalWindow) : null);
            }) : Task.FromResult<(DesktopTarget? Verified, DesktopTarget.PasteFallback? Fallback)>((null, null));
            var candidate = new Recording();
            recording = candidate;
            elapsed.Restart();
            candidate.Failed += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!ReferenceEquals(recording, candidate))
                    return;
                if (busy)
                    stopPending = true;
                else
                    _ = End();
            }));
            await candidate.StartAsync(settings.Language,
                settings.ModelId,
                (preview, stable, committed, level) => Interlocked.Exchange(ref pendingPreview,
                    new PreviewFrame(candidate, preview, stable, committed, level)));
            var captured = await captureTask;
            target = captured.Verified;
            fallbackTarget = captured.Fallback;
            recording = candidate;
            RecordButton.Content = "Остановить запись";
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Caution");
            Status.Text = "Идёт запись";
            Meter.Visibility = Visibility.Visible;
            CopyResultButton.IsEnabled = false;
            ClearResultButton.IsEnabled = false;
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
            overlay.End(ex.Message);
            global = false;
            var failedRecording = recording;
            recording = null;
            if (failedRecording != null)
            {
                try
                {
                    await failedRecording.StopAsync();
                }
                catch { }
            }
            if (ModelFiles.Damaged)
                RefreshModel();
        }
        finally
        {
            busy = false;
            RecordButton.IsEnabled = true;
        }
        if (stopPending && recording != null)
            await End();
    }
    // The focused element belongs to another application, so it is inspected off the
    // interface thread. An application that does not answer in time is left to the
    // capture checks, which reject password fields as well.
    private static async Task<bool> SecureFocusedAsync()
    {
        var check = Task.Run(DesktopTarget.SecureFocused);
        return await Task.WhenAny(check, Task.Delay(300)) == check && check.Result;
    }
    private static string RecoveryNotice(RecoveryKind kind) => kind switch
    {
        RecoveryKind.Remainder => "Вставлено частично · остаток в буфере · Ctrl+V",
        RecoveryKind.Replace => "Вставлено частично · полный текст в буфере",
        _ => "Текст скопирован · Ctrl+V"
    };
    private void DrainPreview()
    {
        var frame = Interlocked.Exchange(ref pendingPreview, null);
        if (frame != null && ReferenceEquals(recording, frame.Source))
            UpdatePreview(frame.Text, frame.Stable, frame.Committed, recording.LatestLevel);
        else if (recording != null && !stopPending)
        {
            Meter.Value = recording.LatestLevel;
            if (global)
                overlay.Update(lastPreview, recording.LatestLevel);
            TryLiveDelivery();
        }
    }
    private void UpdatePreview(string preview, string stable, string committed, float level)
    {
        if (recording == null)
            return;
        if (lastPreview != preview)
            previewChangedAt = Environment.TickCount64;
        lastPreview = preview;
        latestStable = stable;
        latestCommitted = committed;
        if (Result.Text != preview)
            Result.Text = preview;
        Meter.Value = level;
        if (global)
            overlay.Update(preview, level);
        TryLiveDelivery();
    }
    private void TryLiveDelivery()
    {
        if (settings.InsertAfterDictation
            || busy
            || !global
            || target == null
            || deliveryFailed
            || recording == null
            || !deliveryTask.IsCompleted
            || Environment.TickCount64 < nextLiveAttempt)
            return;
        if (live.Next(settings, delivered, latestStable, latestCommitted, Environment.TickCount64) is { } next)
            deliveryTask = DeliverLiveAsync(next.Raw, next.Text);
    }
    private async Task DeliverLiveAsync(string raw, string text)
    {
        await DeliverAsync(text, true);
        if (delivered == text)
            live.Confirmed(raw);
    }
    private async Task DeliverAsync(string text, bool live = false)
    {
        var activeTarget = target;
        if (activeTarget == null || deliveryFailed || text == delivered)
            return;
        var previous = delivered;
        try
        {
            var result = await Task.Run(() =>
            {
                if (live && DesktopTarget.ModifiersHeld() && !activeTarget.CanLiveWithModifiers())
                    return (Deferred: true, Success: false, Locations: new List<(string Word, Point Destination)>());
                var applyClock = Stopwatch.StartNew();
                bool applied = activeTarget.Apply(text, !live && settings.InsertAfterDictation);
                DeliveryLog.Write($"perf:apply-ms={applyClock.ElapsedMilliseconds} success={applied}");
                if (!applied)
                    return (Deferred: activeTarget.CanRetry()
                        || activeTarget.HasUnconfirmedWrite, Success: false, Locations: new List<(string Word, Point Destination)>());
                var locations = new List<(string Word, Point Destination)>();
                if (!settings.InsertAfterDictation)
                {
                    int common = 0;
                    while (common < previous.Length && common < text.Length && previous[common] == text[common])
                        common++;
                    // Include new/changed words even when the ASR also revised an earlier word.
                    while (common > 0 && common < text.Length && !char.IsWhiteSpace(text[common]) && !char.IsWhiteSpace(text[common - 1]))
                        common--;
                    locations.AddRange(activeTarget.WordLocations(common));
                    DeliveryLog.Write($"effects:words={locations.Count} revised={!text.StartsWith(previous, StringComparison.Ordinal)}");
                }
                return (Deferred: false, Success: true, Locations: locations);
            });
            if (result.Deferred)
            {
                delivered = activeTarget.Inserted;
                DeliveryLog.Write("delivery:deferred");
                nextLiveAttempt = Environment.TickCount64 + 200;
                return;
            }
            // A pending write may have been confirmed before the failure: recovery must start
            // from what the field really holds, or the clipboard would repeat those words.
            if (!result.Success)
            {
                delivered = activeTarget.Inserted;
                DeliveryLog.Write("delivery:failed");
                deliveryFailed = true;
                return;
            }
            delivered = text;
            foreach (var (word, point) in result.Locations)
                overlay.Flight(word, point, settings.Effect, settings.EffectOpacity, settings.EffectScale);
        }
        catch
        {
            delivered = activeTarget.Inserted;
            deliveryFailed = true;
        }
    }
    private async Task End()
    {
        if (busy || recording == null)
            return;
        busy = true;
        finishing = true;
        finishingSince = Environment.TickCount64;
        RecordButton.IsEnabled = false;
        Status.Text = "Обработка…";
        if (global)
            overlay.Processing();
        var active = recording;
        var wasGlobal = global;
        bool recovered = false, compatibilityPasted = false;
        string final = "", message = "Готово", notice = "", replacementNote = "";
        try
        {
            var transcript = await active.StopAsync();
            // A shortcut that merely shared the dictation key leaves no text behind.
            var replaced = new List<(string From, string To)>();
            final = cancelRequested ? "" : settings.ApplyDictionary(transcript, replaced);
            if (settings.ShowReplacements && replaced.Count > 0)
                replacementNote = "Заменено: " + string.Join(",  ", replaced.Select(r => r.From + " → " + r.To));
            if (active.DeviceLost)
                message = "Микрофон отключился · распознано записанное";
            if (!string.IsNullOrWhiteSpace(final) && settings.KeepHistory)
            {
                try
                {
                    HistorySearch.Add(history, final, DateTimeOffset.Now);
                    LocalHistory.Save(history);
                    RefreshHistory();
                }
                catch (Exception ex)
                {
                    DeliveryLog.Write("history:save-failed");
                    message = ex.Message;
                }
            }
            await deliveryTask;
            DrainPreview();
            recording = null;
            Result.Text = final;
            Meter.Value = 0;
            if (!string.IsNullOrWhiteSpace(final))
            {

                if (wasGlobal)
                {
                    if (target == null && !deliveryFailed && originalWindow != 0 && DesktopTarget.ForegroundWindow() == originalWindow)
                        target = await Task.Run(() => DesktopTarget.ForegroundWindow() == originalWindow ? DesktopTarget.Capture() : null);
                    for (int i = 0; i < 10 && DesktopTarget.ModifiersHeld(); i++)
                        await Task.Delay(20);
                    if (deliveryFailed && target != null && await Task.Run(target.CanRetry))
                    {
                        deliveryFailed = false;
                        DeliveryLog.Write("delivery:retry-at-final");
                    }
                    await DeliverAsync(final);
                    for (int retry = 0; TranscriptDelivery.RetryFinal(retry, target != null, delivered == final, deliveryFailed); retry++)
                    {
                        await Task.Delay(200);
                        await DeliverAsync(final);
                    }
                    if (settings.LearnCorrections && target != null && !deliveryFailed && delivered == final)
                        correctionWatch = CorrectionWatch.Start(target, TimeSpan.FromSeconds(settings.CorrectionWindowSeconds), Learned);
                    // No live writes were possible if no verified target was ever captured.
                    // Do not try a blind paste after any attempted or uncertain write.
                    if (DesktopTarget.PasteFallback.Eligible(target != null, deliveryFailed, delivered, fallbackTarget != null)
                        && fallbackTarget != null)
                    {
                        var fallback = fallbackTarget;
                        if (await Task.Run(() => fallback.TryPaste(final)))
                        {
                            compatibilityPasted = true;
                            DeliveryLog.Write("delivery:compatibility-paste-attempted");
                            message = "\u041f\u043e\u043f\u044b\u0442\u043a\u0430 \u0432\u0441\u0442\u0430\u0432\u043a\u0438, \u043f\u0440\u043e\u0432\u0435\u0440\u044c\u0442\u0435 \u0442\u0435\u043a\u0441\u0442";
                        }
                    }
                    if (!compatibilityPasted && delivered != final)
                    {
                        // Offer only what is missing from the field. After an unconfirmed write the field is unknown, so offer everything.
                        var (clip, kind) = target?.HasUnconfirmedWrite == true
                            ? (final, RecoveryKind.Replace)
                            : TranscriptDelivery.Recovery(delivered, final);
                        DeliveryLog.Write("delivery:clipboard-recovery kind=" + kind);
                        try
                        {
                            Clipboard.SetText(clip);
                            recovered = true;
                            message = notice = RecoveryNotice(kind);
                        }
                        catch
                        {
                            message = "Текст сохранён в окне диктовки; буфер недоступен.";
                        }
                    }
                }
                try
                {

                    stats.Record(final, active.CapturedDuration);
                    stats.Save();
                    RefreshStats();
                }
                catch (Exception ex)
                {
                    message += " · Не удалось сохранить данные: " + ex.Message;
                }
            }
        }
        catch (Exception ex)
        {
            await deliveryTask;
            DrainPreview();
            message = ex.GetBaseException().Message;
            if (!string.IsNullOrWhiteSpace(lastPreview))
            {
                Result.Text = lastPreview;
                if (wasGlobal && !cancelRequested && delivered != lastPreview)
                {
                    var (clip, kind) = TranscriptDelivery.Recovery(delivered, lastPreview);
                    try
                    {
                        Clipboard.SetText(clip);
                        recovered = true;
                        notice = RecoveryNotice(kind);
                        message += " · " + notice;
                    }
                    catch
                    {
                        message += " · Текст в окне диктовки";
                    }
                }
            }
        }
        finally
        {
            recording = null;
            Interlocked.Exchange(ref pendingPreview, null);
            RecordButton.Content = "Начать запись";
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentFill");
            ClearResultButton.IsEnabled = !string.IsNullOrWhiteSpace(Result.Text);
            Meter.Visibility = Visibility.Collapsed;
            CopyResultButton.IsEnabled = !string.IsNullOrWhiteSpace(Result.Text);
            RecordButton.IsEnabled = true;
            busy = false;
            Status.Text = message;
            if (wasGlobal)
            {
                if (recovered || message != "Готово" || replacementNote.Length == 0)
                    overlay.End(recovered ? notice : message == "Готово" ? null : message);
                else
                    overlay.End(replacementNote, TimeSpan.FromSeconds(3));
            }
            global = false;
            target = null;
            fallbackTarget = null;
            finishing = false;
            if (pendingLearned is { } waiting)
            {
                pendingLearned = null;
                Learned(waiting);
            }
            // The dictation key was pressed again during this work and, if it is a held
            // key, is still down. Begin marks the window busy before it first waits, so
            // a release arriving right after this is seen as a stop request.
            if (queued.Take())
            {
                DeliveryLog.Write("dictation:queued-start");
                _ = Begin(true);
            }
        }
    }
    private void CopyResult(object s, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(Result.Text))
            CopyText(Result.Text);
    }
    private void ClearResult(object s, RoutedEventArgs e)
    {
        if (busy || recording != null)
            return;
        Result.Clear();
        CopyResultButton.IsEnabled = false;
        ClearResultButton.IsEnabled = false;
    }
    private void CopyHistory(object s, RoutedEventArgs e)
    {
        if ((s as FrameworkElement)?.DataContext is HistoryRow row)
            CopyText(row.Item.Text);
    }
    // Another application can hold the clipboard open; that must not end SparkSay.
    private void CopyText(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            Status.Text = "Буфер обмена занят другим приложением. Повторите.";
        }
    }
    internal void ReportError(string message)
    {
        Status.Text = message;
    }
    private void DeleteHistory(object s, RoutedEventArgs e)
    {
        if ((s as FrameworkElement)?.DataContext is HistoryRow { Item: var item })
        {
            try
            {
                history.Remove(item);
                LocalHistory.Save(history);
                RefreshHistory();
            }
            catch (Exception ex)
            {
                Status.Text = ex.Message;
                RefreshHistory();
            }
        }
    }
    private void ClearHistory(object s, RoutedEventArgs e)
    {
        if (MessageBox.Show("Очистить журнал? Все сохранённые фразы будут удалены.", "SparkSay", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            try
            {
                LocalHistory.Clear();
                history.Clear();
                RefreshHistory();
            }
            catch (Exception ex)
            {
                Status.Text = ex.Message;
            }
        }
    }
    private bool updateBusy;
    private UpdateService? offeredBy;
    private CheckedUpdate? offered;
    private string dismissedVersion = "";
    private readonly System.Windows.Threading.DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(24) };

    // The button in the settings: look now and say what was found.
    private async void CheckUpdates(object s, RoutedEventArgs e)
    {
        if (updateBusy || busy || recording != null)
            return;
        updateBusy = true;
        UpdateButton.IsEnabled = false;
        UpdateState.Text = "Проверка подписанного канала…";
        try
        {
            var service = WindowsUpdateConfiguration.Create();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var next = await service.CheckAsync(timeout.Token);
            if (next == null)
            {
                UpdateState.Text = "Это последняя версия";
                SidebarVersion.Text = "SparkSay " + installedVersion + ", последняя версия";
                return;
            }
            dismissedVersion = "";
            OfferUpdate(service, next);
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("update:failed " + ex.GetType().Name);
            UpdateState.Text = UpdateService.FailureText(ex);
        }
        finally
        {
            UpdateButton.IsEnabled = true;
            updateBusy = false;
        }
    }

    // Quietly look for a newer version shortly after start, then once a day while
    // SparkSay stays in the tray. Nobody asked, so a failure is not reported.
    private async Task LookForUpdate()
    {
        // A card already shown is refreshed too: its signed file expires, and a newer
        // release may have been published while SparkSay stayed in the tray.
        if (!settings.AutoUpdateCheck || updateBusy)
            return;
        try
        {
            var service = WindowsUpdateConfiguration.Create();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var next = await service.CheckAsync(timeout.Token);
            if (next != null && next.Manifest.Version != dismissedVersion && !updateBusy)
                OfferUpdate(service, next);
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("update:check-failed " + ex.GetType().Name);
        }
    }

    // A small card in the sidebar: it takes no focus and blocks nothing.
    private void OfferUpdate(UpdateService service, CheckedUpdate next)
    {
        offeredBy = service;
        offered = next;
        UpdateBannerText.Text = "Доступна версия " + next.Manifest.Version;
        UpdateBannerNote.Text = "Загрузка и перезапуск займут около минуты.";
        SidebarVersion.Text = "SparkSay " + installedVersion;
        UpdateBannerInstall.IsEnabled = true;
        UpdateBanner.Visibility = Visibility.Visible;
        UpdateState.Text = "Доступна версия " + next.Manifest.Version;
    }

    private void DismissUpdate(object s, RoutedEventArgs e)
    {
        // Not now: the card comes back at the next start.
        dismissedVersion = offered?.Manifest.Version ?? "";
        offered = null;
        offeredBy = null;
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    // Download, verify, unpack beside the running copy and restart into the new version.
    private async void InstallOfferedUpdate(object s, RoutedEventArgs e)
    {
        if (offered is not { } next || offeredBy is not { } service || updateBusy)
            return;
        if (busy || recording != null)
        {
            UpdateBannerNote.Text = "Сначала завершите диктовку или загрузку.";
            return;
        }
        updateBusy = true;
        UpdateButton.IsEnabled = false;
        UpdateBannerInstall.IsEnabled = false;
        string? file = null;
        try
        {
            // The download has no overall limit, so a slow connection still finishes;
            // the service gives up only a connection that has gone silent.
            UpdateBannerNote.Text = "Загрузка…";
            file = await service.DownloadAsync(next, Path.Combine(ModelFiles.Root, "Updates"), CancellationToken.None);
            UpdateBannerNote.Text = "Подпись проверена. Установка…";
            var exe = await UpdateInstall.StageAsync(service, next, file, CancellationToken.None);
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            start.ArgumentList.Add("--wait-old");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(start);
            exitRequested = true;
            Close();
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("update:failed " + ex.GetType().Name);
            UpdateBannerNote.Text = UpdateService.FailureText(ex);
        }
        finally
        {
            // The downloaded package is needed only until it is staged.
            if (file != null)
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            UpdateButton.IsEnabled = true;
            UpdateBannerInstall.IsEnabled = true;
            updateBusy = false;
        }
    }
}

// The journal shows phrases grouped by day; each line keeps the phrase it stands for.
internal sealed record HistoryDay(string Title, List<HistoryRow> Rows);
internal sealed record HistoryRow(HistoryItem Item, string Time)
{
    public string Text => Item.Text;
}
