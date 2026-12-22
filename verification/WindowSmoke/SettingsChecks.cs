using System.IO;
using System.Windows.Controls;
using System.Windows.Input;
using static SparkSay.Checking;
using static SparkSay.Sight;

namespace SparkSay;

// The settings page: what is changed is saved, and what is not says so.
public partial class MainWindow
{
    private static readonly (string, Action)[] SettingsChecks =
    [
        ("every choice on the settings page is saved", ChoicesSaved),
        ("a change during a dictation is refused where the user sees it", RefusedInView),
        ("a sign-in switch Windows refuses goes back, and other changes are saved", SignInRefused),
        ("a choice that cannot be saved goes back and says why", SaveFailed),
        ("the microphone is chosen from a list", MicrophoneList),
        ("the wheel scrolls the page and leaves a closed list alone", WheelOverList),
        ("Whisper without the Visual C++ package says what to install, and finds it afterwards", WhisperPackage),
        ("a click on a slider goes to that place, and the arrows step", SliderSteps),
    ];

    private static void ChoicesSaved() => InWindow((w, hand) =>
    {
        w.AttachHotkey();
        w.Open(w.SettingsPage);
        void Saved<T>(string what, Action change, Func<UserSettings, T> read, T expected)
        {
            change();
            Wait(20);
            Require(Equals(read(w.settings), expected), $"{what}: {read(w.settings)} is in use");
            Require(Equals(read(UserSettings.Load()), expected), $"{what}: {read(UserSettings.Load())} is in the file");
        }
        Saved("language", () => w.RecognitionLanguage.SelectedIndex = 1, s => s.Language, "ru");
        Saved("insertion", () => w.InsertionChoice.SelectedIndex = 1, s => s.InsertAfterDictation, true);
        Saved("theme", () => w.ThemeChoice.SelectedIndex = 1, s => s.Theme, "light");
        Require(!w.darkTheme, "the light theme was chosen and is not shown");
        Saved("effect", () => w.EffectChoice.SelectedIndex = 2, s => s.Effect, "Ice");
        Saved("text only", () => w.IndicatorChoice.SelectedIndex = 1, s => (s.ShowWave, s.ShowTranscript), (false, true));
        Saved("wave only", () => w.IndicatorChoice.SelectedIndex = 0, s => (s.ShowWave, s.ShowTranscript), (true, false));
        Saved("position", () => w.PositionChoice.SelectedIndex = 1, s => s.OverlayAtTop, true);
        Saved("replacements", () => w.ReplacementsChoice.SelectedIndex = 1, s => s.ShowReplacements, true);
        Require(w.ShowReplacementsToggle.IsChecked == true, "the dictionary page shows another value for the same setting");
        Saved("taskbar", () => hand.Click(w.TaskbarToggle), s => s.ShowTaskbar, false);
        Require(!w.ShowInTaskbar, "the window stays in the taskbar");
        Saved("sign-in", () => hand.Click(w.LoginToggle), s => s.LaunchAtLogin, true);
        Saved("updates", () => hand.Click(w.AutoUpdateToggle), s => s.AutoUpdateCheck, false);
        Saved("hold", () => w.HoldMode.IsChecked = true, s => s.PushToTalk, true);
        Saved("toggle", () => w.ToggleMode.IsChecked = true, s => s.PushToTalk, false);
        w.OpacitySlider.Value = .5;
        w.ScaleSlider.Value = 1.2;
        Saved("sliders", w.SaveSliders, s => (s.EffectOpacity, s.EffectScale), (.5, 1.2));
        w.Open(w.DictionaryPage);
        Saved("time to correct", () => w.CorrectionWindowChoice.SelectedIndex = 3, s => s.CorrectionWindowSeconds, 20);
        Saved("learning", () => hand.Click(w.LearnToggle), s => s.LearnCorrections, false);
        w.Open(w.HistoryPage);
        Saved("journal", () => hand.Click(w.JournalEnabled), s => s.KeepHistory, false);
    });

    private static void RefusedInView() => InWindow((w, hand) =>
    {
        w.Open(w.SettingsPage);
        _ = w.dictation.Toggle(system: false);
        Wait(100);
        Require(w.Dictating, "no dictation is running");
        try
        {
            hand.Click(w.TaskbarToggle);
            Require(w.TaskbarToggle.IsChecked == true && w.settings.ShowTaskbar, "the switch was turned during a dictation");
            Require(Unseen(w, "Сначала завершите диктовку") is null, "the refusal " + Unseen(w, "Сначала завершите диктовку"));
        }
        finally
        {
            _ = w.dictation.Toggle(system: false);
            Wait(200);
        }
    });

    private static void SignInRefused() => InWindow((w, hand) =>
    {
        w.Open(w.SettingsPage);
        LoginLaunch.Failure = "Планировщик заданий недоступен.";
        hand.Click(w.LoginToggle);
        var said = Unseen(w, "Планировщик заданий недоступен");
        bool on = w.LoginToggle.IsChecked == true;
        hand.Click(w.TaskbarToggle);
        Require(!UserSettings.Load().ShowTaskbar, "the next change on the page did not reach the file");
        Require(!on, "the switch stays on although SparkSay will not start at sign-in");
        Require(said is null, "the reason " + said);
        Require(!w.settings.LaunchAtLogin && !UserSettings.Load().LaunchAtLogin, "the setting was saved as on");
    });

    private static void SaveFailed() => InWindow((w, hand) =>
    {
        w.Open(w.SettingsPage);
        var file = Path.Combine(ModelFiles.Root, "settings.json");
        Directory.CreateDirectory(file);
        w.PositionChoice.SelectedIndex = 1;
        Wait(20);
        Require(w.PositionChoice.SelectedIndex == 0 && !w.settings.OverlayAtTop, "the list shows a place that was not saved");
        w.EffectChoice.SelectedIndex = 3;
        w.ThemeChoice.SelectedIndex = 1;
        hand.Click(w.TaskbarToggle);
        Require(w.EffectChoice.SelectedIndex == 0 && w.ThemeChoice.SelectedIndex == 0 && w.darkTheme && w.TaskbarToggle.IsChecked == true && w.ShowInTaskbar,
            "a control keeps what was not saved");
        Require(Unseen(w, "Не сохранено") is null, "nothing says that the choice was not saved");
        Directory.Delete(file);
        w.PositionChoice.SelectedIndex = 1;
        Wait(20);
        Require(UserSettings.Load().OverlayAtTop, "after the trouble is over the choice is not saved either");
    });

    private static void MicrophoneList() => InWindow((w, hand) =>
    {
        w.Open(w.SettingsPage);
        var list = w.FindName("MicrophoneChoice") as ComboBox;
        Require(list is { IsVisible: true }, "there is no list of microphones");
        string[] Names() => list!.Items.OfType<ComboBoxItem>().Select(i => (string)i.Content).ToArray();
        Require(list!.SelectedIndex == 0 && Names().SequenceEqual(["Как в Windows", "Test microphone"]), "the list offers " + string.Join(", ", Names()));
        list.SelectedIndex = 1;
        Wait(20);
        Require(UserSettings.Load().Microphone == "Test microphone", "the chosen microphone was not saved");
        w.settings.Microphone = "Headset";
        list.IsDropDownOpen = true;
        Wait(50);
        Require(Names().SequenceEqual(["Как в Windows", "Test microphone", "Headset (не подключён)"]) && list.SelectedIndex == 2,
            "with another microphone saved the list offers " + string.Join(", ", Names()));
        Require(w.settings.Microphone == "Headset", "opening the list changed the microphone to «" + w.settings.Microphone + "»");
        // A long name leaves no room for these words in the closed list.
        Require(Unseen(w, "Сейчас не подключён") is null, "that the chosen microphone is away " + Unseen(w, "Сейчас не подключён"));
        list.IsDropDownOpen = false;
        list.SelectedIndex = 0;
        Wait(20);
        Require(UserSettings.Load().Microphone == "", "the choice of Windows was not saved");
        Require(Unseen(w, "Сейчас не подключён") is not null, "the page says that a microphone is away after another was chosen");
        list.IsDropDownOpen = true;
        Wait(50);
        Require(Names().Length == 2, "a microphone that is neither chosen nor connected stays in the list");
    });

    private static void WhisperPackage() => InWindow((w, _) =>
    {
        const string row = "Нужен пакет Microsoft Visual C++";
        var windows = VisualCpp.Folder;
        var empty = Directory.CreateTempSubdirectory("sparksay-package-").FullName;
        try
        {
            VisualCpp.Folder = empty;
            w.PackageChanged();
            w.Open(w.SettingsPage);
            Require(All<TextBlock>(w).Any(t => t.IsVisible && t.Text == row), "the settings do not offer the package");
            Require(All<Button>(w).Any(b => b.IsVisible && "Скачать с сайта Microsoft".Equals(b.Content)), "there is no button to get it");
            w.SelectModel("whisper-tiny");
            Wait(50);
            Require(w.settings.ModelId == "tinyasr", "a model that cannot work was chosen");
            Require(Unseen(w, PackageNeeded) is null, "the refusal " + Unseen(w, PackageNeeded));
            w.settings.ModelId = "whisper-tiny";
            Require(((IDictationView)w).ModelProblem() == PackageNeeded, "a dictation does not say why it cannot start");
            w.settings.ModelId = "tinyasr";
            Require(((IDictationView)w).ModelProblem() == null, "TinyASR asks for the package too");
            void Install(string library)
            {
                foreach (var name in new[] { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "vcomp140.dll" })
                    File.Copy(library, Path.Combine(empty, name), true);
                w.PackageChanged();
                Wait(50);
            }
            bool Offered() => All<TextBlock>(w).Any(t => t.IsVisible && t.Text == row);
            // Version 10 of a library of Windows stands in for an old package.
            Install(Path.Combine(Environment.SystemDirectory, "ntdll.dll"));
            Require(Offered(), "a package older than whisper.cpp was built with is taken for a good one");
            // .NET brings a Visual C++ library of its own.
            Install(Path.Combine(Path.GetDirectoryName(typeof(System.Windows.Window).Assembly.Location)!, "vcruntime140_cor3.dll"));
            Require(!Offered() && !VisualCpp.MissingFor("whisper-tiny"), "the installed package is not noticed");
        }
        finally
        {
            VisualCpp.Folder = windows;
            Directory.Delete(empty, true);
        }
    });

    private static void WheelOverList() => InWindow((w, hand) =>
    {
        w.Open(w.SettingsPage);
        w.ThemeChoice.Focus();
        w.ThemeChoice.BringIntoView();
        Wait(50);
        double before = w.SettingsPage.VerticalOffset;
        hand.Wheel(w.ThemeChoice, -120);
        Require(w.ThemeChoice.SelectedIndex == 0 && w.settings.Theme == "system", "the wheel changed the theme to " + w.settings.Theme);
        Require(w.SettingsPage.VerticalOffset > before, "the page did not move");
    });

    private static void SliderSteps() => InWindow((w, hand) =>
    {
        w.Open(w.SettingsPage);
        foreach (var slider in new[] { w.OpacitySlider, w.ScaleSlider })
        {
            slider.Value = slider.Minimum + .1;
            hand.Click(slider, new(slider.ActualWidth * .75, slider.ActualHeight / 2));
            double expected = slider.Minimum + (slider.Maximum - slider.Minimum) * .75;
            Require(Math.Abs(slider.Value - expected) < .06, $"{slider.Name} went to {slider.Value:P0} instead of {expected:P0}");
            double before = slider.Value;
            slider.Focus();
            hand.Press(Key.Left);
            Require(Math.Abs(before - slider.Value - .05) < .001, $"an arrow moved {slider.Name} by {before - slider.Value:P0}");
            before = slider.Value;
            hand.Press(Key.PageDown);
            Require(before - slider.Value is > .15 and < .3, $"Page Down moved {slider.Name} by {before - slider.Value:P0}");
        }
    });
}
