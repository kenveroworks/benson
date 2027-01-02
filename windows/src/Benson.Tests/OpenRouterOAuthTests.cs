using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Signing in with OpenRouter: one approval in the browser gives Benson a key, and nobody else can use the code.</summary>
[TestFixture]
public sealed class OpenRouterOAuthTests
{
    /// <summary>Stands in for openrouter.ai's "POST /api/v1/auth/keys".</summary>
    private sealed class KeyServer(Func<HttpRequestMessage, Dictionary<string, string>, (int Status, string Body)> answer) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var sent = JsonSerializer.Deserialize<Dictionary<string, string>>(await request.Content!.ReadAsStringAsync(ct))!;
            var (status, body) = answer(request, sent);
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private const string Refusal = """{"error":{"code":403,"message":"Invalid code or code_verifier"}}""";
    private static KeyServer NoServer => new((_, _) => (500, string.Empty));

    private static Dictionary<string, string> Query(Uri url) =>
        url.Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2)).ToDictionary(part => part[0], part => Uri.UnescapeDataString(part[1]));

    /// <summary>Plays the browser: reads the address and visits the callback the way OpenRouter redirects.</summary>
    private static Func<Uri, Task<bool>> Browser(Func<string, string[]> visits, ConcurrentQueue<(string Path, HttpStatusCode Status, string Page)>? seen = null) => async url =>
    {
        var query = Query(url);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        foreach (string path in visits(query["state"]))
        {
            using var page = await http.GetAsync(new Uri(new Uri(query["callback_url"]), path));
            seen?.Enqueue((path, page.StatusCode, await page.Content.ReadAsStringAsync()));
        }
        return true;
    };

    private static SignInException Fails(AsyncTestDelegate signIn) => Assert.ThrowsAsync<SignInException>(signIn)!;

    [Test]
    public void TheChallengeMatchesTheExampleInRfc7636() =>
        Assert.That(OpenRouterOAuth.CodeChallenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"), Is.EqualTo("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"));

    [Test]
    public void EachSignInGetsAFreshVerifierAndState()
    {
        var (a, b) = (OpenRouterOAuth.MakePkce(), OpenRouterOAuth.MakePkce());
        Assert.That(a.Verifier, Is.Not.EqualTo(b.Verifier));
        Assert.That(a.State, Is.Not.EqualTo(b.State));
        Assert.That(a.Verifier, Does.Match("^[A-Za-z0-9_-]{43}$"), "32 random bytes, within the 43 to 128 characters that PKCE allows");
        Assert.That(a.State, Does.Match("^[A-Za-z0-9_-]+$"));
        Assert.That(a.Challenge, Is.EqualTo(OpenRouterOAuth.CodeChallenge(a.Verifier)));
    }

    [Test]
    public void TheAddressCarriesTheChallengeAndNeverTheVerifier()
    {
        var url = OpenRouterOAuth.AuthorizationUrl(51423, new OpenRouterOAuth.Pkce("the-verifier", "chal-lenge_1", "st4te"));
        Assert.That(url.GetLeftPart(UriPartial.Path), Is.EqualTo("https://openrouter.ai/auth"));
        Assert.That(Query(url), Is.EquivalentTo(new Dictionary<string, string>
        {
            ["callback_url"] = "http://localhost:51423/callback",
            ["code_challenge"] = "chal-lenge_1",
            ["code_challenge_method"] = "S256",
            ["state"] = "st4te",
            ["key_label"] = "Benson"
        }));
        Assert.That(url.AbsoluteUri, Does.Contain("callback_url=http%3A%2F%2Flocalhost%3A51423%2Fcallback").And.Not.Contain("verifier"));
    }

    [TestCase("/callback?code=abc123&state=good", OpenRouterOAuth.CallbackKind.Code)]
    [TestCase("/callback?state=good&code=abc123", OpenRouterOAuth.CallbackKind.Code)]
    [TestCase("/callback?code=abc123&state=evil", OpenRouterOAuth.CallbackKind.Foreign)]
    [TestCase("/callback?code=abc123", OpenRouterOAuth.CallbackKind.Foreign)]
    [TestCase("/callback?error=access_denied", OpenRouterOAuth.CallbackKind.Denied)]
    [TestCase("/favicon.ico", OpenRouterOAuth.CallbackKind.NotFound)]
    [TestCase("/callback", OpenRouterOAuth.CallbackKind.NotFound)]
    [TestCase("/elsewhere?code=abc123&state=good", OpenRouterOAuth.CallbackKind.NotFound)]
    public void OnlyACallbackWithTheRightStateGivesACode(string target, OpenRouterOAuth.CallbackKind kind) =>
        Assert.That(OpenRouterOAuth.ReadCallback(target, "good"), Is.EqualTo((kind, kind == OpenRouterOAuth.CallbackKind.Code ? "abc123" : string.Empty)));

    [TestCase("GET /callback?code=a&state=b HTTP/1.1\r\nHost: localhost\r\n\r\n", "/callback?code=a&state=b")]
    [TestCase("GET /callback?code=a", null)]
    [TestCase("POST /callback HTTP/1.1\r\n", null)]
    [TestCase("GET http://evil/ HTTP/1.1\r\n", null)]
    public void OnlyAFinishedGetIsRead(string head, string? target) =>
        Assert.That(OpenRouterOAuth.RequestTarget(Encoding.UTF8.GetBytes(head)), Is.EqualTo(target));

    [Test]
    public async Task TheCodeAndTheVerifierAreTradedForAKey()
    {
        var server = new KeyServer((request, sent) =>
        {
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(request.RequestUri!.AbsoluteUri, Is.EqualTo("https://openrouter.ai/api/v1/auth/keys"));
            Assert.That(request.Headers.Authorization, Is.Null, "no key exists yet");
            Assert.That(sent.Keys, Is.EquivalentTo(new[] { "code", "code_verifier", "code_challenge_method" }));
            Assert.That(sent["code_challenge_method"], Is.EqualTo("S256"));
            return sent["code"] == "c0de" && sent["code_verifier"] == "v3rifier" ? (200, """{"key":"sk-or-v1-mocked","user_id":"user_1"}""") : (403, Refusal);
        });
        using var http = new HttpClient(server);
        Assert.That(await OpenRouterOAuth.ExchangeAsync("c0de", "v3rifier", http), Is.EqualTo("sk-or-v1-mocked"));
        var refused = Fails(() => OpenRouterOAuth.ExchangeAsync("c0de", "wrong", http));
        Assert.That((refused.Problem, refused.Status), Is.EqualTo((SignInProblem.ExchangeFailed, 403)));
    }

    [TestCase("""{"user_id":"user_1"}""")]
    [TestCase("""{"key":""}""")]
    [TestCase("""{"key":7}""")]
    [TestCase("[]")]
    [TestCase("not json")]
    [TestCase("")]
    public void AReplyWithoutAKeyIsNotAKey(string reply) =>
        Assert.That(Assert.Throws<SignInException>(() => OpenRouterOAuth.ReadKey(200, reply))!.Problem, Is.EqualTo(SignInProblem.InvalidResponse));

    [Test]
    public void EveryProblemIsSaidInPlainWords()
    {
        foreach (var problem in Enum.GetValues<SignInProblem>())
            foreach (int status in new[] { 0, 403, 500 })
                Assert.That(new SignInException(problem, status).Message, Is.Not.Empty.And.Not.Contain("\u2014").And.EndWith("."));
    }

    [Test]
    public async Task ApprovingInTheBrowserGivesAKey_AndStrangersAreIgnored()
    {
        string? challenge = null;
        using var http = new HttpClient(new KeyServer((_, sent) =>
            sent["code"] == "real-code" && OpenRouterOAuth.CodeChallenge(sent["code_verifier"]) == challenge
                ? (200, """{"key":"sk-or-v1-signed-in","user_id":"user_1"}""")
                : (403, Refusal)));
        var seen = new ConcurrentQueue<(string Path, HttpStatusCode Status, string Page)>();
        var browser = Browser(state => ["/favicon.ico", "/callback?code=forged&state=wrong", $"/callback?code=real-code&state={state}"], seen);
        string key = await OpenRouterOAuth.SignInAsync(http, url =>
        {
            challenge = Query(url)["code_challenge"];
            return browser(url);
        }, TimeSpan.FromSeconds(20));
        Assert.That(key, Is.EqualTo("sk-or-v1-signed-in"));
        Assert.That(seen.Select(s => s.Status), Is.EqualTo(new[] { HttpStatusCode.NotFound, HttpStatusCode.BadRequest, HttpStatusCode.OK }));
        Assert.That(seen.Last().Page, Does.Contain("You can close this tab"));
    }

    [Test]
    public void DenyingInTheBrowserEndsTheSignIn()
    {
        using var http = new HttpClient(NoServer);
        var denied = Fails(() => OpenRouterOAuth.SignInAsync(http, Browser(_ => ["/callback?error=access_denied"]), TimeSpan.FromSeconds(20)));
        Assert.That(denied.Problem, Is.EqualTo(SignInProblem.Denied));
    }

    [Test]
    public void NobodyAnsweringAndNoBrowserAreSaid()
    {
        using var http = new HttpClient(NoServer);
        Assert.That(Fails(() => OpenRouterOAuth.SignInAsync(http, _ => Task.FromResult(true), TimeSpan.FromSeconds(0.3))).Problem, Is.EqualTo(SignInProblem.TimedOut));
        Assert.That(Fails(() => OpenRouterOAuth.SignInAsync(http, _ => Task.FromResult(false))).Problem, Is.EqualTo(SignInProblem.BrowserUnavailable));
    }

    // ---------------- what setup and Settings show ----------------

    [Test]
    public async Task SigningInSavesTheKeyAndPicksOpenRouter()
    {
        using var folder = new NameCheckTests.TempFolder();
        var secrets = new InMemorySecretStore();
        var state = folder.NewState(secrets);
        Assert.That(OpenRouterSignIn.FirstShown(state), Is.EqualTo(LLMProviderChoice.Pro), "without a key, the plan stands first");
        var signIn = new OpenRouterSignIn(state, secrets, Browser(s => [$"/callback?code=real-code&state={s}"]),
            () => new HttpClient(new KeyServer((_, _) => (200, """{"key":"sk-or-v1-signed-in"}"""))));
        var shown = new List<(bool Waiting, string Note)>();
        signIn.Changed += () => shown.Add((signIn.IsWaiting, signIn.Note));

        Assert.That(await signIn.StartAsync(), Is.True);
        Assert.That(secrets.Load(SecretAccount.OpenRouter), Is.EqualTo("sk-or-v1-signed-in"));
        Assert.That((state.HasOpenRouterKey, state.ProviderChoice), Is.EqualTo((true, LLMProviderChoice.OpenRouter)));
        Assert.That(shown.Select(s => s.Waiting), Is.EqualTo(new[] { true, false }));
        Assert.That(shown[0].Note, Is.EqualTo("Approve Benson in your browser, then come back here."));
        Assert.That(signIn.Problem, Is.Null);
    }

    [Test]
    public async Task CancelStopsTheWaitWithoutAWord_AndAProblemIsSaid()
    {
        using var folder = new NameCheckTests.TempFolder();
        var secrets = new InMemorySecretStore();
        var state = folder.NewState(secrets);
        var waiting = new OpenRouterSignIn(state, secrets, _ => Task.FromResult(true), () => new HttpClient(NoServer));
        var run = waiting.StartAsync();
        Assert.That(waiting.IsWaiting, Is.True);
        Assert.That(await waiting.StartAsync(), Is.False, "one at a time");
        waiting.Cancel();
        Assert.That(await run, Is.False);
        Assert.That((waiting.IsWaiting, waiting.Problem), Is.EqualTo((false, (string?)null)));

        var noBrowser = new OpenRouterSignIn(state, secrets, _ => Task.FromResult(false), () => new HttpClient(NoServer));
        Assert.That(await noBrowser.StartAsync(), Is.False);
        Assert.That(noBrowser.Note, Is.EqualTo("Benson could not open your browser. Paste a key instead."));
        Assert.That((state.HasOpenRouterKey, state.ProviderChoice), Is.EqualTo((false, LLMProviderChoice.Anthropic)));
    }

    [Test]
    public void SetupKeepsShowingTheProviderInUse()
    {
        using var folder = new NameCheckTests.TempFolder();
        var secrets = new InMemorySecretStore();
        secrets.Save("sk-ant-test", SecretAccount.Anthropic);
        var state = folder.NewState(secrets);
        Assert.That(OpenRouterSignIn.FirstShown(state), Is.EqualTo(LLMProviderChoice.Anthropic));
        state.ProviderChoice = LLMProviderChoice.OpenAI;
        Assert.That(OpenRouterSignIn.FirstShown(state), Is.EqualTo(LLMProviderChoice.OpenAI));
    }
}
