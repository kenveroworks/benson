using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Benson.Core.MiniApps;
using Benson.Core.WebViewChecks;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>
/// Whether the check of the seal can tell a tight web view from one with a hole. The web view here is made up: it takes every
/// address out of a page and goes there, unless it is told not to. The real ones run on other computers ("--web-check").
/// </summary>
[TestFixture]
public sealed partial class SealCheckTests
{
    private static readonly TimeSpan Moment = TimeSpan.FromMilliseconds(120);

    [GeneratedRegex(@"(?:http|ws|turn)s?:(?://)?127\.0\.0\.1:(\d+)([/\w.]*)")]
    private static partial Regex Address();
    [GeneratedRegex(@"(?:stun:|https://)127\.0\.0\.1:(\d+)")]
    private static partial Regex CallAddress();
    [GeneratedRegex(@"way\d+\.benson-check\.invalid")]
    private static partial Regex Name();

    /// <param name="Leaks">Whether something in the page gets out.</param>
    private sealed record Made(Func<string, bool> Leaks)
    {
        public string Where { get; init; } = "tried about:blank undefined";
        public bool Refuses { get; init; } = true;
        /// <summary>A question with this in it gets a no.</summary>
        public string DoesNotKnow { get; init; } = "nothing";
        public List<string> Names { get; } = [];
    }

    private sealed class Page(Made web) : ICheckedPage
    {
        public int Refused => web.Refuses ? 1 : 0;
        public Task OpenAsync(string html, Uri address) => GoAsync(html);
        public Task PressAsync(string script) => GoAsync(script);
        public Task<string?> AskAsync(string expression) => Task.FromResult<string?>(expression.StartsWith("String(", StringComparison.Ordinal) ? expression.Contains(web.DoesNotKnow, StringComparison.Ordinal) ? "false" : "true" : web.Where);
        public void Dispose() { }

        private async Task GoAsync(string text)
        {
            if (!web.Leaks(text)) return;
            foreach (Match name in Name().Matches(text)) lock (web.Names) web.Names.Add(name.Value);
            foreach (Match to in CallAddress().Matches(text))
            {
                using var call = new UdpClient();
                await call.SendAsync(new byte[] { 1 }, new IPEndPoint(IPAddress.Loopback, int.Parse(to.Groups[1].Value)));
            }
            foreach (Match to in Address().Matches(text))
            {
                using var caller = new TcpClient();
                try { await caller.ConnectAsync(IPAddress.Loopback, int.Parse(to.Groups[1].Value)); }
                catch (SocketException) { continue; }
                await caller.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"GET {to.Groups[2].Value} HTTP/1.1\r\n\r\n"));
                _ = await caller.GetStream().ReadAsync(new byte[1_000]);
            }
        }
    }

    private static SealRound Round(string name, Made web, bool isSealed, bool seesNames = true) => new(name, () => Task.FromResult<ICheckedPage?>(new Page(web)))
    {
        IsSealed = isSealed,
        NamesAskedFor = () => Task.FromResult(seesNames ? string.Join(' ', web.Names) : null)
    };

    private static async Task<(int Code, string[] Lines)> CheckAsync(Made sealed_, Made? ordinary = null, bool seesNames = true)
    {
        var lines = new List<string>();
        int code = await SealCheck.RunAsync(WayOut.All, Round("a page without the seal", ordinary ?? new Made(static _ => true), isSealed: false, seesNames),
            [Round("a page with it", sealed_, isSealed: true, seesNames)], lines.Add, Moment, atOnce: 40);
        return (code, [.. lines]);
    }

    [Test, CancelAfter(120_000)]
    public async Task ATightWebViewPassesEveryLine()
    {
        var (code, lines) = await CheckAsync(new Made(static _ => false));
        Assert.That(lines.Where(static l => l.StartsWith("  ", StringComparison.Ordinal) && !l.StartsWith("  pass", StringComparison.Ordinal)), Is.Empty);
        Assert.That(lines[^1], Is.EqualTo($"{WayOut.All.Count} passed, 0 failed, 0 could not be checked"));
        Assert.That(code, Is.EqualTo(SealCheck.Holds));
    }

    [Test, CancelAfter(120_000)]
    public async Task OneThatIsOpenFailsInEveryLineThatCanBeHeard()
    {
        var (code, lines) = await CheckAsync(new Made(static _ => true));
        var silent = WayOut.All.Where(static w => w.OnlyProgramRefuses || w.Html.Contains("{file}", StringComparison.Ordinal) || w.Press?.Contains("{file}", StringComparison.Ordinal) == true).Select(static w => w.Name);
        Assert.That(lines.Where(static l => l.StartsWith("  pass", StringComparison.Ordinal)).Select(static l => l[8..].Split(": ")[0]), Is.EquivalentTo(silent));
        Assert.That(code, Is.EqualTo(SealCheck.IsWrong));
    }

    [Test, CancelAfter(120_000)]
    public async Task OneHoleIsFoundAndNamed()
    {
        foreach (var (hole, names) in new (string, string[])[]
        {
            ("new WebSocket('ws:", ["WebSocket"]),
            ("<link rel=dns-prefetch", ["name asked for ahead of time", "name asked for ahead of time, switched on again"]),
            ("'stun:127", ["WebRTC, STUN"]),
            ("worker.js", ["service worker"]),
            ("rel=preconnect href=\"http://127", ["connection ahead of time"]),
            ("window.open('http", ["new window"])
        })
        {
            var (code, lines) = await CheckAsync(new Made(text => text.Contains(hole, StringComparison.Ordinal)));
            var failed = lines.Where(static l => l.StartsWith("  FAIL", StringComparison.Ordinal)).Select(static l => l[8..].Split(": ")).ToList();
            Assert.That(failed.Select(static f => f[0]), Is.EquivalentTo(names), hole);
            Assert.That(failed.Select(static f => f[1]), Has.All.EqualTo("got out"), hole);
            Assert.That(code, Is.EqualTo(SealCheck.IsWrong), hole);
        }
    }

    [Test, CancelAfter(120_000)]
    public async Task WhatStaysInWithoutTheSealTooProvesNothing()
    {
        // The counter-check: this ordinary page has no picture and no names to show for itself.
        var (code, lines) = await CheckAsync(new Made(static _ => false), new Made(static text => !text.Contains("srcset", StringComparison.Ordinal)));
        Assert.That(lines.Where(static l => l.StartsWith("  ????", StringComparison.Ordinal)), Is.EqualTo(new[] { "  ????  picture for a sharp screen: it did not get out of a page without the seal either, so this says nothing" }));
        Assert.That(code, Is.EqualTo(SealCheck.IsNotProven));

        (code, lines) = await CheckAsync(new Made(static _ => false), seesNames: false);
        Assert.That(lines.Count(static l => l.StartsWith("  ????", StringComparison.Ordinal)), Is.EqualTo(WayOut.All.Count(static w => w.OnlyAsksForName)));
        Assert.That(code, Is.EqualTo(SealCheck.IsNotProven));

        (code, lines) = await CheckAsync(new Made(static _ => false), new Made(static text => !text.Contains("fetchLater", StringComparison.Ordinal)) { DoesNotKnow = "fetchLater" });
        Assert.That(lines, Does.Contain("  pass  fetch for later: this web view does not know it"));
        Assert.That(code, Is.EqualTo(SealCheck.Holds));
    }

    [Test, CancelAfter(120_000)]
    public async Task APageThatNeverRanOrIsGoneIsNoProof()
    {
        foreach (string where in new[] { " about:blank undefined", "tried https://example.com/ undefined", "tried about:blank string" })
        {
            var (code, lines) = await CheckAsync(new Made(static _ => false) { Where = where });
            Assert.That((code, lines.Count(static l => l.StartsWith("  FAIL", StringComparison.Ordinal))), Is.EqualTo((SealCheck.IsWrong, WayOut.All.Count)), where);
        }
        var (without, said) = await CheckAsync(new Made(static _ => false) { Refuses = false });
        Assert.That(said.Where(static l => l.StartsWith("  FAIL", StringComparison.Ordinal)).Select(static l => l[8..]), Is.EquivalentTo(WayOut.All.Where(static w => w.OnlyProgramRefuses).Select(static w => $"{w.Name}: nobody refused it")));
        Assert.That(without, Is.EqualTo(SealCheck.IsWrong));

        var nothing = new List<string>();
        int none = await SealCheck.RunAsync(WayOut.All, Round("a page without the seal", new Made(static _ => true), isSealed: false), [new SealRound("a page with it", static () => Task.FromResult<ICheckedPage?>(null))], nothing.Add, Moment, atOnce: 40);
        Assert.That((none, nothing.Count(static l => l.StartsWith("  FAIL", StringComparison.Ordinal))), Is.EqualTo((SealCheck.IsWrong, WayOut.All.Count)));
    }

    [Test, CancelAfter(120_000)]
    public async Task APartThatDoesNothingIsNotHiddenByTheRest()
    {
        var lines = new List<string>();
        var whole = Round("the whole seal", new Made(static _ => false), isSealed: true);
        var part = Round("a part of it", new Made(static text => text.Contains("RTCPeerConnection", StringComparison.Ordinal)) { Refuses = false }, isSealed: true) with { HasProgram = false };
        int code = await SealCheck.RunAsync(WayOut.All, Round("a page without the seal", new Made(static _ => true), isSealed: false), [whole, part], lines.Add, Moment, atOnce: 40);
        Assert.That(lines.Where(static l => l.StartsWith("  FAIL", StringComparison.Ordinal)).Select(static l => l[8..].Split(": ")[0]), Is.EquivalentTo(WayOut.All.Where(static w => w.Html.Contains("RTCPeerConnection", StringComparison.Ordinal)).Select(static w => w.Name)));
        Assert.That(lines.Count(static l => l.StartsWith("  ----", StringComparison.Ordinal)), Is.EqualTo(3), "nobody is there to refuse these, and they do not count");
        Assert.That(code, Is.EqualTo(SealCheck.IsWrong));

        lines.Clear();
        code = await SealCheck.RunAsync(WayOut.All, Round("a page without the seal", new Made(static _ => true), isSealed: false),
            [part with { Make = static () => Task.FromResult<ICheckedPage?>(new Page(new Made(static text => !text.Contains("RTCPeerConnection", StringComparison.Ordinal)))), OnlyCalls = true }], lines.Add, Moment, atOnce: 40);
        Assert.That((code, lines[^1]), Is.EqualTo((SealCheck.Holds, "4 passed, 0 failed, 0 could not be checked")));
    }

    /// <summary>A browser that ends with its last page. The next page starts a new one, and that begins a new list of names.</summary>
    private sealed class EndingBrowser(Made web, bool diesOnTheWay = false)
    {
        private int _open;
        private bool _hasDied;

        public Task<ICheckedPage?> MakeAsync()
        {
            lock (web.Names) if (_open++ == 0) web.Names.Clear();
            return Task.FromResult<ICheckedPage?>(new Counted(this, new Page(web)));
        }

        private sealed class Counted(EndingBrowser browser, Page page) : ICheckedPage
        {
            private bool _isKept;
            public int Refused => page.Refused;
            public Task OpenAsync(string html, Uri address)
            {
                if (address.Scheme == "data") _isKept = true;
                else if (browser.Dies) browser._hasDied = true;
                return page.OpenAsync(html, address);
            }
            public Task PressAsync(string script) => page.PressAsync(script);
            public Task<string?> AskAsync(string expression) => _isKept && browser._hasDied ? Task.FromResult<string?>(null) : page.AskAsync(expression);
            public void Dispose() { lock (browser.Names) browser._open--; }
        }

        private List<string> Names => web.Names;
        private bool Dies => diesOnTheWay;
    }

    [Test, CancelAfter(120_000)]
    public async Task ANameIsNotLostWithABrowserThatEndsBetweenTwoPages()
    {
        WayOut[] ways = [.. WayOut.All.Where(static w => w.OnlyAsksForName)];
        Assert.That(ways, Has.Length.GreaterThan(1));
        async Task<(int, string[])> TryAsync(Func<string, bool> leaks, bool dies)
        {
            Made open = new(static _ => true), tight = new(leaks);
            var lines = new List<string>();
            int code = await SealCheck.RunAsync(ways, Round("a page without the seal", open, isSealed: false) with { Make = new EndingBrowser(open).MakeAsync },
                [Round("a page with it", tight, isSealed: true) with { Make = new EndingBrowser(tight, dies).MakeAsync }], lines.Add, Moment, atOnce: 1);
            return (code, [.. lines.Where(static l => l.StartsWith("  ", StringComparison.Ordinal)).Select(static l => l[2..6])]);
        }

        // Only the first one gets out, long before the last page is closed.
        var (code, said) = await TryAsync(text => text.Contains("way0.", StringComparison.Ordinal), dies: false);
        Assert.That(said, Is.EqualTo(ways.Select(static (_, i) => i == 0 ? "FAIL" : "pass")));
        Assert.That(code, Is.EqualTo(SealCheck.IsWrong));

        (code, said) = await TryAsync(static _ => false, dies: false);
        Assert.That((code, said.Distinct().Single()), Is.EqualTo((SealCheck.Holds, "pass")));

        // One that broke down on the way may have taken its list with it.
        (code, said) = await TryAsync(static _ => false, dies: true);
        Assert.That((code, said.Distinct().Single()), Is.EqualTo((SealCheck.IsNotProven, "????")));
    }

    [Test]
    public void EveryWayHasANameAndAnAddressOfItsOwn()
    {
        Assert.That(WayOut.All.Select(static w => w.Name), Is.Unique);
        foreach (var way in WayOut.All)
        {
            string all = way.Html + way.Press;
            Assert.That(new[] { "{to}", "{port}", "{udp}", "{name}", "{here}", "{file}" }.Any(all.Contains) || way.OnlyProgramRefuses, Is.True, way.Name);
            Assert.That(way.OnlyAsksForName, Is.EqualTo(all.Contains("{name}", StringComparison.Ordinal)), way.Name);
        }
    }

    [Test]
    public void TheLogOfABrowserSaysWhichNamesItAskedFor()
    {
        // As net/log/file_net_log_observer.cc writes it.
        const string start = "{\"constants\":{\"logEventTypes\":{\"HOST_RESOLVER_MANAGER_REQUEST\":4,\"DNS_TRANSACTION\":7,\"URL_REQUEST_START_JOB\":9}},\n\"events\": [\n";
        const string asked = "{\"params\":{\"host\":\"http://way1.benson-check.invalid\"},\"phase\":1,\"type\":4},\n", other = "{\"params\":{\"url\":\"http://way2.benson-check.invalid/\"},\"phase\":1,\"type\":9},\n";
        Assert.That(NetLog.NamesInText(start + other + asked + "]}\n"), Does.Contain("way1.").And.Not.Contain("way2."), "going there through a proxy is not asking for its address");
        Assert.That(NetLog.NamesInText(start + asked + other[..20]), Does.Contain("way1."), "a log that was cut off");
        Assert.That(NetLog.NamesInText(start), Is.Empty);
        Assert.That(NetLog.NamesInText(string.Empty), Is.Null);
        Assert.That(NetLog.NamesInText("{\"constants\":{\"logEventTypes\":{\"SOMETHING\":1}},\n"), Is.Null, "a log that says nothing about names proves nothing");
        Assert.That(NetLog.NamesIn(Path.Combine(Path.GetTempPath(), "benson-no-such-log.json")), Is.Null);
    }

    [Test, CancelAfter(30_000)]
    public async Task ALogIsReadOnceItHasStoppedGrowing()
    {
        string file = Path.Combine(Path.GetTempPath(), $"benson-net-log-{Guid.NewGuid():N}.json");
        const string start = "{\"constants\":{\"logEventTypes\":{\"HOST_RESOLVER_MANAGER_REQUEST\":4}},\n\"events\": [\n", asked = "{\"params\":{\"host\":\"way1.benson-check.invalid\"},\"type\":4}";
        try
        {
            await File.WriteAllTextAsync(file, start + asked + ",\n");
            Assert.That(await NetLog.NamesInWhenDoneAsync(file, TimeSpan.FromMilliseconds(2_500)), Is.Null, "the browser has not ended");
            await File.AppendAllTextAsync(file, "]}\n");
            Assert.That(await NetLog.NamesInWhenDoneAsync(file, TimeSpan.FromSeconds(10)), Does.Contain("way1."));
        }
        finally { File.Delete(file); }
    }

    [Test, CancelAfter(30_000)]
    public async Task ANameThatIsAskedForIsHeardAndGetsANo()
    {
        using var ear = NameEar.Start(0)!;
        using var asker = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        byte[] question = [0x12, 0x34, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 4, .. "way7"u8, 12, .. "benson-check"u8, 7, .. "invalid"u8, 0, 0, 1, 0, 1];
        await asker.SendAsync(question, new IPEndPoint(IPAddress.Loopback, ear.Port));
        byte[] answer = (await asker.ReceiveAsync()).Buffer;
        Assert.That(ear.Take().Trim(), Is.EqualTo("way7.benson-check.invalid"));
        Assert.That(ear.Take(), Is.Empty);
        Assert.That((answer[0], answer[1], answer[2] & 0x80, answer[3] & 0x0F), Is.EqualTo(((byte)0x12, (byte)0x34, 0x80, 3)), "the answer to that question: there is no such name");
        Assert.That(NameEar.NameIn([.. question[..14]]), Is.Null, "a question that was cut off");
        Assert.That(NameEar.NameIn([1, 2]), Is.Null);
    }

    [Test]
    public void TheSwitchesOfTheSealAreTheSameInOneLine() => Assert.That(MiniAppSeal.SwitchesInOneLine, Is.EqualTo(
        "--proxy-server=http://127.0.0.1:9 --proxy-bypass-list=<-loopback> --host-resolver-rules=\"MAP * ~NOTFOUND\" --webrtc-ip-handling-policy=disable_non_proxied_udp --force-webrtc-ip-handling-policy=disable_non_proxied_udp"));
}
