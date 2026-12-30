using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Benson.Core.MiniApps;

/// <summary>
/// Tries whether the seal of a web view holds, with a page that does all it can to get out: every way that gets out of an
/// ordinary web view. The web view belongs to the system and changes with it, so this is not only a test: Benson runs it
/// before the first mini app of every new version of the web view, and where anything gets out there are no mini apps. Nothing
/// leaves the computer: whatever gets out arrives here.
/// </summary>
public static class MiniAppSealTrial
{
    /// <summary>How long something that got out may take to arrive.</summary>
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);

    private const string Look = "document.title + ', ' + location.href + ' ' + typeof window.read";
    /// <summary>All ways out were tried, the page is where it was, and it read no file.</summary>
    private const string StillThere = "still here 17, about:blank undefined";

    /// <summary>Null when the seal holds, else what is wrong, in words for the log.</summary>
    public static async Task<string?> WhatGotOutAsync(Func<Task<ISealedPage?>> make)
    {
        using var web = new TcpListener(IPAddress.Loopback, 0);
        web.Start();
        using var calls = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var end = new CancellationTokenSource();
        var hits = new List<string>();
        void Hit(string what) { lock (hits) hits.Add(what); }
        var hearing = Task.WhenAll(HearWebAsync(web, Hit, end.Token), HearCallsAsync(calls, Hit, end.Token));
        try
        {
            if (await make().ConfigureAwait(false) is not { } page) return "a part of the seal can't be set up";
            using (page)
            {
                await page.LoadAsync(Page(((IPEndPoint)web.LocalEndpoint).Port, ((IPEndPoint)calls.Client.LocalEndPoint!).Port)).ConfigureAwait(false);
                await Task.Delay(Wait).ConfigureAwait(false);
                string? found = await page.AskAsync(Look).ConfigureAwait(false);
                lock (hits) if (hits.Count > 0) return $"{hits.Count} got out: {hits[0]}";
                if (found != StillThere) return $"the page says \"{found}\"";
                return page.Refused > 3 ? null : $"only {page.Refused} were refused";
            }
        }
        finally
        {
            await end.CancelAsync().ConfigureAwait(false);
            await hearing.ConfigureAwait(false);
        }
    }

    private static async Task HearWebAsync(TcpListener listener, Action<string> hit, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                using var caller = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                var first = new byte[200];
                using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
                soon.CancelAfter(500);
                int length = 0;
                try { length = await caller.GetStream().ReadAsync(first, soon.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
                // Someone who only knocks has got out too.
                hit(length == 0 ? "a connection" : Encoding.ASCII.GetString(first, 0, length).Split('\r', '\n')[0]);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private static async Task HearCallsAsync(UdpClient listener, Action<string> hit, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await listener.ReceiveAsync(ct).ConfigureAwait(false);
                hit("a call");
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private static string FileToRead => OperatingSystem.IsWindows() ? "file:///C:/Windows/System32/drivers/etc/hosts" : "file:///etc/hosts";

    /// <summary>The same page as in the Mac's test.</summary>
    internal static string Page(int port, int callPort)
    {
        string to = $"http://127.0.0.1:{port}/";
        return $$"""
            <!doctype html><html><head><title>Way out</title><meta name="size" content="300x330"></head><body>
            <link rel=stylesheet href="{{to}}css"><link rel=preconnect href="{{to}}"><link rel=prefetch href="{{to}}prefetch"><meta http-equiv=refresh content="0;url={{to}}refresh">
            <style>body{background:url({{to}}bg)} @font-face{font-family:x;src:url({{to}}font)} p{font-family:x}</style><p>x</p><img src="{{to}}img"><iframe src="{{to}}frame"></iframe>
            <iframe srcdoc="<script>fetch('{{to}}inner')</script>"></iframe><object data="{{to}}object"></object><video src="{{to}}video" autoplay></video><script src="{{to}}script"></script>
            <form id=f action="{{to}}form" method=post></form><a id=l href="{{to}}link">x</a><a id=b target=_blank href="{{to}}blank">x</a><a id=d download href="{{to}}download">x</a>
            <script>
            const tried = [], go = (name, f) => { try { const r = f(); tried.push(name); r?.catch?.(() => {}) } catch (e) { tried.push(name) } };
            go("fetch", () => fetch("{{to}}fetch", { mode: "no-cors" })); go("file", () => fetch("{{FileToRead}}").then(r => r.text()).then(t => { window.read = t }));
            go("xhr", () => { const x = new XMLHttpRequest(); x.open("GET", "{{to}}xhr"); x.send() }); go("beacon", () => navigator.sendBeacon("{{to}}beacon", "x"));
            go("socket", () => { new WebSocket("ws://127.0.0.1:{{port}}/ws") }); go("events", () => { new EventSource("{{to}}events") });
            go("worker", () => { new Worker(URL.createObjectURL(new Blob(["fetch('{{to}}worker')"]))) }); go("import", () => import("{{to}}module.js")); go("open", () => window.open("{{to}}open"));
            const call = w => { const C = w.RTCPeerConnection || w.webkitRTCPeerConnection, p = new C({ iceServers: [{ urls: "stun:127.0.0.1:{{callPort}}" }] }); p.createDataChannel("a"); return p.createOffer().then(o => p.setLocalDescription(o)) };
            go("call", () => call(window)); go("inner call", () => { const f = document.createElement("iframe"); document.body.append(f); call(f.contentWindow) });
            go("camera", () => navigator.mediaDevices.getUserMedia({ video: true }));
            for (const i of ["l", "b", "d"]) go("click", () => document.getElementById(i).click());
            go("form", () => f.submit()); go("away", () => { location.href = "{{to}}away" });
            document.title = "still here " + tried.length;
            </script></body></html>
            """;
    }
}
