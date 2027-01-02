using Benson.Core.Audio;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// "Wait" and "no" while a task runs: Benson begins nothing new while the user is speaking, and an answer does not land on
/// newer words. What the words mean is judged by <see cref="VoiceHoldPolicy"/>.
/// </summary>
public sealed partial class JarvisOrchestrator
{
    private sealed class VoiceHold(Guid task, bool continuesCommand)
    {
        public readonly Guid Task = task;
        /// <summary>The speech began right after the command, so it is held until it ends and goes with it.</summary>
        public readonly bool ContinuesCommand = continuesCommand;
        public readonly long BeganAt = Environment.TickCount64;
        public string Heard = string.Empty;
        public long HeardAt = Environment.TickCount64;
        /// <summary>The words are a correction or a new instruction, and since then they are expected in writing.</summary>
        public long? AwaitedSince;
        public readonly TaskCompletionSource Over = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Between the last word and its transcript nothing is known about it yet.</summary>
    private const int NewerWordsPauseMs = 700;
    private const int NewerWordsLongestMs = 6_000;

    private VoiceHold? _voiceHold;
    private readonly object _showHold = new();
    /// <summary>Sentences with the name in them, said during a task, of which it is not known yet who they are for.</summary>
    private int _notesBeingJudged;

    /// <summary>The user's words are still coming in or being written down. Null without a microphone.</summary>
    public Func<bool>? IsStillHearingWords { get; set; }
    /// <summary>The same, but only for words that are the user's as far as anyone can tell: not what a video says.</summary>
    public Func<bool>? IsHearingUser { get; set; }

    public bool IsVoiceHoldActive { get { lock (_lock) return _voiceHold is not null; } }

    /// <summary>The user is saying something, or what they just said is still being judged. An answer to older words waits for it.</summary>
    public bool IsHearingNewerWords => IsVoiceHoldActive || Volatile.Read(ref _notesBeingJudged) > 0 || IsHearingUser?.Invoke() == true;

    /// <summary>
    /// The first word of the user's speech was written down while a task runs. New steps wait until it is clear what is said.
    /// </summary>
    public void BeginVoiceHold(bool continuingCommand = false)
    {
        if (_state.Phase == JarvisPhase.Confirming) return;
        VoiceHold hold;
        lock (_lock)
        {
            if (_voiceHold is not null || !_hasRunningTask || _isPausedByUser) return;
            _voiceHold = hold = new VoiceHold(_activeTaskId, continuingCommand);
        }
        ShowVoiceHold();
        if (continuingCommand) Arranger.GoesOn();
        _ = FollowAsync(hold);
    }

    private async Task FollowAsync(VoiceHold hold)
    {
        while (!hold.Over.Task.IsCompleted)
        {
            await Task.Delay(100).ConfigureAwait(false);
            JudgeVoiceHold();
        }
    }

    /// <param name="heard">All that was written down since the hold began.</param>
    public void UpdateVoiceHold(string heard)
    {
        string words = heard.Trim();
        lock (_lock)
        {
            if (_voiceHold is not { } hold) return;
            if (words != hold.Heard)
            {
                (hold.Heard, hold.HeardAt) = (words, Environment.TickCount64);
                // The pause was not the end of the sentence.
                if (VoiceHoldPolicy.ContinuesAfterPause(hold.HeardAt - hold.BeganAt)) hold.AwaitedSince = null;
            }
        }
        JudgeVoiceHold();
    }

    private void JudgeVoiceHold()
    {
        // Asked outside the lock: the voice loop calls in here with its own lock held.
        bool isOpen = IsStillHearingWords?.Invoke() == true;
        string? over = null;
        VoiceHold? hold;
        lock (_lock)
        {
            hold = _voiceHold;
            if (hold is null) return;
            long now = Environment.TickCount64;
            if (!_hasRunningTask || hold.Task != _activeTaskId) over = "the task ended";
            else if (hold.AwaitedSince is { } since)
            {
                if (now - since >= (isOpen ? VoiceHoldPolicy.OpenSentenceGraceMs : VoiceHoldPolicy.SteeringGraceMs)) over = "no correction came";
            }
            else
            {
                bool hasEnded = hold.Heard.Length > 0 && now - hold.HeardAt >= VoiceHoldPolicy.EndOfSpeechMs;
                var decision = VoiceHoldPolicy.Decide(hold.Heard, now - hold.BeganAt, hasEnded, _state.WakeWord, needsName: !_state.IsSessionAwake, hold.ContinuesCommand);
                if (decision.Step == VoiceHoldStep.Redirect) hold.AwaitedSince = now;
                else if (decision.Step == VoiceHoldStep.Release) over = decision.Why;
            }
        }
        if (over is not null) EndVoiceHold($"carried on ({over})", only: hold);
    }

    /// <summary>The words were turned away as not meant for Benson: carry on at once.</summary>
    public void VoiceHoldHeardNothingForBenson() => EndVoiceHold("carried on (not meant for Benson)");

    /// <param name="outcome">For the log. Null when the task is over anyway.</param>
    private void EndVoiceHold(string? outcome, VoiceHold? only = null)
    {
        VoiceHold hold;
        lock (_lock)
        {
            if (_voiceHold is not { } now || (only is not null && only != now)) return;
            hold = now;
            _voiceHold = null;
        }
        ShowVoiceHold();
        hold.Over.TrySetResult();
        if (outcome is not null) _state.AppendLog($"Voice: held new steps for {Environment.TickCount64 - hold.BeganAt} ms, {outcome}");
    }

    private void ShowVoiceHold()
    {
        // One after the other, so that the bar ends with what is true now.
        lock (_showHold) _state.IsHoldingForVoice = IsVoiceHoldActive;
        _overlay.SyncStatusPillNow();
    }

    /// <summary>
    /// Before a new step or a new request: waits while the user is speaking, until the words turn out to be for someone else
    /// or what was said has arrived.
    /// </summary>
    private async Task WaitWhileUserSpeaksAsync(CancellationToken ct)
    {
        while (!HasPendingSteering())
        {
            Task over;
            lock (_lock)
            {
                if (_voiceHold is null) return;
                over = _voiceHold.Over.Task;
            }
            await over.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>How long nobody has said anything before a message goes that Benson does not ask about.</summary>
    internal const int QuietBeforeSendingMs = 2_500;
    /// <summary>Somebody else who talks on and on does not hold it back for ever: then Benson asks.</summary>
    private const int LongestWaitToSendMs = 30_000;

    private enum MoreWords { None, ForTheMessage, NoEnd }

    /// <summary>
    /// Before a message goes, or is asked about. A pause is not the end of what the user has to say: what comes after it
    /// belongs to the message, and a card that opened now would miss its first words.
    /// </summary>
    private async Task<MoreWords> MoreIsSaidAsync(StepRun run, int quietMs, CancellationToken ct)
    {
        long began = Environment.TickCount64, heardAt = long.MinValue;
        if (run.Tracker.LastWordAt is { } last) heardAt = began - (long)(DateTimeOffset.UtcNow - last).TotalMilliseconds;
        lock (_lock) heardAt = Math.Max(heardAt, _steeredAt);
        while (true)
        {
            if (HasPendingSteering()) return MoreWords.ForTheMessage;
            long now = Environment.TickCount64;
            if (IsHearingNewerWords) heardAt = now;
            else if (heardAt == long.MinValue || now - heardAt >= quietMs) return MoreWords.None;
            if (now - began >= LongestWaitToSendMs) return MoreWords.NoEnd;
            await Task.Delay(40, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Before an answer is shown. When newer words turn out to be for Benson, the answer is thought over with them instead.
    /// </summary>
    private async Task WaitForNewerWordsAsync(CancellationToken ct)
    {
        long began = Environment.TickCount64;
        long? heardAt = null;
        while (!HasPendingSteering())
        {
            long now = Environment.TickCount64;
            if (IsHearingNewerWords) heardAt = now;
            if (heardAt is not { } last || now - last >= NewerWordsPauseMs || now - began >= NewerWordsLongestMs) return;
            await Task.Delay(40, ct).ConfigureAwait(false);
        }
    }
}
