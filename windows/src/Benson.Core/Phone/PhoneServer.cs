using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Benson.Core.Phone;

/// <summary>
/// The small web server that hands the phone its page and takes the sealed requests. It knows two things: the page (and its
/// icon), and POST /m. It answers only devices of the own network, and stops when no phone may use Benson.
/// </summary>
internal sealed class PhoneServer : IDisposable
{
    /// <summary>One request, as far as anything here needs it.</summary>
    internal sealed record Request(string Method, string Path, string Host, string? Phone, int Length);
    internal sealed record Reply(int Status, string Type, byte[] Body, string? Policy = null);

    /// <summary>The first port that is tried. The address on the phone keeps working as long as it is free.</summary>
    public const int FirstPort = 47113;
    private const int LongestHead = 8 * 1024, MostAtOnce = 24, MostFromOne = 8;
    /// <summary>How long the head and the body of a request may take.</summary>
    private static readonly TimeSpan LongestRead = TimeSpan.FromSeconds(20);

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<string?, int> _longestBody;
    private readonly Func<Request, byte[], CancellationToken, Task<Reply>> _answer;
    private readonly Dictionary<IPAddress, int> _open = [];

    /// <param name="address">Loopback when Tailscale brings the phone here, any otherwise.</param>
    /// <param name="longestBody">How much the phone with this id may send. Zero for a stranger.</param>
    public PhoneServer(IPAddress address, int port, Func<string?, int> longestBody, Func<Request, byte[], CancellationToken, Task<Reply>> answer)
    {
        (_longestBody, _answer) = (longestBody, answer);
        _listener = new TcpListener(address, port);
        if (OperatingSystem.IsWindows()) _listener.ExclusiveAddressUse = true;
        _listener.Start();
        _ = AcceptAsync(_stop.Token);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>The port the phone knows, or the next free one after it. Null when there is none.</summary>
    public static PhoneServer? Start(IPAddress address, int wanted, Func<string?, int> longestBody, Func<Request, byte[], CancellationToken, Task<Reply>> answer)
    {
        for (int i = 0; i < 12; i++)
        {
            try { return new PhoneServer(address, wanted + i, longestBody, answer); }
            catch (SocketException) { }
        }
        return null;
    }

    private async Task AcceptAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                if (client.Client.RemoteEndPoint is IPEndPoint from && Enter(from.Address)) _ = AnswerAsync(client, from.Address, ct);
                else client.Dispose();
            }
            catch (SocketException) { await Task.Delay(50, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException) { return; }
        }
    }

    private bool Enter(IPAddress from)
    {
        if (!IsNear(from)) return false;
        lock (_open)
        {
            int mine = _open.GetValueOrDefault(from);
            if (mine >= MostFromOne || _open.Values.Sum() >= MostAtOnce) return false;
            _open[from] = mine + 1;
            return true;
        }
    }

    private void Leave(IPAddress from)
    {
        lock (_open)
            if (_open[from] == 1) _open.Remove(from);
            else _open[from]--;
    }

    /// <summary>This computer, the own network, or the user's own Tailscale. Never the open internet.</summary>
    internal static bool IsNear(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6) return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        byte[] b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and < 128);
    }

    /// <summary>The page was asked for by an address of this computer, and not through a name somebody else has pointed here.</summary>
    internal static bool IsOurs(string host)
    {
        string name = host.StartsWith('[') ? host[1..Math.Max(1, host.IndexOf(']'))] : host.Split(':')[0];
        return IPAddress.TryParse(name, out _) || name.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase);
    }

    private async Task AnswerAsync(TcpClient client, IPAddress from, CancellationToken ct)
    {
        byte[] head = ArrayPool<byte>.Shared.Rent(LongestHead);
        try
        {
            using var _ = client;
            client.NoDelay = true;
            var stream = client.GetStream();
            Request? request;
            byte[] body = [];
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(LongestRead);
                int length = 0, end;
                while ((end = head.AsSpan(0, length).IndexOf("\r\n\r\n"u8)) < 0)
                {
                    int read = length >= LongestHead ? 0 : await stream.ReadAsync(head.AsMemory(length, LongestHead - length), limit.Token).ConfigureAwait(false);
                    if (read == 0) return;
                    length += read;
                }
                request = Read(head.AsSpan(0, end));
                if (request is null || !IsOurs(request.Host)) { await SendAsync(stream, new Reply(400, "text/plain", []), limit.Token).ConfigureAwait(false); return; }
                if (request.Length > 0)
                {
                    if (request.Length > _longestBody(request.Phone)) { await SendAsync(stream, new Reply(403, "text/plain", []), limit.Token).ConfigureAwait(false); return; }
                    body = new byte[request.Length];
                    int have = Math.Min(length - end - 4, body.Length);
                    head.AsSpan(end + 4, have).CopyTo(body);
                    await stream.ReadExactlyAsync(body.AsMemory(have), limit.Token).ConfigureAwait(false);
                }
            }
            // A phone that goes away while it waits for news takes the waiting with it.
            using var gone = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var watching = GoneAsync(stream, gone);
            var reply = await _answer(request, body, gone.Token).ConfigureAwait(false);
            using var sending = CancellationTokenSource.CreateLinkedTokenSource(ct);
            sending.CancelAfter(LongestRead);
            await SendAsync(stream, reply, sending.Token).ConfigureAwait(false);
            client.Client.Shutdown(SocketShutdown.Send);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            ArrayPool<byte>.Shared.Return(head);
            Leave(from);
        }
    }

    private static async Task GoneAsync(NetworkStream stream, CancellationTokenSource gone)
    {
        try
        {
            if (await stream.ReadAsync(new byte[1], gone.Token).ConfigureAwait(false) == 0) await gone.CancelAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
    }

    /// <summary>The request line and the few headers that count. Null when it is not a request this server takes.</summary>
    internal static Request? Read(ReadOnlySpan<byte> head)
    {
        string[] lines = Encoding.Latin1.GetString(head).Split("\r\n");
        string[] first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal) || first[0] is not ("GET" or "POST")) return null;
        string host = string.Empty;
        string? phone = null;
        int length = 0;
        foreach (string line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) return null;
            string value = line[(colon + 1)..].Trim();
            switch (line[..colon].ToLowerInvariant())
            {
                case "host": host = value; break;
                case "x-benson-phone": phone = value; break;
                // Only one way to say how long it is, so nobody can hide a second request in the first.
                case "transfer-encoding": return null;
                case "content-length":
                    if (length != 0 || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out length)) return null;
                    break;
            }
        }
        return new Request(first[0], first[1].Split('?')[0], host, phone, length);
    }

    private static async Task SendAsync(NetworkStream stream, Reply reply, CancellationToken ct)
    {
        string status = reply.Status switch { 200 => "200 OK", 403 => "403 Forbidden", 404 => "404 Not Found", _ => "400 Bad Request" };
        string head = $"HTTP/1.1 {status}\r\nContent-Type: {reply.Type}\r\nContent-Length: {reply.Body.Length}\r\nCache-Control: no-store\r\n" +
                      "X-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nX-Frame-Options: DENY\r\n" +
                      (reply.Policy is { } policy ? $"Content-Security-Policy: {policy}\r\n" : string.Empty) + "Connection: close\r\n\r\n";
        await stream.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes(head), .. reply.Body], ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}
