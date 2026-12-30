using System.Net;
using System.Text;
using Benson.Core.Networking;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>A request that gets stuck is sent once more, and the first answer that begins is the one that counts.</summary>
[TestFixture]
public class StuckRequestTests
{
    /// <summary>A server that is made up. Each request gets its own script.</summary>
    private sealed record Script(params (int AfterMs, string Text)[] Pieces)
    {
        public int Status { get; init; } = 200;
        public int StatusAfterMs { get; init; }
        public bool Fails { get; init; }
        public bool NeverEnds { get; init; }
    }

    private sealed class Log
    {
        private readonly List<bool> _asked = [], _begun = [];
        private int _cancelled;
        public bool[] Asked { get { lock (_asked) return [.. _asked]; } }
        public bool[] Begun { get { lock (_begun) return [.. _begun]; } }
        public int Cancelled => Volatile.Read(ref _cancelled);
        public void Ask(bool second) { lock (_asked) _asked.Add(second); }
        public void Begin(bool second) { lock (_begun) _begun.Add(second); }
        public void Cancel() => Interlocked.Increment(ref _cancelled);
    }

    /// <summary>What a script says, piece by piece, as it would come over the network.</summary>
    private sealed class Said(Script script, Log log) : Stream
    {
        private readonly Queue<(int AfterMs, string Text)> _left = new(script.Pieces);
        private bool _isOver;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            try
            {
                if (_left.TryPeek(out var next))
                {
                    await Task.Delay(next.AfterMs, ct);
                    _left.Dequeue();
                    return Encoding.UTF8.GetBytes(next.Text, buffer.Span);
                }
                if (script.Fails) throw new HttpRequestException("the connection was lost");
                if (script.NeverEnds) await Task.Delay(Timeout.Infinite, ct);
                _isOver = true;
                return 0;
            }
            catch (OperationCanceledException)
            {
                if (!_isOver) log.Cancel();
                _isOver = true;
                throw;
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static async Task<(int Status, string Text)> Ask(Script first, Script? second = null, int afterMs = 100, Log? log = null, CancellationToken ct = default)
    {
        log ??= new Log();
        using var answer = await StuckRequest.AskAsync(TimeSpan.FromMilliseconds(afterMs), async (isSecond, stop) =>
        {
            log.Ask(isSecond);
            var script = isSecond ? second ?? new Script() : first;
            try { await Task.Delay(script.StatusAfterMs, stop); }
            catch (OperationCanceledException) { log.Cancel(); throw; }
            if (script is { Fails: true, Pieces.Length: 0 }) throw new HttpRequestException("the connection was lost");
            return new HttpResponseMessage((HttpStatusCode)script.Status) { Content = new StreamContent(new Said(script, log)) };
        }, (_, isSecond) => log.Begin(isSecond), ct);
        await using var stream = await answer.Content.ReadAsStreamAsync(ct);
        var all = new MemoryStream();
        await stream.CopyToAsync(all, ct);
        return ((int)answer.StatusCode, Encoding.UTF8.GetString(all.ToArray()));
    }

    [Test, CancelAfter(20_000)]
    public async Task AnAnswerInTimeIsAskedForOnce()
    {
        var log = new Log();
        Assert.That(await Ask(new Script((0, "data: a\n"), (200, "data: b\n")), log: log), Is.EqualTo((200, "data: a\ndata: b\n")), "a pause in the middle is no reason to ask again");
        Assert.That(log.Asked, Is.EqualTo(new[] { false }));
        Assert.That(log.Begun, Is.EqualTo(new[] { false }));
    }

    [Test, CancelAfter(20_000)]
    public async Task AStuckRequestIsAskedAgainAndTheFirstIsDropped()
    {
        foreach (var stuck in new[] { new Script { StatusAfterMs = 30_000 }, new Script { NeverEnds = true }, new Script((0, ": PROCESSING\n\n"), (50, ": PROC"), (0, "ESSING\n\n")) { NeverEnds = true } })
        {
            var log = new Log();
            long began = Environment.TickCount64;
            Assert.That(await Ask(stuck, new Script((20, "data: b\n")), log: log), Is.EqualTo((200, "data: b\n")));
            Assert.That(log.Asked, Is.EqualTo(new[] { false, true }));
            Assert.That(log.Begun, Is.EqualTo(new[] { true }));
            Assert.That(Environment.TickCount64 - began, Is.LessThan(5_000));
            Assert.That(() => log.Cancelled, Is.EqualTo(1).After(1_000, 10), "it costs nothing more");
        }
    }

    [Test, CancelAfter(20_000)]
    public async Task TheFirstCanStillWinAndNothingIsSaidTwice()
    {
        var log = new Log();
        Assert.That((await Ask(new Script((300, "data: a\n"), (100, "data: a2\n")), new Script((5_000, "data: b\n")), log: log)).Text, Is.EqualTo("data: a\ndata: a2\n"));
        Assert.That(log.Asked, Is.EqualTo(new[] { false, true }));
        Assert.That(log.Begun, Is.EqualTo(new[] { false }));
    }

    [Test, CancelAfter(20_000)]
    public async Task ARefusalIsPassedOnAndOneOfTheSecondIsNot()
    {
        var log = new Log();
        Assert.That(await Ask(new Script((0, "too many")) { Status = 429 }, log: log), Is.EqualTo((429, "too many")));
        Assert.That((log.Asked.Length, log.Begun.Length), Is.EqualTo((1, 0)));
        Assert.That(await Ask(new Script((0, "data: a\n")) { StatusAfterMs = 600 }, new Script((0, "broken")) { Status = 500 }), Is.EqualTo((200, "data: a\n")));
        Assert.That(await Ask(new Script((0, "broken")) { Status = 500, StatusAfterMs = 400 }, new Script((900, "data: b\n"))), Is.EqualTo((200, "data: b\n")), "the words of an error are never taken for an answer");
        Assert.That(await Ask(new Script((0, "broken")) { Status = 500, StatusAfterMs = 400 }, new Script((0, "data: b\n")) { StatusAfterMs = 5_000 }), Is.EqualTo((500, "broken")), "nobody had let the second in by then");
    }

    [Test, CancelAfter(20_000)]
    public async Task WhenOneFailsTheOtherIsWaitedFor()
    {
        Assert.That((await Ask(new Script { StatusAfterMs = 300, Fails = true }, new Script((600, "data: b\n")))).Text, Is.EqualTo("data: b\n"));
        Assert.That((await Ask(new Script((400, "data: a\n")), new Script { Fails = true })).Text, Is.EqualTo("data: a\n"));
        Assert.That((await Ask(new Script(), log: new Log())).Text, Is.Empty, "it ended without a word, and nobody was asked again");
        Assert.ThrowsAsync<HttpRequestException>(() => Ask(new Script { Fails = true }));
        Assert.ThrowsAsync<HttpRequestException>(() => Ask(new Script { StatusAfterMs = 400, Fails = true }, new Script { Fails = true }));
    }

    [Test, CancelAfter(20_000)]
    public async Task StopEndsBoth()
    {
        var log = new Log();
        using var stop = new CancellationTokenSource();
        var work = Ask(new Script { StatusAfterMs = 30_000 }, new Script { StatusAfterMs = 30_000 }, log: log, ct: stop.Token);
        Assert.That(() => log.Asked, Is.EqualTo(new[] { false, true }).After(5_000, 10));
        await stop.CancelAsync();
        Assert.That(async () => await work, Throws.InstanceOf<OperationCanceledException>());
        Assert.That(() => log.Cancelled, Is.EqualTo(2).After(1_000, 10));

        using var early = new CancellationTokenSource(50);
        var only = new Log();
        Assert.That(async () => await Ask(new Script { StatusAfterMs = 30_000 }, afterMs: 10_000, log: only, ct: early.Token), Throws.InstanceOf<OperationCanceledException>());
        Assert.That(only.Asked, Is.EqualTo(new[] { false }), "a stop is no reason to ask again");
    }

    private sealed class StuckOnce : HttpMessageHandler
    {
        public List<(string Body, string Key, Version Version)> Got { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = await request.Content!.ReadAsStringAsync(ct);
            int count;
            lock (Got)
            {
                Got.Add((body, string.Join(',', request.Headers.GetValues("x-api-key")), request.Version));
                count = Got.Count;
            }
            if (count == 1) await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage { Content = new StringContent("data: b\n", Encoding.UTF8, "text/event-stream"), Headers = { { "x-from", "second" } } };
        }
    }

    [Test, CancelAfter(20_000)]
    public async Task TheSameRequestIsSentOnceMore()
    {
        var server = new StuckOnce();
        using var client = new HttpClient(server);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://models.example.org/v1") { Version = HttpVersion.Version20, Content = LlmNetworking.CreateSortedJsonContent(new System.Text.Json.Nodes.JsonObject { ["model"] = "made-up" }) };
        request.Headers.Add("x-api-key", "not-a-key");
        double? after = null;

        using var answer = await StuckRequest.SendAsync(client, request, "made-up", seconds => after = seconds, default, TimeSpan.FromMilliseconds(100));

        Assert.That(await answer.Content.ReadAsStringAsync(), Is.EqualTo("data: b\n"));
        Assert.That((answer.Headers.GetValues("x-from").Single(), answer.Content.Headers.ContentType?.MediaType), Is.EqualTo(("second", "text/event-stream")));
        Assert.That(server.Got, Has.Count.EqualTo(2));
        Assert.That(server.Got[1], Is.EqualTo(server.Got[0]));
        Assert.That(server.Got[0], Is.EqualTo(("{\"model\":\"made-up\"}", "not-a-key", HttpVersion.Version20)));
        Assert.That(after, Is.InRange(0.05, 10));
    }

    [Test, CancelAfter(20_000)]
    public async Task AServerOnThisComputerIsAskedOnce()
    {
        var server = new StuckOnce();
        using var client = new HttpClient(server);
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost:11434/v1/chat/completions") { Content = new StringContent("{}") };
        request.Headers.Add("x-api-key", "not-a-key");
        using var stop = new CancellationTokenSource(400);
        var answer = StuckRequest.SendAsync(client, request, "made-up", null, stop.Token, TimeSpan.FromMilliseconds(50));
        await Task.WhenAny(answer);
        Assert.That(answer.IsCanceled, Is.True, "it is waited for until the user stops it");
        Assert.That(server.Got, Has.Count.EqualTo(1));
    }

    [Test]
    public void HowLongIsTooLongDependsOnTheModel()
    {
        var waits = new UsualWait();
        Assert.That(waits.Limit("new"), Is.EqualTo(UsualWait.UnknownSeconds));
        for (int i = 0; i < 5; i++)
        {
            waits.Note(0.9, "quick");
            waits.Note(4, "slow");
            waits.Note(30, "slowest");
        }
        Assert.That(waits.Limit("quick"), Is.EqualTo(UsualWait.LeastSeconds));
        Assert.That(waits.Limit("slow"), Is.EqualTo(12));
        Assert.That(waits.Limit("slowest"), Is.EqualTo(UsualWait.MostSeconds));
    }
}
