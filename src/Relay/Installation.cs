using Microsoft.Win32;
using System.Security.Cryptography;

namespace Relay;

internal static class Installation
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "RelayDesktop";
    private static string StartupCommand => $"\"{Environment.ProcessPath}\" --startup";

    public static bool StartsWithWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(key?.GetValue(RunName) as string, StartupCommand, StringComparison.OrdinalIgnoreCase);
    }

    public static void SetStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(RunName, StartupCommand, RegistryValueKind.String);
        else if (string.Equals(key.GetValue(RunName) as string, StartupCommand, StringComparison.OrdinalIgnoreCase))
            key.DeleteValue(RunName, throwOnMissingValue: false);
    }

    internal static void Migrate(Preferences preferences, string configs, string engine)
    {
        const string prefix = "Flowseal ";
        if (Directory.Exists(configs))
        {
            foreach (string old in Directory.GetFiles(configs, "Flowseal *.cfg"))
            {
                string file = Path.GetFileName(old);
                if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string name = file.Equals("Flowseal General.cfg", StringComparison.OrdinalIgnoreCase)
                    ? "General (Original).cfg" : file[prefix.Length..];
                string candidate = Path.Combine(configs, name);
                for (int copy = 1; File.Exists(candidate) && !SameProfile(old, candidate); copy++)
                    candidate = Path.Combine(configs, $"{Path.GetFileNameWithoutExtension(name)} - {copy}.cfg");
                if (File.Exists(candidate)) File.Delete(old);
                else File.Move(old, candidate);
                if (string.Equals(preferences.Profile, file, StringComparison.OrdinalIgnoreCase))
                    preferences.Profile = Path.GetFileName(candidate);
            }
        }
        if (preferences.Profile?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true)
            preferences.Profile = preferences.Profile.Equals("Flowseal General.cfg", StringComparison.OrdinalIgnoreCase)
                ? "General (Original).cfg" : preferences.Profile[prefix.Length..];

        string legacy = Path.Combine(engine, "winws.exe");
        if (!File.Exists(legacy) || (File.GetAttributes(legacy) & FileAttributes.ReparsePoint) != 0) return;
        string hash;
        using (var file = File.OpenRead(legacy)) hash = Convert.ToHexString(SHA256.HashData(file));
        if (hash == "AFFB4F69D2EA302A7ABCCD5325D81826E140DDAE014F1E070BC4A6C0DD555188")
            File.Delete(legacy);
    }

    internal static void RestoreMissingConfigLists(string directory)
    {
        const string prefix = "Relay.ConfigLists.";
        var assembly = typeof(Installation).Assembly;
        Directory.CreateDirectory(directory);
        string lists = Path.Combine(directory, "lists");
        Directory.CreateDirectory(lists);
        foreach (string resource in assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal)))
        {
            string name = resource[prefix.Length..];
            string destination = Path.Combine(lists, name);
            string legacy = Path.Combine(directory, name);
            if (File.Exists(legacy))
            {
                if (File.Exists(destination))
                {
                    string backup = Path.Combine(lists, name + ".before-migration-" + Guid.NewGuid().ToString("N"));
                    File.Replace(legacy, destination, backup);
                }
                else File.Move(legacy, destination);
            }
            if (File.Exists(destination)) continue;

            // Publish only the complete list. A concurrent restore or edit takes precedence.
            string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var input = assembly.GetManifestResourceStream(resource)!)
                using (var output = new FileStream(temp, FileMode.CreateNew))
                    input.CopyTo(output);
                try { File.Move(temp, destination); }
                catch (IOException) when (File.Exists(destination)) { }
            }
            finally { File.Delete(temp); }
        }
    }

    private static bool SameProfile(string first, string second)
    {
        long size = new FileInfo(first).Length;
        return size <= 65536 && size == new FileInfo(second).Length &&
            File.ReadAllBytes(first).AsSpan().SequenceEqual(File.ReadAllBytes(second));
    }
}
