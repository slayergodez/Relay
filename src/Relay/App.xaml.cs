using System.Windows;

namespace Relay;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? activate;
    private RegisteredWaitHandle? listener;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--engine-service"])
        {
            EngineService.RunHost();
            Shutdown();
            return;
        }
        if (e.Args is ["--manage-engine-service", string operation, string profile])
        {
            try { await Task.Run(() => EngineService.Manage(operation, profile)); Shutdown(); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Relay", MessageBoxButton.OK, MessageBoxImage.Error); Shutdown(1); }
            return;
        }
        if (e.Args is ["--check-profiles", string pipe])
        {
            int exit = 0;
            try { await ProfileBatch.ServeAsync(pipe); }
            catch { exit = 1; }
            Shutdown(exit);
            return;
        }
        if (e.Args is ["--apply-portable", _, _, _] or ["--apply-setup", _, _, _, _])
        {
            try { await Updates.ApplyAsync(e.Args[1], e.Args[2], e.Args[3], e.Args.ElementAtOrDefault(4)); Shutdown(); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Relay Update", MessageBoxButton.OK, MessageBoxImage.Error); Shutdown(1); }
            return;
        }
        instance = new Mutex(true, @"Local\RelayDesktop.UI", out bool first);
        activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\RelayDesktop.Show");
        bool quiet = e.Args is ["--startup"];
        if (!first)
        {
            if (!quiet) activate.Set();
            Shutdown();
            return;
        }
        var settings = Preferences.Load(out string? warning);
        Appearance.Apply(settings);
        var window = new MainWindow(settings);
        MainWindow = window;
        listener = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => Dispatcher.BeginInvoke(window.Restore), null, -1, false);
        if (!quiet) window.Show();
        _ = Updates.CleanCompletedAsync();
        await window.InitializeAsync(warning);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (MainWindow is MainWindow window) window.EndSession();
        base.OnSessionEnding(e);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        listener?.Unregister(null);
        activate?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
