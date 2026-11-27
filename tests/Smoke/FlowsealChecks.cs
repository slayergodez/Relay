using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Relay;

internal static class FlowsealChecks
{
    public static async Task VerifyAsync(bool native, string? payload = null)
    {
        // SHA-256 over the 1.10.4 BAT filenames (ordinal order) and their command
        // arguments, one per line, with the stock game ports and only paths normalized.
        const string upstream = "B5EC4744EE429D172229DA6F184F21CD82501BADF1AD8B785236EE7422C0A29A";
        var programs = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
        int rules = 0;
        string configs = payload == null ? Paths.Configs : Path.Combine(payload, "configs");
        string engine = payload == null ? Paths.Engine : Path.Combine(payload, "engine");
        int profiles = 0;
        foreach (string file in Directory.EnumerateFiles(configs, "*.cfg"))
        {
            profiles++;
            var profile = Profile.Read(Path.GetFileName(file), configs);
            var flags = profile.Arguments().ToArray();
            if (native) await VerifyWithEngineAsync(engine, profile.FileName, flags);
            if (profile.Strategy != "flowseal")
            {
                if (!flags.Any(a => a.StartsWith("--hostlist-domains=", StringComparison.Ordinal))) throw new Exception(profile.FileName);
                continue;
            }
            string original = profile.FileName.Equals("General (Original).cfg", StringComparison.OrdinalIgnoreCase)
                ? "general.bat" : "general" + Path.GetFileNameWithoutExtension(file)["General".Length..] + ".bat";
            foreach (string arg in flags)
            {
                var value = arg[(arg.IndexOf('=') + 1)..];
                if ((value.EndsWith(".bin", StringComparison.Ordinal) || value.EndsWith(".txt", StringComparison.Ordinal)) && !File.Exists(Path.Combine(engine, value)))
                    throw new FileNotFoundException(profile.FileName + " · " + value);
            }
            programs.Add(original, flags.Select(a => a.Replace("../configs/lists/", "").Replace("../configs/", "")).ToArray());
            rules += profile.Flowseal!.Rules.Length;
        }
        string canonical = string.Concat(programs.Select(p => p.Key + "\n" + string.Join('\n', p.Value) + "\n"));
        if (profiles != 25 || programs.Count != 22 || Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))) != upstream)
            throw new Exception("Flowseal 1.10.4 profile inventory or command-line mismatch");
        Console.WriteLine($"Flowseal 1.10.4: {programs.Count} strategies, {rules} rules, {programs.Values.Sum(a => a.Length)} arguments match upstream.");

        var config = Profile.Read("General (Original).cfg", configs).Flowseal!;
        config.GameTcp = "1024-1934,1936-65535";
        config.Validate("test");
        if (!config.Arguments().Contains("--filter-tcp=1024-1934,1936-65535") ||
            !config.Arguments().Contains("--filter-udp=12")) throw new Exception("Independent game port ranges");
        config.GameTcp = "65536";
        Reject(config);
        config.GameTcp = "12";
        config.Rules[0][0] = "--hostlist=../../untrusted.txt";
        Reject(config);
    }

    private static void Reject(FlowsealRules rules)
    {
        try { rules.Validate("test"); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid rule was accepted");
    }

    public static async Task VerifyPipeAsync()
    {
        string name = "Relay-" + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var start = new ProcessStartInfo(EngineSession.Executable) { WorkingDirectory = Paths.Engine, UseShellExecute = false };
        foreach (string arg in new[] { "--relay-pipe", name, "--dry-run", "--relay-invalid-option" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await pipe.WaitForConnectionAsync(timeout.Token);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            var error = await reader.ReadLineAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            if (error?.StartsWith("Relay Engine", StringComparison.Ordinal) != true || process.ExitCode == 0)
                throw new Exception("Invalid arguments did not produce a pipe error");
        }
        finally { if (!process.HasExited) process.Kill(); }
        Console.WriteLine("Relay Engine reported a parse error while the control channel was waiting for input.");
    }

    private static async Task VerifyWithEngineAsync(string engine, string file, string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(engine, "Relay.exe"))
        {
            WorkingDirectory = engine, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        start.ArgumentList.Add("--relay-check");
        foreach (string arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
        finally { if (!process.HasExited) process.Kill(); }
        var output = await stdout + await stderr;
        if (process.ExitCode != 0 || !output.Contains("command line parameters verified", StringComparison.OrdinalIgnoreCase))
            throw new Exception(file + " · " + output);
        Console.WriteLine("Relay Engine verified " + file);
    }
}
