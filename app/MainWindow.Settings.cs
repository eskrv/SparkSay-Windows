using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
namespace SparkSay;

// The settings page: switches, lists, sliders and the dictation key.
public partial class MainWindow
{
    // Most lists keep the saved value of each choice in its Tag; the first choice is the usual one.
    private static string Picked(ComboBox list) => (list.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
    private static void Pick(ComboBox list, string value) =>
        list.SelectedIndex = Math.Max(0, list.Items.OfType<ComboBoxItem>().ToList().FindIndex(i => value.Equals(i.Tag)));

    // The saved values, shown in the controls. Nothing is saved meanwhile, although the
    // controls report the same change as after a click.
    private void ShowSavedSettings()
    {
        bool wasLoaded = loaded;
        loaded = false;
        try
        {
            HotkeyText.Text = settings.Hotkey;
            HoldMode.IsChecked = settings.PushToTalk;
            ToggleMode.IsChecked = !settings.PushToTalk;
            InsertionChoice.SelectedIndex = settings.InsertAfterDictation ? 1 : 0;
            Pick(RecognitionLanguage, settings.Language);
            Pick(MicrophoneChoice, settings.Microphone);
            Pick(ThemeChoice, settings.Theme);
            Pick(EffectChoice, settings.Effect);
            OpacitySlider.Value = settings.EffectOpacity;
            ScaleSlider.Value = settings.EffectScale;
            IndicatorChoice.SelectedIndex = !settings.ShowTranscript ? 0 : !settings.ShowWave ? 1 : 2;
            PositionChoice.SelectedIndex = settings.OverlayAtTop ? 1 : 0;
            LoginToggle.IsChecked = settings.LaunchAtLogin;
            TaskbarToggle.IsChecked = settings.ShowTaskbar;
            AutoUpdateToggle.IsChecked = settings.AutoUpdateCheck;
            JournalEnabled.IsChecked = settings.KeepHistory;
            LearnToggle.IsChecked = settings.LearnCorrections;
            Pick(CorrectionWindowChoice, settings.CorrectionWindowSeconds.ToString());
            ShowReplacementsToggle.IsChecked = settings.ShowReplacements;
            ReplacementsChoice.SelectedIndex = settings.ShowReplacements ? 1 : 0;
        }
        finally
        {
            loaded = wasLoaded;
        }
    }

    private void RecognitionLanguageChanged(object s, SelectionChangedEventArgs e) =>
        Change(settings.Language, Picked(RecognitionLanguage), v => settings.Language = v);
    private void EffectChanged(object s, SelectionChangedEventArgs e) =>
        Change(settings.Effect, Picked(EffectChoice), v => settings.Effect = v);
    private void PositionChanged(object s, SelectionChangedEventArgs e) =>
        Change(settings.OverlayAtTop, PositionChoice.SelectedIndex == 1, v => settings.OverlayAtTop = v);
    private void IndicatorChanged(object s, SelectionChangedEventArgs e) =>
        Change((settings.ShowWave, settings.ShowTranscript),
            (IndicatorChoice.SelectedIndex != 1, IndicatorChoice.SelectedIndex != 0),
            v => (settings.ShowWave, settings.ShowTranscript) = v);
    private void AutoUpdateChanged(object s, RoutedEventArgs e) =>
        Change(settings.AutoUpdateCheck, AutoUpdateToggle.IsChecked == true, v => settings.AutoUpdateCheck = v);
    private void TaskbarChanged(object s, RoutedEventArgs e) =>
        Change(settings.ShowTaskbar, TaskbarToggle.IsChecked == true, v => ShowInTaskbar = settings.ShowTaskbar = v);
    private void InsertionModeChanged(object s, SelectionChangedEventArgs e) =>
        Change(settings.InsertAfterDictation, InsertionChoice.SelectedIndex == 1, v =>
        {
            settings.InsertAfterDictation = v;
            RefreshInsertionDescription();
        });
    private void RefreshInsertionDescription() => InsertionDescription.Text = settings.InsertAfterDictation
        ? "Текст вставляется одним куском после окончания записи"
        : "Слова появляются по мере речи";

    // Windows starts SparkSay by a task of its own, and it can refuse to change that task.
    private void LoginChanged(object s, RoutedEventArgs e)
    {
        bool on = LoginToggle.IsChecked == true;
        if (!loaded || settings.LaunchAtLogin == on || RefusedNow())
            return;
        try
        {
            settings.SetLaunchAtLogin(on);
        }
        catch (Exception ex)
        {
            // The task was changed and only the settings file was not: the task goes back too.
            // This cannot be written either, so its own failure says nothing new.
            if (settings.LaunchAtLogin == on)
                try
                {
                    settings.SetLaunchAtLogin(!on);
                }
                catch
                {
                    settings.LaunchAtLogin = !on;
                }
            ShowSavedSettings();
            ShowMessage("Автозапуск не изменён. " + Failure.Text(ex));
        }
    }

    private void SettingsPageShown(object s, DependencyPropertyChangedEventArgs e)
    {
        if (SettingsPage.IsVisible)
            ListMicrophones();
    }
    private void MicrophoneListOpened(object? s, EventArgs e) => ListMicrophones();
    private const string Away = " (не подключён)";
    // The microphones connected now. The chosen one stays in the list while it is away,
    // so that the choice is seen and not lost.
    private void ListMicrophones()
    {
        var choices = Microphones.List().Distinct().Select(name => (Text: name, Name: name)).Prepend((Text: "Как в Windows", Name: "")).ToList();
        if (choices.All(c => c.Name != settings.Microphone))
            choices.Add((settings.Microphone + Away, settings.Microphone));
        bool wasLoaded = loaded;
        loaded = false;
        try
        {
            if (!choices.SequenceEqual(MicrophoneChoice.Items.OfType<ComboBoxItem>().Select(i => ((string)i.Content, (string)i.Tag))))
            {
                MicrophoneChoice.Items.Clear();
                foreach (var (text, name) in choices)
                    MicrophoneChoice.Items.Add(new ComboBoxItem { Content = text, Tag = name });
                FitChoice(MicrophoneChoice);
            }
            Pick(MicrophoneChoice, settings.Microphone);
        }
        finally
        {
            loaded = wasLoaded;
        }
        DescribeMicrophone();
    }
    private void MicrophoneChanged(object s, SelectionChangedEventArgs e)
    {
        Change(settings.Microphone, Picked(MicrophoneChoice), v => settings.Microphone = v);
        if (loaded)
            DescribeMicrophone();
    }
    // A name longer than the list ends in an ellipsis: the tooltip has all of it, and the line
    // beside the list says that this microphone is away.
    private void DescribeMicrophone()
    {
        var name = (MicrophoneChoice.SelectedItem as ComboBoxItem)?.Content as string ?? "";
        MicrophoneChoice.ToolTip = MicrophoneChoice.Width > MicrophoneChoice.MaxWidth ? name : null;
        MicrophoneDescription.Text = name.EndsWith(Away)
            ? "Сейчас не подключён: используется тот, что выбран в Windows"
            : "Если выбранный не подключён, используется тот, что выбран в Windows";
    }

    // A slider being dragged reports dozens of values. The effect uses each at once, but the
    // settings file is written once, when the slider has rested; nothing else is touched.
    private readonly SaveDelay sliderSave = new();
    private readonly System.Windows.Threading.DispatcherTimer sliderTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private (double Opacity, double Scale)? savedSliders;
    private void EffectSliderChanged(object s, RoutedPropertyChangedEventArgs<double> e)
    {
        // During a dictation the change is refused like any other setting.
        if (!loaded || RefusedNow())
            return;
        savedSliders ??= (settings.EffectOpacity, settings.EffectScale);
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
            (settings.EffectOpacity, settings.EffectScale) = savedSliders ?? (settings.EffectOpacity, settings.EffectScale);
            ShowSavedSettings();
            ShowMessage("Не сохранено. " + Failure.Text(ex));
        }
        savedSliders = null;
    }

    private void HoldModeChanged(object s, RoutedEventArgs e)
    {
        bool hold = HoldMode.IsChecked == true;
        if (loaded && settings.PushToTalk != hold)
            UseShortcut(settings.Hotkey, hold, hold ? "Режим удержания сохранён." : "Режим переключателя сохранён.");
    }
    private void UsePreset(object s, RoutedEventArgs e)
    {
        if (s is not Button { Tag: string candidate } || RefusedNow())
            return;
        if (candidate == "RightAlt"
            && MessageBox.Show("Правая Alt также может работать как AltGr. Системное действие сохранится. Использовать её для диктовки?",
                "SparkSay",
                MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        UseShortcut(candidate, settings.PushToTalk, ShortcutSaved);
    }

    // The field takes the keyboard after «Изменить» or a click in it, and gives it back when
    // a shortcut was entered, on Esc and on Tab.
    private const string ShortcutSaved = "Сочетание сохранено.";
    private bool capturing;
    private string captureHint = "";
    private void AskForShortcut(string hint) => HotkeyStatus.Text = captureHint = hint;
    private void StartHotkeyCapture(object s, RoutedEventArgs e)
    {
        if (RefusedNow())
            return;
        capturing = true;
        HotkeyText.Focus();
        AskForShortcut("Нажмите нужное сочетание. Esc — отмена.");
    }
    private void HotkeyFieldFocused(object s, KeyboardFocusChangedEventArgs e)
    {
        // Windows gives the focus back to the field when the user returns to SparkSay.
        if (!capturing)
            HotkeyChange.Focus();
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
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        // With any modifier Tab goes on to the next control and never becomes the shortcut.
        if (key == Key.Tab)
            return;
        e.Handled = true;
        // A key still held down after it opened the field, or after it was taken, is no new press.
        if (!capturing || e.IsRepeat)
            return;
        if (key == Key.Escape)
        {
            HotkeyChange.Focus();
            HotkeyStatus.Text = "";
            return;
        }
        if (ModifierOf(key) is var flag && flag != ModifierKeys.None)
        {
            if (modifierCombo == ModifierKeys.None)
                modifierCandidate = key;
            modifierCombo |= flag;
            if (modifierCombo.HasFlag(ModifierKeys.Windows))
                GlobalHotkey.SendMenuMask();
            return;
        }
        modifierCandidate = null;
        modifierCombo = ModifierKeys.None;
        var m = Keyboard.Modifiers;
        if (m == ModifierKeys.None && key is not (>= Key.F1 and <= Key.F11))
        {
            AskForShortcut("Нажмите модификатор или сочетание.");
            return;
        }
        // The field keeps the keyboard until the key is let go.
        capturing = !UseShortcut(ChordName(m, key.ToString()), settings.PushToTalk, ShortcutSaved);
    }
    private void CaptureShortcutReleased(object s, KeyEventArgs e)
    {
        if (!capturing)
        {
            e.Handled = true;
            HotkeyChange.Focus();
            return;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (modifierCombo == ModifierKeys.None || (modifierCombo & ModifierOf(key)) == 0)
            return;
        e.Handled = true;
        var combo = modifierCombo;
        var single = modifierCandidate;
        modifierCandidate = null;
        modifierCombo = ModifierKeys.None;
        bool alone = combo == ModifierOf(single ?? Key.None);
        if (alone && single is Key.LWin or Key.RWin)
        {
            AskForShortcut("Win отдельно занята Windows. Добавьте к ней Ctrl, Alt или Shift.");
            return;
        }
        if (UseShortcut(alone ? single!.Value.ToString() : ChordName(combo, null), settings.PushToTalk, ShortcutSaved))
            HotkeyChange.Focus();
    }
    private void CancelCapture(object s, KeyboardFocusChangedEventArgs e)
    {
        capturing = false;
        modifierCandidate = null;
        modifierCombo = ModifierKeys.None;
        // The reason a shortcut was refused stays; a request to press one does not.
        if (HotkeyStatus.Text == captureHint)
            HotkeyStatus.Text = "";
    }
    // Takes another shortcut or another way of pressing it. If it cannot be used or saved,
    // the earlier one goes on working.
    private bool UseShortcut(string chord, bool hold, string saved)
    {
        if (RefusedNow())
            return false;
        var (earlierChord, earlierHold) = (settings.Hotkey, settings.PushToTalk);
        (settings.Hotkey, settings.PushToTalk) = (chord, hold);
        bool used = ConfigureHotkey();
        var said = used ? saved + HoldStreamingNote() : HotkeyStatus.Text;
        if (used)
            try
            {
                settings.Save();
            }
            catch (Exception ex)
            {
                used = false;
                said = "Не сохранено. " + Failure.Text(ex);
            }
        if (!used)
        {
            (settings.Hotkey, settings.PushToTalk) = (earlierChord, earlierHold);
            ConfigureHotkey();
        }
        ShowSavedSettings();
        HotkeyStatus.Text = said;
        return used;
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
        foreach (Button b in HotkeyPresets.Children)
        {
            bool selected = string.Equals(b.Tag as string, settings.Hotkey, StringComparison.OrdinalIgnoreCase);
            b.SetResourceReference(Control.BorderBrushProperty, selected ? "AccentFill" : "BorderColor");
            b.SetResourceReference(Control.ForegroundProperty, selected ? "Accent" : "Ink");
            b.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
