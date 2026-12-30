namespace Benson.Core.Security;

/// <summary>
/// Which sites count as asked for by the user, for the guard that asks before a link after web content. A page could be
/// behind a site the user did not name. A site they did name counts under its other addresses too ("take me to X" may open
/// twitter.com), and by what they call it: "take me to crazy games" names crazygames.com. Nothing here guesses or opens an
/// address. The same rules as <c>RequestedSitePolicy</c> on the Mac.
/// </summary>
/// <remarks>What the user said is kept next to the hosts they named, as <c>name:</c> entries in the same set.</remarks>
public static class RequestedSitePolicy
{
    private const string NamePrefix = "name:";

    /// <summary>One site under several addresses. Shorteners that can point anywhere (t.co, bit.ly) are never listed.</summary>
    private static readonly string[][] SameSites =
    [
        ["x.com", "twitter.com"],
        ["youtube.com", "youtu.be", "youtube-nocookie.com"],
        ["reddit.com", "redd.it"],
        ["facebook.com", "fb.com", "messenger.com"],
        ["instagram.com", "instagr.am"],
        ["chatgpt.com", "chat.openai.com"],
        ["gmail.com", "mail.google.com"],
        ["discord.com", "discord.gg", "discordapp.com"],
        ["whatsapp.com", "wa.me"],
        ["spotify.com", "spoti.fi"],
        ["amazon.com", "amzn.com", "amzn.to"],
        ["gemini.google.com", "bard.google.com"],
        ["wikipedia.org", "wikimedia.org"]
    ];

    /// <summary>Endings of two parts, so that the name in "bbc.co.uk" is "bbc".</summary>
    private static readonly HashSet<string> TwoPartEndings = new(StringComparer.Ordinal)
    {
        "co.uk", "org.uk", "ac.uk", "gov.uk", "com.au", "net.au", "org.au", "co.nz", "co.jp", "ne.jp", "or.jp",
        "com.br", "com.mx", "co.in", "co.za", "com.sg", "com.tr", "com.cn", "com.hk", "co.kr", "com.ar", "co.il"
    };

    /// <summary>Words that never name a site on their own: "take me to" does not name me.com.</summary>
    private static readonly HashSet<string> NeverNames = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "to", "me", "my", "i", "you", "your", "we", "us", "our", "it", "its", "this", "that",
        "these", "those", "and", "or", "but", "then", "so", "of", "on", "in", "at", "for", "from", "with",
        "into", "onto", "up", "down", "over", "out", "off", "by", "as", "is", "are", "be", "do", "can", "could",
        "would", "will", "please", "now", "just", "some", "any", "all", "new", "go", "get", "take", "open",
        "visit", "launch", "start", "show", "bring", "pull", "head", "navigate", "switch", "find", "search",
        "look", "play", "watch", "check", "use", "let", "lets", "want", "need", "like", "site",
        "website", "page", "app", "tab", "web", "online", "hey", "ok", "okay", "benson", "jarvis", "um", "uh"
    };

    private const int LongestName = 4;

    /// <summary>Whose address it is: "example.co.uk" for "accounts.example.co.uk".</summary>
    internal static string SiteOf(string host)
    {
        string low = host.Trim().ToLowerInvariant().TrimEnd('.');
        if (low.StartsWith("www.", StringComparison.Ordinal)) low = low[4..];
        var labels = low.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('.', labels.TakeLast(TwoPartEndings.Contains(string.Join('.', labels.TakeLast(2))) ? 3 : 2));
    }

    /// <summary>The user's own words ask to open a site, without saying which: "go to the site they mention".</summary>
    public static bool AsksForASite(string? command)
    {
        var words = OutboundSendPolicy.Words(command);
        for (int i = 0; i < words.Count; i++)
        {
            if (words[i] is "open" or "go" or "visit" or "take" or "bring" or "show" or "launch" && !SubmitPolicy.IsHeldBack(words, i) &&
                words.Skip(i + 1).Take(6).Any(w => w is "site" or "website" or "link" or "page" or "homepage" or "url")) return true;
        }
        return false;
    }

    /// <summary>
    /// The names a command says, for the set of allowed hosts: each word, and two to four of them in a row as one, unless
    /// the first or the last of them never names a site.
    /// </summary>
    public static IEnumerable<string> SpokenNames(string? command)
    {
        var words = OutboundSendPolicy.Words(command);
        for (int from = 0; from < words.Count; from++)
        {
            if (NeverNames.Contains(words[from])) continue;
            for (int count = 1; count <= LongestName && from + count <= words.Count; count++)
            {
                if (NeverNames.Contains(words[from + count - 1])) continue;
                string name = string.Concat(words.Skip(from).Take(count));
                if (name.Length is < 3 or > 63 || (count == 1 && name.All(char.IsNumber))) continue;
                yield return NamePrefix + name;
            }
        }
    }

    /// <summary>The host is one the user named, or part of it, or the same site under another address.</summary>
    public static bool IsAllowed(string host, IReadOnlySet<string> allowed)
    {
        string canonical = Canonical(host);
        return canonical.Length > 0 &&
               (allowed.Any(a => !a.StartsWith(NamePrefix, StringComparison.Ordinal) && IsSameSite(canonical, Canonical(a))) ||
                IsSpokenName(canonical, allowed));
    }

    /// <summary>A page title or an app's name holds a name the user said.</summary>
    public static bool NamesSpokenSite(string? text, IReadOnlySet<string> allowed)
    {
        var words = OutboundSendPolicy.Words(text);
        for (int from = 0; from < words.Count; from++)
        {
            for (int count = 1; count <= LongestName && from + count <= words.Count; count++)
            {
                string name = string.Concat(words.Skip(from).Take(count));
                if (name.Length >= 3 && allowed.Contains(NamePrefix + name)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The name in an address: "crazygames" for www.crazy-games.com, "bbc" for bbc.co.uk. Null when something else stands
    /// before it, because that could carry words of the user along.
    /// </summary>
    internal static string? NameIn(string host)
    {
        string[] parts = Canonical(host).Split('.');
        if (parts.Length < 2 || parts.Any(p => p.Length == 0)) return null;
        int ending = parts.Length >= 3 && TwoPartEndings.Contains($"{parts[^2]}.{parts[^1]}") ? 2 : 1;
        string name = parts[0].Replace("-", string.Empty);
        return parts.Length == ending + 1 && name.Length > 0 ? name : null;
    }

    /// <summary>
    /// The user said the name of this site. Its page in one language or for a phone counts (en.wikipedia.org, m.imdb.com):
    /// two letters are too few to carry anything out.
    /// </summary>
    private static bool IsSpokenName(string canonical, IReadOnlySet<string> allowed)
    {
        int dot = canonical.IndexOf('.');
        if (dot > 0 && IsEdition(canonical[..dot]) && NameIn(canonical[(dot + 1)..]) is not null) canonical = canonical[(dot + 1)..];
        return NameIn(canonical) is { } name && allowed.Contains(NamePrefix + name);
    }

    private static bool IsEdition(string part) => part is "m" or "mobile" || (part.Length == 2 && part.All(char.IsAsciiLetter));

    private static bool IsSameSite(string host, string allowed) =>
        allowed.Length > 0 &&
        (IsPartOf(host, allowed) || SameSites.FirstOrDefault(site => site.Any(a => IsPartOf(allowed, a)))?.Any(a => IsPartOf(host, a)) == true);

    private static bool IsPartOf(string host, string site) => host == site || host.EndsWith("." + site, StringComparison.Ordinal);

    /// <summary>Without "www.", in small letters.</summary>
    internal static string Canonical(string host) => SafetyGate.CanonicalHost(host.Trim().TrimEnd('.'));
}
