using System.ComponentModel;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;

namespace Relay;

internal sealed class EngineService : ServiceBase
{
    private const string Name = "RelayDesktopEngine";
    private const string Snapshot = "Service.cfg";
    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RelayDesktopEngine");
    private static string ServiceExe => Path.Combine(Root, "Relay.exe");
    private static string SnapshotMarker => Path.Combine(Root, ".relay-service");
    private static string ImagePath => $"\"{ServiceExe}\" --engine-service";
    private static readonly TimeSpan ControlTimeout = TimeSpan.FromSeconds(45);
    private static readonly bool IsServicePayload = typeof(EngineService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Any(attribute => attribute.Key == "ServicePayload" && bool.TryParse(attribute.Value, out bool enabled) && enabled);
    private EngineSession? session;

    private EngineService() { ServiceName = Name; CanShutdown = true; AutoLog = false; }

    public static void RunHost()
    {
        if (!string.Equals(Environment.ProcessPath, ServiceExe, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Invalid Relay service location");
        using var service = new EngineService();
        Run(service);
    }

    protected override void OnStart(string[] args)
    {
        RequestAdditionalTime(35000);
        session = new EngineSession();
        session.Lost += _ => ThreadPool.QueueUserWorkItem(_ => Stop());
        try { session.StartAsync(Profile.Read(Snapshot), elevate: false).GetAwaiter().GetResult(); }
        catch { session.Dispose(); session = null; throw; }
    }

    protected override void OnStop()
    {
        try { session?.StopAsync().GetAwaiter().GetResult(); }
        finally { session?.Dispose(); session = null; }
    }

    protected override void OnShutdown() => OnStop();

    internal static ServiceControllerStatus? Status()
    {
        using var service = new ServiceController(Name);
        try { return service.Status; }
        catch (InvalidOperationException ex) when (ex.InnerException is Win32Exception { NativeErrorCode: 1060 }) { return null; }
    }

    internal static async Task RunElevatedAsync(string operation, string profile)
    {
        if (!IsServicePayload) throw new IOException("Use a published Relay build to manage the service.");
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        foreach (string arg in new[] { "--manage-engine-service", operation, profile }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Could not start service management");
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new IOException("Relay service operation failed.");
    }

    internal static void Manage(string operation, string profile)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("Administrator rights are required.");
        using var gate = new Mutex(false, @"Global\RelayDesktop.ServiceControl");
        try { if (!gate.WaitOne(ControlTimeout)) throw new IOException("Relay service is busy."); }
        catch (AbandonedMutexException) { }
        try
        {
            if (operation == "install") { Install(profile); return; }
            if (Status() == null) return;
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{Name}");
            if (!string.Equals(key?.GetValue("ImagePath") as string, ImagePath, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Unexpected Relay service registration.");
            if (operation == "start") Start();
            else if (operation is "stop" or "remove")
            {
                StopService();
                if (operation == "remove") { Sc("delete", Name); RemoveSnapshot(); }
            }
            else throw new ArgumentException("Unknown service operation.");
        }
        finally { gate.ReleaseMutex(); }
    }

    private static void Install(string profile)
    {
        if (Status() != null) throw new IOException("Remove the existing Relay service first.");
        if (!IsServicePayload) throw new IOException("Use a published Relay build.");
        var selected = Profile.Read(profile);
        EngineSession.VerifyEngine();
        AdvancedTools.RequireOrdinaryPath(Root);
        if (Directory.Exists(Root)) RemoveSnapshot();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        foreach (var (sid, access) in new[] { (WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl),
                     (WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl),
                     (WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute) })
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), access,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(Root).Create(security);
        bool registered = false;
        try
        {
            File.WriteAllText(SnapshotMarker, Name);
            File.Copy(Environment.ProcessPath!, ServiceExe);
            string engine = Path.Combine(Root, "engine");
            Directory.CreateDirectory(engine);
            foreach (var (_, name) in EngineSession.ReadManifest())
                File.Copy(Path.Combine(Paths.Engine, name), Path.Combine(engine, name));
            EngineSession.VerifyEngine(engine);
            string configs = Path.Combine(Root, "configs");
            Installation.RestoreMissingConfigLists(configs);
            foreach (string name in new[] { "ipset-all.txt", "ipset-exclude-user.txt", "list-exclude-user.txt", "list-general-user.txt" })
            {
                string source = Path.Combine(Paths.Configs, "lists", name);
                if (File.Exists(source))
                {
                    using var input = File.OpenRead(source);
                    if (input.Length > 4 * 1024 * 1024) throw new IOException("Config list exceeds 4 MiB.");
                    using var output = File.Create(Path.Combine(configs, "lists", name));
                    input.CopyTo(output);
                }
            }
            File.WriteAllText(Path.Combine(configs, Snapshot), JsonSerializer.Serialize(selected, Paths.Json));
            Sc("create", Name, "binPath=", ImagePath, "start=", "demand", "DisplayName=", "Relay Engine");
            registered = true;
            using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{Name}", writable: true)
                ?? throw new IOException("Relay service registration is unavailable."))
                key.SetValue("Environment", new[] { $"DOTNET_BUNDLE_EXTRACT_BASE_DIR={Path.Combine(Root, "runtime")}" },
                    Microsoft.Win32.RegistryValueKind.MultiString);
            Start();
            Sc("config", Name, "start=", "auto");
        }
        catch
        {
            if (registered) { StopService(); Sc("delete", Name); }
            RemoveSnapshot();
            throw;
        }
    }

    private static void RemoveSnapshot()
    {
        if (!Directory.Exists(Root)) return;
        AdvancedTools.RequireOrdinaryPath(Root);
        AdvancedTools.RequireOrdinaryTree(Root);
        if (!File.Exists(SnapshotMarker) || File.ReadAllText(SnapshotMarker) != Name)
            throw new IOException("The service folder is not a Relay snapshot.");
        Directory.Delete(Root, recursive: true);
    }

    private static void Start()
    {
        using var service = new ServiceController(Name);
        if (service.Status == ServiceControllerStatus.Stopped) service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, ControlTimeout);
    }

    private static void StopService()
    {
        using var service = new ServiceController(Name);
        if (service.Status == ServiceControllerStatus.StartPending)
            service.WaitForStatus(ServiceControllerStatus.Running, ControlTimeout);
        if (service.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)) service.Stop();
        service.WaitForStatus(ServiceControllerStatus.Stopped, ControlTimeout);
    }

    private static void Sc(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Could not open Service Control Manager.");
        process.WaitForExit();
        if (process.ExitCode != 0) throw new Win32Exception(process.ExitCode);
    }
}
