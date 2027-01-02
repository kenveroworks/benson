using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Benson.Core.Brain;
using Benson.Core.Images;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The AI is included: signing in, where requests go, and what counts as a command. The keys here are made up.</summary>
[TestFixture]
public sealed class BensonProTests
{
    private const string Pro = "kv_made_up_for_a_test", Other = "sk-or-v1-made-up-for-a-test";
    private static readonly Uri Chat = new("https://api.usebenson.com/v1/chat/completions");

    // ---------------- where a request goes ----------------

    [Test]
    public void TheKeyDecidesWhereARequestGoes()
    {
        static string[] Places(string key) =>
            [.. new[] { new Uri(OpenRouterCatalog.BaseUrlFor(key)), JevAccess.OpenRouter(key).Endpoint, EarlyQuestionClient.UrlFor(key), new ImageRequest(ImageModels.All[0], key, "a boat").Address }.Select(static u => u.Host).Distinct()];
        Assert.That(Places(Pro), Is.EqualTo(new[] { "api.usebenson.com" }));
        Assert.That(Places(Other), Is.EqualTo(new[] { "openrouter.ai" }));
        Assert.That(Places(string.Empty), Is.EqualTo(new[] { "openrouter.ai" }));
        Assert.That(BensonPro.PlanRequest(Other), Is.Null, "another key is never shown to our server");
        Assert.That(BensonPro.PlanRequest(Pro)!.RequestUri!.AbsoluteUri, Is.EqualTo("https://api.usebenson.com/v1/plan"));
    }

    [Test]
    public void OnlyAServerOnThisComputerCanStandInForTheRealOne()
    {
        Assert.That(BensonPro.Where, Is.EqualTo(BensonPro.Place.Real));
        Assert.That(BensonPro.Place.Here("8801")?.Api, Is.EqualTo("http://localhost:8801/v1"));
        foreach (string? port in new[] { null, "", "0", "-1", "80", "443", "70000", "8801.example.org", "8801/../x" }) Assert.That(BensonPro.Place.Here(port), Is.Null, port);
    }

    [Test]
    public void ItsServerIsSpokenToLikeOpenRouter()
    {
        Assert.That(OpenRouterCatalog.IsOpenRouter(Chat));
        foreach (string address in new[] { "https://api.usebenson.com.example.org/v1", "http://api.usebenson.com/v1", "https://api.usebenson.com:8443/v1", "https://usebenson.com/v1", "https://example.org/api.usebenson.com" })
        {
            Assert.That(BensonPro.IsServer(new Uri(address)), Is.False, address);
            Assert.That(OpenRouterCatalog.IsOpenRouter(new Uri(address)), Is.False, address);
        }
        Assert.That(JevAccess.OpenRouter(Pro).Provider, Is.EqualTo("Benson Pro"));
        Assert.That(JevAccess.OpenRouter(Other).Provider, Is.EqualTo("OpenRouter"));
    }

    // ---------------- what is counted ----------------

    private static string? Header(HttpRequestMessage request, string name) => request.Headers.TryGetValues(name, out var all) ? all.Single() : null;

    private static HttpRequestMessage Step(Uri url, string key) => CustomOpenAIClient.BuildHttpRequest(new LLMRequestPayload(
        SystemPrompt: "x",
        Messages: [new ConversationMessage(ConversationRole.User, "open the calendar")],
        ModelId: OpenRouterCatalog.DefaultModel,
        ApiKey: key,
        Tier: ModelTier.Fast,
        ReasoningEffort: ReasoningEffortLevel.Lowest,
        CustomBaseUrl: url.AbsoluteUri,
        Command: "one-command",
        IsBeside: true), url, acceptSse: true);

    [Test]
    public void ACommandIsNamedToOurServerAndToNobodyElse()
    {
        using var own = Step(Chat, Pro);
        Assert.That((Header(own, "X-Command"), Header(own, "X-Beside")), Is.EqualTo(("one-command", "1")));
        Assert.That(own.Headers.Authorization!.Parameter, Is.EqualTo(Pro));
        using var router = Step(new Uri("https://openrouter.ai/api/v1/chat/completions"), Other);
        Assert.That((Header(router, "X-Command"), Header(router, "X-Beside")), Is.EqualTo(((string?)null, (string?)null)));
    }

    private static SideRequest Side(string key) =>
        new(new SideRequest.Route(SideRequest.Api.Chat, OpenRouterCatalog.DefaultModel, key, OpenRouterCatalog.BaseUrlFor(key)), "x", "y", []);

    [Test]
    public async Task WhatIsAskedBesideACommandHasOneNameOfItsOwn()
    {
        var one = Side(Pro);
        using HttpRequestMessage first = one.Request(out _), again = one.Request(out _), another = Side(Pro).Request(out _), router = Side(Other).Request(out _);
        Assert.That(Header(first, "X-Command"), Is.Not.Null.And.EqualTo(Header(again, "X-Command")), "asked again after a stumble it is still the same");
        Assert.That(Header(another, "X-Command"), Is.Not.EqualTo(Header(first, "X-Command")));
        Assert.That(Header(first, "X-Beside"), Is.Null);
        Assert.That(Header(router, "X-Command"), Is.Null);
        string[] names = await BensonPro.AsOneAsync("one-watch", () => Task.FromResult(new[] { Side(Pro).Command, Side(Pro).Command }));
        Assert.That(names, Is.EqualTo(new[] { "one-watch", "one-watch" }));
        Assert.That(Side(Pro).Command, Is.Not.EqualTo("one-watch"), "and only there");
    }

    [Test]
    public async Task AMiniAppWithItsCorrectionsIsOneCommand()
    {
        List<string> names = [];
        int looks = 0;
        await MiniAppWriter.WriteAsync("a timer", null, "timer", new(SideRequest.Api.Chat, OpenRouterCatalog.DefaultModel, Pro, BensonPro.Where.Api), request =>
        {
            names.Add(request.Command);
            return Task.FromResult(new SideRequest.Reply("<!doctype html><html><head><title>Timer</title></head><body><p>0:00</p><script>let a = 1</script></body></html>"));
        }, _ => Task.FromResult(looks++ == 0 ? "a is not defined" : null));
        Assert.That(names, Has.Count.EqualTo(2));
        Assert.That(names.Distinct().Count(), Is.EqualTo(1));
    }

    // ---------------- signing in ----------------

    private static Dictionary<string, string> Query(Uri url) =>
        url.Query.TrimStart('?').Split('&').Select(static part => part.Split('=', 2)).ToDictionary(static part => part[0], static part => Uri.UnescapeDataString(part[1]));

    [Test]
    public void SignsInLikeOpenRouterButAtItsOwnPage()
    {
        var pkce = new OpenRouterOAuth.Pkce("v", "c", "s");
        var url = OpenRouterOAuth.AuthorizationUrl(5_000, pkce, BensonPro.Service);
        Assert.That(url.GetLeftPart(UriPartial.Path), Is.EqualTo("https://usebenson.com/account/"));
        Assert.That(Query(url), Is.EquivalentTo(new Dictionary<string, string>
        {
            ["callback_url"] = "http://localhost:5000/callback", ["code_challenge"] = "c", ["code_challenge_method"] = "S256", ["state"] = "s",
            ["app"] = "benson", ["system"] = OperatingSystem.IsWindows() ? "windows" : "linux"
        }));
        Assert.That(BensonPro.Service.ExchangeUrl, Is.EqualTo("https://usebenson.com/account/token"));
        Assert.That(OpenRouterOAuth.AuthorizationUrl(5_000, pkce).AbsoluteUri, Does.StartWith("https://openrouter.ai/auth?").And.Contain("key_label=Benson").And.Not.Contain("app="));
    }

    /// <summary>Stands in for our server.</summary>
    private sealed class Server(string key, string plan, int status = 200) : HttpMessageHandler
    {
        public ConcurrentQueue<(string Address, string? Key)> Asked { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Enqueue((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.Parameter));
            bool isToken = request.RequestUri.AbsolutePath.EndsWith("/token", StringComparison.Ordinal);
            return Task.FromResult(new HttpResponseMessage(isToken ? HttpStatusCode.OK : (HttpStatusCode)status)
            {
                Content = new StringContent(isToken ? JsonSerializer.Serialize(new { key }) : plan, Encoding.UTF8, "application/json")
            });
        }
    }

    private const string FullPlan = """{"plan":"pro","active":true,"commands":{"used":1204,"of":1800},"images":{"used":3,"of":25},"extra":0,"model":"a/b"}""";

    /// <summary>Plays the browser: the person says yes on the page, and it sends them back.</summary>
    private static async Task<bool> Approve(Uri url)
    {
        var asked = Query(url);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using var _ = await http.GetAsync(new Uri($"{asked["callback_url"]}?code=abc&state={asked["state"]}"));
        return true;
    }

    [Test]
    public async Task SigningInMakesItReadyAndSigningOutTakesItBack()
    {
        using var folder = new NameCheckTests.TempFolder();
        var secrets = new InMemorySecretStore();
        var state = folder.NewState(secrets);
        var server = new Server(Pro, FullPlan);
        var account = new BensonProAccount(state, secrets, Approve, () => new HttpClient(server, disposeHandler: false));
        Assert.That(account.Note, Is.EqualTo(BensonPro.Offer));

        Assert.That(await account.SignInAsync(), Is.True);
        await account.RefreshAsync();
        Assert.That(SpinWait.SpinUntil(() => account.Plan is not null, 5_000));
        Assert.That((state.UsesPro, state.HasUsablePrimaryProvider, state.ProModelId), Is.EqualTo((true, true, "a/b")));
        Assert.That(account.Note, Is.EqualTo($"{1_204:N0} of {1_800:N0} AI commands and 3 of 25 images used this month."));
        Assert.That(SettingsCards.Source(state).Title, Is.EqualTo("Connected through Benson Pro"));
        Assert.That(server.Asked.Select(static a => new Uri(a.Address).Host).Distinct(), Is.EquivalentTo(new[] { "usebenson.com", "api.usebenson.com" }));
        Assert.That(state.NameCheckAccess()?.Provider, Is.EqualTo("Benson Pro"));

        account.SignOut();
        Assert.That((state.HasPro, state.HasUsablePrimaryProvider, account.Note, secrets.Load(SecretAccount.Pro)), Is.EqualTo((false, false, BensonPro.Offer, (string?)null)));
    }

    [Test]
    public async Task AnAnswerThatIsNoKeyOfOursIsNotKept()
    {
        using var folder = new NameCheckTests.TempFolder();
        var secrets = new InMemorySecretStore();
        var state = folder.NewState(secrets);
        var account = new BensonProAccount(state, secrets, Approve, () => new HttpClient(new Server(Other, FullPlan)));
        Assert.That(await account.SignInAsync(), Is.False);
        Assert.That((state.HasPro, secrets.Load(SecretAccount.Pro), secrets.Load(SecretAccount.OpenRouter)), Is.EqualTo((false, (string?)null, (string?)null)));
        Assert.That(account.Trouble, Is.Not.Null.And.Not.Contain("key").And.Not.Contain("OpenRouter"), "there is none to paste");
    }

    [Test]
    public async Task SaysWhenThePlanIsOver()
    {
        using var folder = new NameCheckTests.TempFolder();
        var secrets = new InMemorySecretStore();
        secrets.Save(Pro, SecretAccount.Pro);
        var state = folder.NewState(secrets);
        state.RefreshSecretStatus();
        foreach (var (server, said) in new[]
        {
            (new Server(Pro, """{"active":false,"commands":{"used":0,"of":0},"images":{"used":0,"of":0},"extra":0}"""), BensonPro.Text(BensonPro.Problem.NoPlan)),
            (new Server(Pro, """{"error":{"code":"signed_out","message":"x"}}""", 401), BensonPro.SignedOutHere),
            (new Server(Pro, "<html>", 503), "Benson Pro isn\u2019t answering right now.")
        })
        {
            var account = new BensonProAccount(state, secrets, Approve, () => new HttpClient(server));
            await account.RefreshAsync();
            Assert.That(account.Trouble, Is.EqualTo(said));
            // Only who was signed out is asked to sign in again. The plan page is the way for the others.
            Assert.That(account.NeedsSignIn, Is.EqualTo(said == BensonPro.SignedOutHere));
        }
    }

    [Test]
    public async Task SigningInAgainAfterBeingSignedOutPutsItRight()
    {
        using var folder = new NameCheckTests.TempFolder();
        var secrets = new InMemorySecretStore();
        secrets.Save("kv_the_old_one", SecretAccount.Pro);
        var state = folder.NewState(secrets);
        state.RefreshSecretStatus();
        var server = new Server(Pro, """{"error":{"code":"signed_out","message":"x"}}""", 401);
        var account = new BensonProAccount(state, secrets, Approve, () => new HttpClient(server, disposeHandler: false));
        await account.RefreshAsync();
        state.ProviderChoice = LLMProviderChoice.Pro;
        Assert.That((account.NeedsSignIn, account.Title), Is.EqualTo((true, BensonPro.Name)), "it does not say that it is connected");

        server = new Server(Pro, FullPlan);
        Assert.That(await account.SignInAsync(), Is.True);
        Assert.That(SpinWait.SpinUntil(() => account.Plan is not null, 5_000));
        Assert.That((account.NeedsSignIn, account.Trouble, secrets.Load(SecretAccount.Pro)), Is.EqualTo((false, (string?)null, Pro)));
    }

    // ---------------- what is left, and what goes wrong ----------------

    [Test]
    public void TheUsagePageSaysWhatIsUsedOfTheMonth()
    {
        var plan = BensonPro.Plan.Read(FullPlan.Replace("\"extra\"", "\"live\":{\"used\":661,\"of\":3600},\"ends\":1801569600000,\"leaves\":false,\"extra\"", StringComparison.Ordinal))!;
        Assert.That(SettingsCards.InPlan.Select(part => string.Concat(SettingsCards.UsedOf(part.Of(plan)!, part.IsTime).Select(static t => t.Text))), Is.EqualTo(new[] { $"{1_204:N0} of {1_800:N0}", "3 of 25", "12 of 60 min" }));
        string day = DateTimeOffset.FromUnixTimeMilliseconds(1_801_569_600_000).ToLocalTime().ToString("m", System.Globalization.CultureInfo.CurrentCulture);
        Assert.That(plan.UntilInWords, Is.EqualTo($"Your next month starts on {day}."));
        Assert.That((plan with { Leaves = true }).UntilInWords, Is.EqualTo($"Your plan ends on {day}."));
        Assert.That(BensonPro.Plan.Read(FullPlan)!.UntilInWords, Is.Null, "a server that doesn't say it");
        foreach (double odd in new[] { -1, 0, 1e300, double.NaN }) Assert.That((plan with { Ends = odd }).UntilInWords, Is.Null);
        Assert.That((new BensonPro.Share(30, 25).Part, new BensonPro.Share(0, 0).Part), Is.EqualTo((1d, 0d)));
    }

    [Test]
    public void DollarsAreOnlyThereForOwnKeys()
    {
        using var folder = new NameCheckTests.TempFolder();
        var secrets = new InMemorySecretStore();
        secrets.Save(Pro, SecretAccount.Pro);
        var state = folder.NewState(secrets);
        state.ProviderChoice = LLMProviderChoice.Pro;
        state.RecordUsage(900, 0, 90, 0.02, BensonPro.Name);
        Assert.That((SettingsCards.ShowsCosts(state), state.MonthlyUsageStats.TotalEstimatedUsd), Is.EqualTo((false, 0d)), "the plan has paid for it");
        state.RecordUsage(900, 0, 90, 0.02, "OpenRouter");
        Assert.That(SettingsCards.ShowsCosts(state), Is.True);
        Assert.That(SettingsCards.PaidTo(state).Select(static paid => paid.Name), Is.EqualTo(new[] { "OpenRouter" }));
    }

    [Test]
    public void ReadsWhatIsLeft()
    {
        Assert.That(BensonPro.Plan.Read(FullPlan)!.Commands, Is.EqualTo(new BensonPro.Share(1_204, 1_800)));
        Assert.That(new BensonPro.Plan(true, new(1_800, 1_800), new(0, 25), 600).InWords, Does.EndWith("and 600 extra ones left."));
        Assert.That(new BensonPro.Plan(false, new(0, 0), new(0, 0), 0).InWords, Is.EqualTo("There is no active plan on this account."));
        Assert.That(BensonPro.Plan.Read(FullPlan)!.Live, Is.Null, "a server from before");
        Assert.That(BensonPro.Plan.Read(FullPlan.Replace("\"extra\"", "\"live\":{\"used\":90,\"of\":3600},\"extra\"", StringComparison.Ordinal))!.Live, Is.EqualTo(new BensonPro.Share(90, 3_600)));
        foreach (string other in new[] { "", "<html>", "{}", "null", "[]" }) Assert.That(BensonPro.Plan.Read(other), Is.Null, other);
    }

    [Test]
    public void EveryLimitIsSaidPlainlyAndLeadsSomewhere()
    {
        foreach (var problem in Enum.GetValues<BensonPro.Problem>())
        {
            var error = LLMClientException.HttpError(problem == BensonPro.Problem.SignedOut ? 401 : 402, $$$"""{"error":{"code":"{{{BensonPro.Code(problem)}}}","message":"x"}}""");
            Assert.That(BensonPro.ProblemIn(error), Is.EqualTo(problem));
            Assert.That(SideRequest.Explain(error), Is.EqualTo(BensonPro.Text(problem)));
            var shown = ErrorPresenter.Present(LlmErrorClassifier.Present(error, BensonPro.Name), LLMProviderChoice.Pro);
            Assert.That(shown.Message, Is.EqualTo(BensonPro.Text(problem)));
            Assert.That(shown.ActionLabel, Is.EqualTo(problem == BensonPro.Problem.SignedOut ? "Sign In" : "Open Account"));
            Assert.That(BensonPro.Text(problem), Does.Not.Contain("key"), "there is none");
        }
        Assert.That(BensonPro.ProblemIn(LLMClientException.HttpError(402, """{"error":{"message":"Insufficient credits"}}""")), Is.Null, "another provider's words");
        Assert.That(BensonPro.ProblemIn(LLMClientException.HttpError(503, "no_plan")), Is.Null);
    }

    /// <summary>An answer that only talks about such a word is no error.</summary>
    [Test]
    public void AnAnswerIsNotTakenForAProblem() =>
        Assert.That(ErrorPresenter.Present("The code no_plan means that there is no plan.", LLMProviderChoice.Pro), Is.Null);

    [Test]
    public void CostsNothingMoreThanThePlan()
    {
        using var usage = JsonDocument.Parse("""{"cost":0.02}""");
        Assert.That(OpenRouterCatalog.ReportedCostUsd(usage.RootElement, Chat), Is.EqualTo(0));
        Assert.That(OpenRouterCatalog.ReportedCostUsd(usage.RootElement, new Uri("https://openrouter.ai/api/v1/chat/completions")), Is.EqualTo(0.02));
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.RecordUsage(1_000, 0, 50, 0.02, BensonPro.Name);
        Assert.That(state.TodaySpendUsd, Is.EqualTo(0));
    }

    // ---------------- in the app ----------------

    [Test]
    public void ASignedOutPlanNeverSpendsOnASavedKey()
    {
        using var folder = new NameCheckTests.TempFolder();
        var secrets = new InMemorySecretStore();
        foreach (var account in new[] { SecretAccount.Anthropic, SecretAccount.OpenAI, SecretAccount.OpenRouter }) secrets.Save(Other, account);
        var state = folder.NewState(secrets);
        state.ProviderChoice = LLMProviderChoice.Pro;
        state.RefreshSecretStatus();
        Assert.That((state.HasUsablePrimaryProvider, state.UsesPro), Is.EqualTo((false, false)));
        Assert.That(OtherModel.InUse(state), Is.Null);
        Assert.That(ImageModels.InUse(null, prefersOpenAI: false, hasOpenRouterKey: false, hasOpenAIKey: false, isPro: true), Is.EqualTo(ImageModels.All[0]));
    }

    [Test]
    public void ItCanBeHad()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        Assert.That(BensonPro.IsOnSale, Is.True);
        Assert.That(BensonPro.IsOffered(state), Is.True);
        Assert.That(OpenRouterSignIn.FirstShown(state), Is.EqualTo(LLMProviderChoice.Pro));
        Assert.That((LLMProviderChoice.Pro.ToWireValue(), CoreEnumExtensions.FromWireValue("pro"), SecretAccount.Pro.KeyName()), Is.EqualTo(("pro", (LLMProviderChoice?)LLMProviderChoice.Pro, "benson_pro")));
    }
}
