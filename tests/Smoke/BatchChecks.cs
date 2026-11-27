using System.IO.Pipes;
using System.Text.Json;
using Relay;

internal static class BatchChecks
{
    internal static async Task VerifyAsync()
    {
        string name = "Relay-check-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serve = ProfileBatch.ServeAsync(name);
        await server.WaitForConnectionAsync(timeout.Token);
        using var reader = new StreamReader(server, leaveOpen: true);
        using var writer = new StreamWriter(server, leaveOpen: true) { AutoFlush = true };
        string[] invalid = ["../invalid.cfg", "invalid.txt", "../other.cfg"];
        await writer.WriteLineAsync(JsonSerializer.Serialize(invalid).AsMemory(), timeout.Token);
        foreach (string file in invalid)
        {
            BatchResult begin = await ReadAsync();
            BatchResult end = await ReadAsync();
            if (begin.File != file || begin.Probes != null || begin.Error != null ||
                end.File != file || end.Probes != null || string.IsNullOrEmpty(end.Error))
                throw new Exception("Unexpected order or error state in profile batch");
        }
        await serve.WaitAsync(timeout.Token);
        Console.WriteLine("Batch IPC ordered start/error pairs and continued to the next profile.");
        await VerifyDisconnectAsync(timeout.Token);

        async Task<BatchResult> ReadAsync() =>
            JsonSerializer.Deserialize<BatchResult>(await reader.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException())!;
    }

    private static async Task VerifyDisconnectAsync(CancellationToken token)
    {
        string name = "Relay-check-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var serve = ProfileBatch.ServeAsync(name);
        await server.WaitForConnectionAsync(token);
        string payload = JsonSerializer.Serialize(Enumerable.Repeat("../invalid.cfg", 200).ToArray()) + "\n";
        await server.WriteAsync(System.Text.Encoding.UTF8.GetBytes(payload), token);
        using var reader = new StreamReader(server, leaveOpen: true);
        if (await reader.ReadLineAsync(token) == null) throw new Exception("Missing profile progress");
        server.Dispose();
        await serve.WaitAsync(token);
        Console.WriteLine("Batch worker stopped after the controlling pipe was closed.");
    }
}
