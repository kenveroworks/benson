using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Benson.Core.Networking;

namespace Benson.Core.Security;

/// <summary>The tokens of one ChatGPT sign-in.</summary>
/// <param name="RefreshToken">Works once: each refresh brings the next one.</param>
public sealed record ChatGPTCredential(
    string ClientId, string Subject, string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, DateTimeOffset? EarliestRefreshAt = null)
{
    /// <summary>Never the tokens, wherever this may be written.</summary>
    public override string ToString() => "a ChatGPT sign-in";
}

/// <summary>
/// Benson's registration with one ChatGPT account. OpenAI ties the client ID to that account and workspace, so another account
/// needs another registration.
/// </summary>
/// <param name="Subject">Null until a sign-in has gone all the way through.</param>
public sealed record ChatGPTRegistration(string ClientId, string? Subject = null, string? Email = null);

public enum ChatGPTSignInProblem
{
    Denied,
    TimedOut,
    BrowserUnavailable,
    ListenerFailed,
    /// <summary>Signed in, but without the permission to use the plan.</summary>
    PlanNotShared,
    /// <summary>Another account than the one Benson is registered with.</summary>
    DifferentAccount,
    UnverifiedIdentity,
    ExchangeFailed,
    InvalidResponse
}

/// <summary>Why a ChatGPT sign-in did not work, in words for the person who tried it. Stopping it is an OperationCanceledException.</summary>
public sealed class ChatGPTSignInException(ChatGPTSignInProblem problem, ChatGPTTokenException? refusal = null) : Exception(problem switch
{
    ChatGPTSignInProblem.Denied => "Sign-in was cancelled in the browser.",
    ChatGPTSignInProblem.TimedOut => "Sign-in timed out. Try again.",
    ChatGPTSignInProblem.BrowserUnavailable => "Benson could not open your browser.",
    ChatGPTSignInProblem.ListenerFailed => "Benson could not start sign-in on this computer. Try again.",
    ChatGPTSignInProblem.PlanNotShared => "ChatGPT did not let Benson use your plan. Sign in again and allow it. It needs ChatGPT Plus or Pro.",
    ChatGPTSignInProblem.DifferentAccount => "That is another ChatGPT account. Choose \u201CUse Another Account\u201D to switch.",
    ChatGPTSignInProblem.UnverifiedIdentity => "Benson could not verify the reply from ChatGPT. Try again.",
    // Seen with an account that has no paid plan. OpenAI's guide does not say what such an account gets.
    ChatGPTSignInProblem.ExchangeFailed when refusal?.Code == "invalid_grant" =>
        "ChatGPT did not accept the sign-in. It needs ChatGPT Plus or Pro. If you have one of them, try again.",
    ChatGPTSignInProblem.ExchangeFailed => $"ChatGPT could not finish sign-in ({refusal?.Code ?? $"HTTP {refusal?.Status ?? 0}"}). Try again.",
    _ => "ChatGPT sent an unexpected reply. Try again."
})
{
    public ChatGPTSignInProblem Problem { get; } = problem;
    public ChatGPTTokenException? Refusal { get; } = refusal;
}

/// <summary>A refusal from the token endpoint.</summary>
/// <param name="reason">What OpenAI adds to the code, such as <c>refresh_token_invalidated</c>.</param>
/// <param name="explanation">OpenAI's explanation for people. Never holds anything that was sent.</param>
public sealed class ChatGPTTokenException(int status, string? code, string? reason = null, string? explanation = null)
    : Exception(Summarize(status, code, reason, explanation))
{
    public int Status { get; } = status;
    public string? Code { get; } = code;
    public string? Reason { get; } = reason;
    public string? Explanation { get; } = explanation;

    /// <summary>For the log.</summary>
    public string Summary => Message;

    private static string Summarize(int status, string? code, string? reason, string? explanation) => string.Join(' ',
        new[] { $"HTTP {status}", code, reason is null ? null : $"({reason})", explanation is null ? null : $"\u201C{explanation}\u201D" }.Where(part => part is not null));

    /// <summary>The refresh token is used up or revoked: only signing in again helps. Anything else may pass.</summary>
    public bool EndsSignIn => Code is "invalid_grant" or "invalid_refresh_token" or "token_expired" or "refresh_token_expired"
        or "refresh_token_invalidated" or "refresh_token_reused";
}

/// <summary>
/// "Continue with ChatGPT", the same as on the Mac: OpenAI's Sign in with ChatGPT for open-source apps, which lets Benson run on
/// the user's ChatGPT plan. As documented at developers.openai.com/siwc/token-sharing-open-source (checked December 2026).
///
/// 1. Benson listens on a free loopback port and opens OpenAI's authorization page. The first time it asks for a new
///    registration (<c>client_id=dynamic_agent_client</c>); after that it uses the client ID it was given.
/// 2. Once the user approves, the browser comes back with <c>code</c>, <c>state</c> and, for a new registration, <c>client_id</c>.
/// 3. Benson trades the code for an access token (one hour), a refresh token (30 days, replaced at each use) and an ID token, and
///    checks the ID token's signature and that the plan may be used.
///
/// There is no client secret. Only what belongs to one account goes to the secret store (<see cref="ChatGPTSession"/>).
/// </summary>
public static partial class ChatGPTOAuth
{
    public const string Issuer = "https://auth.openai.com";
    public const string AuthorizeUrl = "https://auth.openai.com/api/accounts/authorize";
    public const string TokenUrl = "https://auth.openai.com/api/accounts/oauth/token";
    public const string RevokeUrl = "https://auth.openai.com/api/accounts/oauth/revoke";
    public const string SigningKeysUrl = "https://auth.openai.com/.well-known/jwks.json";
    /// <summary>Where the user sees what Benson has used, and sets how much it may use.</summary>
    public const string UsageUrl = "https://chatgpt.com/settings/usage";
    public const string Resource = "https://api.openai.com/v1";
    public const string CallbackPath = "/auth/callback";
    /// <summary>Asks for a new registration. Never saved, and never used for a token.</summary>
    public const string NewRegistrationClientId = "dynamic_agent_client";
    public const string AppName = "Benson";
    /// <summary>Without this scope the account is signed in but its plan may not be used.</summary>
    public const string PlanScope = "chatgpt.tokens.use.direct";
    public static readonly string[] Scopes = ["openid", "profile", "email", "offline_access", "resource.invoke", PlanScope];

    private const int LargestReply = 1024 * 1024;

    // ---------------- the authorization page ----------------

    /// <summary>The random values of one sign-in.</summary>
    /// <param name="Nonce">Comes back inside the ID token, which ties the token to this sign-in.</param>
    public sealed record Attempt(OpenRouterOAuth.Pkce Pkce, string Nonce)
    {
        public static Attempt Make() => new(OpenRouterOAuth.MakePkce(), OpenRouterOAuth.RandomText(32));
    }

    /// <summary>OpenAI accepts any port here, but only <c>127.0.0.1</c> and not <c>localhost</c>.</summary>
    public static string CallbackUrl(int port) => $"http://127.0.0.1:{port}{CallbackPath}";

    public static Uri AuthorizationUrl(string callbackUrl, Attempt attempt, ChatGPTRegistration? registration, string hostId)
    {
        List<(string Name, string Value)> items =
        [
            ("client_id", registration?.ClientId ?? NewRegistrationClientId),
            ("response_type", "code"),
            ("redirect_uri", callbackUrl),
            ("scope", string.Join(' ', Scopes)),
            ("resource", Resource),
            ("state", attempt.Pkce.State),
            ("nonce", attempt.Nonce),
            ("code_challenge", attempt.Pkce.Challenge),
            ("code_challenge_method", "S256"),
            ("ext_agent_host_id", hostId)
        ];
        if (registration is null) items.Add(("agent_name_hint", AppName));
        else if (registration.Email is { } email) items.Add(("login_hint", email));
        return new Uri($"{AuthorizeUrl}?{FormEncoded(items)}");
    }

    internal static string FormEncoded(IEnumerable<(string Name, string Value)> items) =>
        string.Join('&', items.Select(item => $"{item.Name}={Uri.EscapeDataString(item.Value)}"));

    // ---------------- callback ----------------

    /// <param name="ClientId">The client ID of a new registration. A sign-in with a saved one may leave it out.</param>
    public sealed record Grant(string Code, string? ClientId);

    /// <summary>Reads a request target such as <c>/auth/callback?code=...&amp;state=...&amp;client_id=...</c>.</summary>
    public static (OpenRouterOAuth.CallbackKind Kind, Grant? Grant) ReadCallback(string target, string expectedState)
    {
        int mark = target.IndexOf('?');
        if ((mark < 0 ? target : target[..mark]) != CallbackPath) return (OpenRouterOAuth.CallbackKind.NotFound, null);
        string query = mark < 0 ? string.Empty : target[(mark + 1)..].Split('#')[0];
        var parts = query.Split('&').Select(part => part.Split('=', 2)).Where(part => part.Length == 2).ToList();
        // Spaces arrive as "+", which only matters for the scopes, and those are read from the token reply.
        string? Value(string name) => parts.Where(part => part[0] == name).ToList() is [var only] && only[1].Length > 0 ? Uri.UnescapeDataString(only[1]) : null;
        if (Value("code") is null && Value("error") is null) return (OpenRouterOAuth.CallbackKind.NotFound, null);
        if (Value("state") != expectedState) return (OpenRouterOAuth.CallbackKind.Foreign, null);
        if (Value("iss") is { } sender && sender != Issuer) return (OpenRouterOAuth.CallbackKind.Foreign, null);
        if (Value("code") is not { } code) return (OpenRouterOAuth.CallbackKind.Denied, null);
        return (OpenRouterOAuth.CallbackKind.Code, new Grant(code, Value("client_id") is { } id && IsIssuedClientId(id) ? id : null));
    }

    private static bool IsIssuedClientId(string id) => id != NewRegistrationClientId && ClientIdShape().IsMatch(id);

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,200}\z")]
    private static partial Regex ClientIdShape();

    [GeneratedRegex(@"\A[A-Za-z0-9_.-]{1,80}\z")]
    private static partial Regex CodeShape();

    // ---------------- tokens ----------------

    /// <param name="Scopes">Null when the reply does not repeat them: nothing changed.</param>
    /// <param name="EarliestRefreshAt">Refreshing before this is turned down.</param>
    public sealed record TokenReply(
        string AccessToken, string? RefreshToken, string? IdToken, TimeSpan ExpiresIn, IReadOnlySet<string>? Scopes, DateTimeOffset? EarliestRefreshAt)
    {
        public override string ToString() => "ChatGPT tokens";
    }

    /// <summary>What is sent to one of OpenAI's sign-in addresses.</summary>
    public sealed record FormRequest(string Url, IReadOnlyList<(string Name, string Value)> Items)
    {
        public override string ToString() => Url;

        public string Body => FormEncoded(Items);

        internal HttpRequestMessage Message()
        {
            var request = new HttpRequestMessage(HttpMethod.Post, Url)
            {
                Content = new StringContent(Body, Encoding.UTF8, new MediaTypeHeaderValue("application/x-www-form-urlencoded"))
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return request;
        }
    }

    public static FormRequest ExchangeRequest(Grant grant, string clientId, string verifier, string callbackUrl) => new(TokenUrl,
    [
        ("grant_type", "authorization_code"),
        ("client_id", clientId),
        ("code", grant.Code),
        ("code_verifier", verifier),
        ("redirect_uri", callbackUrl),
        ("resource", Resource)
    ]);

    public static FormRequest RefreshRequest(string refreshToken, string clientId) => new(TokenUrl,
    [
        ("grant_type", "refresh_token"),
        ("client_id", clientId),
        ("refresh_token", refreshToken),
        ("resource", Resource)
    ]);

    public static FormRequest RevokeRequest(string refreshToken, string clientId) => new(RevokeUrl,
    [
        ("token", refreshToken),
        ("token_type_hint", "refresh_token"),
        ("client_id", clientId)
    ]);

    /// <summary>Error bodies are reduced to their codes and one short explanation; tokens are never logged.</summary>
    public static TokenReply ParseTokenReply(int status, string body)
    {
        var root = ReadObject(body);
        if (status is < 200 or >= 300)
        {
            string? Word(JsonElement? value) => Text(value) is { } text && CodeShape().IsMatch(text) ? text : null;
            var error = Field(root, "error");
            string explanation = string.Join(' ', (Text(Field(root, "error_description")) ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            throw new ChatGPTTokenException(
                status, Word(error) ?? Word(Field(error, "code")), Word(Field(root, "error_reason")), explanation.Length == 0 ? null : explanation);
        }
        string? Said(string name) => Text(Field(root, name)) is { Length: > 0 } text ? text : null;
        if (Said("access_token") is not { } accessToken
            || !(Said("token_type") ?? "bearer").Equals("bearer", StringComparison.OrdinalIgnoreCase)
            || Number(Field(root, "expires_in")) is not { } expiresIn || expiresIn <= 0 || expiresIn > TimeSpan.FromDays(3650).TotalSeconds)
            throw new ChatGPTSignInException(ChatGPTSignInProblem.InvalidResponse);
        return new TokenReply(
            accessToken, Said("refresh_token"), Said("id_token"), TimeSpan.FromSeconds(expiresIn),
            Said("scope") is { } scopes ? scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet() : null,
            Date(Field(root, "earliest_refresh_at")));
    }

    /// <summary>Seconds since 1970, or ISO 8601.</summary>
    private static DateTimeOffset? Date(JsonElement? value)
    {
        static DateTimeOffset? Seconds(double seconds) =>
            seconds is > -62_000_000_000 and < 253_000_000_000 ? DateTimeOffset.UnixEpoch.AddSeconds(seconds) : null;
        if (Number(value) is { } number) return Seconds(number);
        if (Text(value) is not { } text) return null;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double written)) return Seconds(written);
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;
    }

    internal static async Task<TokenReply> RequestTokensAsync(FormRequest request, HttpClient http, CancellationToken ct = default)
    {
        using var message = request.Message();
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        string body = await LlmNetworking.ReadLimitedStringAsync(response.Content, LargestReply, ct).ConfigureAwait(false);
        try { return ParseTokenReply((int)response.StatusCode, body); }
        catch (ChatGPTTokenException ex) when (ex.Explanation is { } text)
        {
            // An explanation may quote the request, and that holds the code or a token. Checked whole and shortened afterwards:
            // half a token would no longer be recognised.
            bool quotes = request.Items.Any(item => item.Value.Length >= 8 && text.Contains(item.Value, StringComparison.Ordinal));
            throw new ChatGPTTokenException(ex.Status, ex.Code, ex.Reason, quotes ? null : text.Length > 200 ? text[..200] : text);
        }
    }

    // ---------------- identity ----------------

    /// <param name="Subject">Names the account, and stays the same.</param>
    public sealed record Identity(string Subject, string? Email);

    /// <summary>One of OpenAI's public signing keys.</summary>
    public sealed record SigningKey(string Id, byte[] Modulus, byte[] Exponent)
    {
        internal bool Signed(byte[] data, byte[] signature)
        {
            try
            {
                using var rsa = RSA.Create();
                rsa.ImportParameters(new RSAParameters { Modulus = Trimmed(Modulus), Exponent = Trimmed(Exponent) });
                return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
            catch (CryptographicException) { return false; }
        }

        private static byte[] Trimmed(byte[] number) => [.. number.SkipWhile(part => part == 0)];
    }

    public static IReadOnlyList<SigningKey> ParseSigningKeys(string json)
    {
        if (Field(ReadObject(json), "keys") is not { ValueKind: JsonValueKind.Array } keys) return [];
        var found = new List<SigningKey>();
        foreach (var key in keys.EnumerateArray())
        {
            if (Text(Field(key, "kty")) == "RSA" && Text(Field(key, "kid")) is { } id
                && FromBase64Url(Text(Field(key, "n"))) is { } modulus && FromBase64Url(Text(Field(key, "e"))) is { } exponent)
                found.Add(new SigningKey(id, modulus, exponent));
        }
        return found;
    }

    internal static byte[]? FromBase64Url(string? text)
    {
        if (text is null) return null;
        string standard = text.Replace('-', '+').Replace('_', '/');
        try { return Convert.FromBase64String(standard.PadRight((standard.Length + 3) / 4 * 4, '=')); }
        catch (FormatException) { return null; }
    }

    /// <summary>The claims of a token, without any check of who wrote it.</summary>
    internal static JsonElement? UnverifiedClaims(string token)
    {
        string[] parts = token.Split('.');
        return parts.Length == 3 && FromBase64Url(parts[1]) is { } payload ? ReadObject(Encoding.UTF8.GetString(payload)) : null;
    }

    internal static string? SubjectOf(string token) => Text(Field(UnverifiedClaims(token), "sub"));

    /// <summary>Who signed in, once the signature, issuer, audience, expiry and nonce all hold.</summary>
    public static Identity VerifiedIdentity(string idToken, string clientId, string nonce, IReadOnlyList<SigningKey> keys, DateTimeOffset? now = null)
    {
        string[] parts = idToken.Split('.');
        if (parts.Length != 3
            || FromBase64Url(parts[0]) is not { } headerBytes || ReadObject(Encoding.UTF8.GetString(headerBytes)) is not { } header
            || Text(Field(header, "alg")) != "RS256"
            || Text(Field(header, "kid")) is not { } keyId || keys.FirstOrDefault(key => key.Id == keyId) is not { } signer
            || FromBase64Url(parts[2]) is not { } signature
            || !signer.Signed(Encoding.UTF8.GetBytes($"{parts[0]}.{parts[1]}"), signature)
            || UnverifiedClaims(idToken) is not { } claims)
            throw new ChatGPTSignInException(ChatGPTSignInProblem.UnverifiedIdentity);

        List<string?> audience = Field(claims, "aud") switch
        {
            { ValueKind: JsonValueKind.Array } list => [.. list.EnumerateArray().Select(one => Text(one))],
            { ValueKind: JsonValueKind.String } one => [one.GetString()],
            _ => []
        };
        const double clockTolerance = 60;
        double time = (now ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds() / 1000.0;
        if (Text(Field(claims, "iss")) != Issuer
            || !audience.Contains(clientId)
            || (audience.Count != 1 && Text(Field(claims, "azp")) != clientId)
            || Number(Field(claims, "exp")) is not { } expiry || expiry <= time - clockTolerance
            || Text(Field(claims, "nonce")) != nonce
            || Text(Field(claims, "sub")) is not { Length: > 0 } subject)
            throw new ChatGPTSignInException(ChatGPTSignInProblem.UnverifiedIdentity);
        return new Identity(subject, Text(Field(claims, "email")));
    }

    // ---------------- reading JSON ----------------

    private static JsonElement? ReadObject(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    private static JsonElement? Field(JsonElement? from, string name) =>
        from is { ValueKind: JsonValueKind.Object } parent && parent.TryGetProperty(name, out var value) ? value : null;

    private static string? Text(JsonElement? value) => value is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    private static double? Number(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Number } number && number.TryGetDouble(out double read) && double.IsFinite(read) ? read : null;

    // ---------------- the whole way ----------------

    public sealed record SignIn(ChatGPTCredential Credential, ChatGPTRegistration Registration);

    /// <summary>The code was turned down. <paramref name="next"/> is what to try once more with: null asks for a new registration.</summary>
    private sealed class RefusedCode(ChatGPTTokenException error, ChatGPTRegistration? next) : Exception
    {
        public ChatGPTTokenException Error { get; } = error;
        public ChatGPTRegistration? Next { get; } = next;
    }

    /// <summary>
    /// Runs the sign-in. Cancelling stops the wait.
    ///
    /// OpenAI may turn down a code right after it registered Benson ("invalid_grant"). Its own sample app then opens the page once
    /// more, with the registration it has just been given, and so does this.
    /// </summary>
    /// <param name="registration">From an earlier sign-in. Null registers Benson with whichever account the user picks.</param>
    /// <param name="openUrl">Shows the authorization page, and returns false when it could not.</param>
    /// <param name="onRegistered">
    /// Gets what to keep for the next try, so that it does not register Benson a second time: a new registration when the code is
    /// turned down, and with its account once it is certain whose it is, even when that one does not share its plan. Null forgets a
    /// kept one that never worked.
    /// </param>
    /// <param name="onSecondTry">The page is about to be opened once more, and why.</param>
    public static async Task<SignIn> SignInAsync(
        ChatGPTRegistration? registration, string hostId, HttpClient http, Func<Uri, Task<bool>> openUrl, TimeSpan? timeout = null,
        Action<ChatGPTRegistration?>? onRegistered = null, Action<ChatGPTTokenException>? onSecondTry = null, CancellationToken ct = default)
    {
        Task<SignIn> Once(ChatGPTRegistration? with) => SignInOnceAsync(with, hostId, http, openUrl, timeout ?? OpenRouterOAuth.LongestWait, onRegistered, ct);
        try
        {
            RefusedCode refused;
            try { return await Once(registration).ConfigureAwait(false); }
            catch (RefusedCode ex) when (ex.Error.Code == "invalid_grant") { refused = ex; }
            ct.ThrowIfCancellationRequested();
            onSecondTry?.Invoke(refused.Error);
            return await Once(refused.Next).ConfigureAwait(false);
        }
        catch (RefusedCode ex) { throw new ChatGPTSignInException(ChatGPTSignInProblem.ExchangeFailed, ex.Error); }
    }

    private static async Task<SignIn> SignInOnceAsync(
        ChatGPTRegistration? registration, string hostId, HttpClient http, Func<Uri, Task<bool>> openUrl, TimeSpan timeout,
        Action<ChatGPTRegistration?>? onRegistered, CancellationToken ct)
    {
        var attempt = Attempt.Make();
        var (grant, callback) = await AuthorizeAsync(attempt, registration, hostId, openUrl, timeout, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        // The client ID of a saved registration belongs to its account: another one is not taken in its place.
        if (registration is not null && grant.ClientId is { } returned && returned != registration.ClientId)
            throw new ChatGPTSignInException(ChatGPTSignInProblem.DifferentAccount);
        string clientId = registration?.ClientId ?? grant.ClientId ?? throw new ChatGPTSignInException(ChatGPTSignInProblem.InvalidResponse);

        TokenReply reply;
        try { reply = await RequestTokensAsync(ExchangeRequest(grant, clientId, attempt.Pkce.Verifier, callback), http, ct).ConfigureAwait(false); }
        catch (Exception ex)
        {
            var refusal = ex as ChatGPTTokenException;
            // Only a registration that is not to blame is worth a second try, and only one.
            if (registration is null && refusal?.Code != "invalid_client") onRegistered?.Invoke(new ChatGPTRegistration(clientId));
            else if (registration is { Subject: null } && refusal is not null) onRegistered?.Invoke(null);
            if (refusal is null) throw;
            throw new RefusedCode(refusal, registration is null ? new ChatGPTRegistration(clientId) : registration.Subject is null ? null : registration);
        }
        try { return await CheckedAsync(reply, clientId, attempt.Nonce, registration, http, onRegistered, ct).ConfigureAwait(false); }
        catch
        {
            // These tokens work, and nobody is going to use them. Also when the user stopped just now.
            await RevokeAsync(reply.RefreshToken ?? reply.AccessToken, clientId, http).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The sign-in that <paramref name="reply"/> stands for, once it is certain who signed in and that they share their plan.</summary>
    private static async Task<SignIn> CheckedAsync(
        TokenReply reply, string clientId, string nonce, ChatGPTRegistration? registration, HttpClient http,
        Action<ChatGPTRegistration?>? onRegistered, CancellationToken ct)
    {
        if (reply.IdToken is not { } idToken) throw new ChatGPTSignInException(ChatGPTSignInProblem.InvalidResponse);
        using var response = await http.GetAsync(SigningKeysUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        string keys = await LlmNetworking.ReadLimitedStringAsync(response.Content, LargestReply, ct).ConfigureAwait(false);
        var identity = VerifiedIdentity(idToken, clientId, nonce, ParseSigningKeys(keys));
        if (registration?.Subject is { } known && known != identity.Subject) throw new ChatGPTSignInException(ChatGPTSignInProblem.DifferentAccount);
        var account = new ChatGPTRegistration(clientId, identity.Subject, identity.Email);
        if (registration?.Subject is null) onRegistered?.Invoke(account);
        if (reply.Scopes?.Contains(PlanScope) != true) throw new ChatGPTSignInException(ChatGPTSignInProblem.PlanNotShared);
        if (reply.RefreshToken is not { } refreshToken) throw new ChatGPTSignInException(ChatGPTSignInProblem.InvalidResponse);
        return new SignIn(
            new ChatGPTCredential(clientId, identity.Subject, reply.AccessToken, refreshToken, DateTimeOffset.UtcNow + reply.ExpiresIn, reply.EarliestRefreshAt),
            account);
    }

    /// <summary>Asks OpenAI to end what <paramref name="token"/> allows. False when it did not confirm that.</summary>
    internal static async Task<bool> RevokeAsync(string token, string clientId, HttpClient http)
    {
        try
        {
            using var message = RevokeRequest(token, clientId).Message();
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            return (int)response.StatusCode == 200;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { return false; }
    }

    /// <summary>Shows the page and waits for the browser to come back.</summary>
    private static async Task<(Grant Grant, string Callback)> AuthorizeAsync(
        Attempt attempt, ChatGPTRegistration? registration, string hostId, Func<Uri, Task<bool>> openUrl, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var listener = new OAuthCallback<Grant>(target => ReadCallback(target, attempt.Pkce.State), isLocalhost: false);
            string callback = CallbackUrl(listener.Port);
            if (!await openUrl(AuthorizationUrl(callback, attempt, registration, hostId)).ConfigureAwait(false))
                throw new ChatGPTSignInException(ChatGPTSignInProblem.BrowserUnavailable);
            return (await listener.WaitForCodeAsync(timeout, ct).ConfigureAwait(false), callback);
        }
        catch (SignInException ex)
        {
            throw new ChatGPTSignInException(ex.Problem switch
            {
                SignInProblem.Denied => ChatGPTSignInProblem.Denied,
                SignInProblem.TimedOut => ChatGPTSignInProblem.TimedOut,
                _ => ChatGPTSignInProblem.ListenerFailed
            });
        }
    }
}
