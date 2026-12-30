using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Stands in for auth.openai.com and api.openai.com. A status of 0: there is no internet.</summary>
internal sealed class ChatGPTServer(Func<string, Dictionary<string, string>, HttpRequestMessage, (int Status, string Body)> answer) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var (status, reply) = answer(request.RequestUri!.AbsolutePath, Form(body), request);
        if (status == 0) throw new HttpRequestException("offline");
        return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(reply, Encoding.UTF8, "application/json"), RequestMessage = request };
    }

    public static Dictionary<string, string> Form(string text)
    {
        var form = new Dictionary<string, string>();
        foreach (string[] part in text.TrimStart('?').Split('&').Select(static p => p.Split('=', 2)).Where(static p => p.Length == 2))
            form.TryAdd(part[0], Uri.UnescapeDataString(part[1]));
        return form;
    }
}

/// <summary>Writes ID tokens the way OpenAI does, with a key of its own that is made in the test.</summary>
internal sealed class FakeTokenIssuer
{
    private readonly RSA _key = RSA.Create(2048);

    private static string Base64Url(byte[] data) => Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    /// <summary>The public key as OpenAI's list has it.</summary>
    public string SigningKeys
    {
        get
        {
            var key = _key.ExportParameters(false);
            return $$"""{"keys":[{"kty":"EC","kid":"other"},{"kty":"RSA","kid":"test-key","alg":"RS256","n":"{{Base64Url(key.Modulus!)}}","e":"{{Base64Url(key.Exponent!)}}"}]}""";
        }
    }

    public string IdToken(JsonObject claims, string alg = "RS256")
    {
        static string Part(JsonObject json) => Base64Url(Encoding.UTF8.GetBytes(json.ToJsonString()));
        string signed = Part(new JsonObject { ["alg"] = alg, ["kid"] = "test-key" }) + "." + Part(claims);
        return signed + "." + Base64Url(_key.SignData(Encoding.UTF8.GetBytes(signed), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    public static JsonObject Claims(string nonce, string clientId = "oaiapp_1", string subject = "user-1") => new()
    {
        ["iss"] = ChatGPTOAuth.Issuer, ["aud"] = clientId, ["sub"] = subject, ["email"] = "a@example.com", ["nonce"] = nonce,
        ["exp"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600
    };
}

[TestFixture]
public sealed class ChatGPTOAuthTests
{
    private const string HostId = "urn:uuid:00000000-0000-4000-8000-000000000000";
    private const string PlanScopes = "openid chatgpt.tokens.use.direct";
    private static readonly FakeTokenIssuer Issuer = new();

    private static Dictionary<string, string> Query(Uri url) => ChatGPTServer.Form(url.Query);

    // ---------------- the authorization page ----------------

    [Test]
    public void TheFirstSignInRegistersBenson()
    {
        var attempt = new ChatGPTOAuth.Attempt(new OpenRouterOAuth.Pkce("v3rifier", "ch", "st"), "no");
        var url = ChatGPTOAuth.AuthorizationUrl(ChatGPTOAuth.CallbackUrl(51423), attempt, null, HostId);
        Assert.That(url.AbsoluteUri, Does.StartWith("https://auth.openai.com/api/accounts/authorize?"));
        Assert.That(Query(url), Is.EquivalentTo(new Dictionary<string, string>
        {
            ["client_id"] = "dynamic_agent_client",
            ["agent_name_hint"] = "Benson",
            ["ext_agent_host_id"] = HostId,
            ["response_type"] = "code",
            ["redirect_uri"] = "http://127.0.0.1:51423/auth/callback",
            ["scope"] = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct",
            ["resource"] = "https://api.openai.com/v1",
            ["state"] = "st", ["nonce"] = "no", ["code_challenge"] = "ch", ["code_challenge_method"] = "S256"
        }));
        Assert.That(url.AbsoluteUri, Does.Not.Contain("v3rifier"), "the verifier never goes in a URL");
        Assert.That(url.AbsoluteUri, Does.Not.Contain("+"), "spaces are written as %20");
    }

    [Test]
    public void ALaterSignInUsesTheSavedRegistration()
    {
        var url = ChatGPTOAuth.AuthorizationUrl(
            ChatGPTOAuth.CallbackUrl(1), ChatGPTOAuth.Attempt.Make(), new ChatGPTRegistration("oaiapp_1", "user-1", "a+b@example.com"), HostId);
        Assert.That(Query(url)["client_id"], Is.EqualTo("oaiapp_1"));
        Assert.That(Query(url)["login_hint"], Is.EqualTo("a+b@example.com"));
        Assert.That(Query(url).ContainsKey("agent_name_hint"), Is.False, "the name belongs to a new registration only");
        Assert.That(url.AbsoluteUri, Does.Contain("a%2Bb%40example.com"), "a plus would be read as a space");
    }

    [Test]
    public void EachSignInHasItsOwnValues()
    {
        var (a, b) = (ChatGPTOAuth.Attempt.Make(), ChatGPTOAuth.Attempt.Make());
        Assert.That(a.Nonce, Is.Not.EqualTo(b.Nonce).And.Not.Empty);
        Assert.That(a.Pkce.State, Is.Not.EqualTo(b.Pkce.State));
    }

    // ---------------- callback ----------------

    [Test]
    public void CallbackOutcomes()
    {
        static (OpenRouterOAuth.CallbackKind, ChatGPTOAuth.Grant?) Outcome(string target) => ChatGPTOAuth.ReadCallback(target, "good");
        static (OpenRouterOAuth.CallbackKind, ChatGPTOAuth.Grant?) Code(string? clientId) => (OpenRouterOAuth.CallbackKind.Code, new ChatGPTOAuth.Grant("c", clientId));
        (OpenRouterOAuth.CallbackKind, ChatGPTOAuth.Grant?) foreign = (OpenRouterOAuth.CallbackKind.Foreign, null), notFound = (OpenRouterOAuth.CallbackKind.NotFound, null);
        Assert.That(Outcome("/auth/callback?code=c&state=good&client_id=oaiapp_1&scope=a+b"), Is.EqualTo(Code("oaiapp_1")));
        Assert.That(Outcome("/auth/callback?code=c&state=good"), Is.EqualTo(Code(null)));
        Assert.That(Outcome("/auth/callback?code=c&state=good&iss=https%3A%2F%2Fauth.openai.com"), Is.EqualTo(Code(null)));
        Assert.That(Outcome("/auth/callback?code=c&state=good&iss=https%3A%2F%2Fevil.example"), Is.EqualTo(foreign));
        Assert.That(Outcome("/auth/callback?code=c&state=evil"), Is.EqualTo(foreign));
        Assert.That(Outcome("/auth/callback?code=c&state=good&state=evil"), Is.EqualTo(foreign), "two states are none");
        Assert.That(Outcome("/auth/callback?error=access_denied&state=good").Item1, Is.EqualTo(OpenRouterOAuth.CallbackKind.Denied));
        Assert.That(Outcome("/auth/callback?error=access_denied"), Is.EqualTo(foreign), "any page could send this");
        Assert.That(Outcome("/callback?code=c&state=good"), Is.EqualTo(notFound));
        Assert.That(Outcome("/favicon.ico"), Is.EqualTo(notFound));
        Assert.That(Outcome("/auth/callback?code=c&state=good&client_id=dynamic_agent_client"), Is.EqualTo(Code(null)), "that is no client ID of ours");
    }

    // ---------------- tokens ----------------

    [Test]
    public async Task TokenRequests()
    {
        var exchange = ChatGPTOAuth.ExchangeRequest(new ChatGPTOAuth.Grant("c", null), "oaiapp_1", "v", ChatGPTOAuth.CallbackUrl(7));
        using var message = exchange.Message();
        Assert.That(message.RequestUri!.AbsoluteUri, Is.EqualTo(ChatGPTOAuth.TokenUrl));
        Assert.That(message.Content!.Headers.ContentType!.MediaType, Is.EqualTo("application/x-www-form-urlencoded"));
        Assert.That(ChatGPTServer.Form(await message.Content.ReadAsStringAsync()), Is.EquivalentTo(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = "oaiapp_1", ["code"] = "c", ["code_verifier"] = "v",
            ["redirect_uri"] = "http://127.0.0.1:7/auth/callback", ["resource"] = "https://api.openai.com/v1"
        }));
        Assert.That(ChatGPTServer.Form(ChatGPTOAuth.RefreshRequest("r+/=", "oaiapp_1").Body), Is.EquivalentTo(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "oaiapp_1", ["refresh_token"] = "r+/=", ["resource"] = "https://api.openai.com/v1"
        }));
        var revoke = ChatGPTOAuth.RevokeRequest("r", "oaiapp_1");
        Assert.That(revoke.Url, Is.EqualTo(ChatGPTOAuth.RevokeUrl));
        Assert.That(ChatGPTServer.Form(revoke.Body), Is.EquivalentTo(new Dictionary<string, string>
        {
            ["token"] = "r", ["token_type_hint"] = "refresh_token", ["client_id"] = "oaiapp_1"
        }));
    }

    [Test]
    public void TokenReplies()
    {
        var reply = ChatGPTOAuth.ParseTokenReply(200, """
            {"access_token":"a","refresh_token":"r","id_token":"i","token_type":"Bearer","expires_in":3600,
             "scope":"openid chatgpt.tokens.use.direct","earliest_refresh_at":"2026-12-26T10:00:00Z"}
            """);
        Assert.That(reply.AccessToken, Is.EqualTo("a"));
        Assert.That(reply.ExpiresIn, Is.EqualTo(TimeSpan.FromHours(1)));
        Assert.That(reply.Scopes, Is.EquivalentTo(new[] { "openid", "chatgpt.tokens.use.direct" }));
        Assert.That(reply.EarliestRefreshAt, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1_798_279_200)));
        var numeric = ChatGPTOAuth.ParseTokenReply(200, """{"access_token":"a","expires_in":1,"earliest_refresh_at":1798279200}""");
        Assert.That(numeric.EarliestRefreshAt, Is.EqualTo(reply.EarliestRefreshAt));
        Assert.That(numeric.Scopes, Is.Null);
        Assert.That(new ChatGPTCredential("c", "s", "a-token", "r-token", default).ToString(), Does.Not.Contain("a-token").And.Not.Contain("r-token"), "never written by accident");

        foreach (string bad in (string[])["{}", "nonsense", """{"access_token":"a"}""", """{"access_token":"a","expires_in":0}""", """{"access_token":"a","expires_in":1,"token_type":"mac"}"""])
            Assert.That(Assert.Throws<ChatGPTSignInException>(() => ChatGPTOAuth.ParseTokenReply(200, bad), bad)!.Problem, Is.EqualTo(ChatGPTSignInProblem.InvalidResponse), bad);
    }

    [Test]
    public void OnlyAUsedUpRefreshTokenEndsTheSignIn()
    {
        static bool Ends(int status, string body) => Assert.Throws<ChatGPTTokenException>(() => ChatGPTOAuth.ParseTokenReply(status, body))!.EndsSignIn;
        Assert.That(Ends(400, """{"error":"invalid_grant"}"""), Is.True);
        Assert.That(Ends(401, """{"error":{"code":"refresh_token_reused"}}"""), Is.True);
        Assert.That(Ends(503, "<html>"), Is.False);
        Assert.That(Ends(400, """{"error":"invalid_client"}"""), Is.False);
    }

    // ---------------- identity ----------------

    [Test]
    public void IdentityNeedsEveryCheckToHold()
    {
        var keys = ChatGPTOAuth.ParseSigningKeys(Issuer.SigningKeys);
        Assert.That(keys, Has.Count.EqualTo(1));
        ChatGPTOAuth.Identity Identity(string token) => ChatGPTOAuth.VerifiedIdentity(token, "oaiapp_1", "n", keys);
        Assert.That(Identity(Issuer.IdToken(FakeTokenIssuer.Claims("n"))), Is.EqualTo(new ChatGPTOAuth.Identity("user-1", "a@example.com")));

        void Refused(string token, string why) =>
            Assert.That(Assert.Throws<ChatGPTSignInException>(() => Identity(token), why)!.Problem, Is.EqualTo(ChatGPTSignInProblem.UnverifiedIdentity), why);
        string Changed(string key, JsonNode? value)
        {
            var claims = FakeTokenIssuer.Claims("n");
            claims.Remove(key);
            if (value is not null) claims[key] = value;
            return Issuer.IdToken(claims);
        }
        Refused(Changed("iss", "https://evil.example"), "another issuer");
        Refused(Changed("aud", "oaiapp_2"), "another app");
        Refused(Changed("aud", new JsonArray("oaiapp_1", "oaiapp_2")), "two apps, and it does not say it is for us");
        Refused(Changed("nonce", "old"), "another sign-in");
        Refused(Changed("nonce", null), "no sign-in at all");
        Refused(Changed("exp", DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3_600), "expired");
        Refused(Changed("sub", ""), "nobody");
        Refused(Issuer.IdToken(FakeTokenIssuer.Claims("n"), alg: "none"), "an unsigned token");
        Refused(new FakeTokenIssuer().IdToken(FakeTokenIssuer.Claims("n")), "somebody else's signature");
        Refused("a.b", "not a token");
        string[] parts = Issuer.IdToken(FakeTokenIssuer.Claims("n")).Split('.'), other = Issuer.IdToken(FakeTokenIssuer.Claims("n", subject: "user-2")).Split('.');
        Refused($"{parts[0]}.{other[1]}.{parts[2]}", "changed after signing");
        Assert.That(ChatGPTOAuth.ParseSigningKeys("nonsense"), Is.Empty);
    }

    // ---------------- the whole way ----------------

    /// <summary>Plays the browser: reads the page's address and comes back the way OpenAI does.</summary>
    private static Func<Uri, Task<bool>> Browser(Func<Dictionary<string, string>, string> items) => async url =>
    {
        var page = Query(url);
        var callback = new Uri(page["redirect_uri"]);
        using var http = new HttpClient();
        foreach (string target in (string[])["/favicon.ico", "/auth/callback?code=forged&state=wrong", "/auth/callback?" + items(page)])
        {
            try { using var _ = await http.GetAsync(new Uri(callback, target)); }
            catch (HttpRequestException) { }
        }
        return true;
    };

    /// <summary>One sign-in against the fake server, and what it left behind.</summary>
    private sealed class Run
    {
        public string Subject = "user-1", Scope = PlanScopes, Code = "real", Refusal = "invalid_grant";
        public string? SecondCode, ReturnedClientId = "oaiapp_1";
        public List<ChatGPTRegistration> Registered = [];
        public readonly List<string> Revoked = [];
        public readonly List<Dictionary<string, string>> Pages = [];
        public int SecondTries;

        public async Task<ChatGPTOAuth.SignIn> SignInAsync(ChatGPTRegistration? registration = null)
        {
            string nonce = string.Empty, challenge = string.Empty;
            using var http = new HttpClient(new ChatGPTServer((path, form, _) =>
            {
                if (path == "/api/accounts/oauth/revoke")
                {
                    Revoked.Add(form["token"]);
                    return (200, string.Empty);
                }
                if (path == "/.well-known/jwks.json") return (200, Issuer.SigningKeys);
                if (path != "/api/accounts/oauth/token" || form["code"] != "real" || OpenRouterOAuth.CodeChallenge(form["code_verifier"]) != challenge)
                    return (400, $$"""{"error":"{{Refusal}}"}""");
                string token = Issuer.IdToken(FakeTokenIssuer.Claims(nonce, form["client_id"], Subject));
                return (200, $$"""{"access_token":"a1","refresh_token":"r1","id_token":"{{token}}","token_type":"Bearer","expires_in":3600,"scope":"{{Scope}}"}""");
            }));
            return await ChatGPTOAuth.SignInAsync(
                registration, HostId, http,
                Browser(page =>
                {
                    (nonce, challenge) = (page["nonce"], page["code_challenge"]);
                    Pages.Add(page);
                    return $"code={(Pages.Count > 1 ? SecondCode ?? Code : Code)}&state={page["state"]}" + (ReturnedClientId is { } id ? $"&client_id={id}" : string.Empty);
                }),
                TimeSpan.FromSeconds(20),
                onRegistered: made => { if (made is null) Registered.Clear(); else Registered.Add(made); },
                onSecondTry: _ => SecondTries++);
        }

        public async Task<ChatGPTSignInException> FailAsync(ChatGPTRegistration? registration = null)
        {
            try { await SignInAsync(registration); }
            catch (ChatGPTSignInException ex) { return ex; }
            throw new AssertionException("Expected the sign-in to fail");
        }

        public int Opened()
        {
            int count = Pages.Count;
            Pages.Clear();
            return count;
        }
    }

    private static readonly ChatGPTRegistration Known = new("oaiapp_1", "user-1", "a@example.com");

    [Test]
    public async Task AFirstSignIn()
    {
        var run = new Run();
        var result = await run.SignInAsync();
        Assert.That(run.Revoked, Is.Empty);
        Assert.That(result.Registration, Is.EqualTo(Known));
        Assert.That((result.Credential.AccessToken, result.Credential.RefreshToken, result.Credential.ClientId), Is.EqualTo(("a1", "r1", "oaiapp_1")));
        Assert.That(result.Credential.ExpiresAt, Is.EqualTo(DateTimeOffset.UtcNow.AddHours(1)).Within(TimeSpan.FromSeconds(30)));
        Assert.That(run.Registered, Is.EqualTo(new[] { result.Registration }), "kept with the account it belongs to");
    }

    [Test]
    public async Task SigningInAgainKeepsTheAccount()
    {
        var again = new Run { ReturnedClientId = null };
        Assert.That((await again.SignInAsync(Known)).Registration, Is.EqualTo(Known));
        Assert.That(again.Registered, Is.Empty, "nothing new was registered");
        var otherSubject = new Run { Subject = "user-2", ReturnedClientId = null };
        Assert.That((await otherSubject.FailAsync(Known)).Problem, Is.EqualTo(ChatGPTSignInProblem.DifferentAccount));
        Assert.That(otherSubject.Revoked, Is.EqualTo(new[] { "r1" }), "nobody is going to use them");
        Assert.That((await new Run { ReturnedClientId = "oaiapp_9" }.FailAsync(Known)).Problem, Is.EqualTo(ChatGPTSignInProblem.DifferentAccount));
    }

    [Test]
    public async Task SignInWithoutThePlanOrWithoutARegistrationFails()
    {
        var noPlan = new Run { Scope = "openid email" };
        Assert.That((await noPlan.FailAsync()).Problem, Is.EqualTo(ChatGPTSignInProblem.PlanNotShared));
        Assert.That(noPlan.Revoked, Is.EqualTo(new[] { "r1" }));
        Assert.That(noPlan.Registered[0].Subject, Is.EqualTo("user-1"), "it is certain who that was");
        var nobody = new Run { Subject = string.Empty };
        Assert.That((await nobody.FailAsync()).Problem, Is.EqualTo(ChatGPTSignInProblem.UnverifiedIdentity));
        Assert.That(nobody.Registered, Is.Empty, "nothing is kept of an account that was not verified");
        Assert.That(nobody.Revoked, Is.EqualTo(new[] { "r1" }));
        Assert.That((await new Run { ReturnedClientId = null }.FailAsync()).Problem, Is.EqualTo(ChatGPTSignInProblem.InvalidResponse));
    }

    /// <summary>The way to a new account in December 2026: the first code is turned down, the next one with the same registration works.</summary>
    [Test]
    public async Task ATurnedDownCodeOpensThePageOnceMore()
    {
        var run = new Run { Code = "used", SecondCode = "real" };
        var result = await run.SignInAsync();
        Assert.That(result.Credential.AccessToken, Is.EqualTo("a1"));
        Assert.That(result.Registration, Is.EqualTo(Known));
        Assert.That(run.SecondTries, Is.EqualTo(1), "the user is told");
        Assert.That(run.Registered, Is.EqualTo(new[] { new ChatGPTRegistration("oaiapp_1"), result.Registration }));
        Assert.That(run.Pages.Select(static p => p["client_id"]), Is.EqualTo(new[] { ChatGPTOAuth.NewRegistrationClientId, "oaiapp_1" }), "Benson is registered once");
        Assert.That(run.Pages[^1].ContainsKey("agent_name_hint"), Is.False);
        Assert.That(run.Pages.Select(static p => p["state"]).Distinct().Count(), Is.EqualTo(2));
        Assert.That(run.Pages.Select(static p => p["code_challenge"]).Distinct().Count(), Is.EqualTo(2));
    }

    [Test]
    public async Task ARegistrationThatNeverWorkedIsReplaced()
    {
        var run = new Run { Code = "used", SecondCode = "real", Registered = [new("oaiapp_1")] };
        var result = await run.SignInAsync(new ChatGPTRegistration("oaiapp_1"));
        Assert.That(run.Pages.Select(static p => p["client_id"]), Is.EqualTo(new[] { "oaiapp_1", ChatGPTOAuth.NewRegistrationClientId }));
        Assert.That(run.Registered, Is.EqualTo(new[] { result.Registration }));
    }

    [Test]
    public async Task TwoTurnedDownCodesAreEnough()
    {
        var never = new Run { Code = "used" };
        Assert.That((await never.FailAsync()).Refusal, Has.Property("Status").EqualTo(400).And.Property("Code").EqualTo("invalid_grant"));
        Assert.That(never.Opened(), Is.EqualTo(2));
        Assert.That(never.Registered, Is.Empty, "it never worked, so the next sign-in starts over");
        var unknown = new Run { Code = "used", Refusal = "invalid_client" };
        Assert.That((await unknown.FailAsync()).Refusal!.Code, Is.EqualTo("invalid_client"));
        Assert.That(unknown.Opened(), Is.EqualTo(1), "another code would not help");
        Assert.That(unknown.Registered, Is.Empty);
        var known = new Run { Code = "used", ReturnedClientId = null, Registered = [Known] };
        await known.FailAsync(Known);
        Assert.That(known.Opened(), Is.EqualTo(2));
        Assert.That(known.Registered, Is.EqualTo(new[] { Known }), "one that worked before is kept");
    }

    [Test]
    public async Task WhyItWasTurnedDownIsKeptWithoutWhatWasSent()
    {
        static async Task<ChatGPTTokenException> Refusal(string body)
        {
            using var http = new HttpClient(new ChatGPTServer((_, _, _) => (400, body)));
            var request = ChatGPTOAuth.ExchangeRequest(new ChatGPTOAuth.Grant("ac_secret/code", null), "oaiapp_1", "verifier-secret", ChatGPTOAuth.CallbackUrl(5000));
            try { await ChatGPTOAuth.RequestTokensAsync(request, http); }
            catch (ChatGPTTokenException ex) { return ex; }
            throw new AssertionException("Expected a refusal");
        }
        Assert.That((await Refusal("""{"error":"invalid_grant","error_reason":"code_expired","error_description":"The code\nhas expired."}""")).Summary,
            Is.EqualTo("HTTP 400 invalid_grant (code_expired) \u201CThe code has expired.\u201D"));
        foreach (string quoted in (string[])["ac_secret/code", "verifier-secret"])
            Assert.That((await Refusal($$"""{"error":"invalid_grant","error_description":"Bad value {{quoted}}."}""")).Summary, Is.EqualTo("HTTP 400 invalid_grant"));
        // Where the explanation is cut, the first half of a token must not stay.
        Assert.That((await Refusal($$"""{"error":"invalid_grant","error_description":"{{new string('x', 190)}} ac_secret/code"}""")).Summary, Is.EqualTo("HTTP 400 invalid_grant"));
        Assert.That((await Refusal($$"""{"error":"invalid_grant","error_description":"{{new string('y', 500)}}"}""")).Explanation, Has.Length.EqualTo(200));
        Assert.That((await Refusal("""{"error":"not a code <b>"}""")).Summary, Is.EqualTo("HTTP 400"));
    }

    [Test]
    public async Task DenyingTimingOutStoppingAndNoBrowser()
    {
        using var http = new HttpClient(new ChatGPTServer((_, _, _) => (500, string.Empty)));
        async Task<ChatGPTSignInProblem> Failure(Func<Uri, Task<bool>> browser, double seconds)
        {
            try { await ChatGPTOAuth.SignInAsync(null, HostId, http, browser, TimeSpan.FromSeconds(seconds)); }
            catch (ChatGPTSignInException ex) { return ex.Problem; }
            throw new AssertionException("Expected the sign-in to fail");
        }
        Assert.That(await Failure(Browser(static page => $"error=access_denied&state={page["state"]}"), 20), Is.EqualTo(ChatGPTSignInProblem.Denied));
        Assert.That(await Failure(static _ => Task.FromResult(true), 0.3), Is.EqualTo(ChatGPTSignInProblem.TimedOut));
        Assert.That(await Failure(static _ => Task.FromResult(false), 5), Is.EqualTo(ChatGPTSignInProblem.BrowserUnavailable));
        using var stop = new CancellationTokenSource();
        var stopped = ChatGPTOAuth.SignInAsync(null, HostId, http, _ => { stop.CancelAfter(50); return Task.FromResult(true); }, ct: stop.Token);
        Assert.That(async () => await stopped, Throws.InstanceOf<OperationCanceledException>());
    }

    [Test]
    public void MessagesAreInPlainWords()
    {
        ChatGPTSignInException[] errors =
        [
            .. Enum.GetValues<ChatGPTSignInProblem>().Select(static problem => new ChatGPTSignInException(problem)),
            new(ChatGPTSignInProblem.ExchangeFailed, new ChatGPTTokenException(500, "x")),
            new(ChatGPTSignInProblem.ExchangeFailed, new ChatGPTTokenException(502, null)),
            new(ChatGPTSignInProblem.ExchangeFailed, new ChatGPTTokenException(400, "invalid_grant"))
        ];
        foreach (var error in errors)
        {
            Assert.That(error.Message, Does.Not.Contain("\u2014"), "no em dashes in UI text");
            Assert.That(error.Message.ToLowerInvariant(), Does.Not.Contain("key").And.Not.Contain("mac"), "a plan has no key");
        }
        Assert.That(errors[^1].Message, Does.Contain("Plus or Pro").And.Not.Contain("invalid_grant"));
        Assert.That(errors[^2].Message, Is.EqualTo("ChatGPT could not finish sign-in (HTTP 502). Try again."));
    }
}
