using Microsoft.Win32.SafeHandles;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Relay;

internal sealed class EngineSession : IDisposable
{
    internal static readonly string Executable = Path.Combine(Paths.Engine, "Relay.exe");
    private NamedPipeServerStream? pipe;
    private Process? broker;
    private StreamReader? reader;
    private StreamWriter? writer;
    public event Action<string>? Lost;
    public bool Running { get; private set; }

    public async Task StartAsync(Profile profile, bool elevate = true, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var name = "Relay-" + Guid.NewGuid().ToString("N");
        pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var start = new ProcessStartInfo(Executable)
        {
            WorkingDirectory = Paths.Engine,
            UseShellExecute = elevate,
            Verb = elevate ? "runas" : ""
        };
        foreach (string arg in new[] { "--relay-pipe", name }.Concat(profile.Arguments())) start.ArgumentList.Add(arg);
        try
        {
            broker = await Task.Run(() =>
            {
                foreach (var process in Process.GetProcessesByName("winws"))
                    using (process)
                        if (!process.HasExited) throw new IOException("winws.exe is already running");
                VerifyEngine();
                if (profile.Strategy == "flowseal") Installation.RestoreMissingConfigLists(Paths.Configs);
                return Process.Start(start);
            }) ?? throw new IOException("Relay Engine did not start");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            var connected = pipe.WaitForConnectionAsync(timeout.Token);
            if (await Task.WhenAny(connected, broker.WaitForExitAsync(timeout.Token)) != connected)
            {
                cancellation.ThrowIfCancellationRequested();
                throw new IOException(broker.HasExited ? $"Relay Engine exited ({broker.ExitCode}) before connecting" : "Relay Engine did not connect");
            }
            await connected;
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) || pid != broker.Id)
                throw new IOException("Unexpected worker");
            reader = new(pipe, leaveOpen: true);
            writer = new(pipe, leaveOpen: true) { AutoFlush = true };
            string? status = await reader.ReadLineAsync(timeout.Token);
            if (status != "READY") throw new IOException(status ?? "Engine worker disconnected");
            Running = true;
            _ = ObserveAsync(reader);
        }
        catch (OperationCanceledException ex) when (!cancellation.IsCancellationRequested)
        {
            await FinishFailedStartAsync();
            throw new IOException("Relay Engine did not report capture readiness", ex);
        }
        catch { await FinishFailedStartAsync(); throw; }
    }

    private async Task FinishFailedStartAsync()
    {
        try { await StopAsync(); }
        finally { Dispose(); }
    }

    private async Task ObserveAsync(StreamReader input)
    {
        string? reason;
        try { reason = await input.ReadLineAsync(); }
        catch (Exception ex) { reason = ex.Message; }
        if (!Running) return;
        Running = false;
        Lost?.Invoke(reason ?? "Engine worker disconnected");
    }

    public async Task StopAsync()
    {
        Running = false;
        try
        {
            if (writer != null) await writer.WriteLineAsync("STOP");
        }
        catch (IOException) { }
        finally { pipe?.Dispose(); }
        if (broker != null) await broker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    public void Dispose()
    {
        Running = false;
        pipe?.Dispose();
        broker?.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    internal static IEnumerable<(string Hash, string FileName)> ReadManifest()
    {
        using var manifest = typeof(EngineSession).Assembly.GetManifestResourceStream("Relay.engine.sha256")
            ?? throw new InvalidDataException("Missing Relay.engine.sha256");
        using var reader = new StreamReader(manifest);
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2) yield return (parts[0], parts[1]);
        }
    }

    internal static void VerifyEngine(string? directory = null)
    {
        foreach (var (hash, fileName) in ReadManifest())
        {
            using var file = File.OpenRead(Path.Combine(directory ?? Paths.Engine, fileName));
            if (!Convert.ToHexString(SHA256.HashData(file)).Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256: " + fileName);
        }
    }
}
