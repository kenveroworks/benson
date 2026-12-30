using System.Text.Json;

namespace Benson.Core.MiniApps;

/// <summary>
/// What keeps a mini app to itself. The AI wrote its code, so nothing in it is trusted: it can draw, calculate and keep its
/// own notes, and that is all. It can't load or send anything, open a page or a file, or reach Benson, the computer or
/// another app. Every way out is closed twice, by what the page may do and by where its requests could go. A web view that
/// can't do all of this gets no mini apps (<see cref="MiniAppSealTrial"/>). The same rules as on the Mac.
/// </summary>
public static class MiniAppSeal
{
    /// <summary>The first thing in every page, before anything of the app's own. A page can add rules to these but take none away.</summary>
    internal const string Policy = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data: blob:; font-src data:; " +
                                   "media-src data: blob:; connect-src 'none'; frame-src 'none'; child-src 'none'; worker-src 'none'; form-action 'none'; base-uri 'none'";

    /// <summary>What the web view loads, with no address of its own.</summary>
    // The second line keeps it from looking up addresses, which the policy does not cover. Once off, a page can't turn it on.
    public static string Sealed(string html) =>
        $"<!doctype html><meta charset=\"utf-8\"><meta http-equiv=\"x-dns-prefetch-control\" content=\"off\"><meta http-equiv=\"Content-Security-Policy\" content=\"{Policy}\">{html}";

    /// <summary>
    /// For a web view that takes a list of rules: blocks every load but pictures, fonts and sounds that are part of the page
    /// itself.
    /// </summary>
    public const string Rules = """
        [{"trigger":{"url-filter":".*"},"action":{"type":"block"}},
         {"trigger":{"url-filter":"^data:"},"action":{"type":"ignore-previous-rules"}},
         {"trigger":{"url-filter":"^blob:"},"action":{"type":"ignore-previous-rules"}},
         {"trigger":{"url-filter":"^about:"},"action":{"type":"ignore-previous-rules"}}]
        """;

    /// <summary>
    /// Calls between browsers go around all of the above, so there are none. Frozen, so that the app can't bring them back. Runs
    /// first in every page and every frame.
    /// </summary>
    public const string NoCalls = """
        for (const name of ["RTCPeerConnection", "webkitRTCPeerConnection", "RTCDataChannel", "WebTransport", "WebSocket", "EventSource", "Worker", "SharedWorker"]) {
          try { Object.defineProperty(window, name, { value: undefined, writable: false, configurable: false }); } catch (e) {}
        }
        """;

    /// <summary>Whatever would still ask the network for something asks a port where nobody answers.</summary>
    public const string NobodysProxy = "http://127.0.0.1:9";

    /// <summary>
    /// The same for a browser from the family of Chromium, as switches. Also not to this computer itself, which it asks without
    /// its proxy. And no name has an address. Calls between browsers go around a proxy, so those that would are off: Chrome and
    /// Edge listen to the first of the two names for that, and the bare Chromium to the second.
    /// </summary>
    public static readonly IReadOnlyList<string> Switches =
    [
        $"--proxy-server={NobodysProxy}", "--proxy-bypass-list=<-loopback>", "--host-resolver-rules=MAP * ~NOTFOUND",
        "--webrtc-ip-handling-policy=disable_non_proxied_udp", "--force-webrtc-ip-handling-policy=disable_non_proxied_udp"
    ];

    /// <summary>In one line, for a web view that takes them so.</summary>
    public static string SwitchesInOneLine => string.Join(' ', Switches.Select(static s => s.Contains(' ') ? $"{s[..(s.IndexOf('=') + 1)]}\"{s[(s.IndexOf('=') + 1)..]}\"" : s));

    /// <summary>The one thing the page can say to Benson: a text to remember for it. Runs first in the page itself, not in its frames.</summary>
    /// <param name="port">What takes the text in this web view, in JavaScript.</param>
    public static string Memory(string? saved, string port) => $$"""
        (() => {
          const port = {{port}};
          Object.defineProperty(window, "benson", { value: Object.freeze({ saved: {{JsonSerializer.Serialize(saved)}}, save: text => { port?.postMessage(String(text)); } }) });
        })();
        """;

    /// <summary>How high the page is with everything in it: the AI only guesses that.</summary>
    public const string PageHeight =
        "Math.ceil(Math.max(0, ...[...document.body.children].map(e => e.getBoundingClientRect().bottom)) + parseFloat(getComputedStyle(document.body).paddingBottom) + parseFloat(getComputedStyle(document.body).marginBottom))";
}

/// <summary>
/// For a web view that takes a page as text and then says that it goes to a "data:" address with that text in it. It goes to a
/// page without an address of its own. Only true for the text it was just given: whatever else says so is an address like any other.
/// </summary>
public sealed class GivenAsText
{
    private int _isGiven;

    /// <summary>Right before the text is given.</summary>
    public void Give() => Volatile.Write(ref _isGiven, 1);

    /// <summary>What <see cref="MiniAppGuard.MayGo"/> is to be asked.</summary>
    public string AddressOf(string address) =>
        address.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase) && Interlocked.Exchange(ref _isGiven, 0) == 1 ? "about:blank" : address;
}

/// <summary>Lets the page itself in and nothing after it: no link, no form, no download, no window, no camera or microphone.</summary>
public sealed class MiniAppGuard
{
    private int _refused, _hasLoaded;

    /// <summary>How often the page has tried to go somewhere.</summary>
    public int Refused => Volatile.Read(ref _refused);

    /// <summary>Asked before every load. Only the first one of the page itself is let in.</summary>
    /// <param name="address">Where it would go.</param>
    public bool MayGo(string? address, bool isMainFrame, bool isDownload = false)
    {
        if (isMainFrame && !isDownload && address == "about:blank" && Interlocked.Exchange(ref _hasLoaded, 1) == 0) return true;
        Refuse();
        return false;
    }

    /// <summary>It wanted a window, a file, a camera or anything else that it does not get.</summary>
    public void Refuse() => Interlocked.Increment(ref _refused);
}
