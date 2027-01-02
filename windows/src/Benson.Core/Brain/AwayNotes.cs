using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Brain;

/// <summary>
/// A notification when Benson is done or needs an answer and nobody is at the computer. At the computer the bar says it, so
/// there is none.
/// </summary>
public sealed class AwayNotes
{
    /// <param name="Id">The same question never has two.</param>
    public sealed record Note(string Id, string Title, string Body);

    public abstract record News
    {
        public sealed record Question(string Words) : News;
        /// <summary>What it came to, in Benson's words. Null when it only said "Done".</summary>
        public sealed record Over(string? Words, bool IsWell) : News;
        /// <summary>A reminder, or what Benson was keeping an eye on.</summary>
        public sealed record Told(string Words) : News;
        /// <summary>A background task, by its name.</summary>
        public sealed record Errand(string Name, string Words, bool Asks) : News;

        internal bool Waits => this is Question or Errand { Asks: true };
    }

    /// <summary>As long without a key, a click or a command, and nobody is there.</summary>
    public const long AwayAfterMs = 120_000;
    private const int LongestBody = 180;

    public Func<bool> IsLocked { get; set; } = () => false;
    /// <summary>Milliseconds since the user last did anything, when the news is this old. Where nobody can tell, somebody is taken to be there.</summary>
    public Func<long, long> QuietForMs { get; set; } = _ => 0;
    /// <summary>Shows it. Null on a system that has no notifications.</summary>
    public Action<Note>? Send { get; set; }
    public Action<string>? Withdraw { get; set; }
    /// <summary>Between two looks at whether somebody is there.</summary>
    public Func<CancellationToken, Task> Pause { get; set; } = ct => Task.Delay(5_000, ct);

    private readonly object _lock = new();
    private readonly Dictionary<string, CancellationTokenSource> _waiting = [];
    private readonly HashSet<string> _sent = [];
    private (string Text, bool IsWell)? _lastReply;

    internal bool IsWaiting { get { lock (_lock) return _waiting.Count > 0; } }

    /// <summary>A card asks for permission, or went.</summary>
    public void Asked(PendingConfirmation? question, Func<bool> isStillWanted)
    {
        Drop("question");
        if (question is null) return;
        var copy = ConfirmCopy.For(question);
        // Where a message goes, never what it says.
        string place = copy.IsMessage ? copy.Message.Split('\n')[0].Trim() : string.Empty;
        Tell("question", new News.Question(place.Length == 0 ? copy.Title : $"{copy.Title} {place}"), isStillWanted);
    }

    /// <summary>Benson said something. It is news once no task goes on.</summary>
    public void Replied(string text, bool isError)
    {
        lock (_lock) _lastReply = (text, !isError);
    }

    public void TaskBegan()
    {
        lock (_lock) _lastReply = null;
        Drop("over");
    }

    public void GotStuck()
    {
        lock (_lock) if (_lastReply is { } last) _lastReply = (last.Text, false);
    }

    public void TaskEnded()
    {
        (string Text, bool IsWell)? last;
        lock (_lock) (last, _lastReply) = (_lastReply, null);
        Tell("over", new News.Over(last?.Text, last?.IsWell ?? true));
    }

    public void HasNews(string text) => Tell("news", new News.Told(text));

    public void ErrandHasNews(string name, string words, bool asks, Func<bool> isStillWanted) =>
        Tell($"errand {name}", new News.Errand(name, words, asks), isStillWanted);

    /// <summary>
    /// Tells them when nobody is there. A question waits for that, because they can leave while it is open. What is over is only
    /// looked at once: someone who asked for a film two minutes ago is there and wants no note in it.
    /// </summary>
    private void Tell(string id, News news, Func<bool>? isStillWanted = null)
    {
        Drop(id);
        if (Send is null) return;
        var cts = new CancellationTokenSource();
        lock (_lock) _waiting[id] = cts;
        _ = WaitAndTellAsync(id, news, isStillWanted ?? (() => true), cts);
    }

    private async Task WaitAndTellAsync(string id, News news, Func<bool> isWanted, CancellationTokenSource cts)
    {
        long since = Environment.TickCount64;
        try
        {
            await Task.Yield();
            while (!cts.IsCancellationRequested && isWanted())
            {
                bool isLocked = IsLocked();
                if (isLocked || QuietForMs(Environment.TickCount64 - since) >= AwayAfterMs)
                {
                    lock (_lock)
                    {
                        if (cts.IsCancellationRequested) return;
                        _sent.Add(id);
                    }
                    Send?.Invoke(NoteFor(id, news, isLocked));
                    return;
                }
                if (!news.Waits) return;
                await Pause(cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            lock (_lock) if (_waiting.TryGetValue(id, out var mine) && ReferenceEquals(mine, cts)) _waiting.Remove(id);
        }
    }

    private void Drop(string id)
    {
        CancellationTokenSource? cts;
        bool wasSent;
        lock (_lock)
        {
            _waiting.Remove(id, out cts);
            wasSent = _sent.Remove(id);
            cts?.Cancel();
        }
        if (wasSent) Withdraw?.Invoke(id);
    }

    /// <summary>
    /// Benson clicks and types too, and the system counts that as input. From the news on its hands are still, so anything later
    /// than that is the user's. Before it only what is known to be theirs counts.
    /// </summary>
    internal static long Quiet(long now, long ageMs, long anyInputAt, long theirInputAt, long saidAt) =>
        now - anyInputAt < ageMs ? now - anyInputAt : now - Math.Max(theirInputAt, saidAt);

    /// <summary>On a locked screen anybody can read it, so there it says nothing about what was done.</summary>
    internal static Note NoteFor(string id, News news, bool isLocked, string? name = null)
    {
        name ??= AssistantName.Current;
        (string title, string body) = news switch
        {
            News.Question(var words) => ($"{name} needs your answer", words),
            News.Over(var words, var isWell) => (isWell ? $"{name} is done" : $"{name} has stopped", words ?? string.Empty),
            News.Told(var words) => ($"{name} has news for you", words),
            News.Errand(var task, var words, var asks) =>
                (asks ? $"{name} needs your answer" : $"{name} has news about a background task", $"{task}: {words}"),
            _ => throw new ArgumentOutOfRangeException(nameof(news))
        };
        return new Note(id, title, isLocked ? string.Empty : Short(body));
    }

    private static string Short(string text)
    {
        string line = string.Join(' ', PrivacyRedactor.RedactText(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= LongestBody ? line : line[..(LongestBody - 1)].TrimEnd() + "…";
    }
}
