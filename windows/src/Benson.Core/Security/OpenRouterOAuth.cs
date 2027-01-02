using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Benson.Core.Security;

public enum SignInProblem
{
    Denied,
    TimedOut,
    BrowserUnavailable,
    ListenerFailed,
    ExchangeFailed,
    InvalidResponse
}

/// <summary>Why a sign-in did not work, in words for the person who tried it.</summary>
public sealed class SignInException(SignInProblem problem, int status = 0) : Exception(problem switch
{
    SignInProblem.Denied => "Sign-in was cancelled in the browser.",
    SignInProblem.TimedOut => "Sign-in timed out. Try again.",
    SignInProblem.BrowserUnavailable => "Benson could not open your browser. Paste a key instead.",
    SignInProblem.ListenerFailed => "Benson could not start sign-in on this computer. Paste a key instead.",
    SignInProblem.ExchangeFailed when status == 403 => "OpenRouter did not accept the sign-in code. Try again.",
    SignInProblem.ExchangeFailed => $"OpenRouter could not finish sign-in (HTTP {status}). Try again, or paste a key.",
    _ => "OpenRouter sent an unexpected reply. Try again, or paste a key."
})
{
    public SignInProblem Problem { get; } = problem;
    public int Status { get; } = status;
}

/// <summary>
/// "Sign in with OpenRouter", the same as on the Mac: OAuth with PKCE, as documented at
/// openrouter.ai/docs/guides/overview/auth/oauth.
///
/// 1. Benson makes a random verifier, its S256 challenge and a random state, listens on a free port that only this computer
///    can reach, and opens openrouter.ai/auth in the browser with the challenge, the state and that address.
/// 2. Once the user approves, OpenRouter sends the browser to that address with a code and the same state.
/// 3. Benson trades the code and the verifier for an ordinary API key on the user's account, which is saved like a pasted one.
///    A code works once and is useless without the verifier, which goes nowhere else.
/// </summary>
public static class OpenRouterOAuth
{
    public const string AuthorizeUrl = "https://openrouter.ai/auth";
    public const string ExchangeUrl = "https://openrouter.ai/api/v1/auth/keys";
    public const string CallbackPath = "/callback";
    /// <summary>Prefills the label of the key that OpenRouter makes.</summary>
    public const string KeyLabel = "Benson";
    /// <summary>A code expires after 10 minutes, so waiting longer cannot work.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(10);

    /// <summary>Who is signed in to. Benson Pro is signed in to in the same way.</summary>
    /// <param name="Extra">What its page is told as well.</param>
    public sealed record Service(string Name, string AuthorizeUrl, string ExchangeUrl, IReadOnlyList<(string Name, string Value)> Extra)
    {
        public static readonly Service OpenRouter = new("OpenRouter", OpenRouterOAuth.AuthorizeUrl, OpenRouterOAuth.ExchangeUrl, [("key_label", KeyLabel)]);
    }

    public sealed record Pkce(string Verifier, string Challenge, string State);

    public static Pkce MakePkce()
    {
        string verifier = RandomText(32);
        return new Pkce(verifier, CodeChallenge(verifier), RandomText(16));
    }

    /// <summary>S256: base64url without padding of the SHA-256 of the verifier.</summary>
    public static string CodeChallenge(string verifier) => Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));

    internal static string RandomText(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    private static string Base64Url(byte[] data) => Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static Uri AuthorizationUrl(int port, Pkce pkce, Service? service = null)
    {
        service ??= Service.OpenRouter;
        (string Name, string Value)[] query =
        [
            ("callback_url", $"http://localhost:{port}{CallbackPath}"),
            ("code_challenge", pkce.Challenge),
            ("code_challenge_method", "S256"),
            ("state", pkce.State),
            .. service.Extra
        ];
        return new Uri($"{service.AuthorizeUrl}?{string.Join('&', query.Select(q => $"{q.Name}={Uri.EscapeDataString(q.Value)}"))}");
    }

    // ---------------- callback ----------------

    public enum CallbackKind
    {
        /// <summary>The code, from a callback with the right state.</summary>
        Code,
        /// <summary>The user turned the request down.</summary>
        Denied,
        /// <summary>The state is missing or wrong: not from this sign-in.</summary>
        Foreign,
        /// <summary>Something else the browser asked for, such as its icon for the page.</summary>
        NotFound
    }

    /// <summary>Reads a request target such as "/callback?code=...&amp;state=...".</summary>
    public static (CallbackKind Kind, string Code) ReadCallback(string target, string expectedState)
    {
        int mark = target.IndexOf('?');
        if ((mark < 0 ? target : target[..mark]) != CallbackPath) return (CallbackKind.NotFound, string.Empty);
        var query = (mark < 0 ? string.Empty : target[(mark + 1)..]).Split('&').Select(part => part.Split('=', 2)).Where(part => part.Length == 2).ToList();
        string? Value(string name) => query.FirstOrDefault(part => part[0] == name) is { } found ? Uri.UnescapeDataString(found[1]).Trim() : null;
        if (Value("code") is { Length: > 0 } code) return Value("state") == expectedState ? (CallbackKind.Code, code) : (CallbackKind.Foreign, string.Empty);
        return (Value("error") is not null ? CallbackKind.Denied : CallbackKind.NotFound, string.Empty);
    }

    /// <summary>The target of "GET /callback?code=x HTTP/1.1", once that line is complete.</summary>
    public static string? RequestTarget(ReadOnlySpan<byte> head)
    {
        int end = head.IndexOf("\r\n"u8);
        if (end < 0) return null;
        string[] parts = Encoding.UTF8.GetString(head[..end]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts is ["GET", ['/', ..], var version] && version.StartsWith("HTTP/1.", StringComparison.Ordinal) ? parts[1] : null;
    }

    /// <summary>The page in the browser stands on its own: nothing on it is loaded from anywhere.</summary>
    private const string PageStyle = ":root{--back:#fff;--ink:#0b0c0f;--soft:#5f6470;color-scheme:light dark}@media(prefers-color-scheme:dark){:root{--back:#111214;--ink:#f2f3f5;--soft:#a2a7b3}}body{margin:0;min-height:100vh;box-sizing:border-box;padding:24px;display:grid;place-content:center;justify-items:center;text-align:center;font:16px/1.5 -apple-system,system-ui,sans-serif;background:var(--back);color:var(--ink)}h1{font-size:28px;line-height:1.2;letter-spacing:-.02em;margin:22px 0 8px}p{margin:0;max-width:24em;color:var(--soft)}";
    private const string PageIcon = "<svg width='72' height='72' viewBox='0 0 26 26' aria-hidden='true'><clipPath id='c'><rect width='26' height='26' rx='6'/></clipPath><g clip-path='url(#c)'><rect width='26' height='26' fill='#0552D6'/><circle cx='8.6' cy='8.6' r='17.5' fill='#0F74F5'/><circle cx='8.6' cy='8.6' r='12' fill='#3A9BFF'/><circle cx='8.6' cy='8.6' r='7' fill='#7CC2FF'/><path d='M2.2 30V16.2C2.2 9 7 5 13 5s10.8 4 10.8 11.2V30Z' fill='#fff'/><rect x='7.6' y='11' width='3.2' height='7.2' rx='1.6' fill='#0A2A6B'/><rect x='15.2' y='11' width='3.2' height='7.2' rx='1.6' fill='#0A2A6B'/></g></svg>";

    internal static byte[] Page(CallbackKind kind)
    {
        var (status, title, text) = kind switch
        {
            CallbackKind.Code => ("200 OK", "Signed in", "Benson is finishing sign-in. You can close this tab and go back to Benson."),
            CallbackKind.Denied => ("200 OK", "Sign-in cancelled", "Sign-in was cancelled. You can close this tab."),
            CallbackKind.Foreign => ("400 Bad Request", "Not this sign-in", "This link is not from the sign-in Benson started. Start again from Benson."),
            _ => ("404 Not Found", "Not found", "Nothing here.")
        };
        byte[] body = Encoding.UTF8.GetBytes(
            $"<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>{title}</title>" +
            $"<style>{PageStyle}</style></head><body>{PageIcon}<h1>{title}</h1><p>{text}</p></body></html>");
        string head = $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n" +
                      "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
        return [.. Encoding.ASCII.GetBytes(head), .. body];
    }

    // ---------------- exchange ----------------

    /// <summary>No cookies, and no redirect that could take the verifier elsewhere.</summary>
    public static HttpClient MakeExchangeClient() =>
        new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>The key for a code. It is never logged, and what an error says is reduced to its status.</summary>
    public static async Task<string> ExchangeAsync(string code, string verifier, HttpClient http, CancellationToken ct = default, Service? service = null)
    {
        string body = new JsonObject { ["code"] = code, ["code_verifier"] = verifier, ["code_challenge_method"] = "S256" }.ToJsonString();
        using var request = new HttpRequestMessage(HttpMethod.Post, (service ?? Service.OpenRouter).ExchangeUrl)
        {
            Content = new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json"))
        };
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        string reply = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ReadKey((int)response.StatusCode, reply);
    }

    public static string ReadKey(int status, string reply)
    {
        if (status is < 200 or >= 300) throw new SignInException(SignInProblem.ExchangeFailed, status);
        try
        {
            if (JsonNode.Parse(reply) is JsonObject root && root["key"] is JsonValue value && value.TryGetValue(out string? key) && key.Trim().Length > 0)
                return key.Trim();
        }
        catch (JsonException) { }
        throw new SignInException(SignInProblem.InvalidResponse);
    }

    // ---------------- the whole way ----------------

    /// <summary>Runs the sign-in and returns the new key.</summary>
    /// <param name="openUrl">Shows the page in the default browser, and returns false when it could not.</param>
    public static async Task<string> SignInAsync(HttpClient http, Func<Uri, Task<bool>> openUrl, TimeSpan? timeout = null, CancellationToken ct = default, Service? service = null)
    {
        var pkce = MakePkce();
        using var callback = new OAuthCallback<string>(target => ReadCallback(target, pkce.State));
        if (!await openUrl(AuthorizationUrl(callback.Port, pkce, service)).ConfigureAwait(false)) throw new SignInException(SignInProblem.BrowserUnavailable);
        string code = await callback.WaitForCodeAsync(timeout ?? LongestWait, ct).ConfigureAwait(false);
        return await ExchangeAsync(code, pkce.Verifier, http, ct, service).ConfigureAwait(false);
    }
}

/// <summary>
/// Answers the browser that comes back from OpenRouter or ChatGPT, on a port that only this computer can reach. It takes the
/// first callback with the right state, ignores everything else (a page that guessed the port), and stops when the sign-in ends.
/// </summary>
internal sealed class OAuthCallback<TGrant> : IDisposable
{
    private const int LongestHead = 16 * 1024;
    private readonly Func<string, (OpenRouterOAuth.CallbackKind Kind, TGrant? Grant)> _read;
    private readonly List<TcpListener> _listeners;
    private readonly TaskCompletionSource<TGrant> _code = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stop = new();

    /// <param name="read">What a request target is, and the code in it.</param>
    /// <param name="isLocalhost">The page comes back to "localhost". Otherwise to 127.0.0.1, and nothing else can be sent the code.</param>
    public OAuthCallback(Func<string, (OpenRouterOAuth.CallbackKind Kind, TGrant? Grant)> read, bool isLocalhost = true)
    {
        _read = read;
        try { _listeners = isLocalhost ? Listen() : [Start(IPAddress.Loopback, 0)]; }
        catch (SocketException) { throw new SignInException(SignInProblem.ListenerFailed); }
        foreach (var listener in _listeners) _ = AcceptAsync(listener, _stop.Token);
    }

    public int Port => PortOf(_listeners[0]);

    private static int PortOf(TcpListener listener) => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>
    /// "localhost" is 127.0.0.1 and ::1, and a browser may try either one. Benson holds the port on both, so no other program
    /// can be sent the code.
    /// </summary>
    private static List<TcpListener> Listen()
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            var listener = Start(IPAddress.Loopback, 0);
            if (!Socket.OSSupportsIPv6) return [listener];
            try { return [listener, Start(IPAddress.IPv6Loopback, PortOf(listener))]; }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied) { listener.Stop(); }
            // This computer has no ::1.
            catch (SocketException) { return [listener]; }
        }
        throw new SignInException(SignInProblem.ListenerFailed);
    }

    private static TcpListener Start(IPAddress address, int port)
    {
        var listener = new TcpListener(address, port);
        // Without it another program could take the same port on Windows.
        if (OperatingSystem.IsWindows()) listener.ExclusiveAddressUse = true;
        listener.Start();
        return listener;
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { _ = AnswerAsync(await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false), ct); }
            catch (SocketException) { await Task.Delay(50, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException) { return; }
        }
    }

    private async Task AnswerAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var stream = client.GetStream();
            var head = new byte[LongestHead];
            int length = 0;
            while (head.AsSpan(0, length).IndexOf("\r\n\r\n"u8) < 0)
            {
                int read = length == head.Length ? 0 : await stream.ReadAsync(head.AsMemory(length), limit.Token).ConfigureAwait(false);
                if (read == 0) return;
                length += read;
            }
            if (OpenRouterOAuth.RequestTarget(head.AsSpan(0, length)) is not { } target) return;
            var (kind, grant) = _read(target);
            try
            {
                // First the page: the sign-in ends this listener.
                await stream.WriteAsync(OpenRouterOAuth.Page(kind), limit.Token).ConfigureAwait(false);
                client.Client.Shutdown(SocketShutdown.Send);
            }
            finally
            {
                if (kind == OpenRouterOAuth.CallbackKind.Code && grant is not null) _code.TrySetResult(grant);
                else if (kind == OpenRouterOAuth.CallbackKind.Denied) _code.TrySetException(new SignInException(SignInProblem.Denied));
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    public async Task<TGrant> WaitForCodeAsync(TimeSpan timeout, CancellationToken ct)
    {
        try { return await _code.Task.WaitAsync(timeout, ct).ConfigureAwait(false); }
        catch (TimeoutException) { throw new SignInException(SignInProblem.TimedOut); }
    }

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var listener in _listeners) listener.Stop();
        _stop.Dispose();
    }
}
