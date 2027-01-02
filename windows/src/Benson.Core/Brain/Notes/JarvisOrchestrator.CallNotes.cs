using System.Diagnostics;
using Benson.Core.Audio;
using Benson.Core.State;

namespace Benson.Core.Brain;

/// <summary>
/// Notes during a call, for whoever switched them on: they begin and end with the call. The user is heard through the
/// microphone and the others through what the computer plays. The app that has the call is asked for nothing.
/// </summary>
public sealed partial class JarvisOrchestrator
{
    /// <summary>How often it looks whether there is a call, and during one.</summary>
    internal static readonly TimeSpan CallLook = TimeSpan.FromSeconds(4), CallLookDuring = TimeSpan.FromSeconds(2);
    /// <summary>A call that is gone for less than this was only interrupted.</summary>
    internal static readonly TimeSpan HungUp = TimeSpan.FromSeconds(8);
    /// <summary>So long after the question the app knows whether there is a call.</summary>
    private static readonly TimeSpan CallAnswer = TimeSpan.FromMilliseconds(400);
    /// <summary>With fewer words than this nobody was reached.</summary>
    internal const int FewestWords = 12;

    /// <summary>The switch in the settings.</summary>
    public const string CallNotesTitle = "Take notes in calls";
    public static string CallNotesDetail =>
        $"During a call {AssistantName.Current} writes down what you and the others say, then shows a summary and puts your tasks on your list. It listens on this computer, tells the others apart by voice, and keeps neither sound nor voices. " +
        "Only the text goes to your AI model. Tell the others about it: in many places they have to agree.";

    /// <summary>The shortcut, on the page of the call notes.</summary>
    public const string NotesKeyTitle = "Only this call", NotesKeyDetail = "Press it in a call, and again for the summary. The others hear nothing. Outside a call it starts ramble mode.";

    private readonly CancellationTokenSource _callsEnd = new();
    private Func<bool>? _isInCall;

    /// <summary>Hands on what the computer plays, mono at 16 kHz, until it is disposed. Null: this computer does not give it.</summary>
    public Func<Action<short[]>, IDisposable?>? HearsTheComputer { get; set; }

    /// <summary>The app says how to know that there is a call, once.</summary>
    public void WatchCalls(Func<bool> isInCall)
    {
        _isInCall = isInCall;
        var calls = new CallTurns();
        var offer = new CallOffer();
        _ = Task.Run(async () =>
        {
            try
            {
                while (!_callsEnd.IsCancellationRequested)
                {
                    bool mayOffer = MayOfferNotes;
                    if (_state.TakesNotesInCalls || IsTakingNotes || mayOffer)
                    {
                        // The first question makes it look, the second has the answer (CallWatch).
                        isInCall();
                        await Task.Delay(CallAnswer, _callsEnd.Token).ConfigureAwait(false);
                    }
                    LookAtCall(calls, offer, Stopwatch.GetElapsedTime(0));
                    await Task.Delay(calls.IsOn || _state.OffersNotes ? CallLookDuring : mayOffer ? CallOffer.Look : CallLook, _callsEnd.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    internal void LookAtCall(CallTurns calls, CallOffer offer, TimeSpan now)
    {
        // Switched off it hears nothing, so the notes are over.
        if (IsTakingNotes && !_state.IsWakeListeningEnabled) TellNotes(NoteOrder.Done);
        bool isNoting = IsTakingNotes && _state.Notes is { IsCall: true };
        // Without the setting only notes the user asked for in a call end with it, and now and then they are offered.
        if (!_state.TakesNotesInCalls && !isNoting)
        {
            calls.Forget();
            bool isPossible = MayOfferNotes;
            if (offer.Turn(isPossible && _isInCall?.Invoke() == true, isPossible, now) is not { } shows) return;
            if (shows) _state.CallNotesOfferedAt = DateTimeOffset.Now;
            _state.OffersNotes = shows;
            return;
        }
        _state.OffersNotes = false;
        switch (calls.Turn(_isInCall?.Invoke() == true, isNoting, now))
        {
            case CallTurn.Begin when !IsTakingNotes && !_state.IsMuted:
                if (BeginNotes(isCall: true).IsOn) calls.HasBegun = true;
                break;
            case CallTurn.End:
                TellNotes(NoteOrder.Done);
                break;
        }
    }

    private bool CanTakeNotes => Microphone is not null && (WritesDown is not null || _parakeet.IsModelDownloaded || EarlybirdLocalStt.IsAvailableOnDisk());

    /// <summary>Notes can be offered now, if there is a call. While the card is there only what would make it useless counts.</summary>
    private bool MayOfferNotes =>
        _state is { SuggestsCallNotes: true, TakesNotesInCalls: false, HasCompletedOnboarding: true, IsWakeListeningEnabled: true, IsMuted: false, IsListeningPausedForLock: false, NoteCard: null } &&
        !IsTakingNotes && (_state.OffersNotes ||
            CallOffer.IsDue(_state.CallNotesOfferedAt, DateTimeOffset.Now) && !HasRunningTask && _state.QuestionOnScreen is null && string.IsNullOrWhiteSpace(_state.ReplyCardText) && CanTakeNotes);

    /// <summary>
    /// The shortcut: notes of this call only, whatever the setting says, and once more for the summary. The others in the call
    /// hear nothing of it. Outside a call it is ramble mode.
    /// </summary>
    public async Task NotesKeyPressedAsync()
    {
        if (IsTakingNotes)
        {
            TellNotes(NoteOrder.Done);
            return;
        }
        bool isCall = false;
        if (_isInCall is { } isInCall)
        {
            // The first question makes it look, the second has the answer (CallWatch).
            isInCall();
            await Task.Delay(CallAnswer).ConfigureAwait(false);
            isCall = isInCall();
        }
        if (IsTakingNotes) return;
        var (reply, isOn) = BeginNotes(isCall);
        if (!isCall) Tell(reply);
        // The bar says that notes are taken.
        else if (!isOn) _state.ShowReply(reply, 6, speak: false);
    }

    /// <summary>A button on the card that offers notes, or the same in words. The notes are for this call only.</summary>
    public void AnswerOffer(OfferAnswer answer)
    {
        if (!_state.OffersNotes) return;
        _state.OffersNotes = false;
        if (answer == OfferAnswer.NeverAgain) _state.SuggestsCallNotes = false;
        // The bar says that notes are taken, and in the call nothing is said about it.
        if (answer == OfferAnswer.TakeNotes && BeginNotes(isCall: true) is { IsOn: false } failed) _state.ShowReply(failed.Reply, 6, speak: false);
    }
}

internal enum CallTurn { None, Begin, End }

/// <summary>When the notes of a call begin and end.</summary>
internal sealed class CallTurns
{
    private TimeSpan? _lastSeen;

    public bool IsOn => _lastSeen is not null;
    /// <summary>There were notes of this call. If the user ended them, they do not begin again.</summary>
    public bool HasBegun { get; set; }

    public void Forget() => (_lastSeen, HasBegun) = (null, false);

    public CallTurn Turn(bool isInCall, bool isNoting, TimeSpan now)
    {
        if (isInCall)
        {
            _lastSeen = now;
            HasBegun |= isNoting;
            return HasBegun ? CallTurn.None : CallTurn.Begin;
        }
        if (_lastSeen is not { } seen)
        {
            // Asked for by the user while there was a call that nobody had looked for.
            if (isNoting) _lastSeen = now;
            return CallTurn.None;
        }
        if (now - seen < JarvisOrchestrator.HungUp) return CallTurn.None;
        Forget();
        return isNoting ? CallTurn.End : CallTurn.None;
    }
}
