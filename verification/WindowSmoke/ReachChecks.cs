using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using static SparkSay.Checking;
using static SparkSay.Sight;

namespace SparkSay;

// The window without a mouse: Tab, the dictation key, a screen reader.
public partial class MainWindow
{
    private static readonly (string, Action)[] ReachChecks =
    [
        ("Tab goes through every page, and each stop is marked and named", TabStops),
        ("the shortcut changes only when asked, and Tab is never a shortcut", ShortcutField),
        ("a screen reader hears names, not glyph codes or records", SpokenNames),
        ("a screen reader can turn the switches", SwitchesByScreenReader),
        ("the card about learned words has a real undo button", LearnedCard),
    ];

    // A window of its own for each check, with nothing saved before it.
    private static void InWindow(Action<MainWindow, Hand> check, Action<MainWindow>? prepare = null)
    {
        foreach (var file in new[] { "history.json", "statistics.json", "settings.json" }.Select(f => System.IO.Path.Combine(ModelFiles.Root, f)))
            if (System.IO.Directory.Exists(file))
                System.IO.Directory.Delete(file);
            else
                System.IO.File.Delete(file);
        LoginLaunch.Failure = null;
        SystemLook.Reset();
        var window = new MainWindow(verification: true) { Width = 1000, Height = 700 };
        try
        {
            prepare?.Invoke(window);
            window.Show();
            window.Activate();
            Wait(120);
            check(window, new Hand(window));
        }
        finally
        {
            window.hotkey?.Dispose();
            window.Close();
        }
    }
    private ScrollViewer[] Pages => [DictationPage, HistoryPage, DictionaryPage, StatsPage, SettingsPage];
    private void Open(ScrollViewer page)
    {
        Navigate(page);
        // A page has nothing in it until it has been laid out once.
        Wait(30);
        foreach (var part in All<Expander>(page).ToList())
            part.IsExpanded = true;
        Wait(100);
    }
    // Something on every page.
    private static void Fill(MainWindow w)
    {
        for (int i = 0; i < 3; i++)
            w.history.Add(new HistoryItem(DateTimeOffset.Now.AddMinutes(-i), "Фраза " + i));
        w.settings.Dictionary = Enumerable.Range(0, 5).Select(i => new ReplacementRule("вариант " + i, "Слово" + i, i == 0)).ToList();
        w.RefreshHistory();
        w.RefreshDictionary();
        w.Result.Text = "Распознанные слова";
        w.CopyResultButton.IsEnabled = w.ClearResultButton.IsEnabled = true;
    }
    private void AttachHotkey()
    {
        hotkey = new GlobalHotkey((HwndSource)PresentationSource.FromVisual(this)!);
        typeof(GlobalHotkey).GetField("controller", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(hotkey, new HotkeyController(new QuietHotkeys()));
        Require(ConfigureHotkey(), "the stand-in for shortcuts does not work");
    }
    private static string Which(object? control) => control is FrameworkElement e
        ? $"{e.GetType().Name} «{(e.Name.Length > 0 ? e.Name : (e as ContentControl)?.Content as string ?? e.ToolTip as string ?? e.DataContext?.GetType().Name)}»"
        : "nothing";

    private static void TabStops() => InWindow((w, hand) =>
    {
        var wrong = new List<string>();
        var examined = new HashSet<object>();
        foreach (var page in w.Pages)
        {
            w.Open(page);
            w.NavDictation.Focus();
            var seen = new HashSet<object>();
            for (object? last = null; ; )
            {
                hand.Press(Key.Tab);
                if (Keyboard.FocusedElement is not FrameworkElement stop)
                {
                    wrong.Add(page.Name + ": the focus is lost after " + Which(last));
                    break;
                }
                if (!seen.Add(stop))
                {
                    if (stop == last)
                        wrong.Add(Which(stop) + " keeps the focus");
                    break;
                }
                last = stop;
                if (!examined.Add(stop))
                    continue;
                if (FocusMark(w, stop) < 30)
                    wrong.Add(Which(stop) + " is not marked");
                if (Spoken(stop).Length == 0 || Unspeakable(Spoken(stop)) != null)
                    wrong.Add(Which(stop) + " has no name");
            }
        }
        Require(examined.Count > 60, "only " + examined.Count + " stops were found; " + string.Join("; ", wrong));
        Require(wrong.Count == 0, string.Join("; ", wrong));
    }, Fill);

    private static void ShortcutField() => InWindow((w, hand) =>
    {
        w.AttachHotkey();
        w.Open(w.SettingsPage);
        var saved = w.settings.Hotkey;
        var change = All<Button>(w.SettingsPage).First(b => "Изменить".Equals(b.Content));
        w.HotkeyText.Focus();
        hand.Press(Key.F9);
        Require(w.settings.Hotkey == saved, "a key pressed while the field had the focus became the shortcut");
        w.HotkeyText.Focus();
        hand.Press(Key.Tab, ModifierKeys.Shift);
        Require(w.settings.Hotkey == saved, "Shift+Tab became the shortcut");
        w.NavSettings.Focus();
        for (int i = 0; i < 12 && !w.ToggleMode.IsKeyboardFocused && !w.HoldMode.IsKeyboardFocused; i++)
            hand.Press(Key.Tab);
        Require(w.ToggleMode.IsKeyboardFocused || w.HoldMode.IsKeyboardFocused, "Tab stopped at " + Which(Keyboard.FocusedElement));

        change.Focus();
        hand.Press(Key.Space);
        Require(w.HotkeyText.IsKeyboardFocused && Unseen(w, "Нажмите нужное сочетание") == null, "«Изменить» does not ask for a shortcut");
        hand.Press(Key.Escape);
        Require(change.IsKeyboardFocused && Unseen(w, "Нажмите нужное сочетание") != null && w.settings.Hotkey == saved, "Esc does not end it");
        change.Focus();
        hand.Press(Key.Space);
        hand.Press(Key.Tab, ModifierKeys.Shift);
        Require(!w.HotkeyText.IsKeyboardFocused && Unseen(w, "Нажмите нужное сочетание") != null && w.settings.Hotkey == saved, "Shift+Tab does not leave the field");
        hand.Click(w.HotkeyText);
        Require(w.HotkeyText.IsKeyboardFocused && Unseen(w, "Нажмите нужное сочетание") == null, "a click in the field does not ask for a shortcut");
        hand.Press(Key.F9, ModifierKeys.Control);
        Require(w.settings.Hotkey == "Ctrl+F9" && UserSettings.Load().Hotkey == "Ctrl+F9" && w.HotkeyText.Text == "Ctrl+F9", "the new shortcut was not saved");
        Require(change.IsKeyboardFocused, "after a new shortcut the focus is on " + Which(Keyboard.FocusedElement));
    });

    private static void SpokenNames() => InWindow((w, _) =>
    {
        var wrong = new SortedSet<string>();
        foreach (var page in w.Pages)
        {
            w.Open(page);
            foreach (var peer in Peers(UIElementAutomationPeer.CreatePeerForElement(w)).Where(p => p.IsControlElement()))
            {
                var kind = peer.GetAutomationControlType();
                if (Unspeakable(peer.GetName()) is { } bad)
                    wrong.Add($"{kind} «{bad}»");
                bool needed = peer.IsKeyboardFocusable()
                    || kind is AutomationControlType.ListItem or AutomationControlType.DataItem or AutomationControlType.ProgressBar;
                if (needed && peer.GetName().Length == 0)
                    wrong.Add($"{kind} {peer.GetAutomationId()} without a name");
            }
        }
        Require(wrong.Count == 0, wrong.Count + " wrong: " + string.Join("; ", wrong));
        Require(Peers(UIElementAutomationPeer.CreatePeerForElement(w.ReplacementList)).Any(p => p.GetName() == "вариант 1 → Слово1"),
            "a dictionary row does not say what it replaces");
        w.Open(w.HistoryPage);
        Require(Peers(UIElementAutomationPeer.CreatePeerForElement(w)).Any(p => p.GetAutomationControlType() == AutomationControlType.Button
            && p.GetName() == "Удалить" && p.GetHelpText() == "Фраза 1"), "the buttons of a phrase do not say which phrase they belong to");
    }, Fill);

    private static void SwitchesByScreenReader() => InWindow((w, _) =>
    {
        w.AttachHotkey();
        foreach (var (page, toggle, read) in new (ScrollViewer, CheckBox, Func<UserSettings, bool>)[]
            {
                (w.SettingsPage, w.TaskbarToggle, s => s.ShowTaskbar),
                (w.SettingsPage, w.AutoUpdateToggle, s => s.AutoUpdateCheck),
                (w.SettingsPage, w.LoginToggle, s => s.LaunchAtLogin),
                (w.HistoryPage, w.JournalEnabled, s => s.KeepHistory),
                (w.DictionaryPage, w.LearnToggle, s => s.LearnCorrections),
                (w.DictionaryPage, w.ShowReplacementsToggle, s => s.ShowReplacements),
            })
        {
            w.Open(page);
            bool before = read(w.settings);
            ((IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(toggle).GetPattern(PatternInterface.Toggle)).Toggle();
            Wait(20);
            Require(toggle.IsChecked == !before && read(UserSettings.Load()) == !before, toggle.Name + " moved, and nothing was saved");
        }
        w.Open(w.StatsPage);
        ((ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(w.ChartWeek).GetPattern(PatternInterface.SelectionItem)).Select();
        Wait(20);
        Require(w.ChartBars.Children.Count == 7, "«7 дней» was chosen, and the chart shows " + w.ChartBars.Children.Count);
    });

    private static void LearnedCard()
    {
        bool undone = false;
        var card = new CorrectionToast();
        card.Show([("гитхаб", "GitHub")], false, () => undone = true);
        Wait(100);
        var window = (OverlayWindow)typeof(CorrectionToast).GetField("window", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(card)!;
        try
        {
            var undo = Peers(UIElementAutomationPeer.CreatePeerForElement(window)).FirstOrDefault(p => p.GetName() == "Отменить" && p.GetPattern(PatternInterface.Invoke) != null);
            Require(undo != null, "«Отменить» is not a button");
            Require(!undo!.IsKeyboardFocusable(), "the card can take the keyboard from the text field");
            new Hand(window).Click(All<FrameworkElement>(window).First(e => UIElementAutomationPeer.FromElement(e) == undo));
            Require(undone && !window.IsVisible, "«Отменить» does nothing");
        }
        finally
        {
            window.Close();
        }
    }
}
