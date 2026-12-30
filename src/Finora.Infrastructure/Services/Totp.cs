using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Finora.Infrastructure.Services;

/// <summary>Códigos de 6 dígitos das apps de autenticação (RFC 6238: SHA-1, 30 segundos).</summary>
public static class Totp
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static long StepAt(DateTime utc) => new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeSeconds() / 30;

    public static string Code(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(secret, counter);
        var offset = hash[^1] & 0x0F;
        var value = BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(offset, 4)) & 0x7FFFFFFF;
        return (value % 1_000_000).ToString("D6");
    }

    /// <summary>Descodifica base32 (aceita espaços e minúsculas); null se tiver outros caracteres.</summary>
    public static byte[]? DecodeSecret(string? base32)
    {
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in (base32 ?? string.Empty).ToUpperInvariant())
        {
            if (c is ' ' or '-' or '=') continue;
            var value = Alphabet.IndexOf(c);
            if (value < 0) return null;
            buffer = ((buffer << 5) | value) & 0xFFFF;
            bits += 5;
            if (bits < 8) continue;
            bits -= 8;
            bytes.Add((byte)(buffer >> bits));
        }
        return bytes.ToArray();
    }
}
