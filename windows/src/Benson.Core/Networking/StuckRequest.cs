using System.Diagnostics;
using System.Net;

namespace Benson.Core.Networking;

/// <summary>How long an AI usually takes to begin its answer, for each model since Benson was started.</summary>
internal sealed class UsualWait
{
    public static UsualWait Shared { get; } = new();
    public const double LeastSeconds = 5, MostSeconds = 20, UnknownSeconds = 8;
    private readonly Dictionary<string, List<double>> _waits = new(StringComparer.Ordinal);

    public void Note(double seconds, string model)
    {
        lock (_waits)
        {
            if (!_waits.TryGetValue(model, out var known)) _waits[model] = known = [];
            known.Add(seconds);
            if (known.Count > 15) known.RemoveAt(0);
        }
    }

    /// <summary>Nothing for this long is not slow any more, it is stuck. A model that thinks for long gets more time.</summary>
    public double Limit(string model)
    {
        lock (_waits)
        {
            if (!_waits.TryGetValue(model, out var known) || known.Count < 3) return UnknownSeconds;
            return Math.Clamp(known.Order().ElementAt(known.Count / 2) * 3, LeastSeconds, MostSeconds);
        }
    }
}

/// <summary>
/// Sends a request once more when no answer has begun after a while, and goes on with the one that answers first. One of many
/// requests gets stuck at a server, and used to keep Benson thinking until it timed out.
/// </summary>
internal static class StuckRequest
{
    public delegate Task<HttpResponseMessage> Open(bool isSecond, CancellationToken ct);

    /// <param name="onAskedAgain">The second one has answered, so many seconds after the first was sent.</param>
    /// <param name="limit">For tests: how long to wait instead of what is usual for the model.</param>
    public static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, string model, Action<double>? onAskedAgain, CancellationToken ct, TimeSpan? limit = null) =>
        // A server on this computer is not stuck, it is loading the model, and would do the same work twice.
        request.RequestUri is { } address && CustomOpenAIClient.IsLocalEndpoint(address) ? client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct) :
        AskAsync(limit ?? TimeSpan.FromSeconds(UsualWait.Shared.Limit(model)), (isSecond, stop) =>
        {
            // Over a connection of its own: the first one can be what is stuck.
            var over = isSecond && ReferenceEquals(client, LlmNetworking.SharedStreamClient) ? LlmNetworking.SpareStreamClient : client;
            return over.SendAsync(isSecond ? Again(request) : request, HttpCompletionOption.ResponseHeadersRead, stop);
        }, (seconds, isSecond) =>
        {
            if (isSecond) onAskedAgain?.Invoke(seconds);
            else UsualWait.Shared.Note(seconds, model);
        }, ct);

    /// <summary>The answer that counts, as soon as it begins, is refused or ends. What was read of it to find out is still in it.</summary>
    /// <param name="onBegun">After how many seconds, and whether it is the answer to the second one.</param>
    public static async Task<HttpResponseMessage> AskAsync(TimeSpan limit, Open open, Action<double, bool>? onBegun, CancellationToken ct)
    {
        long sent = Stopwatch.GetTimestamp();
        var first = new Try(open, isSecond: false, ct);
        Try? second = null, chosen = null;
        try
        {
            using (var timer = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                bool isInTime = await Task.WhenAny(first.Done, Task.Delay(limit, timer.Token)).ConfigureAwait(false) == first.Done;
                await timer.CancelAsync().ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (!isInTime) second = new Try(open, isSecond: true, ct);
            }
            var counts = second is null ? first : await WhichCountsAsync(first, second).ConfigureAwait(false);
            var (response, hasBegun) = await counts.Done.ConfigureAwait(false);
            chosen = counts;
            if (hasBegun) onBegun?.Invoke(Stopwatch.GetElapsedTime(sent).TotalSeconds, counts == second);
            return response;
        }
        finally
        {
            // It costs nothing more.
            first.Leave(isChosen: chosen == first);
            second?.Leave(isChosen: chosen == second);
        }
    }

    /// <summary>
    /// What the first one refuses is the answer, unless the second has been let in by then. A refusal of the second only means
    /// that the first has to do. When one fails or says nothing, the other may still answer.
    /// </summary>
    private static async Task<Try> WhichCountsAsync(Try first, Try second)
    {
        var early = await Task.WhenAny(first.Done, second.Done).ConfigureAwait(false) == first.Done ? first : second;
        var other = early == first ? second : first;
        if (!early.Done.IsCompletedSuccessfully) return other;
        var (response, hasBegun) = early.Done.Result;
        return hasBegun || (early == first && !response.IsSuccessStatusCode && !second.IsLetIn) ? early : other;
    }

    /// <summary>Servers send a comment (": …") now and then while nothing happens. That is no beginning.</summary>
    internal static bool IsBeginning(ReadOnlySpan<byte> said)
    {
        foreach (var line in said.SplitAny("\r\n"u8))
            if (said[line] is { Length: > 0 } text && text[0] != (byte)':') return true;
        return false;
    }

    /// <summary>The same request once more. A message can be sent only once, its body as often as one likes.</summary>
    private static HttpRequestMessage Again(HttpRequestMessage request)
    {
        var again = new HttpRequestMessage(request.Method, request.RequestUri) { Version = request.Version, VersionPolicy = request.VersionPolicy, Content = request.Content };
        foreach (var header in request.Headers) again.Headers.TryAddWithoutValidation(header.Key, header.Value);
        return again;
    }

    private sealed class Try
    {
        private readonly CancellationTokenSource _stop;
        private volatile bool _isLetIn;

        public Try(Open open, bool isSecond, CancellationToken ct)
        {
            _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Done = RunAsync(open, isSecond, _stop.Token);
        }

        public Task<(HttpResponseMessage Response, bool HasBegun)> Done { get; }

        /// <summary>The server has said that it will answer.</summary>
        public bool IsLetIn => _isLetIn;

        private async Task<(HttpResponseMessage, bool)> RunAsync(Open open, bool isSecond, CancellationToken stop)
        {
            var response = await open(isSecond, stop).ConfigureAwait(false);
            try
            {
                if (!response.IsSuccessStatusCode) return (response, false);
                _isLetIn = true;
                var body = await response.Content.ReadAsStreamAsync(stop).ConfigureAwait(false);
                var said = new MemoryStream();
                byte[] piece = new byte[4096];
                bool hasBegun = false;
                while (!hasBegun && await body.ReadAsync(piece, stop).ConfigureAwait(false) is > 0 and var read)
                {
                    said.Write(piece, 0, read);
                    hasBegun = IsBeginning(said.GetBuffer().AsSpan(0, (int)said.Length));
                }
                said.Position = 0;
                var whole = new StreamContent(new Rejoined(said, body));
                foreach (var header in response.Content.Headers) whole.Headers.TryAddWithoutValidation(header.Key, header.Value);
                response.Content = whole;
                return (response, hasBegun);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }

        /// <summary>The one that counts is read on by whoever asked. The other is broken off.</summary>
        public void Leave(bool isChosen)
        {
            if (!isChosen) _stop.Cancel();
            _ = Done.ContinueWith(done =>
            {
                _ = done.Exception;
                if (!isChosen && done.IsCompletedSuccessfully) done.Result.Response.Dispose();
                _stop.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    /// <summary>What has been read of a stream already, and then the rest of it.</summary>
    private sealed class Rejoined(MemoryStream said, Stream rest) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            said.Position < said.Length ? said.ReadAsync(buffer, cancellationToken) : rest.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => said.Position < said.Length ? said.Read(buffer, offset, count) : rest.Read(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            if (disposing) rest.Dispose();
            base.Dispose(disposing);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
