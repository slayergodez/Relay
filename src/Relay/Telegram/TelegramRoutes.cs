using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;

namespace Relay;

internal static class TelegramRoutes
{
    private static readonly IReadOnlyDictionary<int, IPAddress> PublicDcs = Parse(
        (1, "149.154.175.50"), (2, "149.154.167.51"), (3, "149.154.175.100"),
        (4, "149.154.167.91"), (5, "149.154.171.5"), (203, "91.105.192.100"));
    private static readonly IReadOnlyDictionary<int, IPAddress> TestDcs = Parse(
        (1, "149.154.175.10"), (2, "149.154.167.40"), (3, "149.154.175.117"));
    private static readonly IPAddress WebSocketAddress = IPAddress.Parse("149.154.167.220");
    private static readonly HttpMessageInvoker WebSocketHttp = CreateHttp(null);
    private static readonly HttpMessageInvoker PinnedHttp = CreateHttp(WebSocketAddress);

    private static IReadOnlyDictionary<int, IPAddress> Parse(params (int Dc, string Ip)[] addresses) =>
        addresses.ToDictionary(entry => entry.Dc, entry => IPAddress.Parse(entry.Ip));

    public static bool IsKnown(TelegramDestination destination) =>
        (destination.Test ? TestDcs : PublicDcs).ContainsKey(destination.Dc);

    public static async Task<TelegramConnection> ConnectAsync(TelegramDestination destination, bool allowTcp, CancellationToken token)
    {
        var hosts = WebSocketHosts(destination);
        string path = destination.Test ? "apiws_test" : "apiws";
        Exception? failure = null;
        using (var budget = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            budget.CancelAfter(TimeSpan.FromSeconds(7));
            foreach (string host in hosts)
            {
                if (budget.IsCancellationRequested) break;
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
                attempt.CancelAfter(TimeSpan.FromSeconds(3));
                bool usePin = !destination.Test && destination.Dc is 2 or 4;
                try { return await OpenWebSocketAsync(new Uri($"wss://{host}/{path}"), usePin ? PinnedHttp : WebSocketHttp, attempt.Token); }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    ex is WebSocketException or HttpRequestException or IOException or OperationCanceledException)
                {
                    failure = ex;
                }
            }
        }
        token.ThrowIfCancellationRequested();
        if (!allowTcp) throw new IOException("Telegram WebSocket is unavailable", failure);

        var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            await client.ConnectAsync((destination.Test ? TestDcs : PublicDcs)[destination.Dc], 443, deadline.Token);
            return new TelegramTcpConnection(client);
        }
        catch (Exception ex) when (!token.IsCancellationRequested && ex is SocketException or OperationCanceledException)
        {
            client.Dispose();
            throw new IOException("Telegram WebSocket and TCP are unavailable", ex);
        }
        catch { client.Dispose(); throw; }
    }

    private static IEnumerable<string> WebSocketHosts(TelegramDestination destination)
    {
        int number = destination.Dc == 203 ? 2 : destination.Dc;
        if (destination.Media) yield return $"kws{number}-1.web.telegram.org";
        yield return $"kws{number}.web.telegram.org";
    }

    internal static async Task<TelegramConnection> OpenWebSocketAsync(Uri uri, HttpMessageInvoker http, CancellationToken token)
    {
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("binary");
        socket.Options.HttpVersion = HttpVersion.Version11;
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
        try
        {
            await socket.ConnectAsync(uri, http, token);
            return new TelegramWebSocketConnection(socket);
        }
        catch { socket.Dispose(); throw; }
    }

    private static HttpMessageInvoker CreateHttp(IPAddress? address)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
        if (address != null)
        {
            // Only the dialed IP changes. The URL host still supplies TLS SNI and
            // certificate validation, and .NET verifies the WebSocket upgrade.
            handler.ConnectCallback = async (context, token) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(address, context.DnsEndPoint.Port, token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            };
        }
        return new(handler);
    }
}

internal abstract class TelegramConnection : IDisposable
{
    public abstract bool UsesWebSocket { get; }
    public abstract ValueTask<int> ReadAsync(Memory<byte> data, CancellationToken token);
    public abstract ValueTask WriteAsync(ReadOnlyMemory<byte> data, bool end, CancellationToken token);
    public abstract void Dispose();
}

internal sealed class TelegramTcpConnection(TcpClient client) : TelegramConnection
{
    private readonly NetworkStream stream = client.GetStream();
    public override bool UsesWebSocket => false;
    public override ValueTask<int> ReadAsync(Memory<byte> data, CancellationToken token) => stream.ReadAsync(data, token);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> data, bool end, CancellationToken token) => stream.WriteAsync(data, token);
    public override void Dispose() => client.Dispose();
}

internal sealed class TelegramWebSocketConnection(WebSocket socket) : TelegramConnection
{
    public override bool UsesWebSocket => true;
    public override async ValueTask<int> ReadAsync(Memory<byte> data, CancellationToken token)
    {
        while (true)
        {
            var frame = await socket.ReceiveAsync(data, token);
            if (frame.MessageType == WebSocketMessageType.Close) return 0;
            if (frame.MessageType != WebSocketMessageType.Binary) throw new InvalidDataException("Expected a binary Telegram WebSocket message");
            if (frame.Count != 0) return frame.Count;
        }
    }
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> data, bool end, CancellationToken token) =>
        socket.SendAsync(data, WebSocketMessageType.Binary, end, token);
    public override void Dispose() => socket.Dispose();
}
