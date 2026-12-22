using System.IO;
using System.Windows;
using System.Diagnostics;
namespace SparkSay;

// Looking for a newer version and installing it.
public partial class MainWindow
{
    private bool updateBusy;
    private UpdateService? offeredBy;
    private CheckedUpdate? offered;
    private string dismissedVersion = "";
    private readonly System.Windows.Threading.DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(24) };

    // The button in the settings: look now and say what was found.
    private async void CheckUpdates(object s, RoutedEventArgs e)
    {
        if (updateBusy)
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
            // Unpacking and checking thousands of files must not freeze the window.
            var exe = await Task.Run(() => UpdateInstall.StageAsync(service, next, file, CancellationToken.None));
            // The restart waits until nothing would be lost by it.
            while (Dictating || ModelBusy)
            {
                UpdateBannerNote.Text = Dictating
                    ? "Обновление готово. SparkSay перезапустится после диктовки."
                    : "Обновление готово. SparkSay перезапустится после загрузки модели.";
                await WhenIdle();
                await modelWork;
            }
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            start.ArgumentList.Add("--wait-old");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(start);
            await Exit();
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
