using System.Security.Cryptography;

namespace Relay;

internal sealed class AesCounter : IDisposable
{
    private readonly Aes aes = Aes.Create();
    private readonly ICryptoTransform cipher;
    private readonly byte[] counter;
    private readonly byte[] input = new byte[256];
    private readonly byte[] output = new byte[256];
    private int position;
    private int end;

    public AesCounter(ReadOnlySpan<byte> key, ReadOnlySpan<byte> iv)
    {
        counter = iv.ToArray();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        var material = key.ToArray();
        try { aes.Key = material; cipher = aes.CreateEncryptor(); }
        finally { CryptographicOperations.ZeroMemory(material); }
    }

    public void Apply(Span<byte> data)
    {
        while (!data.IsEmpty)
        {
            if (position == end)
            {
                end = Math.Min(input.Length, ((data.Length - 1) / 16 + 1) * 16);
                for (int offset = 0; offset < end; offset += 16)
                {
                    counter.CopyTo(input, offset);
                    for (int i = counter.Length - 1; i >= 0; i--)
                        if (++counter[i] != 0) break;
                }
                cipher.TransformBlock(input, 0, end, output, 0);
                position = 0;
            }
            int count = Math.Min(end - position, data.Length);
            for (int i = 0; i < count; i++) data[i] ^= output[position + i];
            data = data[count..];
            position += count;
        }
    }

    public void Dispose()
    {
        cipher.Dispose();
        aes.Dispose();
        CryptographicOperations.ZeroMemory(counter);
        CryptographicOperations.ZeroMemory(input);
        CryptographicOperations.ZeroMemory(output);
    }
}
