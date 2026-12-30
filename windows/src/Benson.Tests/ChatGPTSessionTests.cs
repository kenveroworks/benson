using System.Net.Http;
using System.Text.Json;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The secret store of a test, with a clock and a count of what was asked.</summary>
internal sealed class ChatGPTDesk : ISecretStore
{
    private readonly object _lock = new();
    private readonly InMemorySecretStore _kept = new();
    private DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    public readonly List<string> Refreshes = [];
    public readonly List<string> Revoked = [];
    public int Changes;
    /// <summary>False: nothing can be saved or removed.</summary>
    public bool Takes = true;

    public ChatGPTVault Vault => new(this);
    public DateTimeOffset Now { get { lock (_lock) return _now; } }
    public void Wait(double seconds) { lock (_lock) _now += TimeSpan.FromSeconds(seconds); }

    /// <summary>A sign-in whose access token has <paramref name="secondsLeft"/> to go. Null: nobody is signed in.</summary>
    public ChatGPTDesk(double? secondsLeft, double? earliestRefreshIn = null)
    {
        if (secondsLeft is not { } left) return;
        Vault.Save(new ChatGPTCredential("oaiapp_1", "user-1", "a1", "r1", _now.AddSeconds(left), earliestRefreshIn is { } wait ? _now.AddSeconds(wait) : null));
        Vault.Save(new ChatGPTRegistration("oaiapp_1", "user-1", "a@example.com"));
    }

    public bool Save(string value, SecretAccount account) => Takes && _kept.Save(value, account);
    public bool Exists(SecretAccount account) => _kept.Exists(account);
    public string? Load(SecretAccount account) => _kept.Load(account);
    public bool Delete(SecretAccount account) => Takes && _kept.Delete(account);

    /// <summary>Answers refreshes with the next tokens (a2 and r2, a3 and r3), or with <paramref name="refusal"/>.</summary>
    public ChatGPTSession Session(
        (int Status, string Body)? refusal = null, int revokeStatus = 200, Action? whileRefreshing = null, Action? onChange = null) => new(
        Vault,
        new HttpClient(new ChatGPTServer((path, form, _) =>
        {
            if (path.EndsWith("/revoke", StringComparison.Ordinal))
            {
                lock (_lock) Revoked.Add(form["token"]);
                return (revokeStatus, string.Empty);
            }
            int count;
            lock (_lock)
            {
                Refreshes.Add(form["refresh_token"]);
                count = Refreshes.Count;
            }
            Thread.Sleep(50);
            whileRefreshing?.Invoke();
            return refusal ?? (200, $$"""{"access_token":"a{{count + 1}}","refresh_token":"r{{count + 1}}","token_type":"Bearer","expires_in":3600}""");
        })),
        () => Now, () => { Interlocked.Increment(ref Changes); onChange?.Invoke(); });
}

/// <summary>Keeping a ChatGPT sign-in alive: when the token is replaced, and what ends the sign-in.</summary>
[TestFixture]
public sealed class ChatGPTSessionTests
{
    private static async Task<Exception?> Failure(Func<Task> body)
    {
        try { await body(); }
        catch (Exception ex) { return ex; }
        return null;
    }

    private static bool NeedsSignIn(Exception? error) => error is ChatGPTPlanException { Problem: ChatGPTPlanProblem.SignInNeeded };

    [Test]
    public async Task AFreshTokenIsUsedAsItIs()
    {
        var desk = new ChatGPTDesk(3_000);
        Assert.That(await desk.Session().AccessTokenAsync(), Is.EqualTo("a1"));
        Assert.That(desk.Refreshes, Is.Empty);
    }

    [Test]
    public async Task ATokenAboutToRunOutIsReplacedAndSaved()
    {
        var desk = new ChatGPTDesk(60);
        var session = desk.Session();
        Assert.That(await session.AccessTokenAsync(), Is.EqualTo("a2"));
        var saved = desk.Vault.Credential()!;
        Assert.That(saved.RefreshToken, Is.EqualTo("r2"), "each refresh token works once");
        Assert.That(saved.ExpiresAt, Is.EqualTo(desk.Now.AddHours(1)));
        desk.Wait(3_590);
        await session.AccessTokenAsync();
        Assert.That(desk.Refreshes, Is.EqualTo(new[] { "r1", "r2" }));
    }

    [Test]
    public async Task IdleRefreshRunsAheadOfTime()
    {
        var desk = new ChatGPTDesk(500);
        var session = desk.Session();
        Assert.That(await session.AccessTokenAsync(), Is.EqualTo("a1"));
        await session.KeepFreshAsync();
        Assert.That(await session.AccessTokenAsync(), Is.EqualTo("a2"));
        await new ChatGPTDesk(null).Session().KeepFreshAsync();
    }

    [Test]
    public async Task RefreshWaitsUntilOpenAIAllowsIt()
    {
        Assert.That(await new ChatGPTDesk(60, earliestRefreshIn: 30).Session().AccessTokenAsync(), Is.EqualTo("a1"), "it still works for a minute");
        Assert.That(await new ChatGPTDesk(-10, earliestRefreshIn: 30).Session().AccessTokenAsync(), Is.EqualTo("a2"), "nothing to lose by trying");
    }

    [Test]
    public async Task RequestsAtTheSameTimeShareOneRefresh()
    {
        var desk = new ChatGPTDesk(-10);
        var session = desk.Session();
        string[] tokens = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => session.AccessTokenAsync())));
        Assert.That(tokens.Distinct(), Is.EqualTo(new[] { "a2" }));
        Assert.That(desk.Refreshes, Is.EqualTo(new[] { "r1" }));
    }

    [Test]
    public async Task StoppingACommandDoesNotLoseTheNewToken()
    {
        var desk = new ChatGPTDesk(-10);
        var session = desk.Session();
        using var stop = new CancellationTokenSource();
        var command = session.AccessTokenAsync(ct: stop.Token);
        await Task.Delay(20);
        stop.Cancel();
        Assert.That(await Failure(() => command), Is.InstanceOf<OperationCanceledException>());
        Assert.That(() => desk.Vault.Credential()!.RefreshToken, Is.EqualTo("r2").After(3_000, 10));
    }

    [Test]
    public async Task APassingProblemKeepsTheSignIn()
    {
        foreach (var refusal in ((int, string)[])[(503, "<html>"), (0, string.Empty)])
        {
            Assert.That(await new ChatGPTDesk(60).Session(refusal).AccessTokenAsync(), Is.EqualTo("a1"), "good for another minute");
            var expired = new ChatGPTDesk(-10);
            var error = await Failure(() => expired.Session(refusal).AccessTokenAsync());
            Assert.That(error, Is.Not.Null);
            Assert.That(NeedsSignIn(error), Is.False);
            Assert.That(expired.Vault.Credential(), Is.Not.Null, "the next try may work");
            Assert.That(expired.Changes, Is.Zero);
        }
    }

    [Test]
    public async Task ARefusedRefreshTokenEndsTheSignInButKeepsTheRegistration()
    {
        var desk = new ChatGPTDesk(60);
        Assert.That(NeedsSignIn(await Failure(() => desk.Session((400, """{"error":"invalid_grant"}""")).AccessTokenAsync())), Is.True);
        Assert.That(desk.Vault.Credential(), Is.Null);
        Assert.That(desk.Vault.Registration()!.ClientId, Is.EqualTo("oaiapp_1"), "signing in again is one click, not a new registration");
        Assert.That(desk.Changes, Is.EqualTo(1), "Settings show it");
    }

    [Test]
    public async Task NobodySignedIn() => Assert.That(NeedsSignIn(await Failure(() => new ChatGPTDesk(null).Session().AccessTokenAsync())), Is.True);

    [Test]
    public async Task ARejectedTokenIsReplacedOnce()
    {
        var desk = new ChatGPTDesk(3_000);
        var session = desk.Session();
        Assert.That(await session.AccessTokenInsteadOfAsync("a1"), Is.EqualTo("a2"));
        Assert.That(await session.AccessTokenInsteadOfAsync("a1"), Is.EqualTo("a2"), "another request has replaced it already");
        Assert.That(desk.Refreshes, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task ANewSignInWinsOverALateRefresh()
    {
        var desk = new ChatGPTDesk(-10);
        var session = desk.Session(whileRefreshing: () => desk.Vault.Save(new ChatGPTCredential("oaiapp_2", "user-2", "new", "new-r", desk.Now.AddHours(1))));
        Assert.That(await session.AccessTokenAsync(), Is.EqualTo("new"));
        Assert.That(desk.Vault.Credential()!.RefreshToken, Is.EqualTo("new-r"));
        Assert.That(desk.Revoked, Is.EqualTo(new[] { "r2" }), "nobody uses the late ones");
    }

    [Test]
    public async Task ALateRefreshDoesNotSignInAgain()
    {
        var desk = new ChatGPTDesk(-10);
        var session = desk.Session(whileRefreshing: () => desk.Vault.Save((ChatGPTCredential?)null));
        Assert.That(NeedsSignIn(await Failure(() => session.AccessTokenAsync())), Is.True);
        Assert.That(desk.Vault.Credential(), Is.Null);
        Assert.That(desk.Revoked, Is.EqualTo(new[] { "r2" }));
    }

    /// <summary>Each refresh token works once, so new ones that could not be saved must not be lost.</summary>
    [Test]
    public async Task TokensTheStoreDoesNotTakeAreKeptAndSavedLater()
    {
        var desk = new ChatGPTDesk(-10) { Takes = false };
        var session = desk.Session();
        Assert.That(await session.AccessTokenAsync(), Is.EqualTo("a2"));
        Assert.That(desk.Vault.Credential()!.RefreshToken, Is.EqualTo("r1"));
        desk.Wait(3_600);
        Assert.That(await session.AccessTokenAsync(), Is.EqualTo("a3"));
        Assert.That(desk.Refreshes, Is.EqualTo(new[] { "r1", "r2" }), "never the used one again");
        desk.Takes = true;
        Assert.That(await session.AccessTokenAsync(), Is.EqualTo("a3"));
        Assert.That(desk.Vault.Credential()!.RefreshToken, Is.EqualTo("r3"));
    }

    [Test]
    public async Task SigningOutSaysSoWhenTheStoreKeepsIt()
    {
        var desk = new ChatGPTDesk(3_000) { Takes = false };
        Assert.That(await Failure(() => desk.Session().SignOutAsync()), Is.InstanceOf<ChatGPTVaultException>());
        Assert.That(desk.Revoked, Is.EqualTo(new[] { "r1" }), "OpenAI ended it all the same");
        // Something is saved that Benson cannot read: it goes too.
        var unreadable = new ChatGPTDesk(null);
        unreadable.Save("not a sign-in", SecretAccount.ChatGPT);
        Assert.That(await unreadable.Session().SignOutAsync(), Is.True);
        Assert.That(unreadable.Exists(SecretAccount.ChatGPT), Is.False);
        Assert.That(unreadable.Changes, Is.EqualTo(1));
    }

    [Test]
    public async Task SigningOut()
    {
        var desk = new ChatGPTDesk(3_000);
        Assert.That(await desk.Session().SignOutAsync(), Is.True);
        Assert.That(desk.Vault.Credential(), Is.Null);
        Assert.That(desk.Revoked, Is.EqualTo(new[] { "r1" }));
        Assert.That(desk.Vault.Registration(), Is.Not.Null);

        var offline = new ChatGPTDesk(3_000);
        Assert.That(await offline.Session(revokeStatus: 503).SignOutAsync(), Is.False);
        Assert.That(offline.Vault.Credential(), Is.Null, "signed out on this computer all the same");
        Assert.That(offline.Revoked, Has.Count.EqualTo(2));
    }

    [Test]
    public void TheHostIdStaysTheSame()
    {
        string path = Path.Combine(Path.GetTempPath(), $"benson-host-{Guid.NewGuid():N}.json");
        try
        {
            string id = new AppState(new InMemorySecretStore(), settingsPath: path, eventsLogPath: path + ".log").ChatGPTHostId();
            Assert.That(id, Does.StartWith("urn:uuid:"));
            Assert.That(Guid.TryParse(id[9..], out _), Is.True);
            Assert.That(new AppState(new InMemorySecretStore(), settingsPath: path, eventsLogPath: path + ".log").ChatGPTHostId(), Is.EqualTo(id));
        }
        finally { File.Delete(path); }
    }
}

/// <summary>What setup and Settings show of the sign-in on Windows and Linux.</summary>
[TestFixture]
public sealed class ChatGPTSignInTests
{
    private string _path = string.Empty;

    [SetUp] public void SetUp() => _path = Path.Combine(Path.GetTempPath(), $"benson-chatgpt-{Guid.NewGuid():N}.json");
    [TearDown] public void TearDown() => File.Delete(_path);

    private const string Models = """{"models":[{"slug":"gpt-6-luna","display_name":"GPT-6 Luna","visibility":"list"},{"slug":"gpt-6.2-sol","display_name":"GPT-6.2 Sol","visibility":"list"}]}""";

    private (AppState State, ChatGPTSignIn SignIn) Page(ChatGPTDesk desk, int modelsStatus = 200, int revokeStatus = 200, Func<Uri, Task<bool>>? browser = null)
    {
        var state = new AppState(desk, settingsPath: _path, eventsLogPath: _path + ".log");
        state.ChatGPT = desk.Session(revokeStatus: revokeStatus, onChange: state.RefreshSecretStatus);
        return (state, new ChatGPTSignIn(state, browser ?? (static _ => Task.FromResult(false)), new HttpClient(new ChatGPTServer((_, _, _) => (modelsStatus, Models)))));
    }

    [Test]
    public async Task ThePageSaysWhoIsSignedInAndWhichModelsThereAre()
    {
        var (state, signIn) = Page(new ChatGPTDesk(3_000));
        Assert.That(state.HasChatGPTSignIn, Is.True);
        Assert.That(ChatGPTSignIn.Choices(state).Select(static m => m.Name), Is.EqualTo(new[] { "GPT-6 Luna" }), "the one in use stands alone at first");
        await signIn.RefreshAsync();
        Assert.That(signIn.Note, Is.EqualTo("Signed in as a@example.com."));
        Assert.That(ChatGPTSignIn.Choices(state).Select(static m => m.Id), Is.EqualTo(new[] { "gpt-6-luna", "gpt-6.2-sol" }));
        Assert.That(signIn.ModelsFailed, Is.False);

        var (_, offline) = Page(new ChatGPTDesk(3_000), modelsStatus: 0);
        await offline.RefreshAsync();
        Assert.That(offline.ModelNote, Does.StartWith("Couldn\u2019t refresh"));
    }

    [Test]
    public async Task SigningOutForgetsTheModelsAndSaysWhenItWasNotConfirmed()
    {
        var (state, signIn) = Page(new ChatGPTDesk(3_000));
        await signIn.RefreshAsync();
        await signIn.SignOutAsync();
        Assert.That((state.HasChatGPTSignIn, state.ChatGPTModels.Count, signIn.Problem), Is.EqualTo((false, 0, (string?)null)));
        Assert.That((signIn.KnowsAccount, signIn.Email), Is.EqualTo((true, "a@example.com")), "signing in again is one click");
        Assert.That(signIn.Note, Is.EqualTo("Signs in with your browser."));

        var (_, unconfirmed) = Page(new ChatGPTDesk(3_000), revokeStatus: 503);
        await unconfirmed.SignOutAsync();
        Assert.That(unconfirmed.Problem, Does.StartWith("Signed out on this computer.").And.Contain("disconnect Benson"));
    }

    [Test]
    public async Task ABrowserThatDoesNotOpenIsSaidAndStoppingNeedsNoWords()
    {
        var (state, signIn) = Page(new ChatGPTDesk(null));
        Assert.That(await signIn.StartAsync(), Is.False);
        Assert.That(signIn.Note, Is.EqualTo("Benson could not open your browser."));
        Assert.That((signIn.IsWaiting, signIn.ShowsWelcome, state.HasChatGPTSignIn), Is.EqualTo((false, false, false)));

        ChatGPTSignIn? stopped = null;
        (_, stopped) = Page(new ChatGPTDesk(null), browser: _ => { stopped!.Cancel(); return Task.FromResult(true); });
        Assert.That(await stopped.StartAsync(), Is.False);
        Assert.That((stopped.Problem, stopped.IsWaiting), Is.EqualTo(((string?)null, false)));
    }

    [Test]
    public async Task APageForOneAccountCanBeLeftForAnotherOne()
    {
        // OpenAI refuses another account on the page of the one it knows, and tells only the browser.
        var pages = new List<Uri>();
        var opened = new SemaphoreSlim(0);
        var desk = new ChatGPTDesk(null);
        desk.Vault.Save(new ChatGPTRegistration("oaiapp_1", "user-1", "a@example.com"));
        var (_, signIn) = Page(desk, browser: page => { lock (pages) pages.Add(page); opened.Release(); return Task.FromResult(true); });

        var first = signIn.StartAsync();
        Assert.That(await opened.WaitAsync(20_000), Is.True);
        Assert.That((signIn.IsWaiting, signIn.OffersAnotherAccount), Is.EqualTo((true, true)));
        Assert.That((signIn.Note, signIn.SetupNote), Is.EqualTo((ChatGPTSignIn.OneAccountHint, ChatGPTSignIn.OneAccountHint)));
        Assert.That(ChatGPTSignIn.OneAccountHint, Does.Contain(ChatGPTSignIn.AnotherAccount).And.Length.LessThanOrEqualTo(100), "setup has room for two lines");
        Assert.That(await signIn.StartAsync(), Is.False, "one at a time");

        var second = signIn.StartAsync(asNewAccount: true);
        Assert.That(await opened.WaitAsync(20_000), Is.True);
        Assert.That(await first, Is.False);
        Assert.That((signIn.IsWaiting, signIn.OffersAnotherAccount, signIn.Problem), Is.EqualTo((true, false, (string?)null)));
        Assert.That(signIn.Note, Does.StartWith("Approve Benson in your browser. The sign-in goes to"));
        Assert.That(pages[0].Query, Does.Contain("client_id=oaiapp_1").And.Contain("login_hint="));
        Assert.That(pages[1].Query, Does.Contain("client_id=dynamic_agent_client").And.Not.Contain("login_hint"));

        signIn.Cancel();
        Assert.That(await second, Is.False);
        Assert.That((signIn.IsWaiting, signIn.OffersAnotherAccount, signIn.Problem), Is.EqualTo((false, true, (string?)null)));
        Assert.That(desk.Vault.Registration()?.ClientId, Is.EqualTo("oaiapp_1"), "nothing is forgotten before the new one works");
    }

    [Test]
    public void TheWelcomeComesOnce()
    {
        var (state, _) = Page(new ChatGPTDesk(3_000));
        Assert.That(state.TakeChatGPTWelcome(), Is.True);
        Assert.That(state.TakeChatGPTWelcome(), Is.False);
        Assert.That(Page(new ChatGPTDesk(null)).State.TakeChatGPTWelcome(), Is.False);
    }

    [Test]
    public void NothingTheUserReadsMentionsAMac()
    {
        string[] words = [ChatGPTSignIn.WelcomeText, ChatGPTSignIn.PlanDetail, ChatGPTSignIn.ManageUsageHelp, .. typeof(ChatGPTSignIn).GetFields().Where(static f => f.IsLiteral).Select(static f => (string)f.GetRawConstantValue()!)];
        foreach (string text in words) Assert.That(text, Does.Not.Contain("Mac").And.Not.Contain("Keychain").And.Not.Contain("\u2014"));
    }

    [Test]
    public void ACredentialIsKeptAsItIs()
    {
        var kept = new ChatGPTCredential("oaiapp_1", "user-1", "a", "r", DateTimeOffset.UnixEpoch.AddDays(20_000), DateTimeOffset.UnixEpoch);
        var desk = new ChatGPTDesk(null);
        desk.Vault.Save(kept);
        Assert.That(desk.Vault.Credential(), Is.EqualTo(kept));
        Assert.That(JsonDocument.Parse(desk.Load(SecretAccount.ChatGPT)!).RootElement.TryGetProperty("RefreshToken", out _), Is.True);
        desk.Save("""{"ClientId":"x"}""", SecretAccount.ChatGPT);
        Assert.That(desk.Vault.Credential(), Is.Null, "half a sign-in is none");
    }
}
