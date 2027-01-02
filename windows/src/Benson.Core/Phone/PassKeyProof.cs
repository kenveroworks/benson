using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Benson.Core.Phone;

/// <summary>
/// Face ID or the fingerprint, through the phone's browser (WebAuthn). The phone signs a number that this computer made up for
/// one question, and it only does that after it has recognised its owner. ES256 alone, which every phone has.
/// </summary>
internal static class PassKeyProof
{
    private const byte WasThere = 0x01, WasRecognised = 0x04;

    /// <summary>What the phone sends when the key is made: a public key that can be used, made for this page and this number.</summary>
    /// <returns>The page it belongs to, or null.</returns>
    public static string? MadeFor(byte[]? publicKey, byte[]? client, byte[] number)
    {
        if (publicKey is null || Client(client, "webauthn.create", number) is not { } origin) return null;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKey, out int read);
            return read == publicKey.Length && key.KeySize == 256 ? origin : null;
        }
        catch (CryptographicException) { return null; }
    }

    /// <summary>Whether the owner of the phone has just said yes to the question this number was made for.</summary>
    public static bool IsRight(PairedPhone phone, byte[] number, byte[]? about, byte[]? client, byte[]? signature)
    {
        if (phone is not { PassKey: { } publicKey, PassOrigin: { } origin } || about is not { Length: >= 37 } || signature is null) return false;
        if (Client(client, "webauthn.get", number) != origin) return false;
        if (!about.AsSpan(0, 32).SequenceEqual(SHA256.HashData(Encoding.UTF8.GetBytes(new Uri(origin).Host)))) return false;
        if ((about[32] & (WasThere | WasRecognised)) != (WasThere | WasRecognised)) return false;
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKey, out _);
            byte[] signed = [.. about, .. SHA256.HashData(client!)];
            return key.VerifyData(signed, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException) { return false; }
    }

    /// <summary>The page in what the browser says about itself, when it is a locked one and about this number.</summary>
    private static string? Client(byte[]? json, string kind, byte[] number)
    {
        try
        {
            if (json is null || JsonNode.Parse(json) is not JsonObject said) return null;
            if ((string?)said["type"] != kind || PhoneSeal.Bytes((string?)said["challenge"]) is not { } about || !about.AsSpan().SequenceEqual(number)) return null;
            return (string?)said["origin"] is { } origin && Uri.TryCreate(origin, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps ? origin : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return null; }
    }
}
