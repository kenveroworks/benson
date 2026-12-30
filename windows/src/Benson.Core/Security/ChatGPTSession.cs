using System.Text.Json;
using Benson.Core.Models;
using Benson.Core.Networking;

namespace Benson.Core.Security;

/// <summary>Where the sign-in is kept: the secret store of the app, memory in tests.</summary>
public sealed class ChatGPTVault(ISecretStore secrets)
{
    /// <summary>Null removes it.</summary>
    public bool Save(ChatGPTCredential? credential) => Save(credential, SecretAccount.ChatGPT);

    /// <inheritdoc cref="Save(ChatGPTCredential?)"/>
    public bool Save(ChatGPTRegistration? registration) => Save(registration, SecretAccount.ChatGPTRegistration);

    public ChatGPTCredential? Credential() =>
        Load<ChatGPTCredential>(SecretAccount.ChatGPT) is { ClientId.Length: > 0, Subject.Length: > 0, AccessToken.Length: > 0, RefreshToken.Length: > 0 } kept ? kept : null;

    public ChatGPTRegistration? Registration() =>
        Load<ChatGPTRegistration>(SecretAccount.ChatGPTRegistration) is { ClientId.Length: > 0 } kept ? kept : null;

    private T? Load<T>(SecretAccount account) where T : class
    {
        if (secrets.Load(account) is not { Length: > 0 } kept) return null;
        try { return JsonSerializer.Deserialize<T>(kept); }
        catch (JsonException) { return null; }
    }

    private bool Save<T>(T? value, SecretAccount account) where T : class =>
        value is null ? secrets.Delete(account) : secrets.Save(JsonSerializer.Serialize(value), account);
}

/// <summary>
/// Hands out a working access token for the signed-in ChatGPT account, and keeps the sign-in alive.
///
/// An access token lasts an hour. It is replaced shortly before that, also while Benson has nothing to do: OpenAI turns down a
/// refresh token that has not been used for some hours, long before its 30 days are over (seen in December 2026,
/// github.com/openai/sign-in-with-chatgpt-devkit/issues/5). After a night with the computer asleep that can still happen, and
/// the user then signs in again.
/// </summary>
public sealed class ChatGPTSession
{
    /// <summary>A request never starts with a token that is about to run out.</summary>
    public static readonly TimeSpan RequestMargin = TimeSpan.FromSeconds(120);
    /// <summary>Ahead of time, while nobody waits for it.</summary>
    public static readonly TimeSpan IdleMargin = TimeSpan.FromSeconds(600);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(300);
    private static readonly Lazy<HttpClient> SharedHttp = new(static () => LlmNetworking.CreateHardenedClient(TimeSpan.FromSeconds(20)));

    private readonly ChatGPTVault _vault;
    private readonly Func<HttpClient> _http;
    private readonly Func<DateTimeOffset> _now;
    /// <summary>The sign-in began or ended.</summary>
    private readonly Action? _onChange;
    private readonly Action<string>? _log;
    private readonly object _lock = new();
    private Task<ChatGPTCredential>? _refreshing;
    /// <summary>The newest tokens, while the secret store does not take them. The ones it holds are used up.</summary>
    private ChatGPTCredential? _unsaved;
    private bool _keepsFresh;

    public ChatGPTSession(ChatGPTVault vault, HttpClient? http = null, Func<DateTimeOffset>? now = null, Action? onChange = null, Action<string>? log = null)
    {
        _vault = vault;
        _http = http is null ? () => SharedHttp.Value : () => http;
        _now = now ?? (static () => DateTimeOffset.UtcNow);
        (_onChange, _log) = (onChange, log);
    }

    /// <summary>Who Benson is registered with, also after signing out.</summary>
    public ChatGPTRegistration? Registration() => _vault.Registration();

    // ---------------- token ----------------

    private ChatGPTCredential? Current()
    {
        if (_unsaved is { } waiting) Keep(waiting);
        return _unsaved ?? _vault.Credential();
    }

    private void Keep(ChatGPTCredential credential) => _unsaved = _vault.Save(credential) ? null : credential;

    /// <summary>
    /// A token that still works for at least <paramref name="margin"/>, refreshed first when needed. Throws
    /// <see cref="ChatGPTPlanProblem.SignInNeeded"/> when only signing in again helps.
    /// </summary>
    public async Task<string> AccessTokenAsync(TimeSpan? margin = null, CancellationToken ct = default)
    {
        ChatGPTCredential credential;
        Task<ChatGPTCredential> refreshing;
        bool stillWorks;
        lock (_lock)
        {
            credential = Current() ?? throw new ChatGPTPlanException(ChatGPTPlanProblem.SignInNeeded);
            var now = _now();
            var left = credential.ExpiresAt - now;
            if (left > (margin ?? RequestMargin)) return credential.AccessToken;
            stillWorks = left > TimeSpan.FromSeconds(5);
            if (stillWorks && credential.EarliestRefreshAt > now) return credential.AccessToken;
            refreshing = Refreshed(credential);
        }
        try { return (await refreshing.WaitAsync(ct).ConfigureAwait(false)).AccessToken; }
        // Offline or a passing server problem: the old token is good for a little longer.
        catch (Exception ex) when (stillWorks && !ct.IsCancellationRequested && ex is not ChatGPTPlanException { Problem: ChatGPTPlanProblem.SignInNeeded })
        {
            return credential.AccessToken;
        }
    }

    /// <summary>Another token than <paramref name="rejected"/>, which OpenAI turned down before its time.</summary>
    internal async Task<string> AccessTokenInsteadOfAsync(string rejected, CancellationToken ct = default)
    {
        Task<ChatGPTCredential> refreshing;
        lock (_lock)
        {
            var credential = Current() ?? throw new ChatGPTPlanException(ChatGPTPlanProblem.SignInNeeded);
            // Another request may have replaced it in the meantime.
            if (credential.AccessToken != rejected) return credential.AccessToken;
            refreshing = Refreshed(credential);
        }
        return (await refreshing.WaitAsync(ct).ConfigureAwait(false)).AccessToken;
    }

    /// <summary>
    /// One refresh at a time, because each refresh token works once. It runs on its own: stopping a command must not cut it off
    /// between using up the old token and saving the new one. Called with the lock held.
    /// </summary>
    private Task<ChatGPTCredential> Refreshed(ChatGPTCredential credential) => _refreshing ??= Task.Run(async () =>
    {
        try { return await RefreshAsync(credential).ConfigureAwait(false); }
        finally { lock (_lock) _refreshing = null; }
    });

    private async Task<ChatGPTCredential> RefreshAsync(ChatGPTCredential old)
    {
        ChatGPTOAuth.TokenReply reply;
        try { reply = await ChatGPTOAuth.RequestTokensAsync(ChatGPTOAuth.RefreshRequest(old.RefreshToken, old.ClientId), _http()).ConfigureAwait(false); }
        catch (ChatGPTTokenException ex)
        {
            _log?.Invoke($"ChatGPT did not renew the sign-in: {ex.Summary}");
            if (!ex.EndsSignIn) throw LLMClientException.HttpError(ex.Status, ex.Code ?? string.Empty);
            EndSignIn(old);
            throw new ChatGPTPlanException(ChatGPTPlanProblem.SignInNeeded);
        }
        catch (ChatGPTSignInException)
        {
            throw LLMClientException.ServerStreamError("api_error", "Unexpected reply from ChatGPT sign-in");
        }
        // The reply comes straight from OpenAI over TLS, so its ID token is only compared, not verified once more.
        string? subject = reply.IdToken is { } idToken ? ChatGPTOAuth.SubjectOf(idToken) : null;
        bool isSame = (subject is null || subject == old.Subject) && reply.Scopes?.Contains(ChatGPTOAuth.PlanScope) != false;
        ChatGPTCredential? kept;
        lock (_lock)
        {
            kept = Current();
            if (isSame && kept?.RefreshToken == old.RefreshToken)
            {
                var fresh = old with
                {
                    AccessToken = reply.AccessToken,
                    RefreshToken = reply.RefreshToken ?? old.RefreshToken,
                    ExpiresAt = _now() + reply.ExpiresIn,
                    EarliestRefreshAt = reply.EarliestRefreshAt
                };
                Keep(fresh);
                return fresh;
            }
        }
        // The user signed in anew while this was on its way: that one counts. Or signed out.
        await ChatGPTOAuth.RevokeAsync(reply.RefreshToken ?? reply.AccessToken, old.ClientId, _http()).ConfigureAwait(false);
        if (isSame && kept is not null) return kept;
        EndSignIn(old);
        throw new ChatGPTPlanException(ChatGPTPlanProblem.SignInNeeded);
    }

    private void EndSignIn(ChatGPTCredential credential)
    {
        lock (_lock)
        {
            if (Current()?.RefreshToken != credential.RefreshToken) return;
            _unsaved = null;
            _vault.Save((ChatGPTCredential?)null);
        }
        _onChange?.Invoke();
    }

    /// <summary>Looks every few minutes whether the token needs replacing. Does nothing while signed out.</summary>
    public void StartKeepingFresh(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_keepsFresh) return;
            _keepsFresh = true;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await KeepFreshAsync().ConfigureAwait(false);
                    await Task.Delay(CheckInterval, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }

    /// <summary>Replaces a token that is about to run out, before anybody waits for it.</summary>
    internal async Task KeepFreshAsync()
    {
        try { await AccessTokenAsync(IdleMargin).ConfigureAwait(false); }
        // Signed out, or OpenAI cannot be reached now. The next request says so.
        catch { }
    }

    // ---------------- signing in and out ----------------

    /// <summary>Runs the browser sign-in and keeps the result.</summary>
    /// <param name="asNewAccount">Register Benson with whichever account the user picks, instead of the one it knows.</param>
    public async Task SignInAsync(
        string hostId, Func<Uri, Task<bool>> openUrl, bool asNewAccount = false, Action<ChatGPTTokenException>? onSecondTry = null, CancellationToken ct = default)
    {
        var result = await ChatGPTOAuth.SignInAsync(
            asNewAccount ? null : _vault.Registration(), hostId, _http(), openUrl,
            onRegistered: registration => _vault.Save(registration), onSecondTry: onSecondTry, ct: ct).ConfigureAwait(false);
        bool saved;
        lock (_lock)
        {
            saved = _vault.Save(result.Credential);
            if (saved) _unsaved = null;
        }
        if (!saved)
        {
            await ChatGPTOAuth.RevokeAsync(result.Credential.RefreshToken, result.Credential.ClientId, _http()).ConfigureAwait(false);
            throw new ChatGPTVaultException(isRemoving: false);
        }
        _vault.Save(result.Registration);
        _onChange?.Invoke();
    }

    /// <summary>
    /// Forgets the tokens on this computer and asks OpenAI to end the session. False when OpenAI did not confirm that. Throws
    /// when they are still on this computer.
    /// </summary>
    public async Task<bool> SignOutAsync()
    {
        // A refresh on its way would bring the sign-in back.
        Task<ChatGPTCredential>? refreshing;
        lock (_lock) refreshing = _refreshing;
        if (refreshing is not null) await ((Task)refreshing).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        ChatGPTCredential? credential;
        bool isGone;
        lock (_lock)
        {
            credential = Current();
            _unsaved = null;
            // Also what cannot be read goes.
            isGone = _vault.Save((ChatGPTCredential?)null);
        }
        _onChange?.Invoke();
        bool isRevoked = credential is null;
        for (int attempt = 1; attempt <= 2 && !isRevoked; attempt++)
        {
            if (attempt == 2) await Task.Delay(500).ConfigureAwait(false);
            isRevoked = await ChatGPTOAuth.RevokeAsync(credential!.RefreshToken, credential.ClientId, _http()).ConfigureAwait(false);
        }
        return isGone ? isRevoked : throw new ChatGPTVaultException(isRemoving: true);
    }
}

/// <summary>The secret store did not take the sign-in, or did not let go of it.</summary>
public sealed class ChatGPTVaultException(bool isRemoving) : Exception(isRemoving
    ? $"Could not remove the sign-in from {SecretPlace.Name}."
    : $"Could not save the sign-in in {SecretPlace.Name}.");

/// <summary>What the secret store of this system is called.</summary>
public static class SecretPlace
{
    public static string Name => HostPlatform.IsLinux ? "your keyring" : "Windows Credential Manager";
}
