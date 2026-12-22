using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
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
    private bool exitRequested, closed;
    private bool loaded, hotkeyWorks = true;
    // A shortcut held by another program is tried again: that program may have closed.
    private readonly System.Windows.Threading.DispatcherTimer hotkeyRetry = new() { Interval = TimeSpan.FromSeconds(30) };
    public MainWindow() : this(false) { }
    internal MainWindow(bool verification)
    {
        history = verification ? new() : LocalHistory.Load();
        settings = verification ? new() : UserSettings.Load();
        stats = verification ? new() : DictationStatistics.Load();
        InitializeComponent();
        dictation = new DictationController(settings, overlay, this);
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "-";
        installedVersion = version;
        SidebarVersion.Text = "SparkSay " + version;
        InstalledVersion.Text = "Установлена версия " + version;
        RefreshHistory();
        RefreshModel();
        RefreshStats();
        SourceInitialized += (_, _) => TitleBar.Apply(this, darkTheme);
        ApplyTheme(DarkChosen);
        Navigate(DictationPage);
        ShowSavedSettings();
        RefreshInsertionDescription();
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
                    or InvalidOperationException or COMException) { }
            });
        }
        RefreshShortcutHint();
        if (settings.Damaged)
            Status.Text = "Файл настроек был повреждён: действуют обычные настройки.";
        // These options stay off until the user's settings can be read again.
        if (settings.Unread)
        {
            Status.Text = "Настройки не прочитаны. Перезапустите SparkSay.";
            foreach (var toggle in new[] { JournalEnabled, LearnToggle, AutoUpdateToggle })
            {
                toggle.IsEnabled = false;
                toggle.ToolTip = Status.Text;
                ToolTipService.SetShowOnDisabled(toggle, true);
            }
        }
        demoClock.Tick += (_, _) => DemoTick();
        Activated += (_, _) => PackageChanged();
        if (verification)
        {
            Closed += (_, _) => overlay.Dispose();
            return;
        }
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
                if (!HotkeyText.IsKeyboardFocusWithin)
                    dictation.Press();
            };
            hotkey.Released += () =>
            {
                DeliveryLog.Write("hotkey:released");
                dictation.Release();
            };
            // The dictation key was only part of a shortcut (Ctrl+C, Ctrl+click).
            hotkey.Cancelled += () =>
            {
                DeliveryLog.Write("hotkey:cancelled");
                dictation.Cancel();
            };
            hotkeyRetry.Tick += (_, _) =>
            {
                if (hotkeyWorks || Dictating || HotkeyText.IsKeyboardFocusWithin)
                    return;
                ConfigureHotkey();
                RefreshShortcutHint();
            };
            hotkeyRetry.Start();
            if (!ConfigureHotkey())
                TrayNotice(ShortcutHint.Text);
            if (settings.Unread)
                TrayNotice("Настройки не прочитаны: файл занят или недоступен. Перезапустите SparkSay.");
            else if (settings.Damaged)
                TrayNotice("Файл настроек был повреждён. SparkSay начал с обычных настроек, прежний файл сохранён рядом с новым.");
        };
        tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            Text = "SparkSay",
            Visible = true
        };
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Открыть SparkSay", null, (_, _) => Dispatcher.Invoke(Reveal));
        menu.Items.Add("Выход", null, (_, _) => Dispatcher.Invoke(() => _ = Exit()));
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(Reveal);
        tray.BalloonTipClicked += (_, _) => Dispatcher.Invoke(Reveal);
        Loaded += (_, _) =>
        {
            if (Environment.GetCommandLineArgs().Contains("--background"))
                Hide();
        };
        Closing += (_, e) =>
        {
            // Closing the window leaves SparkSay in the tray, and a dictation goes on.
            if (!exitRequested)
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
            closed = true;
            // A slider moved a moment before leaving is still written.
            if (sliderSave.Take())
                SaveSliders();
            sliderTimer.Stop();
            hotkeyRetry.Stop();
            updateTimer.Stop();
            dictation.Dispose();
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
    // A dictation is starting, running or being finished.
    private bool Dictating => dictation.Active;
    // The dictation panel shows a dictation, so nothing else may close it.
    private bool PanelInUse => dictation.UsesPanel;
    // The next dictation can begin the moment one ends: waits until none is running.
    private async Task WhenIdle()
    {
        while (dictation.Active)
            await dictation.WhenIdle();
    }
    private void StopWatching() => dictation.StopWatchingCorrections();
    private void Reveal()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }
    // Leaves SparkSay once the words being dictated have reached their field.
    // Asked for a second time, it does not wait any longer.
    private async Task Exit()
    {
        if (!exitRequested)
        {
            exitRequested = true;
            modelDownload?.Cancel();
            if (Dictating)
                Status.Text = "SparkSay закроется после диктовки.";
            await dictation.Shutdown();
            await modelWork;
        }
        if (!closed)
            Close();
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
        foreach (var p in new FrameworkElement[] { DictationPage, HistoryPage, SettingsPage, DictionaryPage, StatsPage })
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
    private void ShowSettings(object s, RoutedEventArgs e) => Navigate(SettingsPage);
    private void ShowDictionary(object s, RoutedEventArgs e) => Navigate(DictionaryPage);

    // Another application can hold the clipboard open; that must not end SparkSay.
    private void CopyText(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            ShowMessage("Буфер обмена занят другим приложением. Повторите.");
        }
    }
    internal void ReportError(string message) => ShowMessage(message);
}

// The journal shows phrases grouped by day; each line keeps the phrase it stands for.
internal sealed record HistoryDay(string Title, List<HistoryRow> Rows);
internal sealed record HistoryRow(HistoryItem Item, string Time)
{
    public string Text => Item.Text;
}
