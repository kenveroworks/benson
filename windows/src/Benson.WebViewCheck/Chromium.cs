using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Benson.Core.WebViewChecks;

namespace Benson.WebViewCheck;

/// <summary>
/// A browser of its own, without a window and with a new empty profile, driven by the protocol of its developer tools. Only
/// this one is ever stopped, and its profile is deleted at the end.
/// </summary>
internal sealed class Chromium : IAsyncDisposable
{
    private readonly string _folder;
    private readonly Process _process;
    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonObject>> _open = new();
    private readonly ConcurrentDictionary<string, Action<string, JsonObject>> _listeners = new();
    private Task _reading = Task.CompletedTask;
    private int _last;

    private Chromium(string folder, Process process) => (_folder, _process) = (folder, process);

    private string Log => Path.Combine(_folder, "net-log.json");

    public static async Task<Chromium> StartAsync(string program, IEnumerable<string> switches)
    {
        string folder = Directory.CreateTempSubdirectory("benson-web-check-").FullName, profile = Path.Combine(folder, "profile");
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (string one in (string[])["--headless=new", "--remote-debugging-port=0", $"--user-data-dir={profile}", "--no-first-run", "--no-default-browser-check", "--use-mock-keychain",
                     "--password-store=basic", NetLog.SwitchFor(Path.Combine(folder, "net-log.json")), NetLog.Everything, .. switches, "about:blank"]) start.ArgumentList.Add(one);
        var process = Process.Start(start) ?? throw new IOException("the browser did not start");
        process.OutputDataReceived += static (_, _) => { };
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var browser = new Chromium(folder, process);
        try
        {
            await browser.ConnectAsync(Path.Combine(profile, "DevToolsActivePort"));
            return browser;
        }
        catch
        {
            await browser.DisposeAsync();
            throw;
        }
    }

    /// <summary>The browser writes down where it listens: the port, and below it the path.</summary>
    private async Task ConnectAsync(string file)
    {
        for (int i = 0; i < 300; i++)
        {
            if (_process.HasExited) throw new IOException($"the browser ended at once, with {_process.ExitCode}");
            string[] lines = [];
            try { if (File.Exists(file)) lines = await File.ReadAllLinesAsync(file); }
            catch (IOException) { }
            if (lines is [var port, ['/', ..] path, ..])
            {
                await _socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}{path}"), CancellationToken.None);
                _reading = Task.Run(ReadAsync);
                return;
            }
            await Task.Delay(100);
        }
        throw new IOException("the browser did not say where it listens");
    }

    private async Task ReadAsync()
    {
        var part = new byte[64 * 1_024];
        using var whole = new MemoryStream();
        try
        {
            while (true)
            {
                var got = await _socket.ReceiveAsync(part.AsMemory(), CancellationToken.None);
                if (got.MessageType == WebSocketMessageType.Close) break;
                whole.Write(part, 0, got.Count);
                if (!got.EndOfMessage) continue;
                string text = Encoding.UTF8.GetString(whole.GetBuffer(), 0, (int)whole.Length);
                whole.SetLength(0);
                if (JsonNode.Parse(text) is JsonObject message) Take(message);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException) { }
        foreach (var one in _open.Values) one.TrySetException(new IOException("the browser has ended"));
    }

    private void Take(JsonObject message)
    {
        if (message["id"] is { } id)
        {
            if (!_open.TryRemove((int)id, out var answer)) return;
            if (message["error"] is JsonObject error) answer.TrySetException(new InvalidOperationException((string?)error["message"] ?? "that did not work"));
            else answer.TrySetResult(message["result"] as JsonObject ?? []);
        }
        else if ((string?)message["sessionId"] is { } session && (string?)message["method"] is { } what && _listeners.TryGetValue(session, out var listener))
        {
            listener(what, message["params"] as JsonObject ?? []);
        }
    }

    public async Task<JsonObject> CallAsync(string method, JsonObject? told = null, string? session = null)
    {
        int id = Interlocked.Increment(ref _last);
        var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _open[id] = answer;
        var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = told ?? [] };
        if (session is not null) message["sessionId"] = session;
        await _sending.WaitAsync();
        try { await _socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()).AsMemory(), WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sending.Release(); }
        return await answer.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    /// <summary>A new empty page. Its events come one after the other, on the thread that reads: whoever hears them must not wait for an answer there.</summary>
    public async Task<(string Target, string Session)> OpenAsync(Action<string, JsonObject> hears)
    {
        string target = (string)(await CallAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }))["targetId"]!;
        string session = (string)(await CallAsync("Target.attachToTarget", new JsonObject { ["targetId"] = target, ["flatten"] = true }))["sessionId"]!;
        _listeners[session] = hears;
        await CallAsync("Page.enable", null, session);
        return (target, session);
    }

    public void Close(string target, string session)
    {
        _listeners.TryRemove(session, out _);
        _ = CloseAsync();
        async Task CloseAsync()
        {
            try { await CallAsync("Target.closeTarget", new JsonObject { ["targetId"] = target }); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
    }

    /// <summary>Ends it, as a user would, so that its log is whole.</summary>
    public async Task<string?> EndAsync()
    {
        try { await CallAsync("Browser.close"); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        await WaitForEndAsync(TimeSpan.FromSeconds(15));
        return NetLog.NamesIn(Log);
    }

    private async Task<bool> WaitForEndAsync(TimeSpan longest)
    {
        try
        {
            await _process.WaitForExitAsync().WaitAsync(longest);
            return true;
        }
        catch (TimeoutException) { return false; }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            // This one was started here, and whatever it started itself goes with it.
            try { _process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            await WaitForEndAsync(TimeSpan.FromSeconds(10));
        }
        _socket.Dispose();
        await _reading;
        _process.Dispose();
        for (int i = 0; i < 20 && Directory.Exists(_folder); i++)
        {
            try { Directory.Delete(_folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(250); }
        }
    }
}
