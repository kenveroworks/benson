using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using Benson.Core.Networking;
using Benson.Core.Security;

namespace Benson.Core.Live;

/// <summary>The connection to a live model.</summary>
public interface ILiveLine
{
    void Send(string message);
    void Close();
}

/// <summary>Why it is over, when Benson has not closed it.</summary>
/// <param name="Words">For the user.</param>
/// <param name="MayGoOn">The talk was going on when the other end closed it, so it can go on over a new connection.</param>
public sealed record LiveEnd(string Words, bool MayGoOn = false);

/// <summary>
/// OpenRouter's realtime connection, or the one of Benson Pro, which speaks the same way: the key decides. It is in testing
/// there, so what is not understood is left alone and a refusal is said plainly. The key goes in a header, and neither it nor
/// what is said gets into the log.
/// </summary>
public sealed class OpenRouterLine : ILiveLine
{
    private const int Open = 101;
    private const int LargestMessage = 8 << 20;
    private static readonly TimeSpan LongestConnecting = TimeSpan.FromSeconds(20), LongestGoodbye = TimeSpan.FromSeconds(2);

    /// <summary>The server of Benson Pro knows which model it is.</summary>
    public static Uri Address(LiveModel model, string key = "") => BensonPro.IsKey(key) ? new($"ws{BensonPro.Where.Api["http".Length..]}/live") : new("wss://openrouter.ai/api/alpha/realtime?model=" + model.Id().Replace("/", "%2F", StringComparison.Ordinal)
        + (model.OnlyAt() is { } company ? $"&provider=%7B%22only%22%3A%5B%22{company}%22%5D%7D" : string.Empty));

    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _over = new();
    private readonly Channel<string> _toSend = Channel.CreateUnbounded<string>(new() { SingleReader = true });
    private readonly Action<LiveEvent> _hears;
    private readonly Action<LiveEnd> _ended;
    private readonly bool _isPro;
    private int _isOver;

    public OpenRouterLine(LiveModel model, string key, Action<LiveEvent> hears, Action<LiveEnd> ended) : this(Address(model, key), key, hears, ended) { }

    internal OpenRouterLine(Uri address, string key, Action<LiveEvent> hears, Action<LiveEnd> ended)
    {
        (_hears, _ended, _isPro) = (hears, ended, BensonPro.IsKey(key));
        _ = Task.Run(() => RunAsync(address, key));
    }

    public void Send(string message) => _toSend.Writer.TryWrite(message);

    public void Close()
    {
        if (Interlocked.Exchange(ref _isOver, 1) == 0) _ = Task.Run(SayGoodbyeAsync);
    }

    private async Task RunAsync(Uri address, string key)
    {
        int status = 0;
        try
        {
            _socket.Options.CollectHttpResponseDetails = true;
            _socket.Options.SetRequestHeader("Authorization", $"Bearer {key}");
            _socket.Options.SetRequestHeader("HTTP-Referer", OpenRouterCatalog.AppReferer);
            _socket.Options.SetRequestHeader("X-Title", OpenRouterCatalog.AppTitle);
            using (var connecting = CancellationTokenSource.CreateLinkedTokenSource(_over.Token))
            {
                connecting.CancelAfter(LongestConnecting);
                await _socket.ConnectAsync(address, connecting.Token).ConfigureAwait(false);
            }
            status = Open;
            var sending = SendAllAsync();
            await ListenAsync().ConfigureAwait(false);
        }
        // Why is told by the status. What the exception says could hold what was sent.
        catch (Exception) { if (status == 0) status = Answered(); }
        IsLost(status);
    }

    /// <summary>How a connection that did not open was answered. 0: nobody answered.</summary>
    private int Answered()
    {
        try { return (int)_socket.HttpStatusCode is var status and not Open ? status : 0; }
        catch (ObjectDisposedException) { return 0; }
    }

    private async Task ListenAsync()
    {
        var piece = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var came = await _socket.ReceiveAsync(piece.AsMemory(), _over.Token).ConfigureAwait(false);
            if (came.MessageType == WebSocketMessageType.Close) return;
            if (message.Length + came.Count > LargestMessage) return;
            message.Write(piece, 0, came.Count);
            if (!came.EndOfMessage) continue;
            string text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            message.SetLength(0);
            if (Volatile.Read(ref _isOver) == 0 && LiveEvent.Read(text) is { } heard) _hears(heard);
        }
    }

    /// <summary>One message after the other, which is all that the socket can take.</summary>
    private async Task SendAllAsync()
    {
        try
        {
            await foreach (string message in _toSend.Reader.ReadAllAsync(_over.Token).ConfigureAwait(false))
                await _socket.SendAsync(Encoding.UTF8.GetBytes(message).AsMemory(), WebSocketMessageType.Text, endOfMessage: true, _over.Token).ConfigureAwait(false);
        }
        catch (Exception) { IsLost(Open); }
    }

    private void IsLost(int status)
    {
        if (Interlocked.Exchange(ref _isOver, 1) != 0) return;
        string reason = string.Empty;
        try { reason = _socket.CloseStatusDescription ?? (_socket.HttpResponseHeaders?.TryGetValue(BensonPro.WhyHeader, out var why) == true ? why.FirstOrDefault() : null) ?? string.Empty; }
        catch (ObjectDisposedException) { }
        _ended(_isPro ? EndInPro(status, reason) : new LiveEnd(Words(status, reason), MayGoOn: status == Open));
        Drop();
    }

    private async Task SayGoodbyeAsync()
    {
        try
        {
            using var limit = new CancellationTokenSource(LongestGoodbye);
            if (_socket.State == WebSocketState.Open) await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token).ConfigureAwait(false);
        }
        catch (Exception) { }
        Drop();
    }

    private void Drop()
    {
        _toSend.Writer.TryComplete();
        _over.Cancel();
        _socket.Dispose();
    }

    /// <summary>Our own server says in one word why it is over. When the month's time is used up, a new connection would be no help.</summary>
    internal static LiveEnd EndInPro(int status, string reason)
    {
        if (BensonPro.ProblemIn(reason) is { } problem) return new(BensonPro.Text(problem));
        if (status == Open && reason.Contains("budget", StringComparison.Ordinal)) return new("This talk was ended early. Say \u201Clive mode\u201D to go on.", MayGoOn: true);
        return status is Open or 0 ? new(Words(status, reason), MayGoOn: status == Open) : new("Live is busy right now. Try again in a minute.");
    }

    /// <param name="status">How the connection was answered. 101 means it was open.</param>
    public static string Words(int status, string reason) => status switch
    {
        401 => "OpenRouter turned your key down. You can put in a new one in Settings, under Model.",
        402 => "Your OpenRouter credit is used up, so Live can\u2019t start.",
        403 => "OpenRouter doesn\u2019t let your key use Live yet. It\u2019s still being tested there.",
        404 => "OpenRouter doesn\u2019t offer this live model right now. You can pick the other one in Settings, under Live.",
        429 => "OpenRouter is busy. Try Live again in a minute.",
        Open when reason.Contains("max_session", StringComparison.Ordinal) => "A live talk ends after 30 minutes. Say \u201Clive mode\u201D to go on.",
        Open when reason.Contains("budget", StringComparison.Ordinal) => "OpenRouter ended this talk early. Say \u201Clive mode\u201D to go on.",
        Open => "The connection to Live was lost.",
        _ => "I couldn\u2019t reach Live. Check your internet connection and try again."
    };
}
