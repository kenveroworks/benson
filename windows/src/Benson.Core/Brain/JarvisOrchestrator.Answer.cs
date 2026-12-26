using System.Threading.Channels;
using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Vision;

namespace Benson.Core.Brain;

/// <summary>
/// One look at the screen for the model, and its answer while it is being written. The steps of an answer are taken as
/// they arrive, so the first one runs long before the last one is written.
/// </summary>
public sealed partial class JarvisOrchestrator
{
    private const int ControlDepth = 9;
    /// <summary>A reading that is no older than this is still what is on screen, and need not be taken again.</summary>
    private const int FreshMs = 150;
    /// <summary>On a page that never rests, the answer after this many requests is used in any case.</summary>
    private const int MaxAsksPerLook = 5;
    /// <summary>What the last step brings has this long to show before "finished" is believed.</summary>
    private const int DoneSettleMs = 1200;
    /// <summary>Words that are read off the picture may hold up a request for this long.</summary>
    private const int PictureWordsMs = 250;

    private IncomingAnswer? _incoming;
    private readonly ControlNumbers _numbers = new();

    /// <param name="At">When it was read, as <see cref="Environment.TickCount64"/>.</param>
    private sealed record Look(AccessibilitySnapshot Desktop, IReadOnlyList<AXNodeSnapshot> FurtherDown, IReadOnlyList<WindowOnScreen> Windows, long At);

    /// <summary>Reads the window in front for the model. What was read a moment ago, when the screen came to rest, is not read again.</summary>
    private Look ReadForModel(ScreenWatch? watch, RunningAppInfo front, IReadOnlySet<string> excluded)
    {
        long at = Environment.TickCount64;
        AccessibilitySnapshot desktop;
        // A sheet's cells are only read in full by a new reading.
        if (watch is { Now: { Nodes.Count: > 0, Grid: null, IsIncomplete: false, IsPrivacyBlocked: false } now } && now.Pid == front.Pid && watch.Age <= FreshMs)
        {
            desktop = now;
            at -= watch.Age;
        }
        else
        {
            desktop = _ax.CaptureFrontmostSnapshot(ControlList.Most, ControlDepth, excluded);
        }
        return new Look(_numbers.Number(desktop), desktop.IsPrivacyBlocked ? [] : _ax.FurtherDown(), _ax.WindowsFromTop(), at);
    }

    private ScreenPrint? TakePrint()
    {
        try { return _vision.TakePrint(); }
        catch { return null; }
    }

    private static void GiveUp(ActiveDraft draft)
    {
        draft.Bridge.Cancel();
        try { draft.Cts.Cancel(); } catch { }
    }

    /// <summary>
    /// An answer whose connection broke after some of its steps were taken. Those count, and the next look shows where
    /// they led: starting over would do them twice, and giving up would leave the task half done.
    /// </summary>
    private static LLMResponseResult AsFarAsItCame(StepRun steps, string model) =>
        new(new ModelPlanResponse { Actions = [.. steps.Story.Select(s => s.Step)] }, 0, model, new LLMTokenUsage());

    /// <summary>What Benson tells the model besides the user's words, all of it.</summary>
    private static string? Notes(string? first, string? second) =>
        string.IsNullOrEmpty(first) ? second : string.IsNullOrEmpty(second) ? first : $"{first}\n{second}";

    private IncomingAnswer OpenAnswer(CancellationToken ct)
    {
        var answer = new IncomingAnswer(ct, closed => Interlocked.CompareExchange(ref _incoming, null, closed));
        Volatile.Write(ref _incoming, answer);
        // Said between the look and now.
        if (HasPendingSteering()) answer.Drop();
        return answer;
    }

    /// <summary>
    /// An answer on its way. Until the first of its steps or words is used it can be dropped, because the screen has
    /// changed or the user has said more; then Benson asks again with what is new, and nothing is lost but the wait.
    /// </summary>
    private sealed class IncomingAnswer : IDisposable
    {
        private const int Open = 0, Used = 1, Dropped = 2;

        private readonly Channel<ActionStep> _steps = Channel.CreateUnbounded<ActionStep>(new UnboundedChannelOptions { SingleReader = true });
        private readonly CancellationTokenSource _request, _taking, _watching = new();
        private readonly Action<IncomingAnswer> _onClose;
        private Task _watch = Task.CompletedTask, _take = Task.CompletedTask;
        private int _fate;

        public IncomingAnswer(CancellationToken task, Action<IncomingAnswer> onClose)
        {
            _onClose = onClose;
            _request = CreateLinkedCtsOrThrowCanceled(task);
            _taking = CreateLinkedCtsOrThrowCanceled(task);
            RequestToken = _request.Token;
        }

        /// <summary>For the request that brings the answer.</summary>
        public CancellationToken RequestToken { get; }

        public bool IsDropped => Volatile.Read(ref _fate) == Dropped;

        /// <summary>Drops the answer as soon as the screen is another one than it was asked about.</summary>
        public void Watch(ScreenWatch screen) => _watch = Task.Run(async () =>
        {
            try
            {
                if (await screen.OutdatedAsync(_watching.Token).ConfigureAwait(false)) Drop();
            }
            // An app that cannot be read right now is no reason to lose the answer.
            catch { }
        });

        /// <summary>Starts taking the steps. They come from <see cref="Add"/>.</summary>
        public void Take(Func<ChannelReader<ActionStep>, Func<Task<bool>>, CancellationToken, Task> take)
        {
            var token = _taking.Token;
            _take = Task.Run(() => take(_steps.Reader, BeginAsync, token), CancellationToken.None);
        }

        public void Add(ActionStep step) => _steps.Writer.TryWrite(step);

        /// <summary>To be called before anything of the answer is used. False when it has been dropped.</summary>
        public bool Use()
        {
            if (Interlocked.CompareExchange(ref _fate, Used, Open) == Dropped) return false;
            _watching.Cancel();
            return true;
        }

        /// <summary>Does nothing once a part of it was used: what has begun is finished first.</summary>
        public void Drop()
        {
            if (Interlocked.CompareExchange(ref _fate, Dropped, Open) == Open) Cancel(_request);
        }

        /// <summary>Stops everything, also what has begun.</summary>
        public void Abandon()
        {
            Cancel(_taking);
            Cancel(_request);
        }

        private async Task<bool> BeginAsync()
        {
            if (!Use()) return false;
            // The steps read the screen through the same object as the watch, so that has to be over first.
            await _watch.ConfigureAwait(false);
            return true;
        }

        /// <summary>The reply is complete, or none will come. Returns when the last step that arrived is dealt with.</summary>
        public async Task FinishAsync()
        {
            Use();
            _steps.Writer.TryComplete();
            _watching.Cancel();
            await _watch.ConfigureAwait(false);
            await _take.ConfigureAwait(false);
        }

        public void Dispose()
        {
            _onClose(this);
            _request.Dispose();
            _taking.Dispose();
        }

        private static void Cancel(CancellationTokenSource source)
        {
            try { source.Cancel(); }
            catch (ObjectDisposedException) { }
        }
    }
}
