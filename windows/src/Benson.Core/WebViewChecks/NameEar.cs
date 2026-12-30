using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Benson.Core.WebViewChecks;

/// <summary>
/// Hears which names are asked for, on a computer that asks this one for every address. It says of each that there is no such
/// computer. Only for a computer that is there for tests: nothing on it finds the internet meanwhile.
/// </summary>
public sealed class NameEar : IDisposable
{
    public const string HowTo = "Names can only be heard on a computer that asks Benson for them. On one that is only for tests: sudo sysctl net.ipv4.ip_unprivileged_port_start=53, and \"nameserver 127.0.0.1\" as the only line of /etc/resolv.conf.";

    private readonly UdpClient _listener;
    private readonly StringBuilder _heard = new();

    private NameEar(UdpClient listener)
    {
        _listener = listener;
        _ = HearAsync();
    }

    /// <summary>Null when it may not listen there.</summary>
    public static NameEar? Start(int port = 53)
    {
        try { return new NameEar(new UdpClient(new IPEndPoint(IPAddress.Loopback, port))); }
        catch (SocketException) { return null; }
    }

    internal int Port => ((IPEndPoint)_listener.Client.LocalEndPoint!).Port;

    /// <summary>All names since the last time, one on each line.</summary>
    public string Take()
    {
        lock (_heard)
        {
            string all = _heard.ToString();
            _heard.Clear();
            return all;
        }
    }

    private async Task HearAsync()
    {
        while (true)
        {
            try
            {
                var asked = await _listener.ReceiveAsync().ConfigureAwait(false);
                if (NameIn(asked.Buffer) is not { } name) continue;
                lock (_heard) _heard.AppendLine(name);
                // The same question back, as an answer: no such name.
                byte[] answer = asked.Buffer;
                (answer[2], answer[3]) = (0x81, 0x83);
                await _listener.SendAsync(answer, asked.RemoteEndPoint).ConfigureAwait(false);
            }
            catch (SocketException) { }
            catch (ObjectDisposedException) { return; }
        }
    }

    /// <summary>After twelve bytes the name stands there in parts, each with its length in front.</summary>
    internal static string? NameIn(byte[] question)
    {
        var parts = new List<string>();
        int at = 12;
        while (at < question.Length && question[at] is > 0 and < 64 and var length)
        {
            if (at + 1 + length > question.Length) return null;
            parts.Add(Encoding.ASCII.GetString(question, at + 1, length));
            at += length + 1;
        }
        return parts.Count > 0 ? string.Join('.', parts) : null;
    }

    public void Dispose() => _listener.Dispose();
}
