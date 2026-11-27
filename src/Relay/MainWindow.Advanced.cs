using System.ComponentModel;
using System.Globalization;
using System.ServiceProcess;
using System.Windows;
using System.Windows.Controls;

namespace Relay;

public partial class MainWindow
{
    private bool advancedBusy;
    private ServiceControllerStatus? serviceStatus;
    private bool ServiceInControl => serviceStatus is not (null or ServiceControllerStatus.Stopped);

    private static ServiceControllerStatus? ReadServiceStatus()
    {
        try { return EngineService.Status(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return null; }
    }

    private void AdvancedClick(object sender, RoutedEventArgs e) { page = Page.Advanced; Refresh(); }
    private void AdvancedRefreshClick(object sender, RoutedEventArgs e) => Refresh();

    private bool CanRunLocalEngine()
    {
        if (advancedBusy) return false;
        try
        {
            if (EngineService.Status() is null or ServiceControllerStatus.Stopped) return true;
            AddLog("Error", T("AdvServiceRunning"));
        }
        catch (Exception ex) { AddLog("Error", ex.Message); }
        return false;
    }

    private void RefreshAdvanced()
    {
        ServiceControllerStatus? status = null;
        bool serviceAccessible = true;
        try
        {
            status = EngineService.Status();
            ServiceInfo.Text = status switch
            {
                null => T("AdvNotInstalled"),
                ServiceControllerStatus.Running => T("Running"),
                ServiceControllerStatus.Stopped => T("Stopped"),
                _ => status.ToString()
            };
        }
        catch (Exception ex) { serviceAccessible = false; ServiceInfo.Text = ex.Message; }

        bool idle = !advancedBusy && !changing && !updating && batch == null;
        ServiceInstall.IsEnabled = idle && serviceAccessible && !Running && status == null && Selected != null;
        ServiceStart.IsEnabled = idle && serviceAccessible && !Running && status == ServiceControllerStatus.Stopped;
        ServiceStop.IsEnabled = idle && serviceAccessible && status == ServiceControllerStatus.Running;
        ServiceRemove.IsEnabled = idle && serviceAccessible && status != null;
        var rules = Selected?.Flowseal;
        GameFilter.IsChecked = rules?.GameEnabled == true;
        GameFilter.IsEnabled = idle && !Running && rules != null;
        GameFilterInfo.Text = rules == null ? T("AdvSelectFlowseal") :
            $"{Selected!.FileName} · TCP {rules.GameTcp} · UDP {rules.GameUdp}" + (Running ? $" · {T("AdvStopLocal")}" : "");
        int mode;
        try
        {
            mode = AdvancedTools.IpSetMode();
            IpSetInfo.Text = T(mode switch { 0 => "AdvIpNone", 1 => "AdvIpLoaded", _ => "AdvIpAny" });
            if (Running) IpSetInfo.Text += $" · {T("AdvStopLocal")}";
        }
        catch (Exception ex) { mode = -1; IpSetInfo.Text = ex.Message; }
        IpNone.IsEnabled = idle && !Running && mode >= 0 && mode != 0;
        IpLoaded.IsEnabled = idle && !Running && mode >= 0 && mode != 1;
        IpAny.IsEnabled = idle && !Running && mode >= 0 && mode != 2;
        IpUpdate.IsEnabled = idle && !Running && mode >= 0;
        DiagnosticsRun.IsEnabled = DiscordCache.IsEnabled = SteamCache.IsEnabled = idle;
    }

    private async void ServiceClick(object sender, RoutedEventArgs e)
    {
        var operation = (string)((Button)sender).Tag;
        string file = Selected?.FileName ?? "";
        await RunAdvancedAsync(async () =>
        {
            await EngineService.RunElevatedAsync(operation, file);
            if (operation is "install" or "start") { prefs.Wanted = false; Save(); }
            return T("AdvDone");
        });
    }

    private async void GameFilterClick(object sender, RoutedEventArgs e)
    {
        string? file = Selected?.FileName;
        bool enabled = GameFilter.IsChecked == true;
        if (file == null) return;
        await RunAdvancedAsync(() =>
        {
            var profile = Profile.Read(file);
            var rules = profile.Flowseal ?? throw new InvalidDataException(file);
            rules.SetGameEnabled(enabled);
            rules.Validate(file);
            AdvancedTools.AtomicText(Path.Combine(Paths.Configs, file), JsonSerializer.Serialize(profile, Paths.Json));
            LoadProfiles();
            return Task.FromResult(T("AdvDone"));
        });
    }

    private async void IpSetClick(object sender, RoutedEventArgs e)
    {
        int mode = int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        await RunAdvancedAsync(() =>
        {
            AdvancedTools.SetIpSetMode(mode);
            return Task.FromResult(T("AdvDone"));
        });
    }

    private async void IpUpdateClick(object sender, RoutedEventArgs e) => await RunAdvancedAsync(async () =>
    {
        await AdvancedTools.UpdateIpSetAsync(lifetime.Token);
        return T("AdvDone");
    });

    private async void DiagnosticsClick(object sender, RoutedEventArgs e) => await RunAdvancedAsync(async () =>
    {
        var lines = new List<string>();
        try { await Task.Run(() => EngineSession.VerifyEngine(), lifetime.Token); lines.Add(T("AdvFilesOk")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            lines.Add($"{T("Error")} · {ex.Message}");
        }
        lines.Add($"{T("AdvService")} · {ServiceInfo.Text}");
        try
        {
            var drivers = ServiceController.GetDevices();
            try
            {
                var divert = drivers.Where(driver => driver.ServiceName.StartsWith("WinDivert", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (divert.Length == 0) lines.Add(T("AdvDriverMissing"));
                else lines.AddRange(divert.Select(driver => $"{driver.ServiceName} · {driver.Status}"));
            }
            finally { foreach (var driver in drivers) driver.Dispose(); }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            lines.Add($"WinDivert · {ex.Message}");
        }
        lines.Add(AdvancedTools.IsRunning("winws") ? T("AdvWinwsRunning") : T("AdvWinwsClear"));
        var checks = await Task.WhenAll(SiteCheck.Sites.Select((site, index) => SiteCheck.RunAsync(index, lifetime.Token)));
        lines.AddRange(checks.Select((result, index) => $"{SiteCheck.Sites[index].Name} · {T(result.State)} · {result.Detail}"));
        return string.Join(Environment.NewLine, lines);
    });

    private async void ClearCacheClick(object sender, RoutedEventArgs e)
    {
        bool steam = (string)((Button)sender).Tag == "steam";
        string app = steam ? "Steam" : "Discord";
        if (MessageBox.Show(this, string.Format(CultureInfo.CurrentCulture, T("AdvCacheConfirm"), app), app, MessageBoxButton.YesNo,
            MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await RunAdvancedAsync(async () =>
        {
            int removed = await Task.Run(() => AdvancedTools.ClearCache(steam));
            return string.Format(CultureInfo.CurrentCulture, T(removed == 0 ? "AdvCacheEmpty" : "AdvCacheDone"), app);
        });
    }

    private async Task RunAdvancedAsync(Func<Task<string>> run)
    {
        if (advancedBusy || changing || updating || batch != null || quitting) return;
        advancedBusy = true;
        AdvancedResult.Text = T("Pending");
        Refresh();
        try { AdvancedResult.Text = await run(); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { AdvancedResult.Text = T("Cancelled"); }
        catch (Exception ex) { AdvancedResult.Text = ex.Message; }
        finally { advancedBusy = false; if (!quitting) Refresh(); }
    }
}
