using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using ChaCha = Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305;

namespace Benson.Core.Phone;

/// <summary>
/// Everything between the phone and this computer is sealed with a key that only the two of them have, because a page from the
/// own wifi has no lock of its own. ChaCha20-Poly1305: 12 random bytes, then the sealed text with its tag. What the seal is
/// for ("ask:id", "answer:id:number") is part of it, so one cannot be passed off as another. The page does the same in phone.html.
/// </summary>
internal static class PhoneSeal
{
    public const int KeyBytes = 32, NonceBytes = 12, TagBytes = 16;

    public static byte[] Seal(byte[] key, string about, ReadOnlySpan<byte> text) =>
        Seal(key, about, text, RandomNumberGenerator.GetBytes(NonceBytes));

    internal static byte[] Seal(byte[] key, string about, ReadOnlySpan<byte> text, byte[] nonce)
    {
        var cipher = Cipher(true, key, about, nonce);
        var packed = new byte[NonceBytes + text.Length + TagBytes];
        nonce.CopyTo(packed, 0);
        int done = cipher.ProcessBytes(text, packed.AsSpan(NonceBytes));
        cipher.DoFinal(packed.AsSpan(NonceBytes + done));
        return packed;
    }

    /// <summary>Null when it was sealed with another key, for something else, or changed on the way.</summary>
    public static byte[]? Open(byte[] key, string about, ReadOnlySpan<byte> packed)
    {
        if (packed.Length < NonceBytes + TagBytes) return null;
        var cipher = Cipher(false, key, about, packed[..NonceBytes].ToArray());
        var text = new byte[packed.Length - NonceBytes - TagBytes];
        try
        {
            // Nothing of it is used before the tag is right.
            var room = new byte[packed.Length];
            int done = cipher.ProcessBytes(packed[NonceBytes..], room);
            done += cipher.DoFinal(room.AsSpan(done));
            room.AsSpan(0, done).CopyTo(text);
            return done == text.Length ? text : null;
        }
        catch (InvalidCipherTextException) { return null; }
    }

    private static ChaCha Cipher(bool seals, byte[] key, string about, byte[] nonce)
    {
        var cipher = new ChaCha();
        cipher.Init(seals, new AeadParameters(new KeyParameter(key), TagBytes * 8, nonce, Encoding.UTF8.GetBytes(about)));
        return cipher;
    }

    public static string Text(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static byte[]? Bytes(string? text)
    {
        if (text is null) return null;
        string plain = text.Replace('-', '+').Replace('_', '/');
        try { return Convert.FromBase64String(plain.PadRight(plain.Length + (4 - plain.Length % 4) % 4, '=')); }
        catch (FormatException) { return null; }
    }
}
