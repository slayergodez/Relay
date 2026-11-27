using System.Net;
using System.Net.Http;
using System.Text;

namespace Relay;

internal static class AdvancedTools
{
    private const string NoIps = "203.0.113.113/32\n";
    private const string AllIps = "";
    private static readonly string Lists = Path.Combine(Paths.Configs, "lists");
    private static readonly string ActiveIps = Path.Combine(Lists, "ipset-all.txt");
    private static readonly string DownloadedIps = Path.Combine(Lists, "ipset-full.txt");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 4 * 1024 * 1024 };

    public static int IpSetMode()
    {
        if (!File.Exists(ActiveIps)) return 0;
        return File.ReadAllText(ActiveIps).Trim() switch { "203.0.113.113/32" => 0, "" => 2, _ => 1 };
    }

    public static void SetIpSetMode(int mode)
    {
        int current = IpSetMode();
        if (mode == current) return;
        Directory.CreateDirectory(Lists);
        if (current == 1) AtomicText(DownloadedIps, File.ReadAllText(ActiveIps));
        string value = mode switch
        {
            0 => NoIps,
            1 => File.ReadAllText(File.Exists(DownloadedIps) ? DownloadedIps : Path.Combine(Paths.Engine, "ipset-all.txt.backup")),
            2 => AllIps,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        AtomicText(ActiveIps, value);
    }

    public static async Task UpdateIpSetAsync(CancellationToken token)
    {
        const string address = "https://raw.githubusercontent.com/Flowseal/zapret-discord-youtube/main/.service/ipset-service.txt";
        var list = await Http.GetStringAsync(address, token);
        var lines = list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2 || lines.Any(line => !IPNetwork.TryParse(line, out _) && !IPAddress.TryParse(line, out _)))
            throw new InvalidDataException("Unexpected IP network list");
        Directory.CreateDirectory(Lists);
        AtomicText(DownloadedIps, list);
        if (IpSetMode() == 1) AtomicText(ActiveIps, list);
    }

    internal static void AtomicText(string path, string text)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew))
            using (var writer = new StreamWriter(file, new UTF8Encoding(false))) writer.Write(text);
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static int ClearCache(bool steam)
    {
        if (IsRunning(steam ? "steam" : "Discord") || (steam && IsRunning("steamwebhelper")))
            throw new IOException(steam ? "Exit Steam before clearing its web cache." : "Exit Discord before clearing its cache.");
        string root = Path.Combine(Environment.GetFolderPath(steam ? Environment.SpecialFolder.LocalApplicationData :
            Environment.SpecialFolder.ApplicationData), steam ? "Steam" : "discord");
        string[] relative = steam ? [Path.Combine("htmlcache", "Cache"), Path.Combine("htmlcache", "Code Cache"), Path.Combine("htmlcache", "GPUCache")] :
            ["Cache", "Code Cache", "GPUCache"];
        int removed = 0;
        foreach (string path in relative.Select(item => Path.Combine(root, item)))
        {
            if (!Directory.Exists(path)) continue;
            RequireOrdinaryPath(path);
            RequireOrdinaryTree(path);
            Directory.Delete(path, recursive: true);
            removed++;
        }
        return removed;
    }

    internal static void RequireOrdinaryPath(string path)
    {
        for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Unexpected redirected directory: " + directory.FullName);
    }

    internal static void RequireOrdinaryTree(string path)
    {
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Unexpected redirected entry: " + entry.FullName);
            if (entry is DirectoryInfo child) RequireOrdinaryTree(child.FullName);
        }
    }

    public static bool IsRunning(string name)
    {
        var processes = Process.GetProcessesByName(name);
        try { return processes.Any(process => !process.HasExited); }
        finally { foreach (var process in processes) process.Dispose(); }
    }
}
