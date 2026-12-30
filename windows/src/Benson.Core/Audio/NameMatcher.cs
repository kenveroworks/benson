using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Benson.Core.Audio;

/// <summary>Where something was found, most trusted first.</summary>
internal enum NamePlace
{
    OnScreen,
    Tab,
    Mine,
    KnownSite
}

internal enum NamedTargetKind
{
    Element,
    Tab,
    Window,
    App,
    Site,
    /// <summary>One that Benson made for the user.</summary>
    MiniApp
}

/// <param name="Value">The name of the app, the address of the site, the title of the tab or window.</param>
/// <param name="Id">The number of a control on screen.</param>
internal readonly record struct NamedTarget(NamedTargetKind Kind, string Value, int Id = 0);

/// <summary>Something real that a spoken name may mean: a link on screen, an open window, an app or a site.</summary>
/// <param name="Name">The words compared with what was heard.</param>
/// <param name="Habit">How much this user opens it, 0 to 1. Breaks ties, nothing more.</param>
/// <param name="ShownAs">What it is called when Benson names it, when that is not its name.</param>
internal sealed record NamedThing(string Name, NamePlace Place, NamedTarget Target, double Habit = 0, string? ShownAs = null)
{
    public string Shown => ShownAs ?? Name;
}

/// <summary>What a name means. With one thing in <see cref="Closest"/> it may still not be clear: <see cref="One"/> tells.</summary>
/// <param name="One">The one thing that clearly sounds like it.</param>
/// <param name="Closest">What comes closest when none stands out, or the winner alone.</param>
internal sealed record NameVerdict(NamedThing? One, IReadOnlyList<NamedThing> Closest)
{
    public static readonly NameVerdict None = new(null, []);
}

/// <summary>Finds what a misheard name most likely means, by sound, among things that exist. The same rules as on the Mac.</summary>
internal static partial class NameMatcher
{
    /// <summary>A winner is this far ahead of the next different thing.</summary>
    private const double Lead = 0.10;
    /// <summary>A less trusted place wins only when it sounds this much closer.</summary>
    private const double PlaceLead = 0.10;
    /// <summary>Below this a thing is not compared further.</summary>
    private const double WorthComparing = 0.55;
    /// <summary>Below this the closest things are not worth telling the model about.</summary>
    private const double WorthNaming = 0.65;
    private const double HabitWeight = 0.05;
    private const int LongestName = 40;

    /// <summary>
    /// The likeness a clear winner needs. Most for a link on screen: look-alikes sit side by side on a page, and a wrong
    /// click can do something, while a wrong app only has to be closed.
    /// </summary>
    private static double Needed(NamePlace place) => place switch
    {
        NamePlace.OnScreen => 0.80,
        NamePlace.Mine => 0.76,
        _ => 0.78
    };

    /// <param name="withArticle">
    /// "the menu", "my cart": usually an ordinary word, not a name. It has to fit better, and without a clear winner it
    /// stays an ordinary word.
    /// </param>
    public static NameVerdict Match(string heard, IEnumerable<NamedThing> things, bool withArticle = false)
    {
        string said = Joined(heard);
        if (said.Length is 0 or > LongestName) return NameVerdict.None;
        var sounds = SoundMatch.Pronunciations(heard);

        // The best of each thing: one link can be known by its text, its address and its handle.
        var best = new List<(NamedThing Thing, double Score)>();
        foreach (var thing in things)
        {
            double score = Likeness(said, sounds, thing.Name) + thing.Habit * HabitWeight;
            if (score < WorthComparing) continue;
            int at = best.FindIndex(b => b.Thing.Target == thing.Target || Joined(b.Thing.Name) == Joined(thing.Name));
            if (at < 0) best.Add((thing, score));
            else if (thing.Place < best[at].Thing.Place || thing.Place == best[at].Thing.Place && score > best[at].Score)
                best[at] = (thing, Math.Max(score, best[at].Score));
        }
        if (best.Count == 0) return NameVerdict.None;
        best = [.. best.OrderByDescending(static b => b.Score).ThenBy(static b => b.Thing.Place)];

        // Something with exactly that name is what was meant, wherever else sounds like it.
        if (best.Where(b => Joined(b.Thing.Name) == said).OrderBy(static b => b.Thing.Place).FirstOrDefault().Thing is { } exact) return new(exact, [exact]);

        double extra = withArticle ? 0.08 : 0;
        foreach (var place in best.Select(static b => b.Thing.Place).Distinct().Order())
        {
            var here = best.Where(b => b.Thing.Place == place).ToList();
            var top = here[0];
            if (top.Score < Needed(place) + extra || here.Count > 1 && top.Score - here[1].Score < Lead) continue;
            if (best.Any(b => b.Thing.Place > place && b.Score - top.Score >= PlaceLead)) continue;
            if (best.Any(b => b.Thing.Place < place && b.Score >= WorthNaming && top.Score - b.Score < PlaceLead)) continue;
            return new(top.Thing, [top.Thing]);
        }
        return withArticle ? NameVerdict.None : new(null, [.. best.Where(static b => b.Score >= WorthNaming).Take(3).Select(static b => b.Thing)]);
    }

    /// <summary>Sound and spelling together: spelling alone misses "eggs" for "X", sound alone misses names English rules misread.</summary>
    /// <param name="said">What was heard, <see cref="Joined"/>.</param>
    public static double Likeness(string said, IReadOnlyList<string> sounds, string name)
    {
        string written = Joined(name);
        if (written.Length == 0) return 0;
        if (said == written) return 1;
        double sound = SoundMatch.Likeness(sounds, name);
        return Math.Max(sound, (sound + LettersAlike(said, written)) / 2);
    }

    /// <summary>The letters and numbers alone, small and without accents.</summary>
    public static string Joined(string text)
    {
        var joined = new StringBuilder(text.Length);
        foreach (char c in text.Normalize(NormalizationForm.FormKD))
            if ((char.IsLetter(c) || char.IsNumber(c)) && char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) joined.Append(char.ToLowerInvariant(c));
        return joined.ToString();
    }

    private static double LettersAlike(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int keep = diagonal + (a[i - 1] == b[j - 1] ? 0 : 1);
                diagonal = row[j];
                row[j] = Math.Min(keep, Math.Min(row[j], row[j - 1]) + 1);
            }
        }
        return 1 - (double)row[^1] / Math.Max(a.Length, b.Length);
    }

    // ---------------- the names in what is on screen ----------------

    /// <summary>Parts of an address that name nothing.</summary>
    private static readonly HashSet<string> AddressWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "www", "http", "https", "com", "org", "net", "io", "co", "dev", "app", "ai", "gg", "tv", "me", "uk", "edu", "gov",
        "html", "htm", "php", "index", "en", "us", "package", "packages", "user", "users", "u", "r", "in", "p", "status",
        "about", "home", "blog", "search", "watch", "page", "pages", "id", "ref", "utm"
    };

    /// <summary>The names inside one label or address: the label itself, each part of a web address, a handle without its "@".</summary>
    public static List<string> NamesIn(string label)
    {
        string text = label.Trim([.. " \t\r\n\u00A0•·|—–:,;()[]{}\"'"]);
        if (text.Length is 0 or > 300) return [];
        var names = new List<string>();
        void Add(string name)
        {
            name = name.Trim();
            if (name.Any(char.IsLetter) && name.Length <= 48 && !names.Contains(name)) names.Add(name);
        }
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length <= 5) Add(text);
        foreach (string word in words)
        {
            string bare = word.Trim([.. ".,;:!?()[]{}\"'<>"]);
            if (bare is ['@', _, _, ..]) Add(bare[1..]);
            else if (IsAddress(bare))
            {
                foreach (string part in bare.Split('?')[0].Split(['/', '.', ':', '@'], StringSplitOptions.RemoveEmptyEntries))
                    if (part.Length >= 2 && !AddressWords.Contains(part)) Add(part);
            }
        }
        // A longer label: the names inside it are runs of words that start with a capital.
        if (words.Length is > 2 and <= 24)
        {
            var run = new List<string>();
            void Close()
            {
                if (run.Count is > 0 and <= 4 && run.Count < words.Length) Add(string.Join(' ', run));
                run.Clear();
            }
            foreach (string word in words)
            {
                string bare = Edges().Replace(word, string.Empty);
                if (bare.Length > 0 && char.IsUpper(bare[0])) run.Add(bare);
                else Close();
                if (",.;:|)".Contains(word[^1])) Close();
            }
            Close();
        }
        return names;
    }

    [GeneratedRegex(@"^\p{P}+|\p{P}+$")]
    private static partial Regex Edges();

    /// <summary>"github.com/kenveroworks", "https://example.org/a": letters around a dot or a slash, no spaces.</summary>
    internal static bool IsAddress(string word)
    {
        if (word.Contains("://", StringComparison.Ordinal)) return true;
        int dot = word.IndexOf('.');
        return dot > 0 && word.Length - dot > 2 && char.IsLetter(word[dot + 1]) && !word.EndsWith('.');
    }
}
