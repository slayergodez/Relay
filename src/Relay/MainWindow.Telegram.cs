using System.ComponentModel;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace Relay;

public partial class MainWindow
{
    private TelegramProxy? telegram;
    private TelegramStats telegramStats = new(0, 0, 0, 0, null);
    private readonly DispatcherTimer telegramTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool telegramChanging;
    private bool TelegramRunning => telegram?.Running == true;

    private void InitializeTelegram()
    {
        if (!TelegramProxy.IsValidSecret(prefs.TelegramSecret))
        {
            prefs.TelegramSecret = TelegramProxy.NewSecret();
            Save();
        }
        if (prefs.TelegramPort is < 1 or > 65535) prefs.TelegramPort = 1443;
        TelegramPort.Text = prefs.TelegramPort.ToString(CultureInfo.InvariantCulture);
        TelegramFallback.IsChecked = prefs.TelegramTcpFallback;
        telegramTimer.Tick += (_, _) => { if (page == Page.Telegram) RefreshTelegram(); };
        if (startsWithWindows) StartTelegram();
    }

    private bool ReadTelegramPort()
    {
        if (!int.TryParse(TelegramPort.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
        {
            TelegramFeedback.Text = T("TgInvalidPort");
            return false;
        }
        if (prefs.TelegramPort != port) { prefs.TelegramPort = port; Save(); }
        return true;
    }

    private void StartTelegram()
    {
        try
        {
            telegram = TelegramProxy.Start(prefs.TelegramPort, prefs.TelegramSecret, prefs.TelegramTcpFallback);
            TelegramFeedback.Text = "";
            telegramTimer.Start();
        }
        catch (SocketException ex)
        {
            string message = ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied
                ? T("TgPortBusy") : ex.Message;
            TelegramFeedback.Text = message;
            AddLog("Error", "Telegram · " + message);
        }
    }

    private async Task ReleaseTelegramAsync()
    {
        telegramTimer.Stop();
        var proxy = telegram;
        telegram = null;
        if (proxy == null) return;
        await proxy.DisposeAsync();
        telegramStats = proxy.Stats;
    }

    private void RefreshTelegram()
    {
        bool running = TelegramRunning;
        TelegramStatus.Text = T(telegramChanging ? "Pending" : running ? "Running" : "Stopped");
        TelegramStatus.Foreground = B(running ? "Accent" : "Ink");
        TelegramAddress.Text = $"127.0.0.1:{prefs.TelegramPort}";
        TelegramToggle.Content = T(running ? "TgStop" : "TgStart");
        TelegramToggle.IsEnabled = !telegramChanging && !quitting;
        TelegramPort.IsEnabled = TelegramFallback.IsEnabled = TelegramRotate.IsEnabled = !running && !telegramChanging;
        TelegramOpen.IsEnabled = TelegramCopy.IsEnabled = running && !telegramChanging;
        TelegramKey.Text = "dd" + prefs.TelegramSecret;
        var stats = telegram?.Stats ?? telegramStats;
        TelegramActive.Text = stats.Active.ToString(CultureInfo.CurrentCulture);
        TelegramWs.Text = stats.WebSocket.ToString(CultureInfo.CurrentCulture);
        TelegramTcp.Text = stats.Tcp.ToString(CultureInfo.CurrentCulture);
        TelegramErrors.Text = stats.Failed.ToString(CultureInfo.CurrentCulture);
        TelegramRouteError.Text = stats.LastError ?? "";
        TelegramRouteError.Visibility = stats.LastError == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void TelegramToggleClick(object sender, RoutedEventArgs e)
    {
        if (telegramChanging || quitting) return;
        bool stop = TelegramRunning;
        if (!stop && !ReadTelegramPort()) return;
        telegramChanging = true;
        RefreshTelegram();
        try
        {
            await ReleaseTelegramAsync();
            if (!stop && !quitting) StartTelegram();
        }
        catch (Exception ex) { TelegramFeedback.Text = ex.Message; AddLog("Error", ex.Message); }
        finally { telegramChanging = false; if (!quitting) RefreshTelegram(); }
    }

    private void TelegramPortChanged(object sender, RoutedEventArgs e)
    {
        if (!TelegramRunning && ReadTelegramPort()) { TelegramFeedback.Text = ""; RefreshTelegram(); }
    }

    private void TelegramPreferenceClick(object sender, RoutedEventArgs e)
    {
        prefs.TelegramTcpFallback = TelegramFallback.IsChecked == true;
        Save();
    }

    private void TelegramRotateClick(object sender, RoutedEventArgs e)
    {
        if (TelegramRunning || telegramChanging) return;
        if (MessageBox.Show(this, T("TgConfirmKey"), "Telegram", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        prefs.TelegramSecret = TelegramProxy.NewSecret();
        Save();
        RefreshTelegram();
    }

    private void TelegramCopyClick(object sender, RoutedEventArgs e)
    {
        if (!TelegramRunning) return;
        try
        {
            Clipboard.SetText(TelegramProxy.Link(prefs.TelegramPort, prefs.TelegramSecret));
            TelegramFeedback.Text = T("TgCopied");
        }
        catch (ExternalException) { TelegramFeedback.Text = T("TgClipboardError"); }
    }

    private void TelegramOpenClick(object sender, RoutedEventArgs e)
    {
        if (!TelegramRunning) return;
        try { Process.Start(new ProcessStartInfo(TelegramProxy.Link(prefs.TelegramPort, prefs.TelegramSecret)) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) { TelegramFeedback.Text = T("TgOpenError"); }
    }
}
