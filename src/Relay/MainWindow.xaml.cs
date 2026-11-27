using System.ComponentModel;
using System.Globalization;
using System.ServiceProcess;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using WPath = System.IO.Path;

namespace Relay;

public partial class MainWindow : Window
{
    private readonly Preferences prefs;
    private readonly List<Profile> profiles = [];
    private readonly List<(DateTime Time, string Key, string Detail)> log = [];
    private readonly Dictionary<string, Probe?[]> results = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMinutes(2) };
    private readonly DispatcherTimer serviceMonitor = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly Forms.NotifyIcon tray;
    private readonly System.Drawing.Icon trayIcon;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? probing;
    private EngineSession? engine;
    private bool changing, stopping, quitting, updating;
    private enum Page { Home, Advanced, Settings, Telegram }
    private Page page;
    private bool startupCheckDone;
    private bool startsWithWindows;
    private CancellationTokenSource? batch;
    private string? batchFile;
    private int batchIndex;
    private Profile? Selected => profiles.FirstOrDefault(p => p.FileName.Equals(prefs.Profile, StringComparison.OrdinalIgnoreCase));
    private bool Running => engine?.Running == true;
    private static string T(string key) => Appearance.T(key);
    private Brush B(string key) => (Brush)FindResource(key);
    private static readonly Brush Transparent = Brushes.Transparent;

    internal MainWindow(Preferences settings)
    {
        prefs = settings;
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        using var stream = Application.GetResourceStream(new Uri("Relay.ico", UriKind.Relative))!.Stream;
        trayIcon = new System.Drawing.Icon(stream);
        tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "Relay", Visible = true };
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(Restore);
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) Hide(); };
        Closing += OnClosing;
        timer.Tick += async (_, _) => await CheckSitesAsync();
        serviceMonitor.Tick += (_, _) => { if (ReadServiceStatus() != serviceStatus) Refresh(); };
        serviceMonitor.Start();
    }

    internal async Task InitializeAsync(string? warning)
    {
        AddLog("Ready", "Relay " + Paths.Release);
        if (warning != null) AddLog("Error", warning);
        string previous = prefs.Profile;
        try
        {
            Installation.RestoreMissingConfigLists(Paths.Configs);
            Installation.Migrate(prefs, Paths.Configs, Paths.Engine);
            startsWithWindows = Installation.StartsWithWindows();
        }
        catch (Exception ex) { AddLog("Error", ex.Message); }
        if (previous != prefs.Profile) Save();
        LoadProfiles();
        FeedBox.Text = prefs.Feed;
        IntervalSlider.Value = Math.Clamp(prefs.CheckMinutes, 1, 60);
        InitializeTelegram();
        Refresh();
        if (prefs.Wanted && Selected != null) await ChangeEngineAsync(true);
    }

    internal void Restore()
    {
        if (quitting) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }
    private void Save()
    {
        try { prefs.Save(); }
        catch (Exception ex) { AddLog("SaveError", ex.Message); }
    }
    private void LoadProfiles()
    {
        profiles.Clear();
        try
        {
            Directory.CreateDirectory(Paths.Configs);
            var byName = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase);
            foreach (var file in Directory.EnumerateFiles(Paths.Configs, "*.cfg")
                .OrderBy(x => WPath.GetFileName(x) != "General.cfg")
                .ThenBy(x => WPath.GetFileNameWithoutExtension(x), byName))
                try { profiles.Add(Profile.Read(WPath.GetFileName(file))); } catch (Exception ex) { AddLog("Error", ex.Message); }
        }
        catch (Exception ex) { AddLog("Error", ex.Message); }
        if (Selected == null)
        {
            // A missing profile must never silently start a different strategy.
            prefs.Wanted = false;
            prefs.Profile = profiles.FirstOrDefault()?.FileName ?? "";
            Save();
        }
    }

    private void AddLog(string key, string detail = "")
    {
        log.Insert(0, (DateTime.Now, key, detail));
        if (log.Count > 100) log.RemoveAt(100);
        RenderLog();
    }
    private void RenderLog()
    {
        LogRows.Children.Clear();
        foreach (var entry in log)
        {
            var grid = new Grid { Margin = new Thickness(0,5,0,5) };
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(66) });
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(13) });
            grid.ColumnDefinitions.Add(new());
            var time = new TextBlock { Text = entry.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture), FontFamily = new("Arial"), FontSize = 12, Foreground = B("Muted") };
            var dot = new Ellipse { Width = 5, Height = 5, Fill = entry.Key is "Error" or "SaveError" ? Appearance.Brush("#D66862") : B("Accent"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            var line = new TextBlock { Text = T(entry.Key) + (entry.Detail.Length == 0 ? "" : "  ·  " + entry.Detail),
                FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            line.ToolTip = line.Text;
            Grid.SetColumn(dot, 1); Grid.SetColumn(line, 2);
            grid.Children.Add(time); grid.Children.Add(dot); grid.Children.Add(line);
            LogRows.Children.Add(grid);
        }
        if (log.Count == 0) LogRows.Children.Add(new TextBlock { Text = T("Empty"), Foreground = B("Muted"), Margin = new(0,9,0,0) });
    }

    private async Task SelectAsync(Profile p)
    {
        if (changing || quitting || batch != null || Selected == p) return;
        bool restart = Running;
        prefs.Profile = p.FileName;
        AddLog("Picked", p.FileName);
        Save();
        if (restart) await ChangeEngineAsync(true); else Refresh();
    }
    private async Task ChangeEngineAsync(bool enable, bool checkImmediately = true)
    {
        if (changing || quitting || batch != null || Selected == null) return;
        if (enable && !CanRunLocalEngine()) return;
        changing = true;
        stopping = !enable;
        timer.Stop();
        CancelProbes();
        var p = Selected;
        try
        {
            Refresh();
            await ReleaseEngineAsync();
            if (enable)
            {
                var session = new EngineSession();
                engine = session;
                session.Lost += reason =>
                {
                    if (engine != session || quitting) return;
                    CancelProbes();
                    prefs.Wanted = false;
                    engine = null;
                    timer.Stop();
                    session.Dispose();
                    Save();
                    AddLog("Error", reason);
                    Refresh();
                };
                await session.StartAsync(p);
                if (quitting) return;
                prefs.Wanted = true;
                AddLog("Started", p.FileName);
            }
            else { prefs.Wanted = false; AddLog("Ended", p.FileName); }
        }
        catch (Exception ex)
        {
            engine?.Dispose();
            engine = null;
            prefs.Wanted = false;
            if (ex is Win32Exception { NativeErrorCode: 1223 }) AddLog("Cancelled"); else AddLog("Error", ex.Message);
        }
        finally
        {
            changing = false;
            stopping = false;
            if (!quitting) { Save(); Refresh(); }
        }
        ConfigureCheckTimer();
        if (checkImmediately && Running && !quitting && (prefs.EffectiveCheckMode != "CheckOnce" || !startupCheckDone))
        {
            startupCheckDone = true;
            await CheckSitesAsync();
        }
    }

    private void ConfigureCheckTimer()
    {
        timer.Stop();
        if (quitting || batch != null || !Running || prefs.EffectiveCheckMode == "CheckOnce") return;
        timer.Interval = TimeSpan.FromMinutes(prefs.EffectiveCheckMode == "CheckCustom" ? Math.Clamp(prefs.CheckMinutes, 1, 60) : 2);
        timer.Start();
    }
    private async Task ReleaseEngineAsync()
    {
        var session = engine;
        engine = null;
        if (session == null) return;
        try { await session.StopAsync(); }
        finally { session.Dispose(); }
    }
    private void CancelProbes()
    {
        probing?.Cancel();
        probing = null;
    }
    private async Task CheckSitesAsync()
    {
        if (!Running || changing || quitting || batch != null || Selected == null || probing != null) return;
        string file = Selected.FileName;
        using var check = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        probing = check;
        var values = new Probe?[SiteCheck.Sites.Length];
        results[file] = values;
        Refresh();
        try
        {
            await Task.WhenAll(SiteCheck.Sites.Select(async (_, i) =>
            {
                var result = await SiteCheck.RunAsync(i, check.Token);
                if (probing != check) return;
                values[i] = result;
                RenderProfiles();
            }));
            if (probing == check) AddLog("CheckDone", file + " · " + string.Join(" / ", values.Select(v => T(v?.State ?? "Idle"))));
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested) { }
        catch (Exception ex) { if (probing == check) AddLog("Error", ex.Message); }
        finally { if (probing == check) { probing = null; Refresh(); } }
    }

    private void Refresh()
    {
        serviceStatus = ReadServiceStatus();
        string state = changing ? (stopping ? "Stopping" : "Starting") : Running ? "AdvLocalActive" :
            serviceStatus == ServiceControllerStatus.Running ? "AdvServiceActive" :
            ServiceInControl ? "AdvServiceTransition" : serviceStatus != null ? "AdvServiceStopped" : "Stopped";
        PageTitle.Text = page switch { Page.Telegram => "Telegram", Page.Advanced => T("Advanced"), Page.Settings => T("Settings"), _ => T("Home") };
        HomePage.Visibility = page == Page.Home ? Visibility.Visible : Visibility.Collapsed;
        AdvancedPage.Visibility = page == Page.Advanced ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == Page.Settings ? Visibility.Visible : Visibility.Collapsed;
        TelegramPage.Visibility = page == Page.Telegram ? Visibility.Visible : Visibility.Collapsed;
        SelectButton(HomeNav, page == Page.Home);
        SelectButton(AdvancedNav, page == Page.Advanced);
        SelectButton(SettingsNav, page == Page.Settings);
        SelectButton(TelegramNav, page == Page.Telegram);
        RefreshTelegram();
        if (page == Page.Advanced) RefreshAdvanced();
        StatusTitle.Text = T(state);
        HeroDot.Fill = changing || (ServiceInControl && serviceStatus != ServiceControllerStatus.Running) ?
            Appearance.Brush("#F4C578") : Running || serviceStatus == ServiceControllerStatus.Running ? B("Mint") : Appearance.Brush("#A1B6AD");
        ActionLabel.Text = T(changing ? "Pending" : EngineAction);
        ActionGlyph.Text = Running ? "\uE71A" : "\uE768";
        CurrentFile.Text = ServiceInControl && !Running ? T("AdvServiceOwnProfile") : Selected?.FileName ?? T("NoProfiles");
        ToggleEngine.IsEnabled = (Selected != null || ServiceInControl) && !changing && !updating && !advancedBusy && batch == null;
        CheckNow.IsEnabled = Running && !changing && probing == null && batch == null;
        CheckNow.ToolTip = Running ? T("Check") : T("CheckHint");
        ReloadButton.IsEnabled = !changing && !Running && batch == null;
        CheckAllButton.IsEnabled = !ServiceInControl && !changing && !updating && !advancedBusy && profiles.Count > 0 && batch?.IsCancellationRequested != true;
        CheckAllButton.Content = T(batch == null ? "CheckAll" : "CancelBatch");
        BatchProgress.Visibility = batch == null ? Visibility.Collapsed : Visibility.Visible;
        BatchProgress.Text = batch?.IsCancellationRequested == true ? T("BatchStopping") : batchFile == null
            ? T("Starting") : string.Format(CultureInfo.CurrentCulture, T("BatchProgress"), batchIndex, profiles.Count, batchFile);
        ProfileCount.Text = profiles.Count.ToString("00", CultureInfo.InvariantCulture);
        Edition.Text = T(Paths.Installed ? "Installed" : "Portable");
        VersionLabel.Text = "v" + Paths.Release;
        CloseToTrayBox.IsChecked = prefs.CloseToTray;
        StartupButton.Content = T(startsWithWindows ? "StartupDisable" : "StartupEnable");
        IntervalPanel.Visibility = prefs.EffectiveCheckMode == "CheckCustom" ? Visibility.Visible : Visibility.Collapsed;
        IntervalLabel.Text = string.Format(CultureInfo.CurrentCulture, T("CheckMinutes"), Math.Clamp(prefs.CheckMinutes, 1, 60));
        RenderProfiles();
        RenderSettings();
        RenderLog();
        RenderTray(state);
    }

    private void RenderProfiles()
    {
        ProfileRows.Children.Clear();
        foreach (var p in profiles)
        {
            bool selected = p == Selected;
            var row = new Button { Padding = new(13,10,7,10), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = selected ? B("Selection") : Transparent, BorderBrush = Transparent, Margin = new(0,1,0,1),
                IsEnabled = !changing && !quitting && !updating && batch == null };
            var grid = new Grid();
            foreach (int width in new[] { 23, 0, 65, 65, 48 })
                grid.ColumnDefinitions.Add(new() { Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
            var radio = new Grid { Width = 14, Height = 14, HorizontalAlignment = HorizontalAlignment.Left };
            radio.Children.Add(new Ellipse { Stroke = B(selected ? "Accent" : "Muted"), StrokeThickness = 1.3 });
            if (selected) radio.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = B("Accent") });
            grid.Children.Add(radio);
            var caption = new StackPanel();
            caption.Children.Add(new TextBlock { Text = p.FileName, FontSize = 13, FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
            caption.Children.Add(new TextBlock { Text = prefs.Language == "en" ? p.DescriptionEn : p.DescriptionRu, FontSize = 12, Foreground = B("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(caption, 1);
            grid.Children.Add(caption);
            results.TryGetValue(p.FileName, out var history);
            for (int i = 0; i < SiteCheck.Sites.Length; i++)
            {
                var probe = history?[i];
                string state = probe?.State ?? ((selected && probing != null) || p.FileName == batchFile ? "Checking" : "Idle");
                string color = state switch { "Online" => "#37A578", "Slow" or "Checking" or "Limited" => "#CC932B", "Offline" => "#DD6863", _ => "#87968E" };
                var badge = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center };
                badge.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Appearance.Brush(color), VerticalAlignment = VerticalAlignment.Center });
                badge.Children.Add(new TextBlock { Text = state switch { "Online" => "OK", "Slow" or "Limited" => "!", "Offline" => "×", "Checking" => "…", _ => "—" },
                        Foreground = B("Muted"), FontFamily = new("Arial"), FontSize = 12, Margin = new(5,0,0,0) });
                badge.ToolTip = SiteCheck.Sites[i].Name + " · " + T(state) + (probe == null ? "" : $"\n{probe.Detail}\n{T("LastCheck")} · {probe.Time:T}");
                ToolTipService.SetShowOnDisabled(badge, true);
                AutomationProperties.SetName(badge, badge.ToolTip.ToString());
                Grid.SetColumn(badge, 2 + i);
                grid.Children.Add(badge);
            }
            row.Content = grid;
            AutomationProperties.SetName(row, p.FileName + (selected ? " · " + T("Selected") : ""));
            row.Click += async (_, _) => await SelectAsync(p);
            ProfileRows.Children.Add(row);
        }
        if (profiles.Count == 0) ProfileRows.Children.Add(new TextBlock { Text = T("NoProfiles"), Margin = new(12) });
    }

    private void SelectButton(Button b, bool active)
    {
        b.Background = active ? B("Selection") : Transparent;
        b.Foreground = B(active ? "Accent" : "Muted");
    }
    private void RenderSettings()
    {
        void Options(Panel panel, string[] options, string current, Action<string> set, bool appearance = true)
        {
            panel.Children.Clear();
            foreach (string option in options)
            {
                string title = option switch { "ru" => "Русский", "en" => "English", _ => T(option) };
                var b = new Button { Content = title, FontSize = 13, Margin = new(0,3,6,3), Padding = new(12,5,12,5) };
                SelectButton(b, option == current);
                b.BorderBrush = B(option == current ? "Accent" : "Line");
                b.Click += (_, _) => { set(option); if (appearance) Appearance.Apply(prefs); Save(); UpdateStatus.Text = ""; Refresh(); };
                panel.Children.Add(b);
            }
        }
        Options(Languages, ["ru","en"], prefs.Language, v => prefs.Language = v);
        Options(ColorModes, ["Dark","Light"], prefs.ColorMode == "Light" ? "Light" : "Dark", v => prefs.ColorMode = v);
        Options(AccentColors, ["Blue","Green","Purple","Orange"],
            prefs.AccentColor is "Green" or "Purple" or "Orange" ? prefs.AccentColor : "Blue", v => prefs.AccentColor = v);
        Options(CheckModes, ["CheckDefault","CheckOnce","CheckCustom"], prefs.EffectiveCheckMode,
            mode => { prefs.CheckMode = mode; ConfigureCheckTimer(); }, appearance: false);
    }
    private void RenderTray(string state)
    {
        string profile = ServiceInControl && !Running ? T("AdvServiceOwnProfile") : Selected?.FileName ?? "—";
        string text = $"Relay · {T(state)}\n{profile}";
        tray.Text = text[..Math.Min(text.Length, 63)];
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(T(state) + " · " + profile).Enabled = false;
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(T("Show"), null, (_, _) => Dispatcher.BeginInvoke(Restore));
        var toggle = menu.Items.Add(T(EngineAction), null, (_, _) => Dispatcher.BeginInvoke(async () => await ToggleLocalOrManageServiceAsync()));
        toggle.Enabled = !changing && !updating && !advancedBusy && batch == null && (Selected != null || ServiceInControl);
        menu.Items.Add(T("Quit"), null, (_, _) => Dispatcher.BeginInvoke(async () => await QuitAsync()));
        var old = tray.ContextMenuStrip;
        tray.ContextMenuStrip = menu;
        old?.Dispose();
    }

    private void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void HomeClick(object sender, RoutedEventArgs e) { page = Page.Home; Refresh(); }
    private void SettingsClick(object sender, RoutedEventArgs e) { page = Page.Settings; Refresh(); }
    private void TelegramClick(object sender, RoutedEventArgs e) { page = Page.Telegram; Refresh(); }
    private string EngineAction => Running ? "AdvStopLocalAction" : ServiceInControl ? "AdvManageService" : "AdvStartLocal";
    private async void ToggleClick(object sender, RoutedEventArgs e) => await ToggleLocalOrManageServiceAsync();

    private async Task ToggleLocalOrManageServiceAsync()
    {
        serviceStatus = ReadServiceStatus();
        if (ServiceInControl && !Running)
        {
            page = Page.Advanced;
            Restore();
            Refresh();
        }
        else await ChangeEngineAsync(!Running);
    }
    private async void CheckClick(object sender, RoutedEventArgs e) => await CheckSitesAsync();
    private async void CheckAllClick(object sender, RoutedEventArgs e)
    {
        if (batch != null)
        {
            batch.Cancel();
            Refresh();
            return;
        }
        if (changing || updating || quitting || profiles.Count == 0 || !CanRunLocalEngine()) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        batch = request;
        batchIndex = 0;
        bool restore = false;
        CancelProbes();
        ConfigureCheckTimer();
        Refresh();
        try
        {
            string[] files = profiles.Select(p => p.FileName).ToArray();
            await ProfileBatch.RunAsync(files, async () =>
            {
                restore = Running;
                if (restore) await ReleaseEngineAsync();
                Refresh();
            }, item =>
            {
                if (quitting) return;
                if (item.Error == null && item.Probes == null)
                {
                    batchIndex++;
                    batchFile = item.File;
                    results[item.File] = new Probe?[SiteCheck.Sites.Length];
                }
                else
                {
                    results[item.File] = item.Probes ?? SiteCheck.Sites.Select(_ => new Probe("Offline", item.Error!, DateTime.Now)).ToArray();
                    if (item.Error != null) AddLog("Error", item.File + " · " + item.Error);
                }
                Refresh();
            }, request.Token);
            if (!quitting) AddLog("BatchDone", batchIndex.ToString(CultureInfo.CurrentCulture));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { if (!quitting) AddLog("BatchCancelled"); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { if (!quitting) AddLog("BatchCancelled"); }
        catch (Exception ex) { if (!quitting) AddLog("Error", ex.Message); }
        finally
        {
            batch = null;
            batchFile = null;
            if (!quitting)
            {
                Refresh();
                if (restore) await ChangeEngineAsync(true, checkImmediately: false);
                else ConfigureCheckTimer();
            }
        }
    }
    private void ClearClick(object sender, RoutedEventArgs e) { log.Clear(); RenderLog(); }
    private void ReloadClick(object sender, RoutedEventArgs e) { LoadProfiles(); results.Clear(); Refresh(); }
    private void FolderClick(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(Paths.Configs); Process.Start(new ProcessStartInfo(Paths.Configs) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Relay"); }
    }
    private void PreferenceClick(object sender, RoutedEventArgs e)
    {
        prefs.CloseToTray = CloseToTrayBox.IsChecked == true;
        Save();
    }
    private void StartupClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Installation.SetStartup(!startsWithWindows);
            startsWithWindows = Installation.StartsWithWindows();
            Refresh();
        }
        catch (Exception ex) { AddLog("Error", ex.Message); MessageBox.Show(this, ex.Message, "Relay"); }
    }
    private void IntervalChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IntervalLabel == null || prefs.CheckMinutes == (int)e.NewValue) return;
        prefs.CheckMinutes = (int)e.NewValue;
        IntervalLabel.Text = string.Format(CultureInfo.CurrentCulture, T("CheckMinutes"), prefs.CheckMinutes);
        ConfigureCheckTimer();
        Save();
    }
    private void FeedChanged(object sender, RoutedEventArgs e)
    {
        prefs.Feed = FeedBox.Text.Trim();
        Save();
    }
    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Release manifest (release.json)|*.json", FileName = "release.json" };
        if (dialog.ShowDialog(this) == true) { FeedBox.Text = dialog.FileName; FeedChanged(sender, e); }
    }
    private async void UpdateClick(object sender, RoutedEventArgs e)
    {
        if (updating || changing || advancedBusy || batch != null) return;
        FeedChanged(sender, e);
        string feed = prefs.Feed;
        if (string.IsNullOrWhiteSpace(feed)) { UpdateStatus.Text = T("ChooseFeed"); FeedBox.Focus(); return; }
        updating = true;
        UpdateButton.IsEnabled = false;
        Refresh();
        try
        {
            UpdateStatus.Text = T("Searching");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            deadline.CancelAfter(TimeSpan.FromMinutes(8));
            var release = await Updates.CheckAsync(feed, deadline.Token);
            if (Version.Parse(release.Version) <= Paths.Version) { UpdateStatus.Text = T("Latest") + " · " + Paths.Release; return; }
            UpdateStatus.Text = "v" + release.Version;
            if (MessageBox.Show(this, string.Format(CultureInfo.CurrentCulture, T("Available"), release.Version), "Relay", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            UpdateStatus.Text = T("Downloading");
            var installer = await Updates.PrepareAsync(feed, release, deadline.Token);
            Process.Start(installer)?.Dispose();
            await QuitAsync();
        }
        catch (Exception ex) { if (!quitting) { UpdateStatus.Text = ex.Message; AddLog("Error", ex.Message); } }
        finally { updating = false; if (!quitting) { UpdateButton.IsEnabled = true; Refresh(); } }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (quitting) return;
        e.Cancel = true;
        if (prefs.CloseToTray) Hide(); else Dispatcher.BeginInvoke(async () => await QuitAsync());
    }
    internal void EndSession()
    {
        if (quitting) return;
        quitting = true;
        timer.Stop();
        lifetime.Cancel();
        engine?.Dispose();
        _ = ReleaseTelegramAsync();
        Save();
        DisposeTray();
    }
    private void DisposeTray()
    {
        serviceMonitor.Stop();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        trayIcon.Dispose();
    }
    private async Task QuitAsync()
    {
        if (quitting) return;
        quitting = true;
        timer.Stop();
        prefs.Feed = FeedBox.Text.Trim();
        Save();
        lifetime.Cancel();
        try { await Task.WhenAll(ReleaseEngineAsync(), ReleaseTelegramAsync()); }
        catch (Exception ex) { AddLog("Error", ex.Message); }
        DisposeTray();
        Application.Current.Shutdown();
    }
}
