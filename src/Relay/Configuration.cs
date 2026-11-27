using System.Text.RegularExpressions;

namespace Relay;

internal static class Paths
{
    public static readonly string Root = AppContext.BaseDirectory;
    public static readonly string Configs = Path.Combine(Root, "configs");
    public static readonly string Engine = Path.Combine(Root, "engine");
    public static bool Installed => File.Exists(Path.Combine(Root, "installed.marker"));
    public static string Data => Installed
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RelayDesktop", "data")
        : Path.Combine(Root, "data");
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static readonly Version Version = typeof(Paths).Assembly.GetName().Version!;
    public static string Release => Version.ToString(3);
}

internal sealed class Preferences
{
    public string ColorMode { get; set; } = "Light";
    public string AccentColor { get; set; } = "Blue";

    public string Profile { get; set; } = "General.cfg";
    public string Language { get; set; } = "ru";
    public bool Wanted { get; set; }
    public bool CloseToTray { get; set; } = true;
    public int TelegramPort { get; set; } = 1443;
    public string TelegramSecret { get; set; } = "";
    public bool TelegramTcpFallback { get; set; } = true;
    public bool? PeriodicChecks { get; set; }
    public string? CheckMode { get; set; }
    public int CheckMinutes { get; set; } = 5;
    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveCheckMode => CheckMode is "CheckDefault" or "CheckOnce" or "CheckCustom"
        ? CheckMode : PeriodicChecks == false ? "CheckOnce" : "CheckDefault";
    public string Feed { get; set; } = System.Reflection.CustomAttributeExtensions
        .GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>(typeof(Paths).Assembly)
        .FirstOrDefault(a => a.Key == "ReleaseFeed")?.Value ?? "";
    private static string FilePath => Path.Combine(Paths.Data, "settings.json");

    public static Preferences Load(out string? warning)
    {
        warning = null;
        if (!File.Exists(FilePath)) return new();
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FilePath), Paths.Json) ?? new(); }
        catch (Exception ex) { warning = ex.Message; return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Paths.Data);
        AdvancedTools.AtomicText(FilePath, JsonSerializer.Serialize(this, Paths.Json));
    }
}

internal sealed class Profile
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string FileName { get; private set; } = "";
    public string Strategy { get; set; } = "";
    public FlowsealRules? Flowseal { get; set; }
    public string DescriptionRu { get; set; } = "";
    public string DescriptionEn { get; set; } = "";
    public string[] Domains { get; set; } = [];
    public int Repeats { get; set; } = 6;
    public int SplitPosition { get; set; } = 1;
    public bool Voice { get; set; }

    public static Profile Read(string name, string? directory = null)
    {
        if (string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !name.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid .cfg name");
        string file = Path.Combine(directory ?? Paths.Configs, name);
        if (new FileInfo(file).Length > 65536) throw new InvalidDataException("Profile exceeds 64 KiB");
        var p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(file), Paths.Json) ?? throw new InvalidDataException(name);
        if (p.Strategy == "flowseal")
            (p.Flowseal ?? throw new InvalidDataException($"{name}: missing flowseal rules")).Validate(name);
        else if (p.Strategy is not ("multisplit" or "fakedsplit" or "fake") || p.Repeats is < 1 or > 20 ||
            p.SplitPosition is < 1 or > 100 || p.Domains is not { Length: > 0 and <= 128 } ||
            p.Domains.Any(d => d == null || d.Length > 253 || !Regex.IsMatch(d,
                @"\A(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z]{2,63}\z")) ||
            string.Join(",", p.Domains).Length > 16000) throw new InvalidDataException($"Invalid strategy, domains or parameters ({name})");
        p.FileName = name;
        return p;
    }

    public IEnumerable<string> Arguments()
    {
        if (Strategy == "flowseal")
        {
            foreach (string arg in Flowseal!.Arguments()) yield return arg;
            yield break;
        }
        string hosts = "--hostlist-domains=" + string.Join(",", Domains);
        yield return "--wf-tcp=80,443,2053,2083,2087,2096,8443";
        yield return Voice ? "--wf-udp=443,19294-19344,50000-50100" : "--wf-udp=443";
        yield return "--filter-udp=443";
        yield return hosts;
        yield return "--dpi-desync=fake";
        yield return $"--dpi-desync-repeats={Repeats}";
        yield return "--dpi-desync-fake-quic=quic_initial_www_google_com.bin";
        yield return "--new";
        if (Voice)
        {
            yield return "--filter-udp=19294-19344,50000-50100";
            yield return "--filter-l7=discord,stun";
            yield return "--dpi-desync=fake";
            yield return "--dpi-desync-fake-discord=ACTIVE_DISCORD_UDP.bin";
            yield return "--dpi-desync-fake-stun=ACTIVE_DISCORD_UDP.bin";
            yield return $"--dpi-desync-repeats={Repeats}";
            yield return "--new";
        }
        yield return "--filter-tcp=80,443,2053,2083,2087,2096,8443";
        yield return hosts;
        yield return Strategy == "fakedsplit" ? "--dpi-desync=fake,fakedsplit" : "--dpi-desync=" + Strategy;
        if (Strategy != "fake") yield return $"--dpi-desync-split-pos={SplitPosition}";
        if (Strategy == "multisplit")
        {
            yield return "--dpi-desync-split-seqovl=681";
            yield return "--dpi-desync-split-seqovl-pattern=tls_clienthello_www_google_com.bin";
        }
        else
        {
            yield return $"--dpi-desync-repeats={Repeats}";
            yield return "--dpi-desync-fooling=ts";
            yield return "--dpi-desync-fake-tls=tls_clienthello_www_google_com.bin";
            if (Strategy == "fakedsplit") yield return "--dpi-desync-fakedsplit-pattern=0x00";
        }
    }
}
