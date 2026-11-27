using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Relay;

internal readonly record struct TelegramDestination(int Dc, bool Media, bool Test);

internal sealed class MtProtoTransport : IDisposable
{
    internal const int HeaderSize = 64;
    private const int KeyOffset = 8;
    private const int KeyMaterialSize = 48;
    private const int TagOffset = 56;
    private const int MaxPacket = 16 * 1024 * 1024;
    private const uint Abridged = 0xefefefef;
    private const uint Intermediate = 0xeeeeeeee;
    private const uint Padded = 0xdddddddd;

    public TelegramDestination Destination { get; }
    public byte[] UpstreamHeader { get; }
    private readonly uint tag;
    private readonly AesCounter clientRead, clientWrite, upstreamRead, upstreamWrite;

    private MtProtoTransport(TelegramDestination destination, uint tag, AesCounter clientRead, AesCounter clientWrite)
    {
        Destination = destination;
        this.tag = tag;
        this.clientRead = clientRead;
        this.clientWrite = clientWrite;
        UpstreamHeader = CreateHeader();
        var material = UpstreamHeader.AsSpan(KeyOffset, KeyMaterialSize);
        upstreamWrite = CreateCipher(material, []);
        Span<byte> reversed = stackalloc byte[KeyMaterialSize];
        material.CopyTo(reversed);
        reversed.Reverse();
        upstreamRead = CreateCipher(reversed, []);

        Span<byte> encrypted = stackalloc byte[HeaderSize];
        UpstreamHeader.CopyTo(encrypted);
        BinaryPrimitives.WriteUInt32LittleEndian(encrypted[TagOffset..], tag);
        BinaryPrimitives.WriteInt16LittleEndian(encrypted[(TagOffset + 4)..], (short)(destination.Media ? -destination.Dc : destination.Dc));
        upstreamWrite.Apply(encrypted);
        encrypted[TagOffset..].CopyTo(UpstreamHeader.AsSpan(TagOffset));
    }

    public static MtProtoTransport? Accept(ReadOnlySpan<byte> header, ReadOnlySpan<byte> secret)
    {
        if (header.Length != HeaderSize || secret.Length != 16) return null;
        var material = header.Slice(KeyOffset, KeyMaterialSize);
        var decrypt = CreateCipher(material, secret);
        Span<byte> data = stackalloc byte[HeaderSize];
        header.CopyTo(data);
        decrypt.Apply(data);
        uint tag = BinaryPrimitives.ReadUInt32LittleEndian(data[TagOffset..]);
        int signedDc = BinaryPrimitives.ReadInt16LittleEndian(data[(TagOffset + 4)..]);
        int dc = Math.Abs(signedDc);
        bool test = dc >= 10000;
        var destination = new TelegramDestination(test ? dc - 10000 : dc, signedDc < 0, test);
        if (tag is not (Abridged or Intermediate or Padded) || !TelegramRoutes.IsKnown(destination))
        {
            decrypt.Dispose();
            return null;
        }
        Span<byte> reversed = stackalloc byte[KeyMaterialSize];
        material.CopyTo(reversed);
        reversed.Reverse();
        return new(destination, tag, decrypt, CreateCipher(reversed, secret));
    }

    private static AesCounter CreateCipher(ReadOnlySpan<byte> material, ReadOnlySpan<byte> secret)
    {
        if (secret.IsEmpty) return new(material[..32], material[32..]);
        Span<byte> seed = stackalloc byte[48];
        Span<byte> key = stackalloc byte[32];
        material[..32].CopyTo(seed);
        secret.CopyTo(seed[32..]);
        SHA256.HashData(seed, key);
        try { return new(key, material[32..]); }
        finally { CryptographicOperations.ZeroMemory(seed); CryptographicOperations.ZeroMemory(key); }
    }

    private static byte[] CreateHeader()
    {
        byte[] header = new byte[HeaderSize];
        do { RandomNumberGenerator.Fill(header); }
        while (header[0] == 0xef ||
            BinaryPrimitives.ReadUInt32LittleEndian(header) is
                0x44414548 or 0x54534f50 or 0x20544547 or 0x4954504f or 0xeeeeeeee or 0xdddddddd or 0x02010316 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) == 0);
        return header;
    }

    public void Send(Span<byte> data) { clientRead.Apply(data); upstreamWrite.Apply(data); }
    public void Receive(Span<byte> data) { upstreamRead.Apply(data); clientWrite.Apply(data); }

    // Telegram WebSocket messages carry complete MTProto transport packets, even when
    // a single packet arrives in several TCP reads.
    public async Task SendWebSocketAsync(Stream client, TelegramConnection upstream, CancellationToken token)
    {
        var header = new byte[4];
        var buffer = new byte[32 * 1024];
        while (await client.ReadAsync(header.AsMemory(0, 1), token) != 0)
        {
            clientRead.Apply(header.AsSpan(0, 1));
            int headerLength = tag != Abridged || (header[0] & 0x7f) == 0x7f ? 4 : 1;
            if (headerLength == 4)
            {
                await client.ReadExactlyAsync(header.AsMemory(1, 3), token);
                clientRead.Apply(header.AsSpan(1, 3));
            }
            int remaining = tag == Abridged
                ? (headerLength == 1 ? header[0] & 0x7f : header[1] | header[2] << 8 | header[3] << 16) * 4
                : (int)(BinaryPrimitives.ReadUInt32LittleEndian(header) & 0x7fffffff);
            if (remaining is <= 0 or > MaxPacket) throw new InvalidDataException("MTProto packet size");
            upstreamWrite.Apply(header.AsSpan(0, headerLength));
            await upstream.WriteAsync(header.AsMemory(0, headerLength), end: false, token);
            while (remaining > 0)
            {
                int count = await client.ReadAsync(buffer.AsMemory(0, Math.Min(remaining, buffer.Length)), token);
                if (count == 0) throw new EndOfStreamException();
                remaining -= count;
                Send(buffer.AsSpan(0, count));
                await upstream.WriteAsync(buffer.AsMemory(0, count), remaining == 0, token);
            }
        }
    }

    public void Dispose()
    {
        clientRead.Dispose();
        clientWrite.Dispose();
        upstreamRead.Dispose();
        upstreamWrite.Dispose();
    }
}
