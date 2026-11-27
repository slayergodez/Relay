using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace Relay;

internal sealed record Package(string File, string Sha256);
internal sealed record ReleaseInfo(string Version, Package Portable, Package Setup);

internal static class Updates
{
    private const long MaxPackage = 240L * 1024 * 1024;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(8) };
    private static readonly string Cache = Path.Combine(Path.GetTempPath(), "RelayDesktop-updates");

    private static Uri Source(string source)
    {
        if (Path.IsPathFullyQualified(source)) return new Uri(Path.GetFullPath(source));
        if (Uri.TryCreate(source, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps) return url;
        throw new InvalidDataException(Appearance.T("FeedHint"));
    }

    private static async Task CopyAsync(Uri uri, Stream destination, long maximum, CancellationToken token)
    {
        using var response = uri.IsFile ? null : await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
        response?.EnsureSuccessStatusCode();
        using var input = uri.IsFile ? File.OpenRead(uri.LocalPath) : await response!.Content.ReadAsStreamAsync(token);
        byte[] buffer = new byte[81920];
        long count = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, token)) > 0)
        {
            count += read;
            if (count > maximum) throw new InvalidDataException("Package exceeds size limit");
            await destination.WriteAsync(buffer.AsMemory(0, read), token);
        }
    }

    public static async Task<ReleaseInfo> CheckAsync(string feed, CancellationToken token)
    {
        using var data = new MemoryStream();
        await CopyAsync(Source(feed), data, 65536, token);
        data.Position = 0;
        var release = JsonSerializer.Deserialize<ReleaseInfo>(data, Paths.Json);
        if (release == null || !Version.TryParse(release.Version, out var version) || version.Build < 0)
            throw new InvalidDataException("Invalid release.json");
        Validate(release.Portable, ".zip");
        Validate(release.Setup, ".msi");
        return release;
    }

    private static void Validate(Package? pkg, string ext)
    {
        if (pkg == null || string.IsNullOrEmpty(pkg.File) || !System.Text.RegularExpressions.Regex.IsMatch(pkg.File, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z") ||
            !pkg.File.EndsWith(ext, StringComparison.OrdinalIgnoreCase) || pkg.Sha256?.Length != 64 || !pkg.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Invalid package in release.json");
    }

    public static async Task<ProcessStartInfo> PrepareAsync(string feed, ReleaseInfo release, CancellationToken token)
    {
        var package = Paths.Installed ? release.Setup : release.Portable;
        string stage = Directory.CreateDirectory(Path.Combine(Cache, Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string download = Path.Combine(stage, package.File);
            using (var output = new FileStream(download, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                var manifest = Source(feed);
                var asset = manifest.IsFile ? new Uri(Path.Combine(Path.GetDirectoryName(manifest.LocalPath)!, package.File)) : new Uri(manifest, package.File);
                await CopyAsync(asset, output, MaxPackage, token);
                output.Position = 0;
                if (!Convert.ToHexString(await SHA256.HashDataAsync(output, token)).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256: " + package.File);
            }
            string helper = Path.Combine(stage, "Relay.exe");
            File.Copy(Environment.ProcessPath!, helper);
            if (!Paths.Installed) await Task.Run(() => Extract(download, Path.Combine(stage, "payload")), token);
            var start = new ProcessStartInfo(helper) { UseShellExecute = false };
            using var parent = Process.GetCurrentProcess();
            foreach (string arg in new[] { Paths.Installed ? "--apply-setup" : "--apply-portable", Paths.Root.TrimEnd(Path.DirectorySeparatorChar),
                parent.Id.ToString(CultureInfo.InvariantCulture), parent.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) }) start.ArgumentList.Add(arg);
            if (Paths.Installed) start.ArgumentList.Add(download);
            return start;
        }
        catch { Directory.Delete(stage, true); throw; }
    }

    private static void Extract(string zip, string destination)
    {
        using var archive = ZipFile.OpenRead(zip);
        long expanded = 0;
        foreach (var entry in archive.Entries)
        {
            string[] parts = entry.FullName.Replace('\\','/').Split('/');
            if (parts[^1].Length == 0) continue;
            if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                !(parts is ["Relay.exe"] || parts.Length == 2 && parts[0] is ("configs" or "engine" or "licenses") ||
                  parts is ["configs", "lists", _]))
                throw new InvalidDataException("Unexpected archive entry: " + entry.FullName);
            expanded = checked(expanded + entry.Length);
            if (expanded > MaxPackage * 3) throw new InvalidDataException("Archive exceeds size limit");
            string file = Path.Combine(destination, Path.Combine(parts));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            entry.ExtractToFile(file);
        }
        string engine = Path.Combine(destination, "engine");
        if (!File.Exists(Path.Combine(destination, "Relay.exe")) || !File.Exists(Path.Combine(engine, "Relay.exe")))
            throw new InvalidDataException("Incomplete archive");
    }

    internal static async Task ApplyAsync(string target, string pid, string ticks, string? msi)
    {
        try
        {
            using var parent = Process.GetProcessById(int.Parse(pid, CultureInfo.InvariantCulture));
            if (parent.StartTime.ToUniversalTime().Ticks == long.Parse(ticks, CultureInfo.InvariantCulture))
                await parent.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        }
        catch (ArgumentException) { /* Parent already exited. */ }
        var targetExe = Path.Combine(target, "Relay.exe");
        if (!File.Exists(targetExe)) throw new IOException(targetExe);
        if (msi == null) InstallPortable(Path.Combine(Paths.Root, "payload"), target);
        else
        {
            // Windows Installer parses PROPERTY="value with spaces" itself. Quoting the entire
            // property as ArgumentList would do opens the Windows Installer usage dialog.
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
            {
                UseShellExecute = false,
                Arguments = $"/i \"{Path.GetFullPath(msi)}\" /passive /norestart INSTALLFOLDER=\"{Path.GetFullPath(target)}\""
            };
            using var installer = Process.Start(start)!;
            await installer.WaitForExitAsync();
            if (installer.ExitCode is not (0 or 3010)) throw new IOException("Windows Installer: " + installer.ExitCode);
        }
        File.WriteAllText(Path.Combine(Paths.Root, "complete.marker"), "Relay");
        Process.Start(new ProcessStartInfo(targetExe) { UseShellExecute = true });
    }

    internal static void InstallPortable(string payload, string target)
    {
        string rollback = Path.Combine(target, ".relay-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rollback);
        var installed = new List<(string Dest, string? Backup)>();
        try
        {
            foreach (var source in Directory.EnumerateFiles(payload, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(payload, source);
                string dest = Path.Combine(target, relative);
                if (relative.StartsWith("configs" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(dest)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                string temp = Path.Combine(rollback, Guid.NewGuid().ToString("N"));
                File.Copy(source, temp);
                string? backup = null;
                if (File.Exists(dest))
                {
                    backup = Path.Combine(rollback, Guid.NewGuid().ToString("N"));
                    File.Replace(temp, dest, backup);
                }
                else File.Move(temp, dest);
                installed.Add((dest, backup));
            }
        }
        catch
        {
            foreach (var (dest, backup) in installed.AsEnumerable().Reverse())
            {
                if (backup != null) File.Move(backup, dest, true); else File.Delete(dest);
            }
            Directory.Delete(rollback, true);
            throw;
        }
        Directory.Delete(rollback, true);
    }

    internal static async Task CleanCompletedAsync()
    {
        await Task.Delay(3000);
        if (!Directory.Exists(Cache)) return;
        foreach (var dir in Directory.EnumerateDirectories(Cache))
            if (Guid.TryParseExact(Path.GetFileName(dir), "N", out _) && File.Exists(Path.Combine(dir, "complete.marker")))
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
