using Relay;
using System.Security.Cryptography;

if (args.Length == 0) throw new ArgumentException("Pass the path to builds/release.json; add --network for live HTTP checks.");
if (args[0] is "--telegram" or "--telegram-live")
{
    await TelegramChecks.VerifyAsync(live: args[0] == "--telegram-live");
    return;
}
if (args.Contains("--engine-only"))
{
    EngineSession.VerifyEngine();
    await FlowsealChecks.VerifyAsync(native: true);
    await FlowsealChecks.VerifyPipeAsync();
    if (args.Contains("--live-engine"))
    {
        using var engine = new EngineSession();
        await engine.StartAsync(Profile.Read("General.cfg"));
        try
        {
            Require(engine.Running, "Relay Engine readiness");
            Require(System.Diagnostics.Process.GetProcessesByName("winws").Length == 0, "No winws subprocess");
            Console.WriteLine("Relay Engine capture is active.");
            await Task.WhenAll(SiteCheck.Sites.Select(async (site, i) =>
            {
                var check = await SiteCheck.RunAsync(i, default);
                Console.WriteLine($"{site.Name}: {check.State} · {check.Detail}");
            }));
        }
        finally { await engine.StopAsync(); }
        Require(!engine.Running, "Relay Engine stopped");
        Console.WriteLine("Relay Engine capture stopped and its process exited.");
    }
    return;
}
string feed = Path.GetFullPath(args[0]);
var release = await Updates.CheckAsync(feed, default);
string fixture = Directory.CreateTempSubdirectory("Relay-Smoke-").FullName;
string? stage = null;
try
{
    await TelegramChecks.VerifyAsync();
    await BatchChecks.VerifyAsync();
    try { Profile.Read(@"..\escape.cfg"); throw new Exception("Invalid profile name accepted."); }
    catch (InvalidDataException) { }

    foreach (var pkg in new[] { release.Portable, release.Setup })
    {
        using var stream = File.OpenRead(Path.Combine(Path.GetDirectoryName(feed)!, pkg.File));
        Require(Convert.ToHexString(await SHA256.HashDataAsync(stream)) == pkg.Sha256, pkg.File);
    }
    var corrupt = release with { Portable = release.Portable with { Sha256 = new string('0', 64) } };
    try { await Updates.PrepareAsync(feed, corrupt, default); throw new Exception("Corrupt update accepted."); }
    catch (InvalidDataException ex) when (ex.Message.Contains("SHA-256")) { }
    var start = await Updates.PrepareAsync(feed, release, default);
    stage = Path.GetDirectoryName(start.FileName)!;
    Require(start.ArgumentList[0] == "--apply-portable", "Edition detection");
    string payload = Path.Combine(stage, "payload");
    await FlowsealChecks.VerifyAsync(args.Contains("--dry-run"), payload);
    string stockLists = Path.Combine(payload, "configs", "lists");
    string restoredLists = Path.Combine(fixture, "restored-lists");
    Installation.RestoreMissingConfigLists(restoredLists);
    string[] listNames = ["ipset-all.txt", "ipset-exclude-user.txt", "list-exclude-user.txt", "list-general-user.txt"];
    foreach (string name in listNames)
        Require(File.ReadAllBytes(Path.Combine(restoredLists, "lists", name)).SequenceEqual(File.ReadAllBytes(Path.Combine(stockLists, name))),
            "Embedded list matches release: " + name);
    string userList = Path.Combine(restoredLists, "lists", "ipset-exclude-user.txt");
    File.WriteAllText(userList, "192.0.2.1/32");
    Installation.RestoreMissingConfigLists(restoredLists);
    Require(File.ReadAllText(userList) == "192.0.2.1/32", "Preserve modified exclude list when restoring missing lists");
    var packedProfiles = Directory.GetFiles(Path.Combine(payload, "configs"), "General (*).cfg");
    Require(packedProfiles.Length == 22, "22 Flowseal profiles in the release");
    Require(Directory.GetFiles(Path.Combine(payload, "configs"), "Flowseal*.cfg").Length == 0, "No legacy profile names");
    Require(!File.Exists(Path.Combine(payload, "engine", "winws.exe")), "No legacy winws binary");
    foreach (string packed in packedProfiles)
        Require(File.ReadAllBytes(packed).SequenceEqual(File.ReadAllBytes(Path.Combine(Paths.Configs, Path.GetFileName(packed)))),
            "Packaged profile " + Path.GetFileName(packed));
    string msiPath = Path.Combine(Path.GetDirectoryName(feed)!, release.Setup.File);
    await VerifyMsiAsync(msiPath, fixture, payload);
    string target = Path.Combine(fixture, "Копия с пробелом");
    Directory.CreateDirectory(Path.Combine(target, "configs"));
    Directory.CreateDirectory(Path.Combine(target, "data"));
    File.WriteAllText(Path.Combine(target, "configs", "General.cfg"), "custom profile");
    File.WriteAllText(Path.Combine(target, "configs", "list-general-user.txt"), "example.org");
    File.WriteAllText(Path.Combine(target, "data", "settings.json"), "retained state");
    File.WriteAllText(Path.Combine(target, "Relay.exe"), "old version");
    Updates.InstallPortable(payload, target);
    Require(File.ReadAllText(Path.Combine(target, "configs", "General.cfg")) == "custom profile", "Preserve profile");
    Require(File.ReadAllText(Path.Combine(target, "configs", "list-general-user.txt")) == "example.org", "Preserve user list");
    Require(Directory.GetFiles(Path.Combine(target, "configs"), "General (*).cfg").Length == 22, "Deliver new profiles on upgrade");
    Require(File.ReadAllText(Path.Combine(target, "data", "settings.json")) == "retained state", "Preserve settings");
    Require(File.Exists(Path.Combine(target, "engine", "WinDivert64.sys")), "Packaged driver");
    Require(new FileInfo(Path.Combine(target, "Relay.exe")).Length == new FileInfo(Path.Combine(payload, "Relay.exe")).Length, "Executable replaced");

    string configs = Path.Combine(target, "configs");
    const string oldProfile = "Flowseal General (ALT).cfg";
    File.WriteAllText(Path.Combine(configs, oldProfile), "modified profile");
    File.Copy(Path.Combine(configs, "General (Original).cfg"), Path.Combine(configs, "Flowseal General.cfg"));
    var migrated = new Preferences { Profile = oldProfile, PeriodicChecks = false };
    Installation.Migrate(migrated, configs, Path.Combine(target, "engine"));
    Require(migrated.Profile == "General (ALT) - 1.cfg" &&
        File.ReadAllText(Path.Combine(configs, migrated.Profile)) == "modified profile", "Preserve modified profile during rename");
    Require(Directory.GetFiles(configs, "Flowseal*.cfg").Length == 0, "Remove legacy configuration names on upgrade");
    Require(migrated.EffectiveCheckMode == "CheckOnce", "Migrate disabled periodic checks");

    string partial = Path.Combine(fixture, "rollback");
    Directory.CreateDirectory(partial);
    // Lock the second file in enumeration order so the first replacement must roll back.
    var two = Directory.CreateDirectory(Path.Combine(fixture, "changes"));
    File.WriteAllText(Path.Combine(two.FullName, "a.txt"), "new");
    File.WriteAllText(Path.Combine(two.FullName, "b.txt"), "new");
    var order = two.GetFiles();
    foreach (var file in order) File.WriteAllText(Path.Combine(partial, file.Name), "original");
    using (File.Open(Path.Combine(partial, order[1].Name), FileMode.Open, FileAccess.Read, FileShare.None))
    {
        try { Updates.InstallPortable(two.FullName, partial); throw new Exception("Locked file unexpectedly replaced."); }
        catch (IOException) { }
    }
    Require(order.All(f => File.ReadAllText(Path.Combine(partial, f.Name)) == "original"), "Update rollback");
    Console.WriteLine("Manifest, both hashes, corrupt package rejection, portable replacement, rollback and preservation passed.");

    if (args.Contains("--network"))
        await Task.WhenAll(SiteCheck.Sites.Select(async (site, i) =>
        {
            var probe = await SiteCheck.RunAsync(i, default);
            Console.WriteLine($"{site.Name}: {probe.State} · {probe.Detail}");
        }));
}
finally
{
    if (stage != null) Directory.Delete(stage, true);
    Directory.Delete(fixture, true);
}

static void Require(bool ok, string check)
{
    if (!ok) throw new Exception(check);
}

static async Task VerifyMsiAsync(string msi, string fixture, string payload)
{
    // Administrative installation may omit permanent profile components that are
    // already installed on the test machine. Read the actual cabinet with WiX.
    string packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
    string wix = Path.Combine(packages, "wixtoolset.sdk", "5.0.2", "tools", "net472", "x64", "wix.exe");
    if (!File.Exists(wix)) throw new FileNotFoundException("Build the release first to restore the WiX SDK.", wix);
    string layout = Path.Combine(fixture, "MSI layout");
    var extract = new System.Diagnostics.ProcessStartInfo(wix) { UseShellExecute = false, CreateNoWindow = true };
    foreach (string arg in new[] { "msi", "decompile", msi, "-x", layout, "-o", Path.Combine(fixture, "installer.wxs") })
        extract.ArgumentList.Add(arg);
    using var reader = System.Diagnostics.Process.Start(extract)!;
    await reader.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2));
    Require(reader.ExitCode == 0, "MSI cabinet extraction");

    string MsiFile(string relative)
    {
        byte[] digest = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"RelayDesktop/{relative}"));
        return Path.Combine(layout, "File", $"F{new Guid(digest.AsSpan(0, 16)):N}");
    }
    Require(File.Exists(MsiFile("installed.marker")), "MSI edition marker");
    foreach (string file in Directory.EnumerateFiles(payload, "*", SearchOption.AllDirectories))
    {
        string relative = Path.GetRelativePath(payload, file);
        using var fromZip = File.OpenRead(file);
        using var fromMsi = File.OpenRead(MsiFile(relative));
        Require(SHA256.HashData(fromZip).SequenceEqual(SHA256.HashData(fromMsi)), "MSI/ZIP equivalence: " + relative);
    }
    Console.WriteLine("MSI cabinet and portable payload match.");
}
