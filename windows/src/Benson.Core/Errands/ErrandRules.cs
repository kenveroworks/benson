using System.Collections.Immutable;
using System.Text;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;

namespace Benson.Core.Errands;

/// <summary>
/// What a background task does by itself, and what it asks the user first. Nobody watches it all the time, and the pages it
/// reads may try to give it orders. So: what counts is decided here and never by the AI, and a yes comes from a button.
/// The same rules as on the Mac.
/// <para>
/// Searching, opening a page and filling something in are never a question. What may be the user's own is left out instead.
/// Sending, posting, paying, booking, deleting and signing up are always one, also when the task says to do it.
/// </para>
/// </summary>
/// <param name="Own">What the user said for it, in their own words. Empty when it did not come from them.</param>
/// <param name="IsTainted">The task was put into words after Benson had read something of somebody else's.</param>
public sealed record ErrandRules(string Own = "", bool IsTainted = false)
{
    /// <param name="Why">The question, or the reason when it is never done.</param>
    /// <param name="Instead">What the AI is told to do instead. The user is not asked then.</param>
    /// <param name="Once">A yes holds for this press for the rest of the task, see <see cref="Place.Agreed"/>. Null: it is asked each time.</param>
    public sealed record Risk(string Why, bool IsNever = false, string? Instead = null, string? Once = null);

    /// <summary>Where a step happens.</summary>
    public sealed record Place
    {
        public string Host { get; init; } = string.Empty;
        /// <summary>It came encrypted.</summary>
        public bool IsSecure { get; init; } = true;
        public string Title { get; init; } = string.Empty;
        /// <summary>Typed there and not sent yet.</summary>
        public string Typed { get; init; } = string.Empty;
        /// <summary>Where the user signed in or helped, of what it has read, see <see cref="SiteKey(string, bool)"/>.</summary>
        public IReadOnlySet<string> Personal { get; init; } = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>What the user told it on the way, by the site that was open then, see <see cref="SiteKey(string, bool)"/>.</summary>
        public ImmutableDictionary<string, string> Told { get; init; } = ImmutableDictionary<string, string>.Empty;
        /// <summary>The sites that it has sent something to, see <see cref="SiteOf"/>.</summary>
        public ImmutableHashSet<string> SentTo { get; init; } = ImmutableHashSet<string>.Empty;
        /// <summary>The presses that need no second yes.</summary>
        public ImmutableHashSet<string> Agreed { get; init; } = ImmutableHashSet<string>.Empty;
    }

    private const string SearchHost = "duckduckgo.com";
    private const string HoldsAKey = "it holds a password or a key";

    internal const string MayBeTheirs = "it may hold something of the user's";
    private const int LongestPlainText = 80;

    // What the AI hears instead of the user being asked.
    internal static readonly string PlainerSearch = $"say it in at most {LongestPlainText} characters, without e-mail addresses, codes or long numbers";
    internal const string PlainerPage = "open the site's front page and go on from there, or search in a few plain words";
    internal const string LeftOut = "leave it out, or find another way. Only when the task can't be done without it, ask the user for it and type what they answer";

    /// <summary>Why Benson's browser does not go to an address at all, or null.</summary>
    public static string? Refusal(Uri address, Func<string, bool> isHidden)
    {
        string host = address.IsAbsoluteUri ? address.Host : string.Empty;
        if (!WebSearchEngine.IsSafePublicHttpUrl(address)) return $"{(host.Length > 0 ? host : "That address")} is not on the public web, so it was not opened.";
        return isHidden(address.AbsoluteUri) ? $"{(host.Length > 0 ? host : "That site")} is hidden from Benson, so it was not opened." : null;
    }

    /// <param name="press">What a press on the element would send. Null: nobody has asked the page.</param>
    public Risk? RiskOf(ErrandStep step, PageElement? element, Place place, ErrandPress? press = null)
    {
        switch (step.Op)
        {
            case "search":
                return Carrying(step.Text ?? string.Empty, SearchHost, isSecure: true, place, PlainerSearch);
            case "open":
                if (Errand.AddressOf(step) is not { } url) return null;
                if (SafetyGate.ContainsSecretRawOrDecoded(url.AbsoluteUri)) return new Risk(HoldsAKey, IsNever: true);
                // A name in front of the site's own can carry something as well as the rest can.
                if (SafetyGate.HostLooksLikeEncodedData(url.Host) && (IsTainted || place.Personal.Count > 0 || Heard(url.Host, IsSecure(url), place).Elsewhere.Count > 0)) return new Risk(MayBeTheirs, Instead: PlainerPage);
                string front = url.Host.ToLowerInvariant().Replace(SiteOf(url.Host), string.Empty, StringComparison.Ordinal).Replace("www.", string.Empty, StringComparison.Ordinal);
                string all = string.Join(' ', front, Unescaped(Unescaped(url.AbsolutePath)), Unescaped(url.Query.TrimStart('?')), Unescaped(url.Fragment.TrimStart('#')));
                string words = string.Join(' ', all.Split(['/', '?', '&', '=', '+', '_', '-', '.', ' '], StringSplitOptions.RemoveEmptyEntries));
                return words.Length == 0 ? null : Carrying(words, url.Host, IsSecure(url), place, PlainerPage);
            case "type" or "choose":
                return Carrying(step.Text ?? string.Empty, place.Host, place.IsSecure, place, LeftOut);
            case "click":
                return Pressing(element, press, place);
            default: return null;
        }
    }

    private static string Unescaped(string text) => Uri.UnescapeDataString(text);

    // ---------------- what gets out ----------------

    private Risk? Carrying(string text, string host, bool isSecure, Place from, string instead)
    {
        if (SafetyGate.ContainsSecretRawOrDecoded(text)) return new Risk(HoldsAKey, IsNever: true);
        var words = SpokenWords.Of(text);
        var (here, elsewhere) = Heard(host, isSecure, from);
        if (text.Length == 0 || (words.Count > 0 && words.TrueForAll(here.Contains))) return null;
        bool isFine = from.Personal.Count > 0 || elsewhere.Count > 0
            // What it read where the user is signed in stays there, and so does what they answered, but for a few words to look
            // something up, and none of those from an answer.
            ? (elsewhere.Count == 0 && from.Personal.All(other => MayGo(other, host, isSecure))) || (host == SearchHost && IsPlain(text) && !words.Exists(elsewhere.Contains))
            // Public pages are nobody's secret, so then only the task itself could give something away.
            : !IsTainted || IsPlain(text);
        return isFine ? null : new Risk(MayBeTheirs, Instead: instead);
    }

    public static string SiteOf(string host) => RequestedSitePolicy.SiteOf(host);

    /// <summary>
    /// <paramref name="host"/> belongs to <paramref name="other"/> for certain: it is the same, with or without "www.", or stands
    /// below it. Two hosts beside each other never do, because each name under "github.io" or "com.pl" can be somebody else's.
    /// </summary>
    internal static bool IsPart(string host, string other)
    {
        (host, other) = (RequestedSitePolicy.Canonical(host), RequestedSitePolicy.Canonical(other));
        return other.Length > 0 && (host == other || host.EndsWith("." + other, StringComparison.Ordinal));
    }

    private const string Open = "http://";
    private static bool IsSecure(Uri url) => url.Scheme == Uri.UriSchemeHttps;

    /// <summary>What an answer or a sign-in is filed under. What came encrypted is not for the same host without that.</summary>
    internal static string SiteKey(string host, bool isSecure) => (isSecure || host.Length == 0 ? string.Empty : Open) + RequestedSitePolicy.Canonical(host);
    internal static string SiteKey(Place place) => SiteKey(place.Host, place.IsSecure);

    private static bool IsOpen(string key) => key.StartsWith(Open, StringComparison.Ordinal);
    private static string HostOf(string key) => IsOpen(key) ? key[Open.Length..] : key;

    /// <summary>What was read under <paramref name="key"/>, where the user is signed in, may go to <paramref name="host"/>.</summary>
    private static bool MayGo(string key, string host, bool isSecure) => (isSecure || IsOpen(key)) && IsPart(host, HostOf(key));

    /// <summary>The user is signed in there, or has helped there.</summary>
    private static bool IsTheirs(Place place) => place.Personal.Any(key => IsPart(place.Host, HostOf(key)));

    /// <summary>The words that the user said for the task or as an answer on this very site, and those that they answered only elsewhere.</summary>
    private (HashSet<string> Here, HashSet<string> Elsewhere) Heard(string host, bool isSecure, Place place)
    {
        bool IsHere(string site) => IsOpen(site) != isSecure && IsPart(host, HostOf(site));
        var here = SpokenWords.Of(Own).Concat(place.Told.Where(one => IsHere(one.Key)).SelectMany(static one => SpokenWords.Of(one.Value))).ToHashSet(StringComparer.Ordinal);
        return (here, place.Told.Values.SelectMany(static words => SpokenWords.Of(words)).Where(word => !here.Contains(word)).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Every word of it is one that the user said for the task.</summary>
    internal bool IsUsersOwn(string text)
    {
        var said = SpokenWords.Of(Own).ToHashSet(StringComparer.Ordinal);
        var words = SpokenWords.Of(text);
        return words.Count > 0 && words.TrueForAll(said.Contains);
    }

    /// <summary>A few ordinary words, such as what one looks for. Not an address, a number of somebody's or something packed.</summary>
    internal static bool IsPlain(string text) =>
        text.Length <= LongestPlainText && !text.Contains('@') &&
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(static word => word.Length <= 30 && LongestNumber(word) < 6) &&
        text.EnumerateRunes().Count(Rune.IsNumber) <= 12;

    private static int LongestNumber(string word)
    {
        int longest = 0, now = 0;
        foreach (var rune in word.EnumerateRunes()) longest = Math.Max(longest, now = Rune.IsNumber(rune) ? now + 1 : 0);
        return longest;
    }

    internal static string Short(string? text)
    {
        string line = SpokenWords.OneLine(text);
        // What the user can't see here they are told of, so that nothing is agreed to unseen.
        return line.Length > 200 ? $"{SpokenWords.Start(line, 180)}\u2026 and {line.Length - 180} more characters" : line;
    }

    // ---------------- what a button does ----------------

    /// <summary>
    /// Buttons that spend, publish or sign up, besides those that the safety check knows. Nobody watches here, so rather one
    /// question too many.
    /// </summary>
    /// <param name="typed">What waits there to be sent, which makes a message of "Reply" and "Share".</param>
    private static bool Commits(string name, string typed)
    {
        var words = SpokenWords.Of(name);
        if (name.Length > 36 || words.Count == 0) return false;
        string text = string.Join(' ', words);
        if (typed.Length > 0 && (words[0] is "reply" or "comment" or "share" or "register" or "book" or "reserve")) return true;
        return words[0] is "pay" or "buy" or "subscribe" or "donate" or "bid" or "publish" or "post" or "tweet" or "send" or "delete" || text == "confirm" ||
               text is "book now" or "order now" or "sign up" or "apply now" or "create account" or "create my account" or "start free trial" ||
               ((string[])["confirm and", "confirm order", "confirm booking", "confirm purchase", "confirm payment", "complete order", "complete booking"]).Any(start => text.StartsWith(start, StringComparison.Ordinal));
    }

    /// <summary>An answer of the user's can be in it: they have given one, and not every word is from what they said for the task.</summary>
    private bool MayHoldAnAnswer(string text, Place place) => place.Told.Values.Any(static words => SpokenWords.Of(words).Count > 0) && !IsUsersOwn(text);

    /// <summary>
    /// What goes out with a press, when that counts as sending. Null: nothing does, or it is only looked up.
    /// <para>
    /// Two of the exceptions are not made where something of the user's could go out unasked: a search with several fields that
    /// may hold an answer of theirs, and a plain button beside another form, whose text a script could send as well.
    /// </para>
    /// </summary>
    internal string? MessageIn(ErrandPress press, Place place)
    {
        if (press.Others.Length > 0 && (IsTheirs(place) || MayHoldAnAnswer(press.Others, place))) return press.Text.Length == 0 ? press.Others : $"{press.Text}, {press.Others}";
        return press.Sends && (!press.IsSearch || (press.IsOfSeveral && MayHoldAnAnswer(press.Text, place))) ? press.Text : null;
    }

    /// <summary>
    /// Judged like any press in the user's browser after reading a page, but without what the user said: there it can be the
    /// yes, here nobody sees what goes out until the card shows it.
    /// <para>
    /// Two things a page can't be asked beforehand. A script can send what it holds to another site than its form says, or change
    /// where the form goes at the last moment. And what the user has put by hand into a line outside every form is not seen when
    /// a plain button is pressed: only what the task has typed, and boxes for longer texts.
    /// </para>
    /// </summary>
    private Risk? Pressing(PageElement? element, ErrandPress? press, Place place)
    {
        string name = element?.Name ?? string.Empty, elsewhere = Elsewhere(press?.To, place);
        string? message = press is null ? null : MessageIn(press, place);
        string typed = (message ?? press?.Text) is { Length: > 0 } text ? text : place.Typed;
        var risk = SafetyGate.EvaluateRisk(
            new ActionStep { Op = "press", Target = name }, "Firefox", "firefox", targetElementTitle: name, webTainted: true,
            // This is not the user's own browser, and hidden sites are never opened here.
            privacyShieldEnabled: false,
            outbound: new SafetyOutboundContext(
                RecentTypedText: typed, WindowTitle: place.Title, ConfirmSends: true,
                BrowserUrl: place.Host.Length > 0 ? $"https://{place.Host}/" : string.Empty));
        // What the page does counts, in every language. The words are for a button that sends nothing typed, such as "Delete".
        string button = name.Length == 0 ? "a button without a name" : $"\u201C{Short(name)}\u201D";
        if (risk is null && !Commits(name, typed) && elsewhere.Length == 0 && message is null)
        {
            // The last press of an order often sends nothing that was typed just now. The site knows the user, or has had it before.
            if (press is not { Posts: true } || !(IsTheirs(place) || place.SentTo.Contains(SiteOf(place.Host)))) return null;
            string? once = press.Form.Length == 0 ? null : string.Join('\n', SiteKey(place), name, press.Form);
            return once is not null && place.Agreed.Contains(once) ? null : new Risk($"Press {button} on {place.Host}?", Once: once);
        }
        if (risk is { HardBlocked: true }) return new Risk(risk.Reason, IsNever: true);
        string what = typed.Length == 0 ? string.Empty : $", with \u201C{Short(typed)}\u201D";
        return new Risk($"Press {button} on {place.Host}{what}?{elsewhere}");
    }

    /// <summary>For the question, when a form does not go where its page is from.</summary>
    private static string Elsewhere(string? to, Place place)
    {
        if (string.IsNullOrEmpty(to)) return string.Empty;
        if (!Uri.TryCreate(to, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) return $" It goes to {Short(to)}.";
        string host = RequestedSitePolicy.Canonical(url.Host);
        return host != RequestedSitePolicy.Canonical(place.Host) ? $" It goes to {host}." : place.IsSecure && !IsSecure(url) ? $" It goes to {host} without encryption." : string.Empty;
    }
}
