using System.Windows;
using System.Windows.Shapes;
namespace SparkSay;

// The dictation page, and what a dictation shows in the window.
public partial class MainWindow : IDictationView
{
    private readonly DictationController dictation;
    private string unkeptReason = "";

    private void ToggleRecording(object s, RoutedEventArgs e) => _ = dictation.Toggle(system: false);

    void IDictationView.PhaseChanged(DictationPhase phase)
    {
        bool idle = phase == DictationPhase.Idle;
        if (phase == DictationPhase.Starting)
            correctionToast?.Hide();
        RecordButton.Content = phase is DictationPhase.Starting or DictationPhase.Recording ? "Остановить запись" : "Начать запись";
        RecordButton.IsEnabled = phase != DictationPhase.Finishing;
        StatusDot.SetResourceReference(Shape.FillProperty, phase == DictationPhase.Recording ? "Caution" : "AccentFill");
        Meter.Visibility = phase is DictationPhase.Recording or DictationPhase.Finishing ? Visibility.Visible : Visibility.Collapsed;
        CopyResultButton.IsEnabled = ClearResultButton.IsEnabled = idle && !string.IsNullOrWhiteSpace(Result.Text);
        if (!idle)
            return;
        if (ModelFiles.Damaged)
            RefreshModel();
        if (pendingLearned is { } waiting)
        {
            pendingLearned = null;
            Learned(waiting);
        }
    }
    void IDictationView.ShowStatus(string text) => Status.Text = text;
    void IDictationView.ShowText(string text)
    {
        if (Result.Text != text)
            Result.Text = text;
    }
    void IDictationView.ShowLevel(float level) => Meter.Value = level;
    string? IDictationView.ModelProblem()
    {
        if (VisualCpp.MissingFor(settings.ModelId))
            return PackageNeeded;
        var chosen = AdditionalModels.Find(settings.ModelId);
        bool ready = chosen == null ? settings.ModelId == "tinyasr" && ModelFiles.Available : AdditionalModels.IsInstalled(chosen);
        if (ready)
            return null;
        if (downloadingModel == settings.ModelId)
            return "Модель ещё скачивается. Подождите немного.";
        return chosen != null && AdditionalModels.IsDamaged(chosen)
            ? "Модель повреждена. Скачайте её заново в настройках."
            : "Скачайте модель в настройках SparkSay.";
    }
    string? IDictationView.KeepPhrase(string text)
    {
        if (!settings.KeepHistory)
            return null;
        try
        {
            HistorySearch.Add(history, text, DateTimeOffset.Now);
            LocalHistory.Save(history);
            RefreshHistory();
            unkeptReason = "";
            return null;
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("history:save-failed " + ex.GetType().Name);
            // The phrase itself was delivered. The same trouble is told once, not after every phrase.
            var reason = Failure.Text(ex);
            bool told = unkeptReason == reason;
            unkeptReason = reason;
            return told ? null : reason;
        }
    }
    string? IDictationView.CountPhrase(string text, TimeSpan spoken)
    {
        try
        {
            stats.Record(text, spoken);
            stats.Save();
            RefreshStats();
            return null;
        }
        catch (Exception ex)
        {
            return Failure.Text(ex);
        }
    }
    void IDictationView.Learned(List<(string From, string To)> found) => Learned(found);

    private void CopyResult(object s, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(Result.Text))
            CopyText(Result.Text);
    }
    private void ClearResult(object s, RoutedEventArgs e)
    {
        if (Dictating)
            return;
        Result.Clear();
        CopyResultButton.IsEnabled = false;
        ClearResultButton.IsEnabled = false;
    }
}
