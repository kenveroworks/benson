using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Benson.Core.Security;

/// <summary>Named entries of a system's secret store that each hold a short text.</summary>
public interface ISecretEntries
{
    bool Write(string name, string value);
    /// <summary>Exactly what was written, or null.</summary>
    string? Read(string name);
    /// <summary>True when it is gone, also when it was never there.</summary>
    bool Delete(string name);
}

/// <summary>
/// Keeps a secret that is too long for one entry. Windows Credential Manager takes at most 2,560 bytes, and the tokens of a
/// ChatGPT sign-in can be longer.
///
/// A short secret is one entry under its own name, as API keys have always been. A long one is cut into parts, and the entry under
/// its name says where they are. New parts go next to the old ones and that entry is written last, so whatever goes wrong on the
/// way, either the old secret or the new one is whole.
/// </summary>
public static class LongSecret
{
    public const int LargestEntry = 2_500;
    private const int MostParts = 40;
    private const string Mark = "benson-parts";

    public static bool Save(ISecretEntries entries, string name, string value)
    {
        var old = Place(entries.Read(name));
        if (Encoding.UTF8.GetByteCount(value) <= LargestEntry && Place(value) is null)
        {
            if (!entries.Write(name, value)) return false;
            if (old is { } unused) Clear(entries, name, unused.Slot);
            return true;
        }
        var parts = Parts(value);
        if (parts.Count > MostParts) return false;
        string slot = old?.Slot == "a" ? "b" : "a";
        for (int index = 0; index < parts.Count; index++)
        {
            if (entries.Write(PartName(name, slot, index), parts[index])) continue;
            Clear(entries, name, slot);
            return false;
        }
        if (!entries.Write(name, string.Join(':', Mark, slot, parts.Count.ToString(CultureInfo.InvariantCulture), Sum(value))))
        {
            Clear(entries, name, slot);
            return false;
        }
        if (old is { } used) Clear(entries, name, used.Slot);
        return true;
    }

    /// <summary>The secret behind what the entry under its name holds. Null when a part of it is missing.</summary>
    public static string? Whole(ISecretEntries entries, string name, string? entry)
    {
        if (Place(entry) is not { } place) return entry;
        var value = new StringBuilder();
        for (int index = 0; index < place.Count; index++)
        {
            if (entries.Read(PartName(name, place.Slot, index)) is not { } part) return null;
            value.Append(part);
        }
        return Sum(value.ToString()) == place.Sum ? value.ToString() : null;
    }

    public static bool Delete(ISecretEntries entries, string name)
    {
        // Parts first: without the entry under its name nobody would find them again.
        bool isGone = true;
        if (Place(entries.Read(name)) is not null) isGone = Clear(entries, name, "a") & Clear(entries, name, "b");
        return entries.Delete(name) && isGone;
    }

    private static bool Clear(ISecretEntries entries, string name, string slot)
    {
        for (int index = 0; index < MostParts && entries.Read(PartName(name, slot, index)) is not null; index++)
            if (!entries.Delete(PartName(name, slot, index))) return false;
        return true;
    }

    private static string PartName(string name, string slot, int index) => string.Create(CultureInfo.InvariantCulture, $"{name}/{slot}{index}");

    private static (string Slot, int Count, string Sum)? Place(string? entry) =>
        entry?.Split(':') is [Mark, "a" or "b", var count, { Length: 64 } sum] parts
            && int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out int known) && known is > 0 and <= MostParts
            ? (parts[1], known, sum) : null;

    private static string Sum(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static List<string> Parts(string value)
    {
        var parts = new List<string>();
        int start = 0, bytes = 0, at = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > LargestEntry)
            {
                parts.Add(value[start..at]);
                (start, bytes) = (at, 0);
            }
            bytes += rune.Utf8SequenceLength;
            at += rune.Utf16SequenceLength;
        }
        parts.Add(value[start..]);
        return parts;
    }
}
