using System.Text.Json;
using Benson.Core.Accessibility;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>What a spoken name can mean on this computer: installed apps, well-known sites, the sites this user opens, and what is open.</summary>
internal static class NameCatalog
{
    // ---------------- sites and apps ----------------

    /// <summary>Sites asked for by name, besides the ones <see cref="VoiceCommandParsers.ResolveSiteOrAppTarget"/> opens at once. An installed app with the same name comes first.</summary>
    internal static readonly (string Name, string Url)[] MoreSites =
    [
        ("Pinterest", "https://www.pinterest.com"), ("eBay", "https://www.ebay.com"), ("Etsy", "https://www.etsy.com"),
        ("Quora", "https://www.quora.com"), ("Medium", "https://medium.com"), ("Substack", "https://substack.com"),
        ("Hulu", "https://www.hulu.com"), ("Canva", "https://www.canva.com"), ("Duolingo", "https://www.duolingo.com"),
        ("Kaggle", "https://www.kaggle.com"), ("Imgur", "https://imgur.com"), ("Tumblr", "https://www.tumblr.com"),
        ("TikTok", "https://www.tiktok.com"), ("Supabase", "https://supabase.com"), ("Hacker News", "https://news.ycombinator.com"),
        ("Airbnb", "https://www.airbnb.com"), ("IMDb", "https://www.imdb.com"), ("Replit", "https://replit.com"),
        ("Behance", "https://www.behance.net"), ("Dribbble", "https://dribbble.com"), ("Facebook", "https://www.facebook.com"),
        ("Bluesky", "https://bsky.app"), ("Stack Overflow", "https://stackoverflow.com"), ("Hugging Face", "https://huggingface.co"),
        ("Product Hunt", "https://www.producthunt.com"), ("Gemini", "https://gemini.google.com"), ("Perplexity", "https://www.perplexity.ai"),
        ("Google Maps", "https://maps.google.com"), ("Google Photos", "https://photos.google.com"), ("Google Translate", "https://translate.google.com")
    ];

    /// <summary>Names of the sites that open at once, spelled the way they are written.</summary>
    internal static readonly string[] InstantSites =
    [
        "X", "Twitter", "YouTube", "Gmail", "GitHub", "Reddit", "LinkedIn", "ChatGPT", "Claude", "Google", "Google Calendar",
        "CrazyGames", "Twitch", "Netflix", "Amazon", "Instagram", "Wikipedia", "Linear", "Vercel", "Stripe", "Google Docs",
        "Google Drive", "Google Sheets"
    ];

    /// <param name="opened">How often each site was opened, by its address. See <see cref="OpenedSites"/>.</param>
    public static List<NamedThing> Sites(IReadOnlyDictionary<string, double> opened)
    {
        var sites = new List<NamedThing>();
        var hosts = new HashSet<string>();
        double most = opened.Values.DefaultIfEmpty().Max();
        double Habit(double count) => most > 0 ? count / most : 0;
        void Add(string name, string url)
        {
            string host = HostOf(url);
            double count = opened.GetValueOrDefault(host);
            hosts.Add(host);
            sites.Add(new(name, count > 0 ? NamePlace.Mine : NamePlace.KnownSite, new(NamedTargetKind.Site, url), Habit(count)));
        }
        foreach (string name in InstantSites)
            if (VoiceCommandParsers.ResolveSiteOrAppTarget(name) is { Kind: SpeculativeTargetKind.Url } site) Add(name, site.Value);
        foreach (var (name, url) in MoreSites) Add(name, url);
        // Sites with no name here go by their address: "example.dev" is "example".
        foreach (var (host, count) in opened)
            if (!hosts.Contains(host))
                sites.AddRange(NameMatcher.NamesIn(host).Where(n => n != host).Select(n => new NamedThing(n, NamePlace.Mine, new(NamedTargetKind.Site, $"https://{host}"), Habit(count), host)));
        return sites;
    }

    public static string HostOf(string url)
    {
        string host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : string.Empty;
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    public static List<NamedThing> Apps(IEnumerable<string> installed, IReadOnlySet<string> excluded, bool privacyOn) =>
        [.. installed.Where(n => n.Length > 0 && !(privacyOn && PrivacyAppPolicy.IsPrivacyBlocked(n, string.Empty, excluded))).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(static n => new NamedThing(n, NamePlace.Mine, new(NamedTargetKind.App, n)))];

    // ---------------- what is on screen and open ----------------

    /// <summary>Roles that lead somewhere when pressed. A switch or a text field is never pressed for a name.</summary>
    private static readonly HashSet<string> LeadsSomewhere =
    [
        "link", "hyperlink", "button", "pushbutton", "tab", "tabitem", "pagetab", "radiobutton", "row", "tablerow", "dataitem", "cell", "tablecell",
        "menuitem", "listitem", "treeitem", "option"
    ];

    /// <summary>The names in every label on screen. What lies under something else is left out: a click there would hit that.</summary>
    public static List<NamedThing> OnScreen(IEnumerable<AXNodeSnapshot> elements) =>
        [.. elements.Where(static e => e.IsEnabled != false && !e.IsCovered && LeadsSomewhere.Contains(TargetResolver.NormalizedRole(e.Role))).SelectMany(static e =>
            NameMatcher.NamesIn(e.Title).DistinctBy(NameMatcher.Joined).Select(n => new NamedThing(n, NamePlace.OnScreen, new(NamedTargetKind.Element, string.Empty, e.Id), 0, e.Title)))];

    /// <summary>The names a title is made of: "Home / X", "work — caffeinate ◂ claude — 80×24" (a terminal, with what runs in it).</summary>
    public static List<string> NamesInTitle(string title) =>
        [.. title.Split(["|", "·", "—", "–", "◂", "▸", " - ", " / "], StringSplitOptions.None).SelectMany(NameMatcher.NamesIn)];

    /// <summary>Open windows, by title and by app. A browser's windows count by app only: its page can be one of a hidden site.</summary>
    public static List<NamedThing> Windows(IEnumerable<OpenWindow> windows) =>
        [.. windows.SelectMany(static w =>
        {
            string app = w.App.AppName;
            if (IsBrowser(w)) return [new NamedThing(app, NamePlace.Tab, new(NamedTargetKind.Window, app))];
            string shown = w.Title.Length == 0 ? app : $"{(w.Title.Length > 48 ? w.Title[..48] : w.Title)}, {app}";
            return NamesInTitle(w.Title).Prepend(app).Where(static n => n.Length > 0).Select(n => new NamedThing(n, NamePlace.Tab, new(NamedTargetKind.Window, shown), 0, shown));
        })];

    public static bool IsBrowser(OpenWindow window) => SafetyGate.IsBrowserApp(window.App.AppName) || SafetyGate.IsBrowserApp(window.App.ProcessName);

    // ---------------- for the model ----------------

    /// <summary>"Krita (app), critter.example (site)": what a name that was not found sounds like.</summary>
    public static string List(IEnumerable<NamedThing> things) => string.Join(", ", things.Select(static t => $"\"{Short(t.Shown)}\" ({t.Target.Kind switch
    {
        NamedTargetKind.Element => "on screen",
        NamedTargetKind.Tab => "open tab",
        NamedTargetKind.Window => "open window",
        NamedTargetKind.App => "app",
        NamedTargetKind.MiniApp => "mini app",
        _ => "site"
    }})"));

    public static string NotFound(string heard, IEnumerable<NamedThing> closest) => $"NOTHING IS CALLED \"{Short(heard)}\". It sounds like: {List(closest)}.";

    internal static string Short(string text) => text.Length > 60 ? text[..60] : text;
}

/// <summary>
/// How often each site was opened through Benson, so a tie goes to one the user knows. Only the site's address and a count,
/// on this computer, never sent anywhere; hidden sites, banks and password managers are left out.
/// </summary>
/// <param name="filePath">Null keeps nothing, for a run that nobody goes on with.</param>
public sealed class OpenedSites(string? filePath)
{
    internal const int Most = 60;

    private readonly object _lock = new();
    private Dictionary<string, double>? _sites;

    internal IReadOnlyDictionary<string, double> All()
    {
        lock (_lock) return new Dictionary<string, double>(Read());
    }

    internal void Record(string url, bool isHidden)
    {
        string host = NameCatalog.HostOf(url);
        if (isHidden || !host.Contains('.') || !host.Any(char.IsLetter)) return;
        lock (_lock)
        {
            var sites = Read();
            // Older visits fade, so a habit that ended stops counting.
            foreach (string name in sites.Keys.ToList()) sites[name] *= 0.99;
            sites[host] = sites.GetValueOrDefault(host) + 1;
            foreach (string name in sites.Where(s => s.Key != host).OrderBy(static s => s.Value).Take(sites.Count - Most).Select(static s => s.Key).ToList()) sites.Remove(name);
            if (filePath is null) return;
            try
            {
                if (Path.GetDirectoryName(filePath) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
                File.WriteAllText(filePath, JsonSerializer.Serialize(sites));
            }
            // It only breaks ties.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private Dictionary<string, double> Read()
    {
        if (_sites is not null) return _sites;
        try { _sites = filePath is null ? [] : JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(filePath)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return _sites ??= [];
    }
}
