using System.Text.RegularExpressions;
using Benson.Core.Audio;

namespace Benson.Core.Brain;

/// <summary>
/// The installed app that a part of its name means: "notes" for Sticky Notes, "photoshop" for Adobe Photoshop 2026, "obs" for
/// OBS Studio. No list of apps decides that, only what the apps on this computer are called.
/// </summary>
internal static partial class AppsByPart
{
    /// <summary>How well a name fits, the best last.</summary>
    internal enum Fit
    {
        None,
        /// <summary>It begins that way: "calc", "Calculator".</summary>
        Beginning,
        /// <summary>Its last word, but for the s: "notes", "OneNote".</summary>
        AlmostWord,
        /// <summary>One or more of its words: "writer", "LibreOffice Writer".</summary>
        Word,
        /// <summary>All of it but the version, or the s: "visual studio", "Visual Studio 2022".</summary>
        Name
    }

    internal readonly record struct Found(NameVerdict Verdict, Fit Fit);

    private const int ShortestPart = 3, ShortestBeginning = 4, MostNamed = 4;

    /// <summary>
    /// The one app that fits best. The last word of a name says what an app is, so of several the one with the fewest other
    /// words before it wins ("backup" is Windows Backup, not Windows Server Backup). A single word from the front has to be a
    /// name: "obs" is, while "disk" is as often a disk as Disk Cleanup. When nothing stands out, all that fit are in
    /// <see cref="NameVerdict.Closest"/>.
    /// </summary>
    /// <param name="everyday">Null, or no answer: then every word can be an ordinary one.</param>
    /// <param name="isTheirs">"My notes" can also be a folder or a file. Only an app that is one for notes counts, by its last word.</param>
    /// <param name="saysApp">Otherwise "open link" is about the screen, not about Phone Link.</param>
    public static Found Match(string heard, IEnumerable<NamedThing> things, IEverydayWords? everyday = null, bool isTheirs = false, bool saysApp = false)
    {
        string said = NameMatcher.Joined(heard);
        if (said.Length < ShortestPart || !saysApp && (SpokenPlaces.Kinds.Contains(said) || OpenMicAddressee.IsOnAScreen(said))) return new(NameVerdict.None, Fit.None);
        bool isOneWord = Words(heard).Count == 1;
        var apps = things.Where(static t => t.Target.Kind == NamedTargetKind.App).DistinctBy(static t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(t => (Thing: t, How: HowFits(said, isOneWord, t.Name))).Where(static a => a.How.Fit != Fit.None).ToList();
        if (isTheirs) apps.RemoveAll(static a => !a.How.IsAtEnd || a.How.Fit == Fit.Beginning);
        if (apps.Count == 0) return new(NameVerdict.None, Fit.None);
        var fit = apps.Max(static a => a.How.Fit);
        var best = apps.Where(a => a.How.Fit == fit).OrderBy(static a => a.How.IsAtEnd ? 0 : 1).ThenBy(static a => a.How.Words).ThenBy(static a => a.How.HasMore ? 1 : 0).ToList();
        var (first, how) = best[0];
        bool stands = best.Count == 1 || how.IsAtEnd && fit != Fit.Beginning &&
            (!best[1].How.IsAtEnd || (best[1].How.Words, best[1].How.HasMore ? 1 : 0).CompareTo((how.Words, how.HasMore ? 1 : 0)) > 0);
        bool needsName = isOneWord && (fit == Fit.Beginning || !how.IsAtEnd);
        return new(stands && !(needsName && (everyday?.Contains(heard.Trim()) ?? true)) ? new(first, [first]) : new(null, [.. best.Take(MostNamed).Select(static a => a.Thing)]), fit);
    }

    /// <param name="IsAtEnd">The last words of the name are it.</param>
    /// <param name="HasMore">There is something in brackets: "PowerShell (x86)" comes after "PowerShell".</param>
    private readonly record struct How(Fit Fit, bool IsAtEnd, int Words, bool HasMore);

    private static How HowFits(string said, bool isOneWord, string name)
    {
        string plain = InBrackets().Replace(name, " ");
        bool hasMore = plain != name;
        var words = WithoutVersion(Words(plain));
        // "OneNote" is two words as well.
        var parts = WithoutVersion([.. Words(plain, splitsHumps: true)]);
        if (words.Count == 0) return default;
        string one = Singular(said);
        if (Singular(string.Concat(words)) == one) return new(Fit.Name, true, words.Count, hasMore);
        foreach (var some in new[] { words, parts })
            if (Run(some, w => w == said) is { } isLast) return new(Fit.Word, isLast, some.Count, hasMore);
        foreach (var some in new[] { words, parts })
            if (Run(some, w => Singular(w) == one) == true) return new(Fit.AlmostWord, true, some.Count, hasMore);
        return isOneWord && one.Length >= ShortestBeginning && words.Count == 1 && words[0].StartsWith(one, StringComparison.Ordinal) ? new(Fit.Beginning, true, 1, hasMore) : default;
    }

    /// <summary>Whether some of the words, one after the other, are it: null when none are, true when they are the last.</summary>
    private static bool? Run(List<string> words, Func<string, bool> isIt)
    {
        bool? found = null;
        for (int from = 0; from < words.Count; from++)
        {
            string run = string.Empty;
            for (int to = from; to < words.Count; to++)
            {
                run += words[to];
                if (isIt(run)) found = found == true || to == words.Count - 1;
            }
        }
        return found;
    }

    private static List<string> Words(string text, bool splitsHumps = false) =>
        [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).SelectMany(w => splitsHumps ? Humps().Split(w) : [w]).Select(NameMatcher.Joined).Where(static w => w.Length > 0)];

    private static List<string> WithoutVersion(List<string> words)
    {
        while (words.Count > 1 && words[^1].All(char.IsDigit)) words.RemoveAt(words.Count - 1);
        return words;
    }

    private static string Singular(string word) => word.Length > 3 && word[^1] == 's' && word[^2] != 's' ? word[..^1] : word;

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")]
    private static partial Regex InBrackets();

    /// <summary>Between the words of "OneNote".</summary>
    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})")]
    private static partial Regex Humps();
}
