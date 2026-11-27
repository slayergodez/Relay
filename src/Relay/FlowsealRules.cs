using System.Globalization;

namespace Relay;

internal sealed class FlowsealRules
{
    // These are the option/value pairs in the shipped upstream strategies. Do not
    // forward arbitrary winws options from a user-editable file to the elevated worker.
    private static readonly HashSet<string> Supported = LoadOptions();
    public string GameTcp { get; set; } = "12";
    public string GameUdp { get; set; } = "12";
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SavedGameTcp { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SavedGameUdp { get; set; }
    public string[] Capture { get; set; } = [];
    public string[][] Rules { get; set; } = [];

    private static HashSet<string> LoadOptions()
    {
        using var stream = typeof(FlowsealRules).Assembly.GetManifestResourceStream("Relay.Flowseal.options")
            ?? throw new InvalidDataException("Flowseal.options");
        using var reader = new StreamReader(stream);
        var options = reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return options.Concat(options.Select(arg => arg.Replace("../configs/lists/", "../configs/")))
            .ToHashSet(StringComparer.Ordinal);
    }

    public void Validate(string file)
    {
        if (!ValidPorts(GameTcp) || !ValidPorts(GameUdp) ||
            (SavedGameTcp != null && !ValidPorts(SavedGameTcp)) || (SavedGameUdp != null && !ValidPorts(SavedGameUdp)))
            throw new InvalidDataException($"{file}: invalid gameTcp/gameUdp port range");
        if (Capture is not [string tcp, string udp] || !tcp.StartsWith("--wf-tcp=", StringComparison.Ordinal) ||
            !udp.StartsWith("--wf-udp=", StringComparison.Ordinal) || !Supported.Contains(tcp) || !Supported.Contains(udp) ||
            Rules is not { Length: > 0 and <= 32 })
            throw new InvalidDataException($"{file}: invalid capture or rules");
        foreach (var rule in Rules)
        {
            if (rule is not { Length: > 0 } || rule.Any(arg => !Supported.Contains(arg) || arg.StartsWith("--wf-", StringComparison.Ordinal)))
                throw new InvalidDataException($"{file}: unsupported rule option");
        }
        if (Arguments().Sum(arg => arg.Length + 1) > 30000)
            throw new InvalidDataException($"{file}: command line exceeds 30000 characters");
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool GameEnabled => GameTcp != "12" || GameUdp != "12";

    public void SetGameEnabled(bool enabled)
    {
        if (enabled == GameEnabled) return;
        if (enabled)
        {
            GameTcp = SavedGameTcp ?? "1024-65535";
            GameUdp = SavedGameUdp ?? "1024-65535";
        }
        else
        {
            SavedGameTcp = GameTcp;
            SavedGameUdp = GameUdp;
            GameTcp = GameUdp = "12";
        }
    }

    private static bool ValidPorts(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 128) return false;
        foreach (string item in value.Split(','))
        {
            string[] ends = item.Split('-');
            if (ends.Length > 2 || !Port(ends[0], out int first) ||
                (ends.Length == 2 && (!Port(ends[1], out int last) || first > last))) return false;
        }
        return true;
    }
    private static bool Port(string text, out int port) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1 and <= 65535 && text[0] != '0';

    public IEnumerable<string> Arguments()
    {
        foreach (var arg in Capture) yield return Expand(arg);
        for (int i = 0; i < Rules.Length; i++)
        {
            if (i > 0) yield return "--new";
            foreach (var arg in Rules[i]) yield return Expand(arg);
        }
    }
    private string Expand(string arg) => arg.Replace("{gameTcp}", GameTcp).Replace("{gameUdp}", GameUdp)
        .Replace("../configs/", "../configs/lists/").Replace("../configs/lists/lists/", "../configs/lists/");
}
