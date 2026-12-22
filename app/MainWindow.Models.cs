using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
namespace SparkSay;

// Speech models: the active one, downloads and removal.
public partial class MainWindow
{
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
            : "Около 40 МБ на диске") + ", 0,1–0,4 ГБ памяти. Русский, английский. Текст во время речи";
        RenderModelCatalog();
    }
    private CancellationTokenSource? modelDownload;
    private string? downloadingModel;
    // Ends together with the download that is running now.
    private Task modelWork = Task.CompletedTask;
    // One model at a time is downloaded; dictation goes on meanwhile.
    private bool ModelBusy => modelDownload != null;
    private TextBlock Caption(string text, string brush = "Ink2")
    {
        var t = new TextBlock { Text = text, FontSize = 12, LineHeight = 16, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }
    private const string PackageNeeded = "Моделям Whisper нужен пакет Microsoft Visual C++. Скачайте его в настройках SparkSay.";
    private bool packageOffered;
    // The package was installed or removed while the window was in the background.
    private void PackageChanged()
    {
        if (packageOffered == VisualCpp.Ready)
            RenderModelCatalog();
    }
    private SettingsRow PackageRow()
    {
        var get = new Button { Content = "Скачать с сайта Microsoft" };
        get.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(VisualCpp.Download) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                ShowMessage("Браузер не открылся. Адрес пакета: " + VisualCpp.Download);
            }
        };
        return new SettingsRow
        {
            Style = (Style)FindResource("InnerRow"),
            Header = "Нужен пакет Microsoft Visual C++",
            Description = Caption("Без него модели Whisper не работают. Установите пакет и вернитесь сюда, перезапускать SparkSay не нужно."),
            Content = get
        };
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
        packageOffered = !VisualCpp.Ready;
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
                if (packageOffered && spec.Engine == BatchEngine.Whisper)
                    OtherModelsPanel.Children.Add(PackageRow());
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
                System.Windows.Automation.AutomationProperties.SetName(label, "Используется");
                label.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                actions.Children.Add(label);
            }
            else
            {
                var button = new Button { Content = installed ? "Использовать" : "Скачать", IsEnabled = !ModelBusy };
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
                    var remove = new Button { Content = "Удалить…", IsEnabled = !ModelBusy, Margin = new Thickness(4, 0, 0, 0), Style = (Style)FindResource("Subtle") };
                    remove.Click += (_, _) => RemoveModel(() => AdditionalModels.Remove(spec));
                    actions.Children.Add(remove);
                }
            }
            OtherModelsPanel.Children.Add(row);
        }
    }
    private void SelectModel(string id)
    {
        if (VisualCpp.MissingFor(id))
        {
            RenderModelCatalog();
            ShowMessage(PackageNeeded);
            return;
        }
        if (id == "tinyasr" ? !ModelFiles.Available : AdditionalModels.Find(id) is not { } spec || !AdditionalModels.IsInstalled(spec))
            return;
        Change(settings.ModelId, id, model =>
        {
            TinyAsr.ClearCache();
            BatchRecognizer.ClearCache();
            settings.ModelId = model;
            RefreshModel();
        });
    }
    private void SelectTiny(object s, RoutedEventArgs e) => SelectModel("tinyasr");
    private Task DownloadAdditional(BatchModelSpec spec) => Download(spec.Id, "Загрузка " + spec.Title + "…", token =>
        AdditionalModels.DownloadAsync(spec, new Progress<double>(p =>
        {
            if (downloadingModel == spec.Id)
                ModelStatus.Text = $"{spec.Title} · {p:P0}";
        }), token));
    private void DownloadModel(object s, RoutedEventArgs e) => _ = Download("tinyasr", "Загрузка и проверка…", token =>
    {
        TinyAsr.ClearCache();
        return ModelFiles.DownloadAsync(token);
    });
    private Task Download(string model, string status, Func<CancellationToken, Task> download) =>
        ModelBusy ? modelWork : modelWork = Run(model, status, download);
    private async Task Run(string model, string status, Func<CancellationToken, Task> download)
    {
        using var cancel = modelDownload = new CancellationTokenSource();
        downloadingModel = model;
        CancelModelButton.Visibility = Visibility.Visible;
        DownloadButton.IsEnabled = false;
        RenderModelCatalog();
        string result = "Загрузка завершена";
        ModelStatus.Text = status;
        try
        {
            await download(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            result = cancel.IsCancellationRequested ? "Загрузка отменена" : "Загрузка прервана: истекло время ожидания";
        }
        catch (Exception ex)
        {
            DeliveryLog.Write("model:download-failed " + ex.GetType().Name);
            result = Failure.Text(ex);
        }
        finally
        {
            modelDownload = null;
            downloadingModel = null;
            CancelModelButton.Visibility = Visibility.Collapsed;
            DownloadButton.IsEnabled = true;
            RefreshModel();
            ModelStatus.Text = result;
        }
    }
    private void CancelModel(object s, RoutedEventArgs e) => modelDownload?.Cancel();

    private void DeleteModel(object s, RoutedEventArgs e) => RemoveModel(() =>
    {
        TinyAsr.ClearCache();
        File.Delete(ModelFiles.Asr);
        File.Delete(ModelFiles.Vad);
    });
    private void RemoveModel(Action remove)
    {
        if (RefusedNow()
            || ModelBusy
            || MessageBox.Show("Удалить скачанную модель? Её можно скачать повторно.", "SparkSay", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        try
        {
            remove();
        }
        catch (Exception ex)
        {
            ShowMessage("Не удалено. " + Failure.Text(ex));
        }
        RefreshModel();
    }
}
