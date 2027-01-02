using Benson.Core.Networking;

namespace Benson.Core.MiniApps;

/// <summary>Asks the user's own AI for the page of a mini app, on the side: the user goes on as usual while it is written.</summary>
internal static class MiniAppWriter
{
    /// <summary>Room for the biggest app that was ever asked for, twice over. A server of the user's own may have less.</summary>
    private static int MaxTokens(SideRequest.Route route) =>
        route.Api == SideRequest.Api.Chat && !(Uri.TryCreate(route.BaseUrl, UriKind.Absolute, out var url) && OpenRouterCatalog.IsOpenRouter(url)) ? 16_000 : 32_000;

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

    /// <summary>The page does not run: it goes back with what its code said.</summary>
    private static string Mending(string asked, MiniApp app, string slips) =>
        $"The code of this page stops with an error. Find what causes it, put that right and answer with the whole page again. Change nothing else.\n\nThe error:\n{slips}\n\nWhat the page is for: {asked}\n\nThe page now:\n{app.Html}";

    internal const string TooLong = "\n\nYour last answer was too long and broke off. Write it shorter this time: less of everything that is not needed.";

    public static SideRequest Request(string asked, MiniApp? changing, SideRequest.Route route) => Request(Words(asked, changing), route);

    /// <summary>
    /// Without thinking first. Of 48 apps that a model thought about, 28 never got done: the thinking had used up the room.
    /// Written at once, all of them did, four times as fast, and what does not run is seen when it is tried.
    /// </summary>
    private static SideRequest Request(string words, SideRequest.Route route) => new(route, Instructions, words, []) { MaxTokens = MaxTokens(route), Thinks = false, IsExact = true };

    /// <summary>How often a page that does not run goes back.</summary>
    private const int Mends = 2;

    /// <summary>The app, tried out before anybody sees it.</summary>
    /// <param name="slips">What stops the code of a page, or null when it runs.</param>
    public static async Task<MiniApp> WriteAsync(string asked, MiniApp? before, string? name, SideRequest.Route route, Func<SideRequest, Task<SideRequest.Reply>> send, Func<MiniApp, Task<string?>> slips,
        CancellationToken ct = default)
    {
        // With its corrections it is one command (Benson Pro).
        string counted = Security.BensonPro.NewCommand();
        async Task<MiniApp> Answer(string words)
        {
            var reply = await send(Request(words, route) with { Command = counted }).ConfigureAwait(false);
            return MiniApp.Read(reply.Text, reply.WasCutOff, name);
        }
        string order = Words(asked, before);
        MiniApp app;
        try { app = await Answer(order).ConfigureAwait(false); }
        catch (MiniAppException error) when (error.Problem == MiniAppProblem.CutOff) { app = await Answer(order + TooLong).ConfigureAwait(false); }
        for (int round = 0; await slips(app).ConfigureAwait(false) is { } found; round++)
        {
            MiniApp? better = null;
            if (round < Mends)
            {
                try { better = await Answer(Mending(asked, app, found)).ConfigureAwait(false); }
                catch (Exception) when (!ct.IsCancellationRequested) { }
            }
            if (better is not null) app = better;
            // One that can't be mended is shown as it is: most of it may work. One that never ends only stands still and keeps the computer busy.
            else if (found == MiniAppWindows.Endless) throw new MiniAppException(MiniAppProblem.CutOff);
            else break;
        }
        return app;
    }

    /// <summary>For the window, in plain words.</summary>
    public static string Explain(Exception error) => error is MiniAppException ? error.Message : SideRequest.Explain(error);
}
