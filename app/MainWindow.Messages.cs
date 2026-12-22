using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
namespace SparkSay;

// The line under the pages: what was refused or not saved, and the way back after a deletion.
// It is in view however far the page is scrolled.
public partial class MainWindow
{
    private const string FinishFirst = "Сначала завершите диктовку.";
    private readonly DispatcherTimer messageTimer = new() { Interval = TimeSpan.FromSeconds(7) };
    private Func<Task>? takeBack;

    private void ShowMessage(string text, Func<Task>? undo = null)
    {
        takeBack = undo;
        MessageText.Text = text;
        MessageUndo.Visibility = undo == null ? Visibility.Collapsed : Visibility.Visible;
        MessageLine.Visibility = Visibility.Visible;
        messageTimer.Stop();
        messageTimer.Start();
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(MessageText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
    private void HideMessage()
    {
        bool focused = MessageLine.IsKeyboardFocusWithin;
        messageTimer.Stop();
        takeBack = null;
        MessageLine.Visibility = Visibility.Collapsed;
        if (focused)
            FocusPage();
    }
    // The line stays while the pointer or the keyboard is on it: its button is about to be pressed.
    private void MessageExpired()
    {
        if (!MessageLine.IsMouseOver && !MessageLine.IsKeyboardFocusWithin)
            HideMessage();
    }
    // The first control of the open page.
    private void FocusPage() => new[] { DictationPage, HistoryPage, DictionaryPage, StatsPage, SettingsPage }
        .First(p => p.IsVisible).MoveFocus(new TraversalRequest(FocusNavigationDirection.First));

    private async void UndoDeletion(object s, RoutedEventArgs e)
    {
        if (takeBack is not { } undo)
            return;
        HideMessage();
        await undo();
    }
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        // In a text field Ctrl+Z takes back what was typed there.
        if (takeBack == null || e.Key != Key.Z || Keyboard.Modifiers != ModifierKeys.Control || capturing
            || Keyboard.FocusedElement is TextBox { IsReadOnly: false })
            return;
        e.Handled = true;
        UndoDeletion(this, e);
    }

    // While a dictation starts, runs or finishes, its settings stay as they are.
    private bool RefusedNow()
    {
        if (!Dictating)
            return false;
        ShowSavedSettings();
        ShowMessage(FinishFirst);
        return true;
    }
    // One choice of the user, put to use and written down. A choice that is refused or cannot
    // be written is taken back, so no control shows what is not saved.
    private void Change<T>(T before, T now, Action<T> use, bool duringDictation = false)
    {
        if (!loaded || Equals(before, now) || !duringDictation && RefusedNow())
            return;
        use(now);
        try
        {
            settings.Save();
        }
        catch (Exception ex)
        {
            use(before);
            ShowSavedSettings();
            ShowMessage("Не сохранено. " + Failure.Text(ex));
        }
    }
}
