using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;

namespace Relay;

internal record TelegramStats(int Active, long WebSocket, long Tcp, long Failed, string? LastError);

internal sealed class TelegramProxy : IAsyncDisposable
{
    private readonly CancellationTokenSource shutdown = new();
    private readonly TcpListener listener;
    private readonly byte[] secret;
    private readonly Task work;
    private int active, stopping;
    private long webSocket, tcp, failed;
    private string? lastError;

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public bool Running => !work.IsCompleted && !shutdown.IsCancellationRequested;
    public TelegramStats Stats => new(Volatile.Read(ref active), Interlocked.Read(ref webSocket), Interlocked.Read(ref tcp),
        Interlocked.Read(ref failed), Volatile.Read(ref lastError));

    public static string NewSecret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
    public static bool IsValidSecret(string? value) => value is { Length: 32 } && value.All(Uri.IsHexDigit);
    public static string Link(int port, string secret) => $"tg://proxy?server=127.0.0.1&port={port}&secret=dd{secret}";

    public static TelegramProxy Start(int port, string secret, bool tcpFallback)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (!IsValidSecret(secret)) throw new ArgumentException("Invalid MTProto key", nameof(secret));
        return new TelegramProxy(port, secret, (dc, token) => TelegramRoutes.ConnectAsync(dc, tcpFallback, token));
    }

    internal TelegramProxy(int port, string secret, Func<TelegramDestination, CancellationToken, Task<TelegramConnection>> connect)
    {
        listener = new(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
        this.secret = Convert.FromHexString(secret);
        try { listener.Start(32); }
        catch { CryptographicOperations.ZeroMemory(this.secret); shutdown.Dispose(); listener.Stop(); throw; }
        work = Task.Run(() => AcceptAsync(connect, shutdown.Token));
    }

    private async Task AcceptAsync(Func<TelegramDestination, CancellationToken, Task<TelegramConnection>> connect, CancellationToken token)
    {
        var sessions = new List<Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                sessions.RemoveAll(session => session.IsCompletedSuccessfully);
                if (sessions.Count >= 48) client.Dispose();
                else sessions.Add(HandleAsync(client, connect, token));
            }
        }
        catch (Exception ex) when (token.IsCancellationRequested && ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
        catch (SocketException ex) { Volatile.Write(ref lastError, ex.SocketErrorCode.ToString()); }
        finally
        {
            shutdown.Cancel();
            listener.Stop();
            await Task.WhenAll(sessions).ConfigureAwait(false);
        }
    }

    private async Task HandleAsync(TcpClient client,
        Func<TelegramDestination, CancellationToken, Task<TelegramConnection>> connect, CancellationToken token)
    {
        using (client)
        {
            Interlocked.Increment(ref active);
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var header = new byte[MtProtoTransport.HeaderSize];
                using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    handshake.CancelAfter(TimeSpan.FromSeconds(7));
                    await stream.ReadExactlyAsync(header, handshake.Token).ConfigureAwait(false);
                }
                using var transport = MtProtoTransport.Accept(header, secret);
                if (transport == null)
                {
                    Interlocked.Increment(ref failed);
                    return;
                }
                using var upstream = await connect(transport.Destination, token).ConfigureAwait(false);
                using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    handshake.CancelAfter(TimeSpan.FromSeconds(5));
                    await upstream.WriteAsync(transport.UpstreamHeader, end: true, handshake.Token).ConfigureAwait(false);
                }
                if (upstream.UsesWebSocket) Interlocked.Increment(ref webSocket);
                else Interlocked.Increment(ref tcp);
                await TransferAsync(stream, upstream, transport, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or SocketException or WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
                if (!token.IsCancellationRequested)
                {
                    Interlocked.Increment(ref failed);
                    if (ex is not EndOfStreamException)
                        Volatile.Write(ref lastError, ex is OperationCanceledException ? "Timeout" : ex.Message);
                }
            }
            finally { Interlocked.Decrement(ref active); }
        }
    }

    private static async Task TransferAsync(Stream client, TelegramConnection upstream, MtProtoTransport crypto, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task upload = upstream.UsesWebSocket ? crypto.SendWebSocketAsync(client, upstream, stop.Token) : UploadAsync();
        Task download = DownloadAsync();
        var first = await Task.WhenAny(upload, download).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(upload, download).ConfigureAwait(false); }
        catch when (first.IsCompletedSuccessfully && (upload.IsCanceled || download.IsCanceled)) { }

        async Task UploadAsync()
        {
            var buffer = new byte[32 * 1024];
            int count;
            while ((count = await client.ReadAsync(buffer, stop.Token).ConfigureAwait(false)) != 0)
            {
                crypto.Send(buffer.AsSpan(0, count));
                await upstream.WriteAsync(buffer.AsMemory(0, count), end: true, stop.Token).ConfigureAwait(false);
            }
        }

        async Task DownloadAsync()
        {
            var buffer = new byte[32 * 1024];
            int count;
            while ((count = await upstream.ReadAsync(buffer, stop.Token).ConfigureAwait(false)) != 0)
            {
                crypto.Receive(buffer.AsSpan(0, count));
                await client.WriteAsync(buffer.AsMemory(0, count), stop.Token).ConfigureAwait(false);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref stopping, 1) == 0)
        {
            try { await shutdown.CancelAsync().ConfigureAwait(false); await work.ConfigureAwait(false); }
            finally { CryptographicOperations.ZeroMemory(secret); shutdown.Dispose(); }
        }
        else await work.ConfigureAwait(false);
    }
}
