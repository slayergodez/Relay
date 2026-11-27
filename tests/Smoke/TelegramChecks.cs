using System.Buffers.Binary;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Relay;

internal static class TelegramChecks
{
    private const string Secret = "00112233445566778899aabbccddeeff";
    private const uint Padded = 0xdddddddd;

    public static async Task VerifyAsync(bool live = false)
    {
        VerifyCipher();
        await VerifyRelayAsync(webSocket: true);
        await VerifyRelayAsync(webSocket: false);
        if (live) await VerifyTelegramAsync();
    }

    private static void VerifyCipher()
    {
        var data = Convert.FromHexString("6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e51");
        using var ctr = new AesCounter(Convert.FromHexString("603deb1015ca71be2b73aef0857d77811f352c073b6108d72d9810a30914dff4"),
            Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff"));
        ctr.Apply(data.AsSpan(0, 3));
        ctr.Apply(data.AsSpan(3));
        Require(Convert.ToHexString(data) == "601EC313775789A5B7A7F504BBF3D228F443E3CA4D62B59ACA84E990CACAF5C5", "NIST AES-256 CTR");
    }

    private static async Task VerifyRelayAsync(bool webSocket)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        var fixture = new TcpListener(IPAddress.Loopback, 0);
        fixture.Start();
        int port = ((IPEndPoint)fixture.LocalEndpoint).Port;
        using var http = new HttpMessageInvoker(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
        int dialed = 0;
        await using var proxy = new TelegramProxy(0, Secret, async (destination, ct) =>
        {
            Interlocked.Increment(ref dialed);
            Require(destination == new TelegramDestination(2, true, false), "Signed media DC routing");
            if (webSocket) return await TelegramRoutes.OpenWebSocketAsync(new Uri($"ws://127.0.0.1:{port}/apiws"), http, ct);
            var socket = new TcpClient();
            try { await socket.ConnectAsync(IPAddress.Loopback, port, ct); return new TelegramTcpConnection(socket); }
            catch { socket.Dispose(); throw; }
        });
        try
        {
            using (var invalid = new TcpClient())
            {
                await invalid.ConnectAsync(IPAddress.Loopback, proxy.Port, token);
                var (header, send, receive) = BuildClient(-2, new byte[16]);
                using (send)
                using (receive)
                {
                    await invalid.GetStream().WriteAsync(header, token);
                    Require(await invalid.GetStream().ReadAsync(new byte[1], token) == 0, "Wrong secret rejected");
                }
                Require(Volatile.Read(ref dialed) == 0, "No upstream dial on wrong secret");
            }
            int relayPort = proxy.Port;
            try
            {
                await using var duplicate = TelegramProxy.Start(relayPort, Secret, true);
                throw new Exception("Port collision accepted");
            }
            catch (SocketException) { }

            var server = FakeServerAsync();
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, relayPort, token);
            var (init, encrypt, decrypt) = BuildClient(-2, Convert.FromHexString(Secret));
            using (encrypt)
            using (decrypt)
            {
                var stream = client.GetStream();
                await stream.WriteAsync(init, token);
                byte[] packet = [8, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8];
                encrypt.Apply(packet);
                await stream.WriteAsync(packet.AsMemory(0, 2), token);
                await stream.WriteAsync(packet.AsMemory(2), token);
                var reply = new byte[12];
                await stream.ReadExactlyAsync(reply, token);
                decrypt.Apply(reply);
                Require(reply.SequenceEqual(new byte[] { 8, 0, 0, 0, 8, 7, 6, 5, 4, 3, 2, 1 }), "Reverse relay encryption");
                Require(proxy.Stats.Failed == 1 && (webSocket ? proxy.Stats.WebSocket : proxy.Stats.Tcp) == 1, "Session statistics");
                await proxy.DisposeAsync().AsTask().WaitAsync(token);
                Require(await stream.ReadAsync(new byte[1], token) == 0, "Proxy stop closes the client");
            }
            await server.WaitAsync(token);
            await using var restarted = new TelegramProxy(relayPort, Secret, (_, _) => throw new Exception("Not needed"));
            Require(restarted.Running, "Listen again after stop");
            Console.WriteLine($"Telegram {(webSocket ? "WebSocket" : "TCP")} relay, wrong key, busy port, stop and restart passed.");
        }
        finally { fixture.Stop(); }

        async Task FakeServerAsync()
        {
            using var socket = await fixture.AcceptTcpClientAsync(token);
            var ws = webSocket ? await AcceptWebSocketAsync(socket.GetStream(), token) : null;
            using TelegramConnection upstream = ws != null
                ? new TelegramWebSocketConnection(ws)
                : new TelegramTcpConnection(socket);
            var init = new byte[64];
            if (ws != null) await ReadMessageAsync(ws, init, token);
            else await ReadAsync(upstream, init, token);
            var seed = init[8..56];
            using var fromRelay = Cipher(seed, []);
            using var toRelay = Cipher(seed.Reverse().ToArray(), []);
            fromRelay.Apply(init);
            Require(BinaryPrimitives.ReadUInt32LittleEndian(init.AsSpan(56)) == Padded &&
                BinaryPrimitives.ReadInt16LittleEndian(init.AsSpan(60)) == -2, "Upstream obfuscation header");
            var data = new byte[12];
            if (ws != null) await ReadMessageAsync(ws, data, token);
            else await ReadAsync(upstream, data, token);
            fromRelay.Apply(data);
            Require(data.SequenceEqual(new byte[] { 8, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }), "Forward relay encryption");
            Array.Reverse(data, 4, 8);
            toRelay.Apply(data);
            await upstream.WriteAsync(data, true, token);
            try { await upstream.ReadAsync(new byte[1], token); }
            catch (WebSocketException) { /* Closing a proxy aborts network sessions. */ }
        }
    }

    private static async Task<WebSocket> AcceptWebSocketAsync(NetworkStream stream, CancellationToken token)
    {
        using var request = new MemoryStream();
        var next = new byte[1];
        while (request.Length < 8192)
        {
            await stream.ReadExactlyAsync(next, token);
            request.WriteByte(next[0]);
            if (request.Length >= 4 && request.GetBuffer().AsSpan((int)request.Length - 4, 4).SequenceEqual("\r\n\r\n"u8)) break;
        }
        var lines = Encoding.ASCII.GetString(request.ToArray()).Split("\r\n");
        Require(lines[0] == "GET /apiws HTTP/1.1" && lines.Any(l => l.Equals("Sec-WebSocket-Protocol: binary", StringComparison.OrdinalIgnoreCase)), "WebSocket URL and subprotocol");
        string key = lines.Single(l => l.StartsWith("Sec-WebSocket-Key: ", StringComparison.OrdinalIgnoreCase)).Split(' ')[1];
        string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {accept}\r\nSec-WebSocket-Protocol: binary\r\n\r\n"), token);
        return WebSocket.CreateFromStream(stream, isServer: true, subProtocol: "binary", TimeSpan.FromSeconds(10));
    }

    private static async Task ReadAsync(TelegramConnection connection, Memory<byte> output, CancellationToken token)
    {
        while (!output.IsEmpty)
        {
            int count = await connection.ReadAsync(output, token);
            if (count == 0) throw new EndOfStreamException();
            output = output[count..];
        }
    }

    private static async Task ReadMessageAsync(WebSocket socket, Memory<byte> output, CancellationToken token)
    {
        while (!output.IsEmpty)
        {
            var chunk = await socket.ReceiveAsync(output, token);
            Require(chunk.MessageType == WebSocketMessageType.Binary && chunk.Count > 0, "Binary Telegram message");
            output = output[chunk.Count..];
            Require(chunk.EndOfMessage == output.IsEmpty, "WebSocket preserves MTProto packet boundaries");
        }
    }

    private static async Task VerifyTelegramAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        await using var proxy = new TelegramProxy(0, Secret, (dc, ct) => TelegramRoutes.ConnectAsync(dc, allowTcp: false, ct));
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port, token);
        var (header, send, receive) = BuildClient(2, Convert.FromHexString(Secret));
        using (send)
        using (receive)
        {
            var socket = client.GetStream();
            await socket.WriteAsync(header, token);
            var packet = new byte[44];
            BinaryPrimitives.WriteInt32LittleEndian(packet, 40);
            BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(12), DateTimeOffset.UtcNow.ToUnixTimeSeconds() << 32 | 0x10000000);
            BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(20), 20);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(24), 0xbe7e8ef1); // req_pq_multi
            byte[] nonce = RandomNumberGenerator.GetBytes(16);
            nonce.CopyTo(packet, 28);
            send.Apply(packet);
            await socket.WriteAsync(packet, token);
            var length = new byte[4];
            await socket.ReadExactlyAsync(length, token);
            receive.Apply(length);
            int size = BinaryPrimitives.ReadInt32LittleEndian(length);
            Require(size is >= 40 and <= 65536, "Telegram response length");
            var result = new byte[size];
            await socket.ReadExactlyAsync(result, token);
            receive.Apply(result);
            Require(BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(20)) == 0x05162463 && result.AsSpan(24, 16).SequenceEqual(nonce),
                "Telegram DC2 returned resPQ for the request nonce");
        }
        Require(proxy.Stats.WebSocket == 1 && proxy.Stats.Tcp == 0, "Live WebSocket route");
        Console.WriteLine("Telegram DC2 returned resPQ through the local proxy over WSS.");
    }

    private static (byte[] Header, AesCounter Send, AesCounter Receive) BuildClient(short dc, byte[] secret)
    {
        byte[] plain = RandomNumberGenerator.GetBytes(64);
        plain[0] = 0x71;
        var material = plain[8..56];
        var send = Cipher(material, secret);
        var receive = Cipher(material.Reverse().ToArray(), secret);
        BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(56), Padded);
        BinaryPrimitives.WriteInt16LittleEndian(plain.AsSpan(60), dc);
        byte[] wire = (byte[])plain.Clone();
        send.Apply(wire);
        plain.AsSpan(0, 56).CopyTo(wire);
        return (wire, send, receive);
    }

    private static AesCounter Cipher(byte[] material, byte[] secret) =>
        new(secret.Length == 0 ? material[..32] : SHA256.HashData(material[..32].Concat(secret).ToArray()), material[32..]);

    private static void Require(bool ok, string context) { if (!ok) throw new Exception(context); }
}
