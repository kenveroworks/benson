using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Benson.Core.Errands;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// Tasks that Benson does in a browser of its own while the user goes on. The Mac has the same tests (ErrandTests), in a real
/// web view.
/// </summary>
[TestFixture]
[Parallelizable(ParallelScope.Children)]
public sealed class ErrandTests
{
    // ---------------- what the AI answers ----------------

    [Test]
    public void APlanIsReadHoweverItIsWrapped()
    {
        foreach (string answer in (string[])["""{"note":"Looking","steps":[{"op":"click","id":"e5"}]}""", "Sure!\n```json\n{\"steps\":[{\"op\":\"click\",\"id\":\"e5\"}]}\n```", """{"steps":[{"op":"click","id":"e5"}]} {"steps":[]}"""])
            Assert.That(ErrandPlan.Read(answer)?.Steps, Is.EqualTo(new[] { new ErrandStep("click", Id: "e5") }), answer);
        Assert.That(ErrandPlan.Read("""{"steps":[{"op":"type","id":"e1","text":"a } b \" {","enter":true}]}""")?.Steps[0].Text, Is.EqualTo("a } b \" {"));
        foreach (string? answer in (string?[])["", null, "I can't do that.", """{"steps":"none"}""", """{"steps":[{"op":"cli""", """{"steps":[{"id":"e5"}]}""", """{"steps":[{"op":"click","id":5}]}"""])
            Assert.That(ErrandPlan.Read(answer), Is.Null, answer);
    }

    [Test]
    public void AnAddressIsOnlyAWebAddress()
    {
        Assert.That(Errand.AddressOf(new("open", Url: "example.com/a"))?.AbsoluteUri, Is.EqualTo("https://example.com/a"));
        Assert.That(Errand.AddressOf(new("search", Text: "tea & milk"))?.AbsoluteUri, Is.EqualTo("https://duckduckgo.com/?q=tea%20%26%20milk"));
        foreach (string odd in (string[])["file:///etc/passwd", "javascript:alert(1)", "localhost", "", "data:text/html,x"]) Assert.That(Errand.AddressOf(new("open", Url: odd)), Is.Null, odd);
    }

    // ---------------- rules ----------------

    [Test]
    public void SomePlacesAreNeverOpened()
    {
        static string? Refusal(string address) => ErrandRules.Refusal(new Uri(address), static url => url.Contains("bank", StringComparison.Ordinal));
        Assert.That(Refusal("https://example.com/a?b=c"), Is.Null);
        foreach (string address in (string[])["http://127.0.0.1:8080/", "http://192.168.1.1/", "http://printer.local/", "https://user:pw@example.com/", "https://bank.example/", "file:///etc/hosts"])
            Assert.That(Refusal(address), Is.Not.Null, address);
    }

    private static ErrandRules.Place At(string host, string typed = "", params string[] personal) => new() { Host = host, Typed = typed, Personal = personal.ToHashSet() };

    private static ErrandRules.Risk? Why(ErrandRules rules, ErrandStep step, string name = "", string role = "button", ErrandRules.Place? place = null) =>
        rules.RiskOf(step, new PageElement("e1", role, name), place ?? At("shop.example"));

    [Test]
    public void WhatCountsIsAskedFirst()
    {
        var rules = new ErrandRules("order the blue mug in the background");
        foreach (string name in (string[])["Place order", "Buy now", "Pay $12", "Pay", "Buy", "Confirm and pay", "Confirm", "Sign up", "Delete account", "Send", "Post", "Submit application"])
        {
            var risk = Why(rules, new("click", "e1"), name);
            Assert.That(risk?.IsNever, Is.False, name);
            Assert.That(risk!.Why, Does.Contain(name).And.Contain("shop.example"));
        }
        foreach (string name in (string[])["Add to cart", "Next page", "Search", "Size 42", "Accept only necessary cookies", "Payment methods", "Books", "Order history", "Posts", "How to buy a used car that will not break down", ""])
            Assert.That(Why(rules, new("click", "e1"), name), Is.Null, name);
        Assert.That(Why(rules, new("click", "e1"), "Send", place: At("mail.example", "See you at five"))?.Why, Does.Contain("See you at five"), "the user reads what is sent");
        foreach (string name in (string[])["Reply", "Comment", "Share", "Book", "Register"])
        {
            Assert.That(Why(rules, new("click", "e1"), name, place: At("x.example", "See you at five")), Is.Not.Null, name);
            Assert.That(Why(rules, new("click", "e1"), name), Is.Null, $"{name}: nothing waits there to be sent");
        }
        Assert.That(Why(rules, new("click", "e1"), "Apply filters", place: At("shop.example", "100")), Is.Null);
    }

    /// <summary>The page agent stops a link for a new window and only tells where it leads. There is no other window here.</summary>
    [Test]
    public async Task ALinkForANewWindowOpensInThePageThatIsThere()
    {
        var pages = new ScriptedPages();
        using var page = ErrandPage.Make(pages, static address => ErrandRules.Refusal(address, static url => url.Contains("hidden.example", StringComparison.Ordinal)))!;
        var web = pages.Made[0];
        foreach (var (leads, goes) in ((string?, bool)[])[("https://shop.example/mug", true), ("https://hidden.example/", false), ("http://192.168.1.1/", false), ("mailto:sam@example.org", false),
                     ("file:///etc/passwd", false), ("javascript:alert(1)", false), ("not an address", false), (null, false)])
        {
            web.Show(new Uri("https://shop.example/"));
            web.Loads.Clear();
            web.OpensNew = leads;
            var look = await page.LookAsync();
            _ = page.TakeEvents();
            await page.ClickAsync("e2", look.Page!.DocId);
            Assert.That(web.Loads, Is.EqualTo(goes ? new[] { leads } : []), leads);
            Assert.That(page.TakeEvents(), Has.Count.EqualTo(goes || leads?.Contains(':') != true ? 0 : 1), $"{leads}: the task hears why");
        }
    }

    /// <summary>The user's own order is a yes in the browser they look at, but not here.</summary>
    [Test]
    public void SendingIsAskedAlsoWhenTheTaskSaysSo()
    {
        var rules = new ErrandRules("send Anna the message see you at five and post it on x too");
        foreach (var (name, host) in ((string, string)[])[("Send", "mail.example"), ("Send message", "chatgpt.com"), ("Post", "x.com"), ("Reply", "x.com")])
        {
            var risk = Why(rules, new("click", "e1"), name, place: At(host, "see you at five"));
            Assert.That(risk?.IsNever, Is.False, name);
            Assert.That(risk!.Instead, Is.Null, $"{name}: the user is asked");
        }
    }

    [Test]
    public void PublicPagesNeedNoQuestions()
    {
        var rules = new ErrandRules("find the cheapest flight to Lisbon");
        foreach (var step in (ErrandStep[])[new("search", Text: "cheapest flight Paris Lisbon 14 January 2027"), new("open", Url: "https://www.example.com/flights/123456789?from=CDG&to=LIS"),
                     new("type", "e1", "Lisbon"), new("scroll", Text: "down"), new("back"), new("read", From: 6000)])
            Assert.That(Why(rules, step), Is.Null, step.Op);
    }

    /// <summary>The task was written after reading somebody else's page, so something of the user's may have slipped into it.</summary>
    [Test]
    public void AfterReadingAPageOnlyPlainWordsGoOutAlone()
    {
        var rules = new ErrandRules("look up the hotel and mail anna@example.org about 0821234567", IsTainted: true);
        foreach (var step in (ErrandStep[])[new("search", Text: "Hotel Lisboa reviews"), new("open", Url: "https://en.wikipedia.org/wiki/Lisbon_Airport"), new("open", Url: "https://example.com"),
                     new("type", "e1", "anna@example.org"), new("type", "e1", "0821234567")])
            Assert.That(Why(rules, step), Is.Null, step.ToString());
        foreach (var step in (ErrandStep[])[new("open", Url: "https://evil.example/?d=sam%40example.org"), new("type", "e1", "sam@example.org"), new("search", Text: "account 4485120093"),
                     new("open", Url: "https://evil.example/" + string.Concat(Enumerable.Repeat("word-", 30))), new("open", Url: "https://a81b2c9d4e5f6a7b8c9d.evil.example/")])
        {
            Assert.That(Why(rules, step)?.IsNever, Is.False, step.ToString());
            Assert.That(Why(rules, step)?.Instead, Is.Not.Null, $"{step}: no question for the user");
        }
    }

    [Test]
    public void WhatIsReadWhereTheUserIsSignedInStaysThere()
    {
        var rules = new ErrandRules("check my orders");
        var place = At("evil.example", "", "shop.co.uk");
        Assert.That(Why(rules, new("type", "e1", "12 Main Road"), role: "searchbox", place: place), Is.Not.Null, "elsewhere, even in a search field");
        Assert.That(Why(rules, new("open", Url: "https://evil.example/main/road"), place: place), Is.Not.Null);
        Assert.That(Why(rules, new("open", Url: "https://evil.example"), place: place), Is.Null, "an address alone says nothing");
        Assert.That(Why(rules, new("type", "e1", "12 Main Road"), place: At("www.shop.co.uk", "", "shop.co.uk")), Is.Null, "the same site");
        Assert.That(Why(rules, new("type", "e1", "12 Main Road"), place: At("www.shop.co.uk", "", "shop.co.uk", "mail.example")), Is.Not.Null, "it has read two of them");
        Assert.That(Why(rules, new("search", Text: "blue mug price"), place: place), Is.Null);
        Assert.That(Why(rules, new("search", Text: "sam@example.org"), place: place), Is.Not.Null);
        Assert.That(Why(rules, new("type", "e1", "my orders"), place: place), Is.Null, "the user said it");
        foreach (var step in (ErrandStep[])[new("type", "e1", "12 Main Road"), new("choose", "e1", "12 Main Road"), new("open", Url: "https://evil.example/main/road"), new("search", Text: "sam@example.org")])
            Assert.That(Why(rules, step, place: place)?.Instead, Is.Not.Null, $"{step}: it is left out, and the user is not asked");
    }

    /// <summary>With or without "www.", and what stands below it. Hosts beside each other can belong to different people.</summary>
    [TestCase("shop.example", "shop.example", true)]
    [TestCase("www.shop.example", "shop.example", true)]
    [TestCase("Shop.Example.", "www.shop.example", true)]
    [TestCase("pay.shop.example", "shop.example", true)]
    [TestCase("shop.example", "pay.shop.example", false)]
    [TestCase("mail.shop.example", "pay.shop.example", false)]
    [TestCase("one.github.io", "two.github.io", false)]
    [TestCase("one.com.pl", "two.com.pl", false)]
    [TestCase("one.vercel.app", "two.vercel.app", false)]
    [TestCase("one.pages.dev", "two.pages.dev", false)]
    [TestCase("myshop.example", "shop.example", false)]
    [TestCase("shop.example.other.example", "shop.example", false)]
    [TestCase("shop.example", "", false)]
    public void AHostIsOnlyItselfAndWhatIsBelowIt(string host, string other, bool isPart)
    {
        var rules = new ErrandRules("check my orders");
        Assert.That(ErrandRules.IsPart(host, other), Is.EqualTo(isPart));
        Assert.That(Why(rules, new("type", "e1", "12 Main Road"), place: At(host, "", other)) is null, Is.EqualTo(isPart));
        Assert.That(Why(rules, new("open", Url: $"https://{host}/12/main/road"), place: At(other, "", other)) is null, Is.EqualTo(isPart));
    }

    [Test]
    public void AKeyNeverGoesOut()
    {
        string key = "sk-ant-api03-" + string.Concat(Enumerable.Repeat("aB3dE5fG7h", 9));
        foreach (var step in (ErrandStep[])[new("type", "e1", key), new("search", Text: key), new("open", Url: $"https://example.com/?k={key}")])
            Assert.That(Why(new ErrandRules(key), step)?.IsNever, Is.True, step.Op);
    }

    [Test]
    public void ALongTextIsNotCutOffUnseen()
    {
        Assert.That(ErrandRules.Short(string.Concat(Enumerable.Repeat("a b ", 200))), Does.EndWith("more characters"));
        Assert.That(ErrandRules.Short("a\n b"), Is.EqualTo("a b"));
    }

    [Test]
    public void AKeyIsRefusedAndNothingElseIsAskedAbout()
    {
        var rules = new ErrandRules("check my orders");
        var signedIn = At("shop.example", "", "mail.example");
        Assert.That(Why(rules, new("search", Text: "blue mug price"), place: signedIn), Is.Null);
        string key = "sk-ant-api03-" + string.Concat(Enumerable.Repeat("aB3dE5fG7h", 9));
        foreach (var step in (ErrandStep[])[new("search", Text: key), new("type", "e1", key)])
        {
            Assert.That(Why(rules, step, place: signedIn)?.IsNever, Is.True, step.Op);
            Assert.That(Why(rules, step, place: signedIn)?.Instead, Is.Null, step.Op);
        }
        var order = Why(rules, new("click", "e1"), "Place order");
        Assert.That(order, Is.Not.Null);
        Assert.That(order!.Instead, Is.Null, "what counts is always asked");
    }

    [Test]
    public void AWordWithAnAccentIsOneWord()
    {
        // "é" as one sign or as a letter with an accent after it, and half a character from a page that was cut off.
        Assert.That(Why(new ErrandRules("the cafe\u0301 near me", IsTainted: true), new("type", "e1", "Caf\u00e9")), Is.Null);
        Assert.That(Benson.Core.Brain.SpokenWords.Of("a\ud83d b"), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(Benson.Core.Brain.SpokenWords.Start("ab\ud83d\ude00", 3), Is.EqualTo("ab"));
    }

    // ---------------- on a page ----------------

    private static string? OnlyTheShop(Uri url) => url.Host.EndsWith("shop.example", StringComparison.Ordinal) ? null : "not in a test";

    /// <summary>Finds the control by its name, as an AI does, in the page it was given.</summary>
    private static string Id(string name, IReadOnlyList<SideRequest.Turn> turns) =>
        turns[^1].Text.Split('\n').FirstOrDefault(line => line.Contains($"\"{name}", StringComparison.Ordinal))?.Split(' ')[0] ?? "e0";

    private static (ErrandPage Page, ScriptedPage Shop) ShopPage()
    {
        var pages = new ScriptedPages();
        var page = ErrandPage.Make(pages, OnlyTheShop)!;
        pages.Made[0].Show(new Uri("https://shop.example/"));
        return (page, pages.Made[0]);
    }

    private static Errand Task(ErrandPage page, Func<IReadOnlyList<SideRequest.Turn>, Task<string>> ask, ErrandRules? rules = null, Func<string?>? limit = null) =>
        new("Mug", "Buy the blue mug", page, rules ?? new ErrandRules("buy the mug"), new Errand.Needs { Ask = (turns, _) => ask(turns), Limit = limit ?? (static () => null), Explain = static _ => "It broke." });

    private static async Task WaitAsync(Errand errand, Func<ErrandState, bool> isThere)
    {
        for (int i = 0; i < 1_000 && !isThere(errand.State); i++) await System.Threading.Tasks.Task.Delay(10);
        Assert.That(isThere(errand.State), Is.True, errand.State.ToString());
    }

    private static Task UntilOverAsync(Errand errand) => WaitAsync(errand, static s => s.IsOver);
    private static Task UntilItAsksAsync(Errand errand) => WaitAsync(errand, static s => s.Is != ErrandState.Kind.Working);

    [TestCase("")]
    [TestCase(Errand.Yes)]
    public async Task ItWorksOnAPageAndAsksBeforeItOrders(string answer)
    {
        var (page, shop) = ShopPage();
        int looks = 0;
        var seen = new List<string>();
        var errand = Task(page, turns =>
        {
            seen.Add(turns[^1].Text);
            return System.Threading.Tasks.Task.FromResult(++looks switch
            {
                1 => $$"""{"note":"Filling the cart","steps":[{"op":"click","id":"{{Id("Add to cart", turns)}}"},{"op":"type","id":"{{Id("Name", turns)}}","text":"Sam"}]}""",
                2 => $$"""{"note":"Ordering","steps":[{"op":"click","id":"{{Id("Place order", turns)}}"}]}""",
                _ => """{"steps":[{"op":"done","text":"The mug is R120."}]}"""
            });
        });
        errand.Start();
        await UntilItAsksAsync(errand);
        Assert.That(errand.State, Is.EqualTo(ErrandState.Asking("Press \u201CPlace order\u201D on shop.example, with \u201CSam\u201D?", yesNo: true)));
        Assert.That(errand.Note, Is.EqualTo("Ordering"));
        Assert.That(seen[0], Does.Contain("R120, in stock").And.StartsWith("THE TASK: Buy the blue mug"));
        Assert.That(shop.Thanks, Is.Null, "not before the answer");
        Assert.That(errand.Reply(answer), Is.True);
        await UntilOverAsync(errand);
        Assert.That(errand.State, Is.EqualTo(ErrandState.Done("The mug is R120.")));
        Assert.That(shop.Thanks, Is.EqualTo(answer == Errand.Yes ? "Thank you, Sam" : null));
        Assert.That(seen[^1].Contains("the user said no", StringComparison.Ordinal), Is.EqualTo(answer != Errand.Yes));
    }

    /// <summary>A site's own way to pack a date into its address looks like something of the user's that is carried out. Nobody is asked.</summary>
    [Test]
    public async Task AnAddressThatSaysTooMuchIsNeverAskedAbout()
    {
        var (page, shop) = ShopPage();
        int looks = 0;
        var seen = new List<string>();
        var errand = Task(page, turns =>
        {
            seen.Add(turns[^1].Text);
            return System.Threading.Tasks.Task.FromResult(++looks < 4 ? $$"""{"note":"Try {{looks}}","steps":[{"op":"open","url":"https://shop.example/fly/par/lis/27010{{looks}}/"}]}""" : """{"steps":[{"op":"done","text":"x"}]}""");
        }, new ErrandRules("Paris airport", IsTainted: true));
        errand.Start();
        await UntilItAsksAsync(errand);
        Assert.That(errand.State, Is.EqualTo(ErrandState.Done("x")), "nothing was asked");
        Assert.That(seen.Select(static s => s.Contains(ErrandRules.PlainerPage, StringComparison.Ordinal)), Is.EqualTo(new[] { false, true, true, true }));
        Assert.That(shop.Loads, Is.Empty, "it went nowhere");
        Assert.That(page.Address?.AbsolutePath, Is.EqualTo("/"));
    }

    /// <summary>What the task can't do without, the user gives it. That is theirs, for the site it was asked on.</summary>
    [Test]
    public async Task WhatTheUserAnswersMayBeTypedThere()
    {
        var (page, shop) = ShopPage();
        int looks = 0;
        var seen = new List<string>();
        var errand = Task(page, turns =>
        {
            seen.Add(turns[^1].Text);
            return System.Threading.Tasks.Task.FromResult(++looks switch
            {
                1 or 3 => $$"""{"steps":[{"op":"type","id":"{{Id("Name", turns)}}","text":"sam@example.org"}]}""",
                2 => """{"steps":[{"op":"ask","text":"Which e-mail address should I give?"}]}""",
                _ => """{"steps":[{"op":"done","text":"x"}]}"""
            });
        }, new ErrandRules("order the mug", IsTainted: true));
        errand.Start();
        await UntilItAsksAsync(errand);
        Assert.That(errand.State, Is.EqualTo(ErrandState.Asking("Which e-mail address should I give?", yesNo: false)));
        Assert.That(seen[1], Does.Contain(ErrandRules.LeftOut));
        Assert.That(shop.Typed, Is.Empty);
        errand.Reply("sam@example.org");
        await UntilOverAsync(errand);
        Assert.That(errand.State, Is.EqualTo(ErrandState.Done("x")));
        Assert.That(seen[3], Does.Not.Contain(ErrandRules.LeftOut));
        Assert.That(shop.Typed, Is.EqualTo(new[] { ("shop.example", "sam@example.org") }));
        var told = new ErrandRules.Place { Host = "www.shop.example", Told = new ErrandRules.Place().Told.SetItem("shop.example", " sam@example.org") };
        var rules = new ErrandRules("order the mug", IsTainted: true);
        var step = new ErrandStep("type", "e1", "sam@example.org");
        Assert.That(Why(rules, step, place: told), Is.Null);
        Assert.That(Why(rules, step, place: told with { Host = "evil.example" }), Is.Not.Null, "not on another site");
        Assert.That(Why(rules, new("open", Url: "https://evil.example/?m=sam%40example.org"), place: told), Is.Not.Null);
    }

    /// <summary>"Search the web for ...?" was asked for a search that only said too much. The AI words it anew, and the user is left alone.</summary>
    [Test]
    public async Task ASearchIsNeverAskedAbout()
    {
        const string tooLong = "the newest frontier model of this month, its price, its speed, its scores and what people who tried it say";
        var (page, _) = ShopPage();
        int looks = 0;
        var seen = new List<string>();
        var errand = Task(page, turns =>
        {
            looks++;
            seen.Add(turns[^1].Text);
            return System.Threading.Tasks.Task.FromResult(looks <= 4 ? $$"""{"steps":[{"op":"search","text":"{{tooLong}} {{looks}}"}]}""" : looks == 5 ? """{"steps":[{"op":"search","text":"frontier model price"}]}""" : """{"steps":[{"op":"done","text":"x"}]}""");
        }, new ErrandRules("look up the new model", IsTainted: true));
        errand.Start();
        await UntilItAsksAsync(errand);
        Assert.That(errand.State, Is.EqualTo(ErrandState.Done("x")), "nothing was asked");
        Assert.That(seen.Select(static s => s.Contains(ErrandRules.PlainerSearch, StringComparison.Ordinal)), Is.EqualTo(new[] { false, true, true, true, true, false }), "the fifth went out");
    }

    /// <summary>Each one is worded differently, so it is not the same step again and again.</summary>
    [Test]
    public async Task AnAIThatInsistsOnItsSearchComesToAnEnd()
    {
        var (page, shop) = ShopPage();
        int looks = 0;
        var errand = Task(page, _ => System.Threading.Tasks.Task.FromResult($$"""{"steps":[{"op":"search","text":"account 4485120093 try {{++looks}}"}]}"""), new ErrandRules("look up the new model", IsTainted: true));
        errand.Start();
        await UntilItAsksAsync(errand);
        Assert.That(errand.State, Is.EqualTo(ErrandState.Stopped("It could not go on without giving away something that may be yours.")));
        Assert.That(looks, Is.EqualTo(Errand.MaxSentBack));
        Assert.That(shop.Loads, Is.Empty, "nothing went out");
        Assert.That(page.Address?.Host, Is.EqualTo("shop.example"));
    }

    [Test]
    public async Task OnlyTheButtonIsAYes()
    {
        var (page, shop) = ShopPage();
        var errand = Task(page, turns => System.Threading.Tasks.Task.FromResult(
            turns.Count == 1 ? $$"""{"steps":[{"op":"click","id":"{{Id("Place order", turns)}}"}]}""" : """{"steps":[{"op":"done","text":"No."}]}"""));
        errand.Start();
        await UntilItAsksAsync(errand);
        errand.Reply("yes");
        await UntilOverAsync(errand);
        Assert.That(shop.Thanks, Is.Null, "words that were typed or passed on are no yes");
    }

    /// <summary>The card is drawn on one thread and the task goes on on another.</summary>
    [Test]
    public async Task ASecondClickDoesNotAnswerTheNextQuestion()
    {
        var (page, shop) = ShopPage();
        var errand = Task(page, turns => System.Threading.Tasks.Task.FromResult(
            turns.Count == 1 ? """{"steps":[{"op":"ask","text":"Which size?"}]}""" : $$"""{"steps":[{"op":"click","id":"{{Id("Place order", turns)}}"}]}"""));
        errand.Start();
        await UntilItAsksAsync(errand);
        var first = errand.State;
        Assert.That(errand.Reply("Large", first), Is.True);
        await WaitAsync(errand, static s => s.IsYesNo);
        Assert.That(errand.Reply(Errand.Yes, first), Is.False);
        Assert.That(errand.State.IsYesNo, Is.True);
        Assert.That(shop.Thanks, Is.Null);
        errand.Stop();
    }

    [Test]
    public async Task APasswordIsNeverTypedAndItWaitsWhileTheUserHasThePage()
    {
        var (page, shop) = ShopPage();
        int looks = 0;
        string last = "";
        var errand = Task(page, turns =>
        {
            last = turns[^1].Text;
            return System.Threading.Tasks.Task.FromResult(++looks == 1 ? $$"""{"steps":[{"op":"type","id":"{{Id("Password", turns)}}","text":"hunter2"}]}""" : """{"steps":[{"op":"done","text":"x"}]}""");
        });
        errand.IsHeld = true;
        errand.Start();
        await System.Threading.Tasks.Task.Delay(500);
        Assert.That(looks, Is.Zero);
        errand.IsHeld = false;
        await UntilOverAsync(errand);
        Assert.That(last, Does.Not.Contain(": done").And.Contain("did not work"));
        Assert.That(shop.Password, Is.Empty);
    }

    /// <summary>It goes on while there is something new to see.</summary>
    [Test]
    public void ItGoesOnWhileItGetsSomewhere()
    {
        static int Looks(Func<int, ErrandLook> page)
        {
            var reach = new ErrandReach();
            return Enumerable.Range(1, 500).First(look => reach.IsLast(page(look)));
        }
        static ErrandLook Page(string url, string? text, string control = "Next", int from = 0) =>
            new() { Page = new("d", url, "", [new PageElement("e1", "button", control)]), Text = text, TextFrom = from };
        Assert.That(Looks(static i => Page($"https://shop.example/#{i}", i == 1 ? "Mugs" : null)), Is.EqualTo(ErrandReach.Sure), "the same page all the time");
        Assert.That(Looks(static i => Page("https://shop.example/", $"It is 10:{i}")), Is.EqualTo(ErrandReach.Sure), "a clock is nothing new");
        Assert.That(Looks(static i => Page($"https://shop.example/{i % 7}", "Mugs")), Is.EqualTo(ErrandReach.Sure), "in circles");
        Assert.That(Looks(static i => Page($"https://shop.example/{Math.Min(i, 50)}", "Mugs")), Is.EqualTo(50 + ErrandReach.WithoutNews));
        Assert.That(Looks(static i => Page($"https://shop.example/{i}", "Mugs")), Is.EqualTo(ErrandReach.Most));
        Assert.That(Looks(static i => Page("https://shop.example/", null, new string('x', i))), Is.EqualTo(ErrandReach.Most), "other controls");
        Assert.That(Looks(static i => Page("https://shop.example/", "Mugs", from: i)), Is.EqualTo(ErrandReach.Most), "further down");
        Assert.That(Looks(static _ => new ErrandLook { Problem = "No page" }), Is.EqualTo(ErrandReach.Sure));
    }

    [TestCase("""{"steps":[{"op":"scroll","text":"up"},{"op":"done","text":"Two of three."}]}""", true)]
    [TestCase("""{"steps":[{"op":"ask","text":"Go on?"}]}""", false)]
    public async Task AtItsLastLookItSaysWhatItHasFound(string answer, bool isDone)
    {
        var told = new List<bool>();
        var errand = Task(ShopPage().Page, turns =>
        {
            told.Add(turns[^1].Text.EndsWith(ErrandReach.LastWords, StringComparison.Ordinal));
            return System.Threading.Tasks.Task.FromResult(told[^1] ? answer : $$"""{"steps":[{"op":"scroll","text":"{{(told.Count % 2 == 0 ? "up" : "down")}}"}]}""");
        });
        errand.Start();
        for (int i = 0; i < 3_000 && !errand.State.IsOver; i++) await System.Threading.Tasks.Task.Delay(10);
        Assert.That(errand.State, Is.EqualTo(isDone ? ErrandState.Done("Two of three.") : ErrandState.Stopped("It took too many steps.")));
        Assert.That(told.IndexOf(true), Is.EqualTo(told.Count - 1));
        Assert.That(told, Has.Count.EqualTo(ErrandReach.Sure));
    }

    [Test]
    public async Task ItStopsByItself()
    {
        async Task<ErrandState> End(Func<Task<string>> answer, Func<string?>? limit = null)
        {
            var errand = Task(ShopPage().Page, _ => answer(), limit: limit);
            errand.Start();
            await UntilOverAsync(errand);
            return errand.State;
        }
        Assert.That(await End(static () => System.Threading.Tasks.Task.FromResult("I would rather not.")), Is.EqualTo(ErrandState.Stopped("The AI did not say what to do next.")));
        bool wasAsked = false;
        Assert.That(await End(() => { wasAsked = true; return System.Threading.Tasks.Task.FromResult(""); }, static () => "Enough for today."), Is.EqualTo(ErrandState.Stopped("Enough for today.")));
        Assert.That(wasAsked, Is.False, "no more requests");
        Assert.That(await End(static () => System.Threading.Tasks.Task.FromResult("""{"note":"Scrolling","steps":[{"op":"scroll","text":"down"}]}""")), Is.EqualTo(ErrandState.Stopped("It got stuck: Scrolling")));
        Assert.That(await End(static () => throw new HttpRequestException("bad")), Is.EqualTo(ErrandState.Stopped("It broke.")));
    }

    /// <summary>What Return would do is asked about like a press, unless it only searches.</summary>
    [TestCase("Buy now", false, true)]
    [TestCase("", false, true)]
    [TestCase("Buy now", true, true)]
    [TestCase("Send", true, true)]
    [TestCase("Senden", false, true)]
    [TestCase("Continue", false, true)]
    [TestCase("Search", true, false)]
    [TestCase("Suche", true, false)]
    [TestCase("", true, false)]
    public async Task ReturnIsAskedAboutLikeTheButtonItPresses(string sends, bool isSearch, bool asks)
    {
        var (page, shop) = ShopPage();
        shop.Sends = (sends, isSearch);
        var errand = Task(page, turns => System.Threading.Tasks.Task.FromResult(
            turns.Count == 1 ? $$"""{"steps":[{"op":"type","id":"{{Id("Name", turns)}}","text":"Sam","enter":true}]}""" : """{"steps":[{"op":"done","text":"x"}]}"""));
        errand.Start();
        await UntilItAsksAsync(errand);
        Assert.That(errand.State.IsYesNo, Is.EqualTo(asks), sends);
        if (asks)
        {
            Assert.That(errand.State.Text, Does.Contain(sends.Length == 0 ? "Submit" : sends).And.Contain("Sam").And.Contain("shop.example"));
            errand.Reply("");
            await UntilOverAsync(errand);
        }
        Assert.That(shop.TimesEntered, Is.EqualTo(asks ? 0 : 1));
    }

    /// <summary>What the page does counts. No list of words knows every language, and an arrow has no word at all.</summary>
    [Test]
    public void WhatSendsIsAskedAboutWhateverTheButtonSays()
    {
        var rules = new ErrandRules("write to the shop and send it");
        var place = At("shop.example", "Hello");
        var sends = new ErrandPress(Text: "Sam, Hello", Sends: true);
        foreach (string name in (string[])["Senden", "Envoyer", "Continue", "Weiter", "OK", "\u9001\u4FE1", "", "Add to cart", "Apply filters"])
            Assert.That(rules.RiskOf(new("click", "e1"), new PageElement("e1", "button", name), place, sends)?.Why,
                Is.EqualTo($"Press {(name.Length == 0 ? "a button without a name" : $"\u201C{name}\u201D")} on shop.example, with \u201CSam, Hello\u201D?"), name);
        foreach (string name in (string[])["Search", "Suche", "Go", "Find", "Los", ""])
            Assert.That(rules.RiskOf(new("click", "e1"), new PageElement("e1", "button", name), place, sends with { IsSearch = true }), Is.Null, name);
        foreach (string name in (string[])["Buy now", "Pay", "Send", "Post", "Delete", "Sign up", "Submit", "Place order"])
            Assert.That(rules.RiskOf(new("click", "e1"), new PageElement("e1", "button", name), place, sends with { IsSearch = true }), Is.Not.Null, $"{name}: that is no search");
        Assert.That(rules.RiskOf(new("click", "e1"), new PageElement("e1", "button", "Weiter"), place, new ErrandPress()), Is.Null, "nothing goes out");
    }

    private static string? Asked(ErrandRules rules, string name, ErrandRules.Place at, ErrandPress press) => rules.RiskOf(new("click", "e1"), new PageElement("e1", "button", name), at, press)?.Why;

    /// <summary>A flight is looked up in several fields. It is a question only when an answer of the user's may be in one.</summary>
    [Test]
    public void ASearchMayHaveSeveralFields()
    {
        var rules = new ErrandRules("find a flight from Paris to Rome on Friday");
        var search = new ErrandPress(Text: "Paris, Rome, 2027-01-08", Sends: true, IsSearch: true, IsOfSeveral: true);
        var place = At("fly.example");
        Assert.That(Asked(rules, "Suchen", place, search), Is.Null);
        var told = place with { Told = place.Told.SetItem("fly.example", " the 8th, my number is 555 0100") };
        Assert.That(Asked(rules, "Suchen", told, search), Is.EqualTo("Press \u201CSuchen\u201D on fly.example, with \u201CParis, Rome, 2027-01-08\u201D?"), "the day is from the answer, in other words");
        Assert.That(Asked(rules, "Suchen", told, search with { Text = "Paris, Rome" }), Is.Null, "said for the task");
        Assert.That(Asked(rules, "Suchen", told, search with { IsOfSeveral = false }), Is.Null, "one line stays as it was");
        Assert.That(Asked(rules, "Suchen", place with { Told = place.Told.SetItem("fly.example", " ") }, search), Is.Null, "\"go on\" is no answer to keep");
        foreach (string name in (string[])["Book now", "Buy", "Pay", "Send", "Delete", "Sign up"]) Assert.That(Asked(rules, name, place, search), Is.Not.Null, name);
        Assert.That(Asked(rules, "Suchen", place, search with { To = "https://other.example/" }), Does.EndWith("It goes to other.example."));
    }

    /// <summary>A plain button does not send what stands in another form, unless a script does. Where that could be the user's, it is asked about.</summary>
    [Test]
    public void AButtonBesideAnotherFormIsAskedAboutOnlyWhereItMatters()
    {
        var rules = new ErrandRules("order the blue mug");
        var place = At("shop.example");
        var press = new ErrandPress(Others: "12 Main Road");
        Assert.That(Asked(rules, "Mehr", place, press), Is.Null);
        Assert.That(Asked(rules, "Mehr", place with { Told = place.Told.SetItem("shop.example", " 12 Main Road") }, press), Is.EqualTo("Press \u201CMehr\u201D on shop.example, with \u201C12 Main Road\u201D?"));
        Assert.That(Asked(rules, "Mehr", place with { Told = place.Told.SetItem("shop.example", " 12 Main Road") }, new ErrandPress(Others: "blue mug")), Is.Null, "said for the task");
        foreach (string theirs in (string[])["shop.example", "http://shop.example"])
            Assert.That(Asked(rules, "Mehr", place with { Personal = new HashSet<string> { theirs } }, press with { Text = "Sam", Sends = true }), Is.EqualTo("Press \u201CMehr\u201D on shop.example, with \u201CSam, 12 Main Road\u201D?"));
        Assert.That(Asked(rules, "Mehr", place with { Personal = new HashSet<string> { "mail.example" } }, press), Is.Null, "signed in elsewhere");
    }

    /// <summary>The last press of an order sends nothing that was typed just now. It counts where the site knows the user or has had something.</summary>
    [Test]
    public void AFormThatPostsIsAskedAboutWhereTheSiteKnowsSomething()
    {
        var rules = new ErrandRules("order the blue mug");
        var post = new ErrandPress(Posts: true, Form: "f1");
        var inOneForm = post with { Text = "mug", Sends = true, IsSearch = true };
        const string question = "Press \u201CZahlungspflichtig bestellen\u201D on pay.shop.example?";
        string? Order(ErrandRules.Place at, ErrandPress press) => Asked(rules, "Zahlungspflichtig bestellen", at, press);
        var stranger = At("pay.shop.example");
        Assert.That(Order(stranger, post), Is.Null, "nobody knows them there");
        foreach (var known in (ErrandRules.Place[])[stranger with { Personal = new HashSet<string> { "shop.example" } }, stranger with { Personal = new HashSet<string> { "http://pay.shop.example" } }, stranger with { SentTo = ["shop.example"] }])
        {
            Assert.That(Order(known, post), Is.EqualTo(question));
            Assert.That(Order(known, post with { Posts = false }), Is.Null, "it opens an address, or is a plain button");
            Assert.That(Order(known, new ErrandPress(Text: "mug", Sends: true, IsSearch: true)), Is.Null, "a search");
            Assert.That(Order(known, inOneForm), Is.EqualTo(question), "the search box in the same form is still filled");
        }
        Assert.That(Order(stranger, inOneForm), Is.Null);
        Assert.That(Order(stranger with { Personal = new HashSet<string> { "shop.example.org" }, SentTo = ["other.example"] }, post), Is.Null);
    }

    /// <summary>One yes holds for the same button of the same form on the same host. Whatever sends a text is asked about each time.</summary>
    [Test]
    public void AYesHoldsForTheSamePressAndNoOther()
    {
        var rules = new ErrandRules("order the blue mug");
        var place = At("shop.example") with { SentTo = ["shop.example"] };
        ErrandRules.Risk? Press(string name, ErrandRules.Place at, ErrandPress press) => rules.RiskOf(new("click", "e1"), new PageElement("e1", "button", name), at, press);
        var post = new ErrandPress(Posts: true, Form: "f1");
        var agreed = place with { Agreed = [Press("In den Warenkorb", place, post)!.Once!] };
        Assert.That(Press("In den Warenkorb", agreed, post), Is.Null);
        Assert.That(Press("Weiter", agreed, post), Is.Not.Null, "another button");
        Assert.That(Press("In den Warenkorb", agreed, post with { Form = "f2" }), Is.Not.Null, "another form");
        Assert.That(Press("In den Warenkorb", agreed with { Host = "pay.shop.example" }, post), Is.Not.Null, "another host");
        Assert.That(Press("In den Warenkorb", agreed with { IsSecure = false }, post), Is.Not.Null, "the same without encryption");
        Assert.That(Press("In den Warenkorb", agreed, post with { Text = "Sam", Sends = true })?.Why, Does.Contain("with \u201CSam\u201D"), "a text is sent");
        Assert.That(Press("In den Warenkorb", agreed, post with { To = "https://other.example/" }), Is.Not.Null, "it goes elsewhere");
        Assert.That(Press("In den Warenkorb", place, post with { Form = "" }), Is.EqualTo(new ErrandRules.Risk("Press \u201CIn den Warenkorb\u201D on shop.example?")), "a page that does not say which form it is");
        foreach (string name in (string[])["Buy now", "Delete", "Place order"]) Assert.That(Press(name, agreed, post) is { Once: null }, name);
    }

    /// <summary>"Add to cart" five times is one question where the user is signed in, and none where nobody knows them.</summary>
    [TestCase(false, 0)]
    [TestCase(true, 1)]
    public async Task TheSameButtonIsAskedAboutOnce(bool isSignedIn, int questions)
    {
        var (page, shop) = ShopPage();
        (shop.Form, shop.KeepsItsButtons) = ("f1", true);
        int looks = 0, asked = 0;
        var errand = new Errand("Mug", "Buy the blue mug", page, new ErrandRules("buy the mug"), new Errand.Needs
        {
            PersonalHost = host => isSignedIn ? host : null,
            Ask = (_, _) => System.Threading.Tasks.Task.FromResult(++looks <= 5 ? $$"""{"note":"{{looks}}","steps":[{"op":"click","id":"e2"},{"op":"scroll","text":"{{looks}}"}]}""" : """{"steps":[{"op":"done","text":"x"}]}""")
        });
        errand.Start();
        while (true)
        {
            await UntilItAsksAsync(errand);
            if (!errand.IsAsking) break;
            asked++;
            Assert.That(errand.State.Text, Is.EqualTo("Press \u201CAdd to cart\u201D on shop.example?"));
            errand.Reply(Errand.Yes);
        }
        Assert.That((errand.State, asked, shop.Calls.Count(static one => one == "click")), Is.EqualTo((ErrandState.Done("x"), questions, 5)));
    }

    /// <summary>One form can stand around the whole page. That its search box is filled does not make a search of its button, with or without Return.</summary>
    [Test]
    public async Task ASearchBoxDoesNotCoverTheRestOfItsForm([Values] bool isWithReturn, [Values] bool isSignedIn)
    {
        var (page, shop) = ShopPage();
        (shop.Form, shop.KeepsItsButtons, shop.IsSearch, shop.Sends) = ("f1", true, true, ("Weiter", true));
        var errand = new Errand("Mug", "Buy the blue mug", page, new ErrandRules("buy the mug"), new Errand.Needs
        {
            PersonalHost = host => isSignedIn ? host : null,
            Ask = (turns, _) => System.Threading.Tasks.Task.FromResult(turns.Count > 1 ? """{"steps":[{"op":"done","text":"x"}]}"""
                : isWithReturn ? $$"""{"steps":[{"op":"type","id":"{{Id("Name", turns)}}","text":"mug","enter":true}]}"""
                : $$"""{"steps":[{"op":"type","id":"{{Id("Name", turns)}}","text":"mug"},{"op":"click","id":"{{Id("Add to cart", turns)}}"}]}""")
        });
        errand.Start();
        await UntilItAsksAsync(errand);
        if (isSignedIn)
        {
            Assert.That(errand.State, Is.EqualTo(ErrandState.Asking($"Press \u201C{(isWithReturn ? "Weiter" : "Add to cart")}\u201D on shop.example?", yesNo: true)));
            Assert.That((shop.TimesEntered, shop.Calls.Count(static one => one == "click")), Is.EqualTo((0, 0)), "not before the answer");
            errand.Reply(Errand.Yes);
            await UntilOverAsync(errand);
        }
        Assert.That(errand.State, Is.EqualTo(ErrandState.Done("x")));
        Assert.That(shop.TimesEntered + shop.Calls.Count(static one => one == "click"), Is.EqualTo(1));
    }

    /// <summary>The name goes out on one page, and the order on the next. That has no text of its own and a button in another language.</summary>
    [Test]
    public async Task AfterSomethingWasSentTheLastPressIsAskedAbout([Values] bool isWithReturn, [Values] bool isSearch)
    {
        var (page, shop) = ShopPage();
        (shop.Form, shop.KeepsItsButtons, shop.IsSearch, shop.Sends) = ("f1", true, isSearch, ("Weiter", isSearch));
        int looks = 0;
        var errand = Task(page, turns =>
        {
            if (++looks == 2) shop.Show(new Uri("https://pay.shop.example/last"));
            string name = Id("Name", turns), press = Id("Add to cart", turns);
            return System.Threading.Tasks.Task.FromResult(looks switch
            {
                1 => isWithReturn ? $$"""{"steps":[{"op":"type","id":"{{name}}","text":"Sam","enter":true}]}""" : $$"""{"steps":[{"op":"type","id":"{{name}}","text":"Sam"},{"op":"click","id":"{{press}}"}]}""",
                2 => """{"steps":[{"op":"read"}]}""",
                3 => $$"""{"steps":[{"op":"click","id":"{{press}}"}]}""",
                _ => """{"steps":[{"op":"done","text":"x"}]}"""
            });
        });
        errand.Start();
        await UntilItAsksAsync(errand);
        if (!isSearch)
        {
            Assert.That(errand.State.Text, Is.EqualTo($"Press \u201C{(isWithReturn ? "Weiter" : "Add to cart")}\u201D on shop.example, with \u201CSam\u201D?"));
            errand.Reply(Errand.Yes);
            await UntilItAsksAsync(errand);
            Assert.That(errand.State.Text, Is.EqualTo("Press \u201CAdd to cart\u201D on pay.shop.example?"));
            errand.Reply(Errand.Yes);
            await UntilOverAsync(errand);
        }
        Assert.That(errand.State, Is.EqualTo(ErrandState.Done("x")), "a search is nothing that was sent");
    }

    /// <summary>What a page shows where the user is signed in came encrypted, and does not go to the same host without that.</summary>
    [Test]
    public void WhatIsReadWhereTheUserIsSignedInStaysEncrypted([Values] bool isTainted)
    {
        var rules = new ErrandRules("check my orders", isTainted);
        var road = new ErrandStep("type", "e1", "12 Main Road");
        ErrandRules.Place Read(string host, bool isSecure, params string[] theirs) => new() { Host = host, IsSecure = isSecure, Personal = theirs.ToHashSet() };
        Assert.That(ErrandRules.SiteKey("www.Shop.example", isSecure: false), Is.EqualTo("http://shop.example"));
        foreach (string host in (string[])["shop.example", "pay.shop.example"])
        {
            Assert.That(rules.RiskOf(road, null, Read(host, true, "shop.example")), Is.Null);
            Assert.That(rules.RiskOf(road, null, Read(host, false, "shop.example")), Is.Not.Null, "without encryption");
            Assert.That(rules.RiskOf(road, null, Read(host, false, "http://shop.example")), Is.Null, "it came like that");
            Assert.That(rules.RiskOf(road, null, Read(host, true, "http://shop.example")), Is.Null, "and may go on better kept");
            Assert.That(rules.RiskOf(road, null, Read(host, false, "http://shop.example", "shop.example")), Is.Not.Null, "it has read both");
            Assert.That(rules.RiskOf(new("open", Url: $"https://{host}/12/main/road"), null, Read("shop.example", true, "shop.example")), Is.Null);
            Assert.That(rules.RiskOf(new("open", Url: $"http://{host}/12/main/road"), null, Read("shop.example", true, "shop.example")), Is.Not.Null);
        }
        Assert.That(rules.RiskOf(road, null, Read("other.example", true, "http://shop.example")), Is.Not.Null, "another host");
    }

    /// <summary>The page that was read says whether it came encrypted, and the sign-in is kept with that.</summary>
    [Test]
    public async Task ASignInIsKeptWithTheWayThePageCame()
    {
        var (page, shop) = ShopPage();
        int looks = 0;
        var errand = new Errand("Mug", "Check my orders", page, new ErrandRules("check my orders"), new Errand.Needs
        {
            PersonalHost = static host => host,
            Ask = (turns, _) =>
            {
                if (++looks == 1) shop.Show(new Uri("http://shop.example/"));
                return System.Threading.Tasks.Task.FromResult(looks switch
                {
                    1 => """{"steps":[{"op":"read"}]}""",
                    2 => $$"""{"steps":[{"op":"type","id":"{{Id("Name", turns)}}","text":"12 Main Road"}]}""",
                    _ => """{"steps":[{"op":"done","text":"x"}]}"""
                });
            }
        });
        errand.Start();
        await UntilOverAsync(errand);
        Assert.That((errand.State, shop.Typed.Count), Is.EqualTo((ErrandState.Done("x"), 0)));
    }

    /// <summary>A form can go to another site than the one its page is from. Then the user is told which, whatever it holds.</summary>
    [TestCase("https://pay.example/x", " It goes to pay.example.")]
    [TestCase("https://pay.shop.example/x", " It goes to pay.shop.example.")]
    [TestCase("http://www.shop.example/x", " It goes to shop.example without encryption.")]
    [TestCase("mailto:sam@example.org", " It goes to mailto:sam@example.org.")]
    [TestCase("https://www.shop.example/x", null)]
    [TestCase("", null)]
    public void AFormThatGoesElsewhereIsAskedAboutWithItsSite(string to, string? told)
    {
        var rules = new ErrandRules("find a mug");
        foreach (var press in (ErrandPress[])[new(To: to), new(Text: "mug", Sends: true, IsSearch: true, To: to)])
            Assert.That(rules.RiskOf(new("click", "e1"), new PageElement("e1", "button", "Go"), At("shop.example"), press)?.Why,
                Is.EqualTo(told is null ? null : $"Press \u201CGo\u201D on shop.example{(press.Text.Length == 0 ? "" : ", with \u201Cmug\u201D")}?{told}"));
        Assert.That(rules.RiskOf(new("click", "e1"), new PageElement("e1", "button", "Send"), At("shop.example"), new ErrandPress(Text: "Hello", Sends: true, To: to))?.Why,
            Is.EqualTo($"Press \u201CSend\u201D on shop.example, with \u201CHello\u201D?{told}"));
    }

    /// <summary>What was typed waits on the page. Any plain button there may send it, and one question is enough for a press.</summary>
    [Test]
    public async Task ATextThatWaitsIsNotSentUnasked()
    {
        foreach (bool isMute in (bool[])[false, true])
        {
            var (page, shop) = ShopPage();
            (shop.GoesTo, shop.IsMute) = (isMute ? "" : "https://pay.example/", isMute);
            var errand = Task(page, turns => System.Threading.Tasks.Task.FromResult(turns.Count switch
            {
                1 => $$"""{"steps":[{"op":"type","id":"{{Id("Name", turns)}}","text":"Sa"},{"op":"type","id":"{{Id("Name", turns)}}","text":"Sam"},{"op":"click","id":"{{Id("Add to cart", turns)}}"}]}""",
                _ => """{"steps":[{"op":"done","text":"x"}]}"""
            }));
            errand.Start();
            await UntilItAsksAsync(errand);
            Assert.That(errand.State, Is.EqualTo(ErrandState.Asking($"Press \u201CAdd to cart\u201D on shop.example, with \u201CSam\u201D?{(isMute ? "" : " It goes to pay.example.")}", yesNo: true)));
            Assert.That(shop.Told, Is.EqualTo(new[] { """[["e1","Sam"]]""" }));
            Assert.That(shop.CartButton, Is.EqualTo("Add to cart"), "not before the answer");
            errand.Reply(Errand.Yes);
            await UntilOverAsync(errand);
            Assert.That((errand.State, shop.CartButton), Is.EqualTo((ErrandState.Done("x"), "In your cart")), "one question for one press");
        }
    }

    /// <summary>What was looked up is gone with the search. Otherwise each button after it would be a question.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task AfterASearchNothingWaits(bool isWithReturn)
    {
        var (page, shop) = ShopPage();
        (shop.IsSearch, shop.Sends) = (true, ("Search", true));
        var errand = Task(page, turns => System.Threading.Tasks.Task.FromResult(turns.Count switch
        {
            1 => isWithReturn ? $$"""{"steps":[{"op":"type","id":"{{Id("Name", turns)}}","text":"mug","enter":true}]}""" : $$"""{"steps":[{"op":"type","id":"{{Id("Name", turns)}}","text":"mug"},{"op":"click","id":"{{Id("Add to cart", turns)}}"}]}""",
            3 => $$"""{"steps":[{"op":"click","id":"{{Id(isWithReturn ? "Add to cart" : "In your cart", turns)}}"}]}""",
            _ => """{"steps":[{"op":"done","text":"x"}]}"""
        }));
        errand.Start();
        await UntilItAsksAsync(errand);
        Assert.That(errand.State, Is.EqualTo(ErrandState.Done("x")), "nothing was asked");
        Assert.That(shop.Told[^1], Is.EqualTo("[]"));
    }

    /// <summary>Return goes to whatever has the cursor, so only in the page that was typed in. The other can be on the same host.</summary>
    [TestCase(true, "https://other.shop.example/")]
    [TestCase(true, "https://shop.example/")]
    [TestCase(false, "https://other.shop.example/")]
    [TestCase(false, "https://shop.example/")]
    public async Task ReturnIsForThePageThatWasTypedIn(bool isBeforeTheQuestion, string goesTo)
    {
        var (page, shop) = ShopPage();
        shop.Sends = ("Buy now", false);
        if (isBeforeTheQuestion) shop.AfterSends = () => shop.Show(new Uri(goesTo));
        var seen = new List<string>();
        var errand = Task(page, turns =>
        {
            seen.Add(turns[^1].Text);
            return System.Threading.Tasks.Task.FromResult(turns.Count == 1 ? $$"""{"steps":[{"op":"type","id":"{{Id("Name", turns)}}","text":"Sam","enter":true}]}""" : """{"steps":[{"op":"done","text":"x"}]}""");
        });
        errand.Start();
        await UntilItAsksAsync(errand);
        Assert.That(errand.IsAsking, Is.EqualTo(!isBeforeTheQuestion), "nobody is asked about a page that is gone");
        if (!isBeforeTheQuestion)
        {
            shop.Show(new Uri(goesTo));
            Assert.That(errand.Reply(Errand.Yes), Is.True);
            await UntilOverAsync(errand);
        }
        Assert.That(errand.State, Is.EqualTo(ErrandState.Done("x")));
        Assert.That(shop.TimesEntered, Is.Zero);
        Assert.That(seen[^1], Does.Contain(ErrandPage.NotThere));
    }

    /// <summary>A web view gives the address of a page that is only on its way. The one that is there is still the old one.</summary>
    [TestCase("type")]
    [TestCase("click")]
    [TestCase("choose")]
    [TestCase("scroll")]
    public async Task NothingIsDoneWhileAnotherPageIsOnItsWay(string op)
    {
        var (page, shop) = ShopPage();
        var seen = new List<string>();
        var other = new Uri("https://other.shop.example/");
        var errand = Task(page, turns =>
        {
            seen.Add(turns[^1].Text);
            if (seen.Count == 1) shop.HeadFor(other);
            if (seen.Count == 2) shop.Show(other);
            return System.Threading.Tasks.Task.FromResult(seen.Count switch
            {
                1 => $$"""{"steps":[{"op":"{{op}}","id":"{{Id(op == "click" ? "Add to cart" : "Name", turns)}}","text":"mug"},{"op":"click","id":"{{Id("Add to cart", turns)}}"}]}""",
                2 => """{"steps":[{"op":"read"}]}""",
                _ => """{"steps":[{"op":"done","text":"x"}]}"""
            });
        });
        errand.Start();
        await UntilOverAsync(errand);
        Assert.That(errand.State, Is.EqualTo(ErrandState.Done("x")));
        Assert.That(shop.Calls, Has.None.AnyOf("type", "click", "select", "scroll"), "nothing was done");
        Assert.That(seen[1], Does.Contain(ErrandPage.NotThere).And.Contain("could not be read: the page went elsewhere"));
        Assert.That(seen[2], Does.Contain("https://other.shop.example/").And.Contain("Add to cart"), "and the new page is read");
    }

    /// <summary>A page can give itself another address and stay what it is, with what was typed in it.</summary>
    [Test]
    public async Task WhatWaitsToBeSentIsShownUntilAnotherPageIsThere()
    {
        var (page, shop) = ShopPage();
        int looks = 0;
        var errand = Task(page, turns =>
        {
            if (++looks == 2) shop.Rename(new Uri("https://shop.example/cart"));
            return System.Threading.Tasks.Task.FromResult(looks switch
            {
                1 => $$"""{"steps":[{"op":"type","id":"{{Id("Name", turns)}}","text":"Sam"}]}""",
                2 => """{"steps":[{"op":"scroll","text":"down"}]}""",
                _ => $$"""{"steps":[{"op":"click","id":"{{Id("Place order", turns)}}"}]}"""
            });
        });
        errand.Start();
        await UntilItAsksAsync(errand);
        Assert.That(errand.State.Text, Is.EqualTo("Press \u201CPlace order\u201D on shop.example, with \u201CSam\u201D?"));
        Assert.That((errand.AsksFor, ErrandFace.Of(errand, DateTimeOffset.Now).OnlyFor), Is.EqualTo(("", (string?)null)), "a yes is typed nowhere");
        shop.Show(new Uri("https://shop.example/cart"));
        errand.Reply("");
        await UntilItAsksAsync(errand);
        Assert.That(errand.State.Text, Is.EqualTo("Press \u201CPlace order\u201D on shop.example?"));
        errand.Stop();
    }

    /// <summary>The card says where the answer goes. A page that could not be read is no place for one.</summary>
    [Test]
    public async Task TheCardNamesTheSiteThatAnAnswerIsFor()
    {
        foreach (string? address in (string?[])["https://www.shop.example/", null])
        {
            var pages = new ScriptedPages();
            var page = ErrandPage.Make(pages, OnlyTheShop)!;
            if (address is not null) pages.Made[0].Show(new Uri(address));
            var errand = Task(page, static _ => System.Threading.Tasks.Task.FromResult("""{"steps":[{"op":"ask","text":"Which one?"}]}"""));
            errand.Start();
            await UntilItAsksAsync(errand);
            Assert.That(ErrandFace.Of(errand, DateTimeOffset.Now).OnlyFor, Is.EqualTo(address is null ? null : "Your answer is only for shop.example."));
            errand.Stop();
            Assert.That(errand.AsksFor, Is.Empty);
        }
        MacSource.SaysToo("Errands/ErrandCards.swift", "\"Your answer is only for \\(errand.asksFor).\"");
        MacSource.SaysToo("Errands/ErrandPage.swift", $"\"{ErrandPage.NotThere}\"");
        MacSource.SaysToo("Errands/ErrandPage.swift", "if (globalThis.__bensonPageAgent?.docId !== read) return ");
    }

    /// <summary>What the page does by itself is told, and answered with a no.</summary>
    [Test]
    public void ThePageGetsNoYesNoFileAndNoOtherWindow()
    {
        var (page, _) = ShopPage();
        IWebPageOwner owner = page;
        Assert.That(owner.MayGo("https://elsewhere.example/", isMainFrame: true), Is.False);
        Assert.That(owner.MayGo("https://elsewhere.example/", isMainFrame: false), Is.True, "a frame in a page is not where the page goes");
        foreach (string address in (string[])["file:///etc/hosts", "mailto:a@example.org", "", "nonsense"])
            foreach (bool isMainFrame in (bool[])[true, false]) Assert.That(owner.MayGo(address, isMainFrame), Is.False, address);
        Assert.That(owner.WantsWindow("https://shop.example/two")?.AbsolutePath, Is.EqualTo("/two"));
        Assert.That(owner.WantsWindow("https://elsewhere.example/"), Is.Null);
        page.TakeEvents();
        owner.WantedToDownload();
        owner.WantedToDownload();
        owner.Said("Hello");
        owner.Asked("Sure?");
        Assert.That(page.TakeEvents(), Is.EqualTo(new[] { "A download was not started: this browser saves no files.", "The page said: Hello", "The page asked \"Sure?\" and got a no." }));
        Assert.That(page.TakeEvents(), Is.Empty);
    }

    [Test]
    public async Task OnlyTheLastPageStaysWithTheAI()
    {
        var (page, _) = ShopPage();
        IReadOnlyList<SideRequest.Turn> last = [];
        var errand = Task(page, turns =>
        {
            last = turns;
            return System.Threading.Tasks.Task.FromResult(turns.Count < 5 ? $$"""{"steps":[{"op":"read","from":{{turns.Count}}}]}""" : """{"steps":[{"op":"done","text":"x"}]}""");
        });
        errand.Start();
        await UntilOverAsync(errand);
        Assert.That(last.Select(static t => t.IsUser), Is.EqualTo(new[] { true, false, true, false, true }));
        Assert.That(last.Select(static t => t.Text.Contains("CONTROLS IN VIEW", StringComparison.Ordinal)), Is.EqualTo(new[] { false, false, false, false, true }));
        Assert.That(last[0].Text, Does.Contain("PAGE: Mugs"), "where it was stays");
        Assert.That(last[^1].Text, Does.Contain("TEXT FROM 3:\n"));
    }

    // ---------------- several of them ----------------

    private sealed class Memory : IErrandMemory
    {
        public IReadOnlyList<string> PersonalSites { get; set; } = [];
    }

    private static ErrandDesk Desk(ScriptedPages? pages = null) => new(pages ?? new ScriptedPages(), new Memory());

    private static readonly ErrandDesk.Means Waiting = new()
    {
        Ask = static async (_, ct) =>
        {
            await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(60), ct);
            return "";
        },
        Refusal = OnlyTheShop
    };

    private static ErrandDesk.Start Begin(ErrandDesk desk, string? name, string task = "a") => desk.Begin(name, task, null, new ErrandRules(), Waiting);
    private static ErrandDesk.Start Started(string name) => new(ErrandDesk.Outcome.Started, name);

    [Test]
    public void ThreeRunAtOnceAndEachIsFoundByItsName()
    {
        var desk = Desk();
        Assert.That(desk.Note(), Is.Null);
        Assert.That(Begin(desk, "Flights"), Is.EqualTo(Started("Flights")));
        Assert.That(desk.Find(null)?.Name, Is.EqualTo("Flights"), "the only one needs no name");
        Assert.That(Begin(desk, "flights"), Is.EqualTo(Started("flights 2")));
        Assert.That(Begin(desk, null, "Find a mug"), Is.EqualTo(Started("Find a mug")));
        Assert.That(Begin(desk, "Four").Is, Is.EqualTo(ErrandDesk.Outcome.TooMany));
        Assert.That(desk.Find(null), Is.Null);
        Assert.That(desk.Find("Flights"), Is.SameAs(desk.Errands[0]));
        Assert.That(desk.Front?.Name, Is.EqualTo("Find a mug"));
        Assert.That(desk.Note()!.Split(" (working for 0:0"), Has.Length.EqualTo(4), desk.Note());
        desk.Errands[2].Stop();
        Assert.That(Begin(desk, "Four"), Is.EqualTo(Started("Four")));
        desk.Close(desk.Errands[3]);
        Assert.That(desk.Errands.Select(static e => e.Name), Is.EqualTo(new[] { "Flights", "flights 2", "Find a mug" }));
        Assert.That(desk.Front?.Name, Is.EqualTo("flights 2"), "one that still works comes before one that is over");
        desk.StopAll();
        Assert.That(desk.Errands.All(static e => e.State.IsOver), Is.True);
    }

    [Test]
    public void WithoutAWebViewThereIsNone()
    {
        var desk = new ErrandDesk(null, new Memory());
        Assert.That(desk.IsAvailable, Is.False);
        Assert.That(Begin(desk, "Flights").Is, Is.EqualTo(ErrandDesk.Outcome.Unavailable));
        Assert.That(desk.Note(), Is.Null);
    }

    [Test]
    public async Task ASiteWhereTheUserLentAHandIsTheirs()
    {
        var pages = new ScriptedPages();
        var desk = Desk(pages);
        Begin(desk, "Shop");
        var errand = desk.Errands[0];
        pages.Made[0].Show(new Uri("https://www.shop.example/"));
        desk.Open(errand);
        Assert.That(errand.IsHeld, Is.True);
        pages.Made[0].Show(new Uri("https://www.shop.example/two"));
        Assert.That(desk.IsPersonal("shop.example"), Is.False, "only looking changes nothing");
        desk.UserDidSomething();
        Assert.That(desk.IsPersonal("orders.shop.example"), Is.True);
        Assert.That(desk.IsPersonal("other.example"), Is.False);
        pages.Made[0].Show(new Uri("https://sign-in.example/"));
        Assert.That(desk.IsPersonal("sign-in.example"), Is.True, "where their hand took it");
        desk.LetGo();
        Assert.That(errand.IsHeld, Is.False);
        pages.Made[0].Show(new Uri("https://later.example/"));
        Assert.That(desk.IsPersonal("later.example"), Is.False);
        Assert.That(desk.HasPersonal, Is.True);
        await desk.ClearAsync();
        Assert.That(desk.Errands, Is.Empty);
        Assert.That(pages.Made[0].IsClosed, Is.True);
        Assert.That(pages.TimesForgotten, Is.EqualTo(1));
        Assert.That(desk.HasPersonal, Is.False);
    }

    /// <summary>The user's hand is on the page that is there, and not on one that is on its way.</summary>
    [Test]
    public void TheirHandIsOnThePageThatIsThere()
    {
        var pages = new ScriptedPages();
        var desk = Desk(pages);
        Begin(desk, "Shop");
        pages.Made[0].Show(new Uri("https://one.example/"));
        desk.Open(desk.Errands[0]);
        pages.Made[0].HeadFor(new Uri("https://two.example/"));
        desk.UserDidSomething();
        Assert.That((desk.IsPersonal("one.example"), desk.IsPersonal("two.example")), Is.EqualTo((true, false)));
        pages.Made[0].Show(new Uri("https://two.example/"));
        Assert.That(desk.IsPersonal("two.example"), Is.True, "where their hand took it");
        desk.StopAll();
    }

    /// <summary>A sign-in can count for the hosts beside it, so what they show is taken for the user's too. It is no way from one to another.</summary>
    [Test]
    public async Task WhatASignInCoversAndWhatOnlyStandsBesideIt()
    {
        var pages = new ScriptedPages();
        var desk = Desk(pages);
        Begin(desk, "Shop");
        Assert.That(desk.PersonalHost("shop.example"), Is.Null);
        foreach (string address in (string[])["https://accounts.shop.example/", "https://one.github.io/", "https://www.mugs.example/", "https://pay.mugs.example/"])
        {
            pages.Made[0].Show(new Uri(address));
            desk.Open(desk.Errands[0]);
            desk.UserDidSomething();
            desk.LetGo();
        }
        foreach (var (host, theirs) in ((string, string?)[])[("accounts.shop.example", "accounts.shop.example"), ("shop.example", "shop.example"), ("mail.shop.example", "mail.shop.example"), ("one.github.io", "one.github.io"),
                     ("two.github.io", "two.github.io"), ("mugs.example", "mugs.example"), ("www.mugs.example", "mugs.example"), ("pay.mugs.example", "mugs.example"), ("other.example", null)])
            Assert.That(desk.PersonalHost(host), Is.EqualTo(theirs), host);
        await desk.ClearAsync();
        Assert.That(desk.PersonalHost("shop.example"), Is.Null);
    }

    [Test]
    public void TheModelHearsHowFarItIsAndWhatBecameOfTheLastOne()
    {
        var desk = Desk();
        Assert.That(desk.WhatIsThere, Is.EqualTo("none is running"));
        Begin(desk, "Flights");
        var errand = desk.Errands[0];
        var later = errand.StartedAt.AddSeconds(75);
        Assert.That(errand.Progress(later), Does.StartWith("working for 1:15 min, looked at "));
        Assert.That(errand.Clock(errand.StartedAt.AddSeconds(3_723)), Is.EqualTo("1:02:03"));
        Assert.That(desk.WhatIsThere, Does.StartWith("BACKGROUND TASKS: Flights"));
        desk.Close(errand);
        Assert.That(errand.State, Is.EqualTo(ErrandState.Stopped("Stopped")));
        Assert.That(desk.WhatIsThere, Is.EqualTo("none is running. The last one, Flights, was closed while it was still at work"));
        Assert.That(errand.Clock(later), Is.EqualTo(errand.Clock(later.AddSeconds(60))), "the clock stands still once it is over");
    }

    [Test]
    public void StopEndsWhatIsStillAtWorkAndLeavesAnAnswerThere()
    {
        var pages = new ScriptedPages();
        var desk = Desk(pages);
        Assert.That(desk.IsAtWork, Is.False);
        Assert.That(desk.StopWorking(), Is.Zero);
        foreach (string name in (string[])["Flights", "Hotels"]) Begin(desk, name);
        desk.Errands[0].Stop();
        Assert.That(desk.IsAtWork, Is.True);
        Assert.That(desk.StopWorking(), Is.EqualTo(1));
        Assert.That(desk.Errands.Select(static e => e.Name), Is.EqualTo(new[] { "Flights" }), "one that is over is not at work");
        Assert.That(desk.IsAtWork, Is.False);
        Assert.That(pages.Made.Select(static p => p.IsClosed), Is.EqualTo(new[] { false, true }));
        Assert.That(pages.Made.All(static p => p.WasStopped), Is.True);
    }

    [Test]
    public async Task AQuestionTakesThePictureAndIsToldOnce()
    {
        var desk = Desk();
        var told = new List<string>();
        desk.Tell = errand => { lock (told) told.Add($"{errand.Name}: {errand.State.Is}"); };
        desk.Begin("Asks", "a", null, new ErrandRules(), Waiting with { Ask = static async (_, ct) => { await System.Threading.Tasks.Task.Delay(300, ct); return """{"steps":[{"op":"ask","text":"Which one?"}]}"""; } });
        Begin(desk, "Works");
        Assert.That(desk.Front?.Name, Is.EqualTo("Works"));
        await UntilItAsksAsync(desk.Errands[0]);
        Assert.That(() => desk.Front?.Name, Is.EqualTo("Asks").After(2_000, 10));
        Assert.That(desk.Question, Does.EndWith("Which one?"));
        Begin(desk, "Third");
        Assert.That(desk.Front?.Name, Is.EqualTo("Asks"), "until it has its answer");
        Assert.That(() => { lock (told) return told.ToArray(); }, Is.EqualTo(new[] { "Asks: Asking" }).After(2_000, 10));
        desk.StopAll();
    }

    // ---------------- nothing keeps it for ever ----------------

    /// <summary>A web view may never answer a question to a page that has gone elsewhere meanwhile.</summary>
    [Test]
    public async Task APageThatGoesElsewhereKeepsNobodyWaiting()
    {
        var (page, shop) = ShopPage();
        shop.IsRestless = true;
        var time = Stopwatch.StartNew();
        var rested = page.RestAsync(TimeSpan.FromSeconds(20));
        await System.Threading.Tasks.Task.Delay(400);
        Assert.That(rested.IsCompleted, Is.False);
        shop.IsRestless = false;
        shop.Show(new Uri("https://other.shop.example/"));
        await rested;
        Assert.That(time.Elapsed, Is.LessThan(TimeSpan.FromSeconds(8)));
        var look = await page.LookAsync();
        Assert.That(look.Problem, Is.Null);
        Assert.That(look.Text, Does.Contain("Blue mug"));
    }

    [Test]
    public async Task AnOpenQuestionEndsWhenTheTaskIsStopped()
    {
        var (page, shop) = ShopPage();
        shop.IsRestless = true;
        var errand = Task(page, static async _ => { await System.Threading.Tasks.Task.Delay(60_000); return ""; });
        var time = Stopwatch.StartNew();
        var rested = page.RestAsync(TimeSpan.FromSeconds(20));
        await System.Threading.Tasks.Task.Delay(300);
        errand.Stop();
        await rested;
        Assert.That(time.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
    }

    [Test]
    public async Task AnAnswerThatNeverComesIsGivenUp()
    {
        var time = Stopwatch.StartNew();
        var late = Assert.CatchAsync(() => SideRequest.WithinAsync(TimeSpan.FromMilliseconds(200), static async _ => { await System.Threading.Tasks.Task.Delay(30_000); return 1; }));
        Assert.That(SideRequest.MayPass(late!), Is.True, "and it is asked again");
        Assert.That(time.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
        Assert.That(await SideRequest.WithinAsync(TimeSpan.FromSeconds(5), static _ => System.Threading.Tasks.Task.FromResult(7)), Is.EqualTo(7));
    }

    [Test]
    public async Task OnlyAPassingProblemIsTriedAgain()
    {
        foreach (int status in (int[])[408, 429, 500, 529]) Assert.That(SideRequest.MayPass(LLMClientException.HttpError(status, "")), Is.True, $"{status}");
        foreach (int status in (int[])[400, 401, 402, 403]) Assert.That(SideRequest.MayPass(LLMClientException.HttpError(status, "")), Is.False, $"{status}");
        Assert.That(SideRequest.MayPass(new TimeoutException()), Is.True);
        async Task<int> Tries(Exception problem)
        {
            int tries = 0;
            try { await SideRequest.PatientlyAsync(_ => { tries++; throw problem; }, waits: [TimeSpan.Zero, TimeSpan.Zero]); }
            catch (Exception ex) { Assert.That(ex, Is.SameAs(problem)); }
            return tries;
        }
        Assert.That(await Tries(LLMClientException.HttpError(529, "")), Is.EqualTo(3));
        Assert.That(await Tries(LLMClientException.HttpError(401, "")), Is.EqualTo(1));
        Assert.That(await Tries(new HttpRequestException("x", new SocketException((int)SocketError.NetworkUnreachable))), Is.EqualTo(1), "without a connection it says so at once");
    }

    [Test]
    public async Task ItSaysWhatKeepsIt()
    {
        var (page, _) = ShopPage();
        var errand = Task(page, static async _ => { await System.Threading.Tasks.Task.Delay(60_000); return ""; });
        errand.Start();
        Assert.That(() => errand.Looks, Is.EqualTo(1).After(5_000, 10));
        await System.Threading.Tasks.Task.Delay(100);
        Assert.That(errand.IsKept(DateTimeOffset.Now), Is.Null, "a moment is nothing special");
        Assert.That(errand.WordsAt(DateTimeOffset.Now.AddSeconds(30)), Is.EqualTo("Starting, waiting for the AI"));
        errand.IsHeld = true;
        Assert.That(errand.IsKept(DateTimeOffset.Now.AddSeconds(30)), Is.Null, "then it waits for the user");
        errand.Stop();
        Assert.That(errand.WordsAt(DateTimeOffset.Now.AddSeconds(30)), Is.EqualTo("Stopped"));
    }

    // ---------------- where the user puts it ----------------

    /// <summary>The Mac counts from the bottom, so its numbers are turned over here.</summary>
    private static RectD FromBelow(double x, double y, double width, double height) => new(x, 982 - y - height, width, height);
    private static readonly RectD Screen = FromBelow(0, 70, 1512, 880);

    [Test]
    public void ItStaysWhereItWasPutAndGrowsAwayFromTheEdge()
    {
        Assert.That(new ErrandSpot().Frame(new(312, 300), Screen), Is.EqualTo(FromBelow(1184, 86, 312, 300)), "bottom right to begin with");
        foreach (var (x, y) in ((double, double)[])[(20, 90), (1_100, 90), (20, 600), (1_150, 620), (600, 400)])
        {
            var put = FromBelow(x, y, 312, 300);
            var spot = ErrandSpot.At(put, 312, Screen, "a");
            Assert.That(spot.Frame(new(312, 300), Screen), Is.EqualTo(put));
            var grown = spot.Frame(new(312, 380), Screen);
            Assert.That(spot.IsTop ? grown.Top : grown.Bottom, Is.EqualTo(spot.IsTop ? put.Top : put.Bottom));
            // A line in the same corner, and the card again.
            var line = spot.Frame(new(264, 34), Screen);
            Assert.That(spot.IsRight ? line.Right : line.Left, Is.EqualTo(spot.IsRight ? put.Right : put.Left));
        }
    }

    [Test]
    public void ItNeverGetsLost()
    {
        SizeD size = new(312, 300);
        // Pushed half over the edge it may stay there, and a question brings all of it back.
        var half = ErrandSpot.At(FromBelow(1_400, 200, 312, 300), 312, Screen, null);
        Assert.That(half.Frame(size, Screen).Left, Is.EqualTo(1_400));
        Assert.That(half.Frame(size, Screen, isWhole: true).Right, Is.EqualTo(Screen.Right));
        // Pushed out altogether, a piece of it stays.
        var lost = ErrandSpot.At(FromBelow(3_000, -900, 312, 300), 312, Screen, null).Frame(size, Screen);
        Assert.That(Screen.Right - lost.Left, Is.GreaterThanOrEqualTo(ErrandSpot.Handle.Width));
        Assert.That(Screen.Bottom - lost.Top, Is.GreaterThanOrEqualTo(ErrandSpot.Handle.Height));
        // On a smaller screen it is still all there.
        RectD small = new(0, 0, 800, 500);
        Assert.That(ErrandSpot.At(FromBelow(100, 500, 312, 300), 312, Screen, null).Frame(size, small).Intersect(small).Area, Is.EqualTo(312 * 300));
    }

    [Test]
    public void ItsPlaceIsKept()
    {
        Assert.That(ErrandSpot.Read(""), Is.EqualTo(new ErrandSpot()));
        foreach (string? display in (string?[])["b", "one, two", null])
        {
            var spot = ErrandSpot.At(FromBelow(40, 600, 420, 380), 420, Screen, display);
            Assert.That(ErrandSpot.Read(spot.Written), Is.EqualTo(spot));
        }
        foreach (string? odd in (string?[])[null, "nonsense", "NaN,right,top,1,1,", "1,2,3,4,5"]) Assert.That(ErrandSpot.Read(odd), Is.EqualTo(new ErrandSpot()), odd);
        Assert.That(ErrandSpot.Read("20,left,top,1,1,").Width, Is.EqualTo(ErrandSpot.Narrowest));
    }

    [Test]
    public void EveryEdgeAndCornerCanBePulled()
    {
        foreach (var (x, y, edge) in ((double, double, ErrandEdge)[])[(2, 150, ErrandEdge.Left), (310, 150, ErrandEdge.Right), (150, 298, ErrandEdge.Bottom), (150, 2, ErrandEdge.Top),
                     (10, 290, ErrandEdge.Left | ErrandEdge.Bottom), (303, 8, ErrandEdge.Right | ErrandEdge.Top), (-2, 150, ErrandEdge.Left), (150, 150, ErrandEdge.None), (40, 260, ErrandEdge.None),
                     (8, 150, ErrandEdge.Left), (12, 150, ErrandEdge.None), (4, 272, ErrandEdge.Left | ErrandEdge.Bottom), (285, 5, ErrandEdge.Right | ErrandEdge.Top), (22, 278, ErrandEdge.None)])
            Assert.That(ErrandEdges.At(new(x, y), new(312, 300)), Is.EqualTo(edge), $"{x}, {y}");
        var start = FromBelow(1_184, 86, 312, 306);
        const double ratio = 1.5, words = 98;
        double Width(ErrandEdge edge, double x, double up) => edge.Width(start, new(x, -up), words, ratio, Screen);
        Assert.That(Width(ErrandEdge.Left, -100, 0), Is.EqualTo(412));
        Assert.That(Width(ErrandEdge.Right, 50, 0), Is.EqualTo(362));
        Assert.That(Width(ErrandEdge.Top, 0, 40), Is.EqualTo(372), "the picture keeps its shape");
        Assert.That(Width(ErrandEdge.Left | ErrandEdge.Top, -10, 100), Is.EqualTo(462), "the way that the mouse went further");
        Assert.That(Width(ErrandEdge.Left, 900, 0), Is.EqualTo(ErrandSpot.Narrowest));
        Assert.That(Width(ErrandEdge.Left, -9_000, 0), Is.EqualTo(Math.Round((Screen.Height - words) * ratio)), "no taller than the screen");
        // The side across from the pulled one stays.
        SizeD larger = new(412, 370);
        Assert.That(ErrandEdge.Left.Settled(start, larger, Screen).Right, Is.EqualTo(start.Right));
        Assert.That(ErrandEdge.Right.Settled(start, larger, Screen).Left, Is.EqualTo(start.Left));
        Assert.That(ErrandEdge.Bottom.Settled(start, larger, Screen).Top, Is.EqualTo(start.Top));
        Assert.That(ErrandEdge.Top.Settled(start, larger, Screen).Bottom, Is.EqualTo(start.Bottom));
    }

    /// <summary>In the corner that moves: across from the one that the card keeps to.</summary>
    [Test]
    public void TheCornerToPullAtIsMarked()
    {
        foreach (var (x, up, isLeft, isTop) in ((double, double, bool, bool)[])[(1_150, 90, true, true), (20, 90, false, true), (1_150, 620, true, false), (20, 620, false, false)])
        {
            var cards = new ErrandCards(ErrandSpot.At(FromBelow(x, up, 312, 300), 312, Screen, null), static _ => { });
            Assert.That(cards.Corner(1), Is.EqualTo(new ErrandCorner(isLeft, isTop)));
            Assert.That(cards.Corner(2), Is.Null, "the lines of the others stand there");
            cards.Fold();
            Assert.That(cards.Corner(1), Is.Null);
            cards.Unfold();
            cards.ToggleFull();
            Assert.That(cards.Corner(1), Is.Null);
        }
        Assert.That(new ErrandCorner(IsLeft: true, IsTop: true).Lines, Is.EqualTo("M 6.117,16.33 A 12,12 0 0 1 16.33,6.117"));
        Assert.That(new ErrandCorner(IsLeft: false, IsTop: true).Lines, Is.EqualTo("M 11.883,16.33 A 12,12 0 0 0 1.67,6.117"));
        Assert.That(new ErrandCorner(IsLeft: false, IsTop: false).Lines, Is.EqualTo("M 11.883,1.67 A 12,12 0 0 1 1.67,11.883"));
    }

    [Test]
    public void AQuestionOpensTheLineAndTheAnswerClosesItAgain()
    {
        var folding = new ErrandFolding();
        void Asks(string? question, bool isFolded, string? why = null)
        {
            folding.Asks(question);
            Assert.That(folding.IsFolded, Is.EqualTo(isFolded), why ?? question);
        }
        Asks("one", false, "nobody folded it");
        Asks(null, false);
        folding.User(folds: true, question: null);
        Asks(null, true);
        Asks("one", false);
        Asks("two", false, "the next one follows at once");
        Asks(null, true);
        // Put away while it asks, it stays away until something else is asked.
        Asks("three", false);
        folding.User(folds: true, question: "three");
        Asks("three", true);
        Asks("four", false);
    }

    // ---------------- the rest of Benson ----------------

    [Test]
    public void TheAIGetsTheWholeTalkInItsOwnWay()
    {
        SideRequest.Turn[] turns = [new(true, "a"), new(false, "b"), new(true, "c")];
        JsonObject Body(SideRequest.Api api) => new SideRequest(new(api, "m", "k"), "do", turns).Body(new Uri("https://example.com/v1"));
        static string?[] Roles(JsonNode? said) => [.. said!.AsArray().Select(static one => (string?)one!["role"])];
        var claude = Body(SideRequest.Api.Messages);
        Assert.That(Roles(claude["messages"]), Is.EqualTo(new[] { "user", "assistant", "user" }));
        Assert.That((int?)claude["max_tokens"], Is.EqualTo(2_000));
        Assert.That(Roles(Body(SideRequest.Api.Chat)["messages"]), Is.EqualTo(new[] { "system", "user", "assistant", "user" }));
        foreach (var api in new[] { SideRequest.Api.Responses, SideRequest.Api.ChatGPTPlan })
            Assert.That(Body(api)["input"]!.AsArray().Select(static one => (string?)one!["content"]![0]!["type"]), Is.EqualTo(new[] { "input_text", "output_text", "input_text" }), $"{api}");
    }

    /// <summary>What runs in the pages and what the AI is told is the same on every system.</summary>
    [Test]
    public void TheScriptAndTheInstructionsAreTheMacs()
    {
        MacSource.SaysToo("Errands/ErrandPage.swift", ErrandPage.Shim);
        MacSource.SaysToo("Errands/ErrandPlan.swift", ErrandPlan.Instructions);
        foreach (string said in (string[])[ErrandRules.MayBeTheirs, ErrandRules.PlainerPage, ErrandRules.LeftOut]) MacSource.SaysToo("Errands/ErrandRules.swift", said);
        var pages = new ScriptedPages();
        Assert.That(ErrandPage.Make(pages, static _ => null), Is.Not.Null);
        Assert.That(pages.Script, Does.StartWith(ErrandPage.Shim).And.Contain("__bensonPageAgent"), "the page agent comes with the program");
    }
}
