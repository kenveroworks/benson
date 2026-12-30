using System.Text.Json;

namespace Benson.Core.Updates;

/// <summary>
/// What a release brings, in a few short lines for the people who use it.
///
/// <c>Resources/Shared/whats-new.json</c> holds them for every system. A copy that was just updated shows its own. The
/// release also puts them into the signed benson-update.json (<see cref="UpdateManifest"/>), so an older copy can say what a
/// newer version brings before it updates.
/// </summary>
public sealed class UpdateNotes
{
    internal const string Resource = "Benson.Shared.whats-new.json";
    /// <summary>Seven, and "And more" when something was left out.</summary>
    public const int MostLines = 8;
    public const int LongestLine = 120;

    public UpdateNotes(string version, string? important = null, IEnumerable<string>? lines = null)
    {
        Version = version;
        Important = Clean(important ?? string.Empty) is { Length: > 0 } reason ? reason : null;
        Lines = [.. (lines ?? []).Select(Clean).Where(static l => l.Length > 0).Take(MostLines)];
    }

    public string Version { get; }
    /// <summary>What this update mends that should not wait, as a sentence. Null for every other update.</summary>
    public string? Important { get; }
    public IReadOnlyList<string> Lines { get; }

    /// <summary>1.2 for 1.2.0.</summary>
    public string ShortVersion => Version.Split('.') is [var major, var minor, "0"] ? $"{major}.{minor}" : Version;

    private static string Clean(string text)
    {
        string line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= LongestLine ? line : line[..(char.IsHighSurrogate(line[LongestLine - 1]) ? LongestLine - 1 : LongestLine)];
    }

    /// <summary>The lines inside this app, under the version it has.</summary>
    public static UpdateNotes Own(string version, string? platform = null)
    {
        using var file = typeof(UpdateNotes).Assembly.GetManifestResourceStream(Resource);
        if (file is null) return new UpdateNotes(version);
        using var words = JsonDocument.Parse(file);
        return In(words.RootElement, version, platform ?? UpdatePlatform.Current);
    }

    /// <summary>What a file says about a version. Whatever is missing or makes no sense there is left out.</summary>
    /// <param name="platform">Such as "win-x64".</param>
    internal static UpdateNotes In(JsonElement words, string version, string platform)
    {
        if (words.ValueKind != JsonValueKind.Object) return new UpdateNotes(version);
        string system = platform.StartsWith("win", StringComparison.Ordinal) ? "windows" : platform.StartsWith("osx", StringComparison.Ordinal) ? "mac" : "linux";
        string? important = words.TryGetProperty("important", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;
        var lines = words.TryGetProperty(system, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(static l => l.ValueKind == JsonValueKind.String).Select(static l => l.GetString()!) : [];
        return new UpdateNotes(version, important, lines);
    }
}
