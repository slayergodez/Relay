using System.IO.Pipes;
using System.Text;

namespace Relay;

internal sealed record BatchResult(string File, Probe[]? Probes = null, string? Error = null);

internal static class ProfileBatch
{
    private const string Prefix = "Relay-check-";

    public static async Task RunAsync(string[] profiles, Func<Task> prepare, Action<BatchResult> report, CancellationToken token)
    {
        string name = Prefix + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        start.ArgumentList.Add("--check-profiles");
        start.ArgumentList.Add(name);
        using var worker = await Task.Run(() => Process.Start(start)) ?? throw new IOException("Profile checker did not start");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var connect = pipe.WaitForConnectionAsync(deadline.Token);
        if (await Task.WhenAny(connect, worker.WaitForExitAsync(deadline.Token)) != connect)
        {
            token.ThrowIfCancellationRequested();
            throw new IOException("Profile checker did not connect");
        }
        await connect;
        if (!EngineSession.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) || pid != worker.Id)
            throw new IOException("Unexpected profile checker");

        using var reader = new StreamReader(pipe, leaveOpen: true);
        try
        {
            token.ThrowIfCancellationRequested();
            await prepare();
            token.ThrowIfCancellationRequested();
            await WriteAsync(pipe, profiles, token);
            while (await reader.ReadLineAsync(token) is { } line)
                report(JsonSerializer.Deserialize<BatchResult>(line) ?? throw new IOException("Invalid profile checker response"));
        }
        finally
        {
            pipe.Dispose();
            await worker.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(12), CancellationToken.None);
        }
        if (worker.ExitCode != 0) throw new IOException($"Profile checker exited ({worker.ExitCode})");
    }

    public static async Task ServeAsync(string name)
    {
        if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[Prefix.Length..], "N", out _))
            throw new InvalidDataException("Invalid profile checker pipe");
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
            System.Security.Principal.TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(10000);
        using var reader = new StreamReader(pipe, leaveOpen: true);
        string? request = await reader.ReadLineAsync();
        if (request == null) return;
        var profiles = JsonSerializer.Deserialize<string[]>(request) ?? throw new InvalidDataException("Missing profiles");
        using var stop = new CancellationTokenSource();
        var watcher = WatchAsync();
        async Task WatchAsync()
        {
            try { await reader.ReadLineAsync(stop.Token); }
            catch (IOException) { }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            stop.Cancel();
        }
        try
        {
            foreach (string file in profiles)
            {
                stop.Token.ThrowIfCancellationRequested();
                await WriteAsync(pipe, new BatchResult(file), stop.Token);
                BatchResult result;
                using (var engine = new EngineSession())
                {
                    bool started = false;
                    try
                    {
                        await engine.StartAsync(Profile.Read(file), elevate: false, cancellation: stop.Token);
                        started = true;
                        var probes = await Task.WhenAll(SiteCheck.Sites.Select((_, i) => SiteCheck.RunAsync(i, stop.Token)));
                        if (!engine.Running) throw new IOException("Relay Engine stopped during the check");
                        result = new(file, probes);
                    }
                    catch (Exception ex) when (!stop.IsCancellationRequested)
                    {
                        result = new(file, Error: ex.Message);
                    }
                    finally { if (started) await engine.StopAsync(); }
                }
                await WriteAsync(pipe, result, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (IOException) when (stop.IsCancellationRequested || !pipe.IsConnected) { }
        finally { await stop.CancelAsync(); await watcher; }
    }

    private static ValueTask WriteAsync<T>(PipeStream pipe, T value, CancellationToken token) =>
        pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value) + "\n"), token);
}
