using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Phone;

/// <summary>A phone that may use Benson, and how a yes on it is proved.</summary>
public sealed record PairedPhone
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public DateTimeOffset PairedAt { get; init; }
    public DateTimeOffset? SeenAt { get; init; }

    /// <summary>The PIN, hashed with a salt of its own. Typed before a yes where the phone has no lock for web pages.</summary>
    public byte[]? PinSalt { get; init; }
    public byte[]? PinHash { get; init; }
    public int WrongPins { get; init; }

    /// <summary>The public half of what Face ID or the fingerprint unlocks on the phone, and the page it belongs to.</summary>
    public byte[]? PassKey { get; init; }
    public string? PassId { get; init; }
    public string? PassOrigin { get; init; }

    /// <summary>After this many wrong ones in a row it takes a new pairing at the computer.</summary>
    public const int MostWrongPins = 5;
    private const int Rounds = 120_000;

    public bool HasPin => PinHash is not null;
    public bool IsPinLocked => WrongPins >= MostWrongPins;

    /// <summary>Four to eight digits.</summary>
    public static bool IsPin(string? pin) => pin is { Length: >= 4 and <= 8 } && pin.All(char.IsAsciiDigit);

    public PairedPhone WithPin(string pin)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        return this with { PinSalt = salt, PinHash = Hash(pin, salt), WrongPins = 0 };
    }

    /// <summary>Whether it is the PIN, and the phone with the try counted.</summary>
    public (bool IsRight, PairedPhone After) Try(string? pin)
    {
        if (PinHash is null || PinSalt is null || IsPinLocked || !IsPin(pin)) return (false, this);
        bool isRight = CryptographicOperations.FixedTimeEquals(Hash(pin!, PinSalt), PinHash);
        return (isRight, this with { WrongPins = isRight ? 0 : WrongPins + 1 });
    }

    private static byte[] Hash(string pin, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, Rounds, HashAlgorithmName.SHA256, 32);
}

/// <summary>
/// The paired phones. The file says which there are. The key of each comes from one secret, which is kept where the API keys
/// are, so the file alone opens nothing.
/// </summary>
internal sealed class PhoneStore(ISecretStore secrets, string? file)
{
    /// <summary>More than anybody has.</summary>
    public const int Most = 8;
    private readonly object _lock = new();
    private List<PairedPhone>? _phones;
    private byte[]? _secret;

    /// <summary>One was added, changed or removed. On any thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<PairedPhone> All { get { lock (_lock) return [.. Loaded()]; } }

    public PairedPhone? Find(string? id) { lock (_lock) return Loaded().Find(phone => phone.Id == id); }

    public byte[] KeyOf(PairedPhone phone)
    {
        lock (_lock) return HMACSHA256.HashData(Secret(), Encoding.UTF8.GetBytes($"phone:{phone.Id}"));
    }

    /// <summary>False when it could not be kept. It is not paired then.</summary>
    public bool Add(PairedPhone phone)
    {
        lock (_lock)
        {
            if (Loaded().Count >= Most) return false;
            _phones!.Add(phone);
            if (!Save()) { _phones.Remove(phone); return false; }
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Changes a phone that is still there. Null when it is not.</summary>
    public PairedPhone? Change(string id, Func<PairedPhone, PairedPhone> change)
    {
        PairedPhone after;
        lock (_lock)
        {
            int at = Loaded().FindIndex(phone => phone.Id == id);
            if (at < 0) return null;
            after = change(_phones![at]);
            if (after == _phones[at]) return after;
            _phones[at] = after;
            Save();
        }
        Changed?.Invoke();
        return after;
    }

    public void Remove(string id)
    {
        lock (_lock)
        {
            if (Loaded().RemoveAll(phone => phone.Id == id) == 0) return;
            Save();
        }
        Changed?.Invoke();
    }

    private List<PairedPhone> Loaded()
    {
        if (_phones is not null) return _phones;
        try { if (file is not null && File.Exists(file)) _phones = JsonSerializer.Deserialize<List<PairedPhone>>(File.ReadAllBytes(file)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        // Without the secret none of them can open anything.
        if (_phones is null || !secrets.Exists(SecretAccount.Phones)) _phones = [];
        return _phones;
    }

    private byte[] Secret()
    {
        if (_secret is not null) return _secret;
        if (PhoneSeal.Bytes(secrets.Load(SecretAccount.Phones)) is { Length: PhoneSeal.KeyBytes } kept) return _secret = kept;
        byte[] made = RandomNumberGenerator.GetBytes(PhoneSeal.KeyBytes);
        secrets.Save(PhoneSeal.Text(made), SecretAccount.Phones);
        return _secret = made;
    }

    private bool Save()
    {
        Secret();
        return file is null || PrivateFile.Write(file, stream => JsonSerializer.Serialize(stream, _phones));
    }
}
