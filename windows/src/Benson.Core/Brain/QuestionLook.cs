using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>
/// Looks whether an app asks something before it closes or leaves what it should. It runs beside whatever comes next, so nothing
/// waits for it, and the next command ends it. Only when there is such a question does Benson come back.
/// </summary>
internal sealed class QuestionLook(QuestionLook.Means means)
{
    internal sealed record Means
    {
        /// <summary>What the app asks now.</summary>
        public required Func<int, Task<AppQuestion?>> Question { get; init; }
        /// <summary>Presses that button of it. False when the app no longer asks this, or goes on asking.</summary>
        public required Func<string, AppQuestion, int, Task<bool>> Press { get; init; }
        /// <summary>Benson is at nothing else, and nobody is saying anything.</summary>
        public required Func<bool> IsFree { get; init; }
        /// <summary>When Benson last asked the user something. The question may have been this one already.</summary>
        public required Func<DateTimeOffset?> LastAsked { get; init; }
        /// <summary>Whether cards come at all: the user can switch them off.</summary>
        public required Func<bool> AsksOnCards { get; init; }
        /// <summary>
        /// Shows the card until it is answered, or until the look ends. True is a yes. Null is no answer to the app: the user wants
        /// something else, or something else came first.
        /// </summary>
        public required Func<SafetyRisk, CancellationToken, Task<bool?>> Ask { get; init; }
        /// <summary>Says it in the bar, and the next words are the answer.</summary>
        public required Action<string> Say { get; init; }
        /// <summary>What came of it, for the log and for what the model remembers.</summary>
        public required Action<string> Note { get; init; }
        public Func<DateTimeOffset> Now { get; init; } = static () => DateTimeOffset.UtcNow;
        public Func<double, CancellationToken, Task> Sleep { get; init; } = static (seconds, ct) => Task.Delay(TimeSpan.FromSeconds(seconds), ct);
    }

    /// <summary>How long a question may take to come. A page is asked first whether it has one.</summary>
    internal const double Seconds = 3;
    /// <summary>How long it waits for its turn after that, while a task goes on or the user is talking.</summary>
    internal const double Patience = 120;

    private CancellationTokenSource? _running;
    /// <summary>The app that asked something at the last look. 0 when there was none, or when it has been answered.</summary>
    private int _asking;

    /// <param name="command">The words this is done for. Empty when they were not the user's own.</param>
    /// <returns>The look, until it is over. Nothing has to wait for it.</returns>
    public Task Begin(int pid, string command)
    {
        var cts = new CancellationTokenSource();
        var began = means.Now();
        Interlocked.Exchange(ref _running, cts)?.Cancel();
        return Task.Run(async () =>
        {
            try { await RunAsync(pid, command, began, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>Whether this app asked something at the last look, and nobody knows of an answer. It may still ask it.</summary>
    public bool WasAsking(int pid) => pid != 0 && Volatile.Read(ref _asking) == pid;

    /// <summary>Something else comes first. What the app asks stays for the user to answer.</summary>
    public void End() => Interlocked.Exchange(ref _running, null)?.Cancel();

    private async Task RunAsync(int pid, string command, DateTimeOffset began, CancellationToken ct)
    {
        // To quit, a browser asks for one page after the other.
        while (await FoundAsync(pid, ct).ConfigureAwait(false) is { } asked && !(means.LastAsked() >= began))
        {
            if (!await PutAsync(asked, pid, command, ct).ConfigureAwait(false)) return;
            began = means.Now();
        }
    }

    /// <summary>The question, once it is Benson's turn to talk about it.</summary>
    private async Task<AppQuestion?> FoundAsync(int pid, CancellationToken ct)
    {
        double Since(DateTimeOffset then) => (means.Now() - then).TotalSeconds;
        var began = means.Now();
        var asked = await means.Question(pid).ConfigureAwait(false);
        while (asked is null)
        {
            if (Since(began) >= Seconds)
            {
                Interlocked.CompareExchange(ref _asking, 0, pid);
                return null;
            }
            await means.Sleep(Since(began) < 1 ? 0.08 : 0.2, ct).ConfigureAwait(false);
            asked = await means.Question(pid).ConfigureAwait(false);
        }
        Volatile.Write(ref _asking, pid);
        // A task that goes on may answer it, and what the user is saying may be about it.
        var seen = means.Now();
        bool hasWaited = false;
        while (!means.IsFree())
        {
            if (Since(seen) >= Patience) return null;
            await means.Sleep(0.15, ct).ConfigureAwait(false);
            hasWaited = true;
        }
        if (hasWaited) asked = await means.Question(pid).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return asked;
    }

    /// <summary>True when the app went on, so that it may ask the next thing.</summary>
    private async Task<bool> PutAsync(AppQuestion asked, int pid, string command, CancellationToken ct)
    {
        if (asked.Choice is not { } choice || (asked.NeedsYes(choice, command) && !means.AsksOnCards()))
        {
            means.Say(asked.InWords);
            return false;
        }
        if (!asked.NeedsYes(choice, command)) return await PressAsync(choice.Goes, asked, pid, "as the user had asked", ct).ConfigureAwait(false);

        // The card goes when the user answers in the app itself.
        using var isOver = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watch = AnsweredThereAsync(asked, pid, isOver);
        var answer = await means.Ask(asked.Risk(choice), isOver.Token).ConfigureAwait(false);
        isOver.Cancel();
        // They have stopped, want something else, or have answered it themselves.
        if (await watch.ConfigureAwait(false) || answer is not { } isYes) return false;
        ct.ThrowIfCancellationRequested();
        return await PressAsync(isYes ? choice.Goes : choice.Stays, asked, pid, $"because the user said {(isYes ? "yes" : "no")}", ct).ConfigureAwait(false) && isYes;
    }

    private async Task<bool> AnsweredThereAsync(AppQuestion asked, int pid, CancellationTokenSource isOver)
    {
        try
        {
            // An app that is slow to answer can seem to ask nothing for once.
            for (int missed = 0; missed < 2;)
            {
                await means.Sleep(0.25, isOver.Token).ConfigureAwait(false);
                missed = asked.Equals(await means.Question(pid).ConfigureAwait(false)) ? 0 : missed + 1;
            }
            isOver.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) { return false; }
        isOver.Cancel();
        Interlocked.CompareExchange(ref _asking, 0, pid);
        return true;
    }

    private async Task<bool> PressAsync(string button, AppQuestion asked, int pid, string why, CancellationToken ct)
    {
        bool isPressed = await means.Press(button, asked, pid).ConfigureAwait(false);
        if (isPressed) Interlocked.CompareExchange(ref _asking, 0, pid);
        ct.ThrowIfCancellationRequested();
        means.Note($"\"{asked.Parts.Question}\": {(isPressed ? "Benson pressed" : "the app did not take a press on")} \"{button}\", {why}");
        return isPressed;
    }
}
