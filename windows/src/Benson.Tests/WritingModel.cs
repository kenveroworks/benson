using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Benson.Tests;

/// <summary>A model on this computer that writes its answers piece by piece, as a real one does, and keeps what it was asked.</summary>
internal sealed class WritingModel : IDisposable
{
    /// <param name="AfterMs">How long the model takes until it writes this.</param>
    /// <param name="Text">A part of the plan. Null: the connection breaks here.</param>
    /// <param name="IsCut">The answer ends after this, because it is longer than one may be.</param>
    internal readonly record struct Piece(int AfterMs, string? Text, bool IsCut = false);

    private readonly HttpListener _listener;
    private readonly Func<int, Piece[]> _answer;
    private readonly ConcurrentDictionary<int, string> _asked = new();
    private readonly CancellationTokenSource _closed = new();
    private int _requests;

    /// <param name="answer">The answer to the first request, the second, and so on.</param>
    public WritingModel(Func<int, Piece[]> answer)
    {
        _answer = answer;
        (_listener, BaseUrl) = Open();
        _ = Task.Run(ListenAsync);
    }

    /// <summary>
    /// A server on a port of this computer that nobody uses. The test runs share the ports: another one can take the port
    /// between finding it and opening it, and then the next one is tried.
    /// </summary>
    internal static (HttpListener Server, string BaseUrl) Open()
    {
        for (int attempt = 1; ; attempt++)
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            var server = new HttpListener();
            server.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                server.Start();
                return (server, $"http://127.0.0.1:{port}/v1");
            }
            catch (HttpListenerException) when (attempt < 20) { }
        }
    }

    public string BaseUrl { get; }
    public int Requests => Volatile.Read(ref _requests);
    /// <summary>When the last piece of each answer was written.</summary>
    public ConcurrentDictionary<int, long> WrittenAt { get; } = new();
    public ConcurrentDictionary<int, long> AskedAt { get; } = new();

    /// <summary>What the model was told last in that request, the first one being 1.</summary>
    public string Asked(int request) => Messages(request) is { Count: > 0 } all ? all[^1].Text : string.Empty;

    /// <summary>What it was told to be, before anything else.</summary>
    public string System(int request) => _asked.TryGetValue(request, out string? body)
        ? string.Join('\n', JsonNode.Parse(body)!["messages"]!.AsArray().Where(m => (string)m!["role"]! == "system").Select(m => m!["content"]!.ToString())) : string.Empty;

    /// <summary>The actions it was offered in that request.</summary>
    public string[] Offered(int request) => _asked.TryGetValue(request, out string? body)
        ? [.. JsonNode.Parse(body)!["tools"]![0]!["function"]!["parameters"]!["properties"]!["actions"]!["items"]!["properties"]!["op"]!["enum"]!.AsArray().Select(static o => (string)o!)] : [];

    /// <summary>The whole request, with the actions that are offered.</summary>
    public string Whole(int request) => _asked.GetValueOrDefault(request) ?? string.Empty;

    /// <summary>How many pictures were in the newest message of that request.</summary>
    public int Pictures(int request) => _asked.TryGetValue(request, out string? body) && JsonNode.Parse(body)!["messages"]!.AsArray()[^1]!["content"] is JsonArray parts
        ? parts.Count(p => (string?)p!["type"] == "image_url") : 0;

    /// <summary>The model that was asked.</summary>
    public string Model(int request) => _asked.TryGetValue(request, out string? body) ? (string)JsonNode.Parse(body)!["model"]! : string.Empty;

    /// <summary>How long the answer to that request may be.</summary>
    public int Room(int request) => _asked.TryGetValue(request, out string? body) ? (int)JsonNode.Parse(body)!["max_tokens"]! : 0;

    /// <summary>Everything the model was told in that request, without the system prompt.</summary>
    public List<(string Role, string Text)> Messages(int request)
    {
        if (!_asked.TryGetValue(request, out string? body)) return [];
        return [.. JsonNode.Parse(body)!["messages"]!.AsArray()
            .Where(m => (string)m!["role"]! != "system")
            .Select(m => ((string)m!["role"]!, m["content"] is JsonArray parts
                ? string.Join("\n", parts.Where(p => (string?)p!["type"] == "text").Select(p => (string)p!["text"]!))
                : (string?)m["content"] ?? string.Empty))];
    }

    private async Task ListenAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext call;
            try { call = await _listener.GetContextAsync(); }
            catch { return; }
            _ = Task.Run(() => AnswerAsync(call));
        }
    }

    private async Task AnswerAsync(HttpListenerContext call)
    {
        try
        {
            using var reader = new StreamReader(call.Request.InputStream, Encoding.UTF8);
            string body = await reader.ReadToEndAsync();
            int n = Interlocked.Increment(ref _requests);
            AskedAt[n] = Environment.TickCount64;
            _asked[n] = body;
            call.Response.ContentType = "text/event-stream";
            call.Response.SendChunked = true;
            string end = "tool_calls";
            foreach (var piece in _answer(n))
            {
                if (piece.AfterMs > 0) await Task.Delay(piece.AfterMs, _closed.Token);
                if (piece.Text is null)
                {
                    call.Response.Abort();
                    return;
                }
                WrittenAt[n] = Environment.TickCount64;
                await Send(call, new JsonObject
                {
                    ["tool_calls"] = new JsonArray(new JsonObject
                    {
                        ["index"] = 0,
                        ["id"] = $"call_{n}",
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = "execute_batch", ["arguments"] = piece.Text }
                    })
                }, null);
                if (!piece.IsCut) continue;
                end = "length";
                break;
            }
            await Send(call, [], end);
            await call.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("data: [DONE]\n\n"));
            call.Response.Close();
        }
        catch
        {
            // Benson did not want this answer any more.
            try { call.Response.Abort(); } catch { }
        }
    }

    private static async Task Send(HttpListenerContext call, JsonObject delta, string? finish)
    {
        var chunk = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish }) };
        await call.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes($"data: {chunk.ToJsonString()}\n\n"));
        await call.Response.OutputStream.FlushAsync();
    }

    public void Dispose()
    {
        _closed.Cancel();
        try { _listener.Stop(); } catch { }
        _listener.Close();
    }
}
