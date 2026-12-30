using System.Text.RegularExpressions;
using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>What a command calls the thing that it opens, besides its name.</summary>
internal enum OpenedKind
{
    Untold,
    App,
    /// <summary>A tab, a site.</summary>
    Page
}

/// <summary>The words of a command that opens or goes to one thing, or opens several.</summary>
internal static partial class OpenPhrases
{
    /// <summary>Longest first, so "open up" wins over "open".</summary>
    public static readonly string[] Prefixes =
    [
        "open up ", "open ", "go onto ", "go on ", "go to ", "head to ", "navigate to ", "take me to ", "switch to ", "pull up ", "bring up ",
        "launch ", "start ", "visit ", "show me ", "get on "
    ];

    /// <summary>Those that open something and nothing else. One can also go to a part of a page, or start a timer.</summary>
    private static readonly string[] Opening = ["open up ", "open ", "pull up ", "bring up ", "launch "];

    /// <summary>Courtesy words after the name that are not part of it ("open X please", "open X for me").</summary>
    private static readonly string[] Courtesies = [" for me please", " please", " for me", " right now", " now", " real quick", " quickly", " thanks", " thank you"];
    private static readonly char[] Edges = [.. " \t\r\n.!?,;:"];

    /// <summary>
    /// The site or app that <paramref name="command"/> names, without articles, a trailing "app", "tab" or "site" and polite
    /// words. Null when it does not start with one of <see cref="Prefixes"/>. What only leads into the command is gone already.
    /// </summary>
    public static string? Target(string command) => Target(command, out _);

    private static string? Target(string command, out OpenedKind kind)
    {
        kind = OpenedKind.Untold;
        string cleaned = command.Trim(Edges);
        if (Prefixes.FirstOrDefault(p => cleaned.StartsWith(p, StringComparison.OrdinalIgnoreCase)) is not { } prefix) return null;
        return Bare(cleaned[prefix.Length..], out kind);
    }

    private static string Bare(string target, out OpenedKind kind)
    {
        kind = OpenedKind.Untold;
        target = target.Trim(Edges);
        foreach (string article in new[] { "the ", "my " })
            if (target.StartsWith(article, StringComparison.OrdinalIgnoreCase)) target = target[article.Length..].Trim(Edges);
        while (Courtesies.FirstOrDefault(c => target.Length > c.Length && target.EndsWith(c, StringComparison.OrdinalIgnoreCase)) is { } polite)
            target = target[..^polite.Length].Trim(Edges);
        foreach (string suffix in new[] { " app", " tab", " website", " site" })
        {
            if (!target.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            target = target[..^suffix.Length].Trim(Edges);
            kind = suffix == " app" ? OpenedKind.App : OpenedKind.Page;
        }
        return target;
    }

    /// <summary>What a command that only opens one thing says of it. Null for one that goes somewhere, which can be a part of a page.</summary>
    public static Part? App(string command)
    {
        string cleaned = command.Trim(Edges);
        return Opening.FirstOrDefault(o => cleaned.StartsWith(o, StringComparison.OrdinalIgnoreCase)) is { } verb && Name(cleaned) is { } name && Target(cleaned, out var kind) is not null
            ? new(name, cleaned[verb.Length..].Trim(Edges), kind, HasVerb: true) : null;
    }

    private const int MostAtOnce = 5;

    /// <param name="Words">All that was said of it: "my calendar app".</param>
    /// <param name="HasVerb">"Open" stands before it.</param>
    public readonly record struct Part(string Name, string Words, OpenedKind Kind, bool HasVerb);

    /// <summary>
    /// The things in "open Notepad, Paint and my calendar". Null for one thing alone. Whether all of them are something that can
    /// be opened is not decided here: "open Notepad and write a poem" has two as well.
    /// </summary>
    public static List<Part>? Several(string command)
    {
        string cleaned = command.Trim(Edges);
        if (!Opening.Any(o => cleaned.StartsWith(o, StringComparison.OrdinalIgnoreCase))) return null;
        var several = new List<Part>();
        foreach (string part in Between().Split(cleaned))
        {
            string thing = part.Trim(Edges);
            string? verb = Opening.FirstOrDefault(o => thing.StartsWith(o, StringComparison.OrdinalIgnoreCase));
            string words = verb is null ? thing : thing[verb.Length..].Trim(Edges);
            string name = Bare(words, out var kind);
            if (name.Length == 0 || name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 4) return null;
            several.Add(new(name, words, kind, verb is not null));
        }
        return several.Count is > 1 and <= MostAtOnce ? several : null;
    }

    [GeneratedRegex(@"\s*,\s*(?:and\s+)?(?:then\s+|also\s+)?|\s+and\s+(?:then\s+|also\s+)?|\s+&\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Between();

    /// <summary>The name in a command that only opens or goes to one thing ("open critter"), null for anything longer.</summary>
    public static string? Name(string command) =>
        Target(command) is { } target && target.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length is >= 1 and <= 4 && !VoiceCommandParsers.LooksLikeMultiStepGoal(target)
            ? target : null;
}
