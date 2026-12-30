using System.Text.Json.Nodes;
using Benson.Core.Errands;
using Benson.Core.MiniApps;
using Benson.Core.WebViewChecks;

namespace Benson.WebViewCheck;

/// <summary>
/// A page for the check of the seal, with it or without. The seal here is the policy and the scripts, and the switches that the
/// browser was started with: all that a browser does by itself. In the app Benson refuses every load as well, which its own
/// "--web-check" tries.
/// </summary>
internal sealed class CheckedPage : ICheckedPage
{
    private readonly Chromium _browser;
    private readonly bool _isSealed, _isGivenAsText;
    private string _target = string.Empty, _session = string.Empty;

    private CheckedPage(Chromium browser, bool isSealed, bool isGivenAsText) => (_browser, _isSealed, _isGivenAsText) = (browser, isSealed, isGivenAsText);

    /// <param name="isSealed">With the policy and the scripts.</param>
    /// <param name="isGivenAsText">Where the switches keep the browser from fetching the page itself.</param>
    public static async Task<ICheckedPage?> MakeAsync(Chromium browser, bool isSealed, bool isGivenAsText)
    {
        var page = new CheckedPage(browser, isSealed, isGivenAsText);
        (page._target, page._session) = await browser.OpenAsync(static (_, _) => { });
        if (!isSealed) return page;
        await page.CallAsync("Page.addScriptToEvaluateOnNewDocument", new JsonObject { ["source"] = MiniAppSeal.NoCalls });
        await page.CallAsync("Page.addScriptToEvaluateOnNewDocument", new JsonObject { ["source"] = $"if (window === window.top) {{\n{MiniAppSeal.Memory(null, "null")}\n}}" });
        // Another empty page, in which those scripts have run.
        await page.CallAsync("Page.navigate", new JsonObject { ["url"] = "about:blank" });
        return page;
    }

    private Task<JsonObject> CallAsync(string method, JsonObject told) => _browser.CallAsync(method, told, _session);

    public int Refused => 0;

    public async Task OpenAsync(string html, Uri address)
    {
        if (!_isGivenAsText)
        {
            await CallAsync("Page.navigate", new JsonObject { ["url"] = address.AbsoluteUri });
            await UntilThereAsync();
            return;
        }
        if (_isSealed && await AskAsync("typeof window.benson + typeof window.WebSocket") != "objectundefined") throw new InvalidOperationException("the scripts of the seal did not run");
        await CallAsync("Runtime.evaluate", new JsonObject { ["expression"] = $"document.open(); document.write({System.Text.Json.JsonSerializer.Serialize(_isSealed ? MiniAppSeal.Sealed(html) : "<!doctype html><meta charset=\"utf-8\">" + html)}); document.close();" });
        await UntilThereAsync();
    }

    private async Task UntilThereAsync()
    {
        for (int i = 0; i < 50 && await AskAsync("document.title") is not "tried"; i++) await Task.Delay(100);
    }

    public Task PressAsync(string script) => CallAsync("Runtime.evaluate", new JsonObject { ["expression"] = script, ["userGesture"] = true });

    public async Task<string?> AskAsync(string expression)
    {
        try { return (string?)(await CallAsync("Runtime.evaluate", new JsonObject { ["expression"] = $"String({expression})", ["returnByValue"] = true }))["result"]?["value"]; }
        // It is on its way to another page.
        catch (InvalidOperationException) { return null; }
    }

    public void Dispose() => _browser.Close(_target, _session);
}

/// <summary>The background browser in the same browser: as little around the page agent as it needs.</summary>
internal sealed class AgentPages(Chromium browser) : IWebPages
{
    public IWebPage Make(IWebPageOwner owner, string script) => new AgentPage(browser, owner, script);
    public Task ForgetEverythingAsync() => Task.CompletedTask;
}

internal sealed class AgentPage : IWebPage
{
    private readonly Chromium _browser;
    private readonly IWebPageOwner _owner;
    private readonly DevToolsWorld _world;
    private readonly Task<(string Target, string Session)> _page;
    private volatile Uri? _address;
    private volatile bool _isLoading;

    public AgentPage(Chromium browser, IWebPageOwner owner, string script)
    {
        (_browser, _owner) = (browser, owner);
        _world = new DevToolsWorld(async (method, told) => (await browser.CallAsync(method, JsonNode.Parse(told) as JsonObject, (await _page!).Session)).ToJsonString(), script);
        _page = StartAsync();
    }

    private async Task<(string Target, string Session)> StartAsync()
    {
        var page = await _browser.OpenAsync(Hears);
        await _browser.CallAsync("Fetch.enable", new JsonObject { ["patterns"] = new JsonArray(new JsonObject { ["urlPattern"] = "*", ["resourceType"] = "Document" }) }, page.Session);
        return page;
    }

    public Uri? Address => _address;
    public bool IsLoading => _isLoading;

    private void Hears(string what, JsonObject told)
    {
        switch (what)
        {
            case "Fetch.requestPaused":
                string id = (string)told["requestId"]!, to = (string?)told["request"]?["url"] ?? string.Empty;
                bool goes = _owner.MayGo(to, isMainFrame: true);
                _isLoading = goes;
                Call(goes ? "Fetch.continueRequest" : "Fetch.failRequest", goes ? new JsonObject { ["requestId"] = id } : new JsonObject { ["requestId"] = id, ["errorReason"] = "Aborted" });
                break;
            case "Page.frameNavigated":
                if (told["frame"]?["parentId"] is not null || !Uri.TryCreate((string?)told["frame"]?["url"], UriKind.Absolute, out var address)) break;
                _address = address;
                _owner.WentTo(address);
                break;
            case "Page.domContentEventFired":
                Later.Do(_world.EnterAsync());
                break;
            case "Page.loadEventFired":
                _isLoading = false;
                break;
            case "Page.javascriptDialogOpening":
                _owner.Asked((string?)told["message"] ?? string.Empty);
                Call("Page.handleJavaScriptDialog", new JsonObject { ["accept"] = false });
                break;
        }
    }

    private void Call(string method, JsonObject told) => Later.Do(CallAsync(method, told));
    private async Task<JsonObject> CallAsync(string method, JsonObject told) => await _browser.CallAsync(method, told, (await _page).Session);

    public void Load(Uri address)
    {
        (_isLoading, _address) = (true, address);
        Call("Page.navigate", new JsonObject { ["url"] = address.AbsoluteUri });
    }

    public void GoBack() => Later.Do(_world.RunAsync("history.back()"));
    public void StopLoading() => Call("Page.stopLoading", []);
    public Task<string?> RunAsync(string body) => _world.RunAsync(body);
    public void Dispose() => Later.Do(CloseAsync());

    private async Task CloseAsync()
    {
        var (target, session) = await _page;
        _browser.Close(target, session);
    }
}

/// <summary>For what nobody waits for: a page that is closed by then has nothing more to say.</summary>
internal static class Later
{
    public static void Do(Task task) => task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
}
