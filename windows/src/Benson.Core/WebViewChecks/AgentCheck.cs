using System.Net;
using System.Net.Sockets;
using System.Text;
using Benson.Core.Errands;

namespace Benson.Core.WebViewChecks;

/// <summary>
/// Whether the background browser can read and press a page in a real web view. The page is a small shop that comes from this
/// program itself, and the reading and pressing is done by the same code as in a real task.
/// </summary>
public static class AgentCheck
{
    private const string Shop = """
        <!doctype html><html lang=en><meta charset="utf-8"><title>Shop</title><style>body { font: 16px sans-serif }</style>
        <h1>Mugs</h1><p>Blue mug 4.20</p>
        <form action="/find" role=search><input type=search name=q aria-label="Search the shop"><button>Search</button></form>
        <form method=post action="https://pay.example/x"><input name=action aria-label="Message"><button>Weiter</button></form>
        <label><input type=radio name=size> Small</label> <select aria-label="Colour"><option>Any</option><option>Blue</option></select>
        <button id=ask onclick="document.title = String(confirm('Order it?'))">Order</button>
        <a href="/hidden">Hidden</a> <a href="/window" target=_blank>Window</a> <a href="/file">File</a> <a href="/moved">Moved</a> <iframe src="/frame" hidden></iframe>
        <script>window.own = 1; document.cookie = "basket=mug; max-age=9999"; setInterval(() => { document.body.dataset.sees = typeof __bensonListener; }, 50);</script></html>
        """;

    /// <param name="hasProgram">False where only the page agent is checked, not the program around the web view.</param>
    /// <param name="knowsFrames">False where the web view does not tell whether the page goes somewhere or a frame in it.</param>
    /// <returns><see cref="SealCheck.Holds"/> or <see cref="SealCheck.IsWrong"/>.</returns>
    public static async Task<int> RunAsync(IWebPages pages, Action<string> say, bool hasProgram = true, bool knowsFrames = true)
    {
        say("The background browser, on a page of Benson's own");
        int wrong = 0;
        void Line(string name, string? problem)
        {
            if (problem is not null) wrong++;
            say($"  {(problem is null ? "pass" : "FAIL")}  {name}{(problem is null ? string.Empty : $": {problem}")}");
        }
        static string? Unless(bool isRight, string otherwise) => isRight ? null : otherwise;

        using var web = new TcpListener(IPAddress.Loopback, 0);
        web.Start();
        using var end = new CancellationTokenSource();
        var asked = new List<string>();
        var serving = ServeAsync(web, asked, end.Token);
        try
        {
            string home = $"http://127.0.0.1:{((IPEndPoint)web.LocalEndpoint).Port}/";
            if (ErrandPage.Make(pages, address => address.AbsolutePath is "/hidden" or "/frame" ? "that is hidden" : null) is not { } page)
            {
                Line("a page can be made", "the web view did not start");
                return SealCheck.IsWrong;
            }
            using (page)
            {
                async Task Try(string name, Func<Task<string?>> what)
                {
                    string? problem;
                    try { problem = await what().WaitAsync(TimeSpan.FromSeconds(40)).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
                    Line(name, problem);
                }
                async Task<(string Id, string Document)> Find(string role, string label)
                {
                    var look = await page.LookAsync().ConfigureAwait(false);
                    var found = look.Page?.Elements.FirstOrDefault(e => e.Role == role && e.Name.Contains(label, StringComparison.Ordinal));
                    return found is null ? throw new WebPageException($"there is no {role} \"{label}\", only {string.Join(", ", look.Page?.Elements.Select(static e => $"{e.Role} \"{e.Name}\"") ?? [look.Problem ?? "nothing"])}") : (found.Id, look.Page!.DocId);
                }
                async Task<string?> Says(string expression, string expected)
                {
                    string? found = await page.View.RunAsync($"return String({expression})").ConfigureAwait(false);
                    return Unless(found == expected, $"\"{expression}\" is \"{found}\"");
                }
                async Task Press(string role, string label)
                {
                    var (id, document) = await Find(role, label).ConfigureAwait(false);
                    await page.ClickAsync(id, document).ConfigureAwait(false);
                    await page.RestAsync().ConfigureAwait(false);
                }
                bool WasAsked(string path) { lock (asked) return asked.Contains(path); }
                async Task<string?> IsStillTheShop()
                {
                    var (id, document) = await Find("searchbox", "Search the shop").ConfigureAwait(false);
                    await page.TypeAsync("green mug", id, document).ConfigureAwait(false);
                    return await Says("document.querySelector('[type=search]').value", "green mug").ConfigureAwait(false);
                }

                await Try("opens a page and reads it", async () =>
                {
                    await page.OpenAsync(new Uri(home)).ConfigureAwait(false);
                    var look = await page.LookAsync().ConfigureAwait(false);
                    return look.Problem ?? Unless(look.Page?.Title == "Shop" && look.Text?.Contains("Blue mug 4.20", StringComparison.Ordinal) == true, $"it read \"{look.Page?.Title}\", \"{look.Text}\"");
                }).ConfigureAwait(false);
                await Try("Benson's scripts and the page's can't see each other", async () =>
                {
                    await Task.Delay(200).ConfigureAwait(false);
                    return await Says("[typeof window.own, typeof __bensonListener, document.body.dataset.sees].join()", "undefined,function,undefined").ConfigureAwait(false);
                }).ConfigureAwait(false);
                await Try("types into a field", async () =>
                {
                    var (id, document) = await Find("searchbox", "Search the shop").ConfigureAwait(false);
                    await page.TypeAsync("blue mug", id, document).ConfigureAwait(false);
                    return await Says("document.querySelector('[type=search]').value", "blue mug").ConfigureAwait(false);
                }).ConfigureAwait(false);
                await Try("chooses from a list", async () =>
                {
                    var (id, document) = await Find("combobox", "Colour").ConfigureAwait(false);
                    await page.ChooseAsync("Blue", id, document).ConfigureAwait(false);
                    return await Says("document.querySelector('select').value", "Blue").ConfigureAwait(false);
                }).ConfigureAwait(false);
                await Try("a page that asks for a yes gets a no", async () =>
                {
                    _ = page.TakeEvents();
                    await Press("button", "Order").ConfigureAwait(false);
                    return await Says("document.title", "false").ConfigureAwait(false) ?? Unless(page.TakeEvents().Any(static e => e.Contains("Order it?", StringComparison.Ordinal)), "nobody was told about the question");
                }).ConfigureAwait(false);
                await Try("does not go where it may not", async () =>
                {
                    await Press("link", "Hidden").ConfigureAwait(false);
                    return Unless(!WasAsked("/hidden"), "it asked for the page") ?? await IsStillTheShop().ConfigureAwait(false);
                }).ConfigureAwait(false);
                if (knowsFrames) await Try("leaves the frames of a page to the page", async () =>
                {
                    _ = page.TakeEvents();
                    await page.OpenAsync(new Uri(home)).ConfigureAwait(false);
                    return Unless(WasAsked("/frame"), "the frame was not opened") ?? Unless(page.TakeEvents() is [], "it was told about the frame");
                }).ConfigureAwait(false);
                await Try("is not sent there by another address either", async () =>
                {
                    await Press("link", "Moved").ConfigureAwait(false);
                    await page.RestAsync().ConfigureAwait(false);
                    return Unless(WasAsked("/moved"), "it did not go to the other one") ?? Unless(!WasAsked("/hidden"), "it asked for the page") ?? await IsStillTheShop().ConfigureAwait(false);
                }).ConfigureAwait(false);
                await Try("knows what a press sends, and where to", async () =>
                {
                    var (field, document) = await Find("textbox", "Message").ConfigureAwait(false);
                    await page.TypeAsync("Hello", field, document).ConfigureAwait(false);
                    var enter = await page.WhatEnterSendsAsync(document).ConfigureAwait(false);
                    if (enter is not { Label: "Weiter", Text: "Hello", Sends: true, IsSearch: false, To: "https://pay.example/x" }) return $"for Return it says {enter}";
                    async Task<ErrandPress> Sends(string role, string label) =>
                        await page.WhatPressSendsAsync((await Find(role, label).ConfigureAwait(false)).Id, document, [(field, "Hello")]).ConfigureAwait(false);
                    if (await Sends("button", "Weiter").ConfigureAwait(false) is not { Text: "Hello", Sends: true, IsSearch: false, To: "https://pay.example/x", Posts: true, Form.Length: > 0 } and var form) return $"for the form's button it says {form}";
                    if (await Sends("button", "Order").ConfigureAwait(false) is not { Text: "Hello", Sends: true, IsSearch: false } and var other) return $"for a button outside it says {other}";
                    if (await Sends("link", "Window").ConfigureAwait(false) is not { Sends: false } and var link) return $"for a link it says {link}";
                    await page.TypeAsync(string.Empty, field, document).ConfigureAwait(false);
                    return await Sends("button", "Order").ConfigureAwait(false) is not { Sends: false } and var empty ? $"with nothing typed it says {empty}" : null;
                }).ConfigureAwait(false);
                await Try("knows what Return would press, and presses it", async () =>
                {
                    var (id, document) = await Find("searchbox", "Search the shop").ConfigureAwait(false);
                    await page.TypeAsync("red mug", id, document).ConfigureAwait(false);
                    var enter = await page.WhatEnterSendsAsync(document).ConfigureAwait(false);
                    if (enter is not { Label: "Search", Text: "red mug", IsSearch: true }) return $"it says {enter}";
                    await page.EnterAsync(document).ConfigureAwait(false);
                    await page.RestAsync().ConfigureAwait(false);
                    var look = await page.LookAsync().ConfigureAwait(false);
                    return Unless(page.Address?.PathAndQuery == "/find?q=red+mug" && look.Text?.Contains("Nothing else here", StringComparison.Ordinal) == true, $"it is at {page.Address} and read \"{look.Text}\"");
                }).ConfigureAwait(false);
                await Try("goes back", async () =>
                {
                    await page.BackAsync().ConfigureAwait(false);
                    return Unless(page.Address?.AbsolutePath == "/", $"it is at {page.Address}");
                }).ConfigureAwait(false);
                await Try("goes on with the old page when an address brings none", async () =>
                {
                    await page.OpenAsync(new Uri(home + "nothing")).ConfigureAwait(false);
                    return Unless(WasAsked("/nothing"), "it did not go there") ?? await IsStillTheShop().ConfigureAwait(false);
                }).ConfigureAwait(false);
                if (hasProgram)
                {
                    await Try("saves no file", async () =>
                    {
                        _ = page.TakeEvents();
                        await Press("link", "File").ConfigureAwait(false);
                        await Task.Delay(500).ConfigureAwait(false);
                        return Unless(page.TakeEvents().Any(static e => e.Contains("download", StringComparison.Ordinal)), "nobody was told about the download") ?? await IsStillTheShop().ConfigureAwait(false);
                    }).ConfigureAwait(false);
                    await Try("a link for a new window opens here", async () =>
                    {
                        await page.OpenAsync(new Uri(home)).ConfigureAwait(false);
                        await Press("link", "Window").ConfigureAwait(false);
                        await page.RestAsync().ConfigureAwait(false);
                        return Unless(page.Address?.AbsolutePath == "/window", $"it is at {page.Address}");
                    }).ConfigureAwait(false);
                    await Try("forgets its cookies", async () =>
                    {
                        if (await Says("document.cookie", "basket=mug").ConfigureAwait(false) is { } before) return before;
                        await pages.ForgetEverythingAsync().ConfigureAwait(false);
                        return await Says("document.cookie", string.Empty).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            await end.CancelAsync().ConfigureAwait(false);
            await serving.ConfigureAwait(false);
        }
        return wrong > 0 ? SealCheck.IsWrong : SealCheck.Holds;
    }

    private static async Task ServeAsync(TcpListener web, List<string> asked, CancellationToken ct)
    {
        try
        {
            while (true) _ = AnswerAsync(await web.AcceptTcpClientAsync(ct).ConfigureAwait(false), asked, ct);
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private static async Task AnswerAsync(TcpClient caller, List<string> asked, CancellationToken ct)
    {
        using (caller)
        {
            try
            {
                using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
                soon.CancelAfter(TimeSpan.FromSeconds(5));
                var stream = caller.GetStream();
                var said = new byte[8_192];
                int length = await stream.ReadAsync(said, soon.Token).ConfigureAwait(false);
                if (Encoding.ASCII.GetString(said, 0, length).Split(' ') is not [_, var path, ..]) return;
                lock (asked) asked.Add(path);
                if (path == "/nothing")
                {
                    await stream.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray(), soon.Token).ConfigureAwait(false);
                    return;
                }
                if (path == "/moved")
                {
                    await stream.WriteAsync("HTTP/1.1 302 Found\r\nLocation: /hidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), soon.Token).ConfigureAwait(false);
                    return;
                }
                byte[] body = Encoding.UTF8.GetBytes(path == "/" ? Shop : "<!doctype html><title>Found</title><p>Nothing else here</p>");
                string kind = path == "/file" ? "application/octet-stream\r\nContent-Disposition: attachment; filename=\"benson-check.bin\"" : "text/html; charset=utf-8";
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {kind}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), soon.Token).ConfigureAwait(false);
                await stream.WriteAsync(body, soon.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException) { }
        }
    }
}
