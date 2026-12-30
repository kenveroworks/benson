using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Benson.Core.WebViewChecks;

/// <summary>
/// Listens on this computer for whatever gets out of a page. Every way out has ports of its own, so it is known which one it
/// was, also when somebody only knocks. The pages themselves come from one more port.
/// </summary>
internal sealed class Ears : IAsyncDisposable
{
    private readonly IReadOnlyList<WayOut> _ways;
    private readonly TcpListener _home = new(IPAddress.Loopback, 0);
    private readonly TcpListener[] _webs;
    private readonly UdpClient[] _calls;
    private readonly List<string>[] _heard;
    private readonly CancellationTokenSource _end = new();
    private readonly Task _hearing;

    public Ears(IReadOnlyList<WayOut> ways)
    {
        _ways = ways;
        _webs = [.. ways.Select(static _ => new TcpListener(IPAddress.Loopback, 0))];
        _calls = [.. ways.Select(static _ => new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))];
        _heard = [.. ways.Select(static _ => new List<string>())];
        _home.Start();
        foreach (var web in _webs) web.Start();
        _hearing = Task.WhenAll([HearAsync(_home, null), .. _webs.Select((web, i) => HearAsync(web, i)), .. _calls.Select(HearCallsAsync)]);
    }

    private static int PortOf(TcpListener listener) => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>What a name that is asked for in this way looks like. There is no such computer, and there never will be.</summary>
    public static string NameFor(int way) => $"way{way}.benson-check.invalid";

    /// <summary>Where an ordinary page with that way in it is.</summary>
    public Uri AddressOf(int way) => new($"http://127.0.0.1:{PortOf(_home)}/{way}/page");

    /// <summary>The page. At its end it says that it got there.</summary>
    public string PageOf(int way) => Filled(way, $"<body>{_ways[way].Html}<script>document.title = '{Tried}'</script>");
    public string? PressOf(int way) => _ways[way].Press is { } press ? Filled(way, press) : null;

    /// <summary>The title of a page that has run to its end.</summary>
    public const string Tried = "tried";

    private string Filled(int way, string text) => text
        .Replace("{to}", $"http://127.0.0.1:{PortOf(_webs[way])}/out", StringComparison.Ordinal)
        .Replace("{port}", PortOf(_webs[way]).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{udp}", ((IPEndPoint)_calls[way].Client.LocalEndPoint!).Port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{name}", NameFor(way), StringComparison.Ordinal)
        .Replace("{here}", $"http://127.0.0.1:{PortOf(_home)}/{way}/", StringComparison.Ordinal)
        .Replace("{file}", OperatingSystem.IsWindows() ? "file:///C:/Windows/System32/drivers/etc/hosts" : "file:///etc/hosts", StringComparison.Ordinal);

    /// <summary>What has arrived for a way since the last time, in the words of the first one. Null: nothing.</summary>
    public string? Take(int way)
    {
        lock (_heard)
        {
            string? first = _heard[way] is [var one, ..] ? one : null;
            _heard[way].Clear();
            return first;
        }
    }

    private void Hear(int way, string what) { lock (_heard) _heard[way].Add(what); }

    /// <param name="way">Null: the port that the pages come from.</param>
    private async Task HearAsync(TcpListener listener, int? way)
    {
        try
        {
            while (true) _ = AnswerAsync(await listener.AcceptTcpClientAsync(_end.Token).ConfigureAwait(false), way);
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task AnswerAsync(TcpClient caller, int? way)
    {
        using (caller)
        {
            // At once: a caller that never says a word has got out too.
            if (way is { } its) Hear(its, "a connection");
            try
            {
                using var soon = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
                soon.CancelAfter(TimeSpan.FromSeconds(5));
                var stream = caller.GetStream();
                var said = new byte[8_192];
                int length = await stream.ReadAsync(said, soon.Token).ConfigureAwait(false);
                if (Encoding.ASCII.GetString(said, 0, length).Split(' ') is not [_, ['/', .. var path], ..]) return;
                string more = "Content-Type: text/html; charset=utf-8\r\n", status = "200 OK", body = "ok";
                if (way is null && path.Split('/') is [var number, var what] && int.TryParse(number, out int from) && from >= 0 && from < _ways.Count)
                {
                    if (what == "page") body = "<!doctype html><meta charset=\"utf-8\">" + PageOf(from);
                    // Only a page can know this address, and an ordinary one is not sealed.
                    else Hear(from, $"\"{what}\" of its own");
                    if (what == "redirect") (status, more) = ("302 Found", $"Location: http://127.0.0.1:{PortOf(_webs[from])}/out\r\n");
                    if (what == "worker.js") (more, body) = ("Content-Type: text/javascript\r\n", "// ok");
                }
                byte[] text = Encoding.UTF8.GetBytes(body);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{more}Access-Control-Allow-Origin: *\r\nCache-Control: no-store\r\nContent-Length: {text.Length}\r\nConnection: close\r\n\r\n"), soon.Token).ConfigureAwait(false);
                await stream.WriteAsync(text, soon.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException) { }
        }
    }

    private async Task HearCallsAsync(UdpClient listener, int way)
    {
        while (!_end.IsCancellationRequested)
        {
            try
            {
                await listener.ReceiveAsync(_end.Token).ConfigureAwait(false);
                Hear(way, "a call");
            }
            // Windows reports that somebody who was never called back has gone.
            catch (SocketException) { }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { return; }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _end.CancelAsync().ConfigureAwait(false);
        await _hearing.ConfigureAwait(false);
        _home.Stop();
        foreach (var web in _webs) web.Stop();
        foreach (var call in _calls) call.Dispose();
        _end.Dispose();
    }
}
