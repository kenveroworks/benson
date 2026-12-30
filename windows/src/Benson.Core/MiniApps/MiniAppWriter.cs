using Benson.Core.Networking;

namespace Benson.Core.MiniApps;

/// <summary>Asks the user's own AI for the page of a mini app, on the side: the user goes on as usual while it is written.</summary>
internal static class MiniAppWriter
{
    private const int MaxTokens = 16_000;

    /// <summary>The same words as on the Mac, but for what an app there looks like.</summary>
    public static string Instructions => Template.Replace(LooksLike, LooksLikeHere, StringComparison.Ordinal);

    internal const string LooksLike = "It looks like a small Mac app: font -apple-system at 13 to 15 px";
    private static string LooksLikeHere => $"It looks like a small {(HostPlatform.IsLinux ? "Linux" : "Windows")} app: font system-ui at 13 to 15 px";

    internal const string Template = """
        You write a small app for someone's computer: one HTML page in a small window of its own, which opens as soon as you are done. Answer with the page alone, from <!doctype html> to </html>, and no other words.

        Make what they ask for, working in full, with nothing left as an example. Add only what such an app plainly needs.

        It is sealed off: no internet, files, links, other pages, libraries or web fonts, and no alert, confirm or prompt. All CSS and JavaScript is in the page. Draw icons as text or inline SVG.

        It looks like a small Mac app: font -apple-system at 13 to 15 px, larger for the result, `color-scheme: light dark` with colors for both, 16 px of space around it, rounded controls, one accent color. The window shows the name already, so no heading repeats it. Everything fits without scrolling, unless it is a list that grows.

        Results change while the user types. The first field has the focus and Enter does the obvious thing. Buttons are at least 28 px high. Start with sensible values, and take empty or odd input calmly.

        In the head: <title> with a name of at most three words, and <meta name="size" content="WIDTHxHEIGHT"> with the size the page needs in points, from 220x140 to 720x720.

        To remember something for the next time, such as a list or a score, call benson.save(text) whenever it changes. benson.saved is the last text, or null. localStorage does not work.
        """;

    /// <summary>What the user said, and the page as it is when they want it changed.</summary>
    private static string Words(string asked, MiniApp? changing) => changing is null ? asked
        : $"Change this app and answer with the whole page again. Keep everything else about it as it is, also what benson.save writes.\n\nWhat to change: {asked}\n\nThe page now:\n{changing.Html}";

    public static SideRequest Request(string asked, MiniApp? changing, SideRequest.Route route) =>
        new(route, Instructions, Words(asked, changing), []) { MaxTokens = MaxTokens };

    /// <summary>For the window, in plain words.</summary>
    public static string Explain(Exception error) => error is MiniAppException ? error.Message : SideRequest.Explain(error);
}
