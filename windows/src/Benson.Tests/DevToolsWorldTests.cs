using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Errands;
using Benson.Core.MiniApps;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Benson's scripts in a page of a Chromium web view, with a browser that only keeps book.</summary>
[TestFixture]
public sealed class DevToolsWorldTests
{
    private sealed class Browser
    {
        public List<(string Method, JsonObject Told)> Calls { get; } = [];
        /// <summary>The page that is there. Each has a world of its own.</summary>
        public int Page { get; set; } = 1;
        public HashSet<int> Entered { get; } = [];
        public string Answer { get; set; } = """{"result":{"type":"undefined"}}""";
        public Exception? Fails { get; set; }

        public async Task<string> CallAsync(string method, string told)
        {
            await Task.Yield();
            if (Fails is not null) throw Fails;
            var json = JsonNode.Parse(told)!.AsObject();
            lock (Calls) Calls.Add((method, json));
            switch (method)
            {
                case "Page.getFrameTree": return """{"frameTree":{"frame":{"id":"MAIN","url":"https://shop.example/"},"childFrames":[{"frame":{"id":"CHILD"}}]}}""";
                case "Page.createIsolatedWorld": return $$"""{"executionContextId":{{Page + 100}}}""";
                case "Page.captureScreenshot": return $$"""{"data":"{{Convert.ToBase64String([1, 2, 3])}}"}""";
            }
            string expression = (string)json["expression"]!;
            if (expression.StartsWith("String(", StringComparison.Ordinal)) return JsonSerializer.Serialize(new { result = new { type = "string", value = Entered.Contains(Page) ? "true" : "false" } });
            if (expression.Contains("__bensonIsIn = true", StringComparison.Ordinal))
            {
                Entered.Add(Page);
                return """{"result":{"type":"undefined"}}""";
            }
            return Answer;
        }

        public IEnumerable<string> Expressions => Calls.Where(static c => c.Method == "Runtime.evaluate").Select(static c => (string)c.Told["expression"]!);
    }

    [Test]
    public async Task ItRunsInAWorldOfItsOwnInTheMainFrame()
    {
        var browser = new Browser { Answer = """{"result":{"type":"string","value":"Blue mug"}}""" };
        var world = new DevToolsWorld(browser.CallAsync, "globalThis.agent = 1;");
        Assert.That(await world.RunAsync("return document.title"), Is.EqualTo("Blue mug"));
        var made = browser.Calls.Single(static c => c.Method == "Page.createIsolatedWorld").Told;
        Assert.That(((string?)made["frameId"], (string?)made["worldName"]), Is.EqualTo(("MAIN", "benson")));
        Assert.That(browser.Calls.Where(static c => c.Method == "Runtime.evaluate").Select(static c => (int)c.Told["contextId"]!), Is.All.EqualTo(101), "never in the page's own world");
        Assert.That(browser.Calls[^1].Told["awaitPromise"]!.GetValue<bool>(), Is.True);
        Assert.That(browser.Expressions.Last(), Does.StartWith("(async () => {").And.Contain("return document.title"));
        Assert.That(browser.Calls.Select(static c => c.Method).Distinct(), Is.EquivalentTo(new[] { "Page.getFrameTree", "Page.createIsolatedWorld", "Runtime.evaluate" }));
    }

    [Test]
    public async Task TheScriptIsThereOnceInEveryPage()
    {
        var browser = new Browser();
        var world = new DevToolsWorld(browser.CallAsync, "globalThis.agent = 1;");
        int TimesSent() => browser.Expressions.Count(static e => e.Contains("globalThis.agent = 1;", StringComparison.Ordinal));
        await world.EnterAsync();
        await world.RunAsync("return 1");
        await world.RunAsync("return 2");
        Assert.That(TimesSent(), Is.EqualTo(1));
        browser.Page = 2;
        Assert.That(await world.RunAsync("return 3"), Is.Null);
        Assert.That(TimesSent(), Is.EqualTo(2), "another page, so it is missing there");
        Assert.That(browser.Expressions.First(static e => e.Contains("agent", StringComparison.Ordinal)), Does.StartWith("(() => { if (globalThis.__bensonIsIn === true) return;"), "two at once run it once");
    }

    [TestCase("""{"result":{},"exceptionDetails":{"text":"Uncaught (in promise)","exception":{"description":"Error: the page is not ready\n    at <anonymous>:2:9"}}}""", "Error: the page is not ready")]
    [TestCase("""{"result":{},"exceptionDetails":{"text":"Uncaught","exception":{"type":"string","value":"no"}}}""", "no")]
    [TestCase("""{"result":{},"exceptionDetails":{"text":"Uncaught"}}""", "Uncaught")]
    [TestCase("[]", "the page did not answer")]
    [TestCase("nothing", "the page did not answer")]
    public void WhatWentWrongIsSaid(string answer, string words)
    {
        var world = new DevToolsWorld(new Browser { Answer = answer }.CallAsync, string.Empty);
        Assert.That(Assert.ThrowsAsync<WebPageException>(() => world.RunAsync("throw 1"))!.Message, Is.EqualTo(words));
    }

    [Test]
    public async Task ABrowserThatIsGoneIsAPageThatIsNotReady()
    {
        var world = new DevToolsWorld(new Browser { Fails = new InvalidOperationException("0x8007139F") }.CallAsync, string.Empty);
        Assert.That(Assert.ThrowsAsync<WebPageException>(() => world.RunAsync("return 1"))!.Message, Is.EqualTo("the page is not ready"));
        Assert.That(await world.PictureAsync(), Is.Null);
    }

    [Test]
    public async Task ItsPictureShowsWhereThePageIsScrolledTo()
    {
        var browser = new Browser();
        Assert.That(await new DevToolsWorld(browser.CallAsync, string.Empty).PictureAsync(), Is.EqualTo(new byte[] { 1, 2, 3 }));
        Assert.That(browser.Calls.Single().Told.ContainsKey("clip"), Is.False);
    }

    /// <summary>The page itself is let in under the name that this web view has for it, and nothing else under that name.</summary>
    [Test]
    public void OnlyThePageThatWasGivenAsTextIsLetIn()
    {
        const string text = "data:text/html;charset=utf-8;base64,PHA+eDwvcD4=";
        var (guard, given) = (new MiniAppGuard(), new GivenAsText());
        Assert.That(guard.MayGo(given.AddressOf(text), isMainFrame: true), Is.False, "nothing was given yet");
        given.Give();
        Assert.That(given.AddressOf("https://shop.example/"), Is.EqualTo("https://shop.example/"));
        Assert.That(guard.MayGo(given.AddressOf(text), isMainFrame: true), Is.True);
        foreach (string later in new[] { text, "about:blank", "data:text/html,x", "https://shop.example/" })
            Assert.That(guard.MayGo(given.AddressOf(later), isMainFrame: true), Is.False, later);
        given = new GivenAsText();
        given.Give();
        Assert.That(new MiniAppGuard().MayGo(given.AddressOf(text), isMainFrame: false), Is.False, "a frame never");
        Assert.That(guard.Refused, Is.EqualTo(5));
    }
}
