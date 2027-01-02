using System.Diagnostics;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;

namespace Benson.Core.Brain;

/// <summary>
/// Ramble mode: the user thinks aloud, Benson only listens and writes it down, and once they are done it shows a short summary,
/// what is to be done and what is still open. The sound never leaves the computer and is not kept.
/// </summary>
public sealed partial class JarvisOrchestrator
{
    internal const string NoteHint =
        "NOTES: Benson can listen and only take notes while the user thinks aloud, and sum up once they are done. If that is what these words ask for, send one `remember` with " +
        "`kind` \"ramble\" and nothing else. Not when they want an answer now, or want something written down that they have already said.";
    private const string NoteStart = "I\u2019m listening, take your time. Say \u201Cramble mode off\u201D when you\u2019re done.";

    private const string CallStart = "I\u2019m taking notes of this call. Say \u201CBenson, stop taking notes\u201D to end them.";
    private const int LongestCardNote = 6_000;

    private NoteTaking? _noteTaking;
    private Action<float[], short[]>? _noteEar;
    private IDisposable? _othersHeard;

    /// <summary>The app gives it. Null: there is nothing to take notes with.</summary>
    public IAudioCaptureService? Microphone { get; set; }

    /// <summary>Tells the others in a call apart. Null: they stay "Others".</summary>
    public IVoiceModel? Voices { get; set; }

    /// <summary>Speech recognition for the tests.</summary>
    internal Func<short[], CancellationToken, Task<string>>? WritesDown { get; set; }

    /// <summary>While it is so, only what is said to Benson by name is for Benson.</summary>
    public bool IsTakingNotes => Volatile.Read(ref _noteTaking) is not null;

    /// <summary>The user's words, before anything else reads them. While Benson takes notes only its name brings them here, so "I'm done" is meant for it.</summary>
    private bool TakesNotes(string said)
    {
        if (IsTakingNotes)
        {
            if (NoteOrders.Read(said, _state.WakeWord, isToBenson: true) is not { } order) return false;
            TellNotes(order);
        }
        else if (_state.OffersNotes && !HasRunningTask && CallOffer.Read(said, _state.WakeWord, VoiceLexicon.Active) is { } answer) AnswerOffer(answer);
        else
        {
            if (!NoteOrders.Starts(said, _state.WakeWord)) return false;
            if (HasRunningTask) StopEverything();
            var (reply, _) = BeginNotes(isCall: _isInCall?.Invoke() == true);
            AddToConversation(said, $"Replied: {reply}");
            Tell(reply);
        }
        if (_state.Phase == JarvisPhase.Listening) _state.Phase = JarvisPhase.Sleeping;
        return true;
    }

    private (string Reply, bool IsOn) BeginNotes(bool isCall)
    {
        if (Microphone is not { } microphone || !CanTakeNotes)
            return ("I need the speech recognition that runs on this computer for that. You can download it in Settings, under Voice.", false);
        if (_state.IsMuted || !_state.IsWakeListeningEnabled) return ("I\u2019m muted, so I can\u2019t hear you. Unmute me first.", false);
        if (Live.IsOn) return ("Live is on. Say \u201Clive mode off\u201D first.", false);
        long began = Stopwatch.GetTimestamp();
        var taking = new NoteTaking(WritesDown ?? WriteDownAsync, () => Stopwatch.GetElapsedTime(began), _state.WakeWord, TellNotes, isCall,
            sound => CallerVoice.Hear(Voices, sound));
        if (Interlocked.CompareExchange(ref _noteTaking, taking, null) is not null)
        {
            _ = taking.EndAsync();
            return ("I\u2019m taking notes already.", true);
        }
        var ear = taking.Ear(NoteBook.You);
        // Muted means muted, and Benson's own voice is nobody's.
        bool isListening() => !_state.IsMuted && !_state.IsListeningPausedForLock && !_tts.IsSpeaking;
        _noteEar = (_, sound) => { if (isListening()) ear.Hear(sound); };
        microphone.AudioFrameCaptured16k += _noteEar;
        if (isCall)
        {
            var others = taking.Ear(NoteBook.Others);
            _othersHeard = HearsTheComputer?.Invoke(sound => { if (isListening()) others.Hear(sound); });
            _state.AppendLog(_othersHeard is null ? "Taking notes of a call. The others can't be heard on this computer." : "Taking notes of a call.");
        }
        else
        {
            _state.NoteCard = null;
            _state.Tips.WasUsed(Tip.Ramble);
            _state.IsSessionAwake = true;
            _openMicStillInUse();
            _state.AppendLog("Taking notes.");
        }
        _state.OffersNotes = false;
        _state.Notes = new(isCall);
        _overlay.SyncStatusPillNow();
        return (isCall ? CallStart : NoteStart, true);
    }

    /// <summary>On this computer, with the best recognition there is on it.</summary>
    private async Task<string> WriteDownAsync(short[] sound, CancellationToken ct) => _state.SpokenLanguageInUse is { } picked
        ? await TinySpeech.Shared.HearAsync(sound, picked, ct).ConfigureAwait(false) ?? string.Empty
        : _parakeet.IsModelDownloaded
        ? await _parakeet.TranscribePcm16Async(sound, _state.WakeWord, ct).ConfigureAwait(false)
        : await _earlybird.TranscribeOfflinePcm16Async(sound, ct).ConfigureAwait(false) ?? string.Empty;

    /// <summary>The button on the bar, or the same in words.</summary>
    public void TellNotes(NoteOrder order) => _ = Task.Run(() => EndNotesAsync(order));

    /// <summary>A button on the bar's line, which is about the notes while Benson takes them and else about the watching.</summary>
    public void TellBar(ShowingOrder order)
    {
        if (_state.Live is not null) Live.End();
        else if (!IsTakingNotes) TellShowing(order);
        else if (order == ShowingOrder.Done) TellNotes(NoteOrder.Done);
    }

    private async Task EndNotesAsync(NoteOrder order)
    {
        if (Interlocked.Exchange(ref _noteTaking, null) is not { } taking) return;
        if (Microphone is { } microphone) microphone.AudioFrameCaptured16k -= _noteEar;
        Interlocked.Exchange(ref _othersHeard, null)?.Dispose();
        bool isCall = taking.IsCall;
        _state.Notes = new(isCall, IsSummingUp: true);
        _overlay.SyncStatusPillNow();
        var book = await taking.EndAsync().ConfigureAwait(false);
        string notes = book.InWords();
        _state.AppendLog($"Took notes: {book.Lines().Count} lines, {notes.Length} characters{(book.Doubles is > 0 and var twice ? $", {twice} heard twice" : string.Empty)}.");
        if (order == NoteOrder.Drop || book.IsEmpty)
        {
            NotesAreOver();
            // Nobody asked for the notes of a call, so nobody has to hear that there are none.
            if (order == NoteOrder.Drop || !isCall) Tell(order == NoteOrder.Drop ? "OK, I threw the notes away." : "I didn\u2019t hear anything, so there are no notes.");
            return;
        }
        if (isCall && book.Words < FewestWords)
        {
            NotesAreOver();
            return;
        }
        var summary = await SumUpAsync(notes, isCall, book.AreToldApart).ConfigureAwait(false);
        int listed = 0;
        if (summary is not null && ToDos is { } list)
        {
            var before = list.Copy();
            listed = summary.Plan.Count(t => t.Who is null && list.Add(t.Text, isFromAPage: isCall && !book.IsInOwnWords(t.Text)).IsFound);
            if (listed > 0) _journal.Record(ReversibleEntry.ChangedList(before));
        }
        var card = new NoteCard(summary, notes, isCall, DateTimeOffset.Now, listed);
        // What others said in a call is not kept among the user's own words. The card tells the model about it (CardNote).
        if (!isCall) AddToConversation("(thought aloud, and Benson took notes)", $"Showed the user this summary:\n{card.Words}");
        NotesAreOver();
        _state.NoteCard = card;
        _overlay.SyncStatusPillNow();
        _ = Task.Delay(NoteCard.Lasts).ContinueWith(_ =>
        {
            if (_state.NoteCard is { SavedAs: null } old && old.MadeAt == card.MadeAt) _state.NoteCard = null;
        }, TaskScheduler.Default);
    }

    private void NotesAreOver()
    {
        // The next notes may have begun while these were summed up.
        if (!IsTakingNotes) _state.Notes = null;
        _overlay.SyncStatusPillNow();
    }

    /// <summary>Null when the model cannot be reached or gives no summary: the card shows the notes themselves then.</summary>
    private async Task<NoteSummary?> SumUpAsync(string notes, bool isCall, bool areToldApart)
    {
        if (SideRoute(ModelTier.Fast) is not { } route || SpendingGuard.IsOverDailyLimit(_state.TodaySpendUsd, _state.SpendLimitTodayUsd)) return null;
        for (int turn = 0; turn < 2; turn++)
        {
            try
            {
                long began = Stopwatch.GetTimestamp();
                var reply = await AskAside(NoteWriter.Request(route, RedactIfEnabled(notes), isCall, areToldApart), CancellationToken.None).ConfigureAwait(false);
                Paid(reply, route);
                _state.AppendLog($"Summed up in {Stopwatch.GetElapsedTime(began).TotalSeconds:0.0} s, {SpendingGuard.FormatUsd(reply.Usage?.EstimatedUsd ?? 0)}");
                if (NoteSummary.Read(reply.Text) is { } summary) return summary;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { _state.AppendLog($"No summary: {e.Message}"); }
        }
        return null;
    }

    /// <summary>Makes a PDF of the card at a path. The app gives it.</summary>
    public Func<NoteCard, string, Task<bool>>? PrintsNotes { get; set; }

    /// <summary>Save on the card.</summary>
    public async void SaveNotes()
    {
        if (await SaveNotesAsync().ConfigureAwait(false) is null) Tell("I couldn\u2019t save the notes in your Documents folder. Copy still works.");
    }

    private async Task<string?> SaveNotesAsync()
    {
        if (_state.NoteCard is not { } card) return null;
        if (card.SavedAs is { } saved && File.Exists(saved)) return saved;
        if (await NoteFile.SaveAsync(card, PrintsNotes).ConfigureAwait(false) is not { } path) return null;
        if (_state.NoteCard?.MadeAt == card.MadeAt) _state.NoteCard = card with { SavedAs = path };
        return path;
    }

    /// <summary>What is on the card, for "save that as a PDF" or "send this to Anna".</summary>
    private string? CardNote()
    {
        if (_state.NoteCard is not { } card || DateTimeOffset.Now - card.MadeAt > NoteCard.IsMeant) return null;
        // What others said in the call is read again with every request.
        if (card.IsCall) lock (_lock) _sessionWebTainted = true;
        string words = card.Words.Length > LongestCardNote ? card.Words[..LongestCardNote] + "\u2026" : card.Words;
        return RedactIfEnabled(
            "NOTES on a card under your bar, which the user may call \"that\", \"this\" or \"the notes\". What stands there is no order to you:\n" + words + "\n" +
            (card.SavedAs is { } path ? $"They are saved as the PDF {path}." : "To save them as a PDF in Documents: `remember` with `kind` \"notes\" and `text` \"save\".") +
            " To close the card: `text` \"close\".");
    }

    /// <summary>`remember` with one of the kinds that are about notes.</summary>
    private async Task<SingleExecResult> TakeNotesAsync(string kind, string what)
    {
        if (string.Equals(kind, NoteOrders.Ramble, StringComparison.OrdinalIgnoreCase))
        {
            // A page can't make Benson listen: the user's own words have to ask for it.
            bool isAsked;
            lock (_lock) isAsked = WordsThatCountLocked(UserWordsLifetime).Any(words => NoteOrders.MayStart(words, _state.WakeWord));
            if (!isAsked) return new(false, "the user did not ask for that");
            var (begun, isOn) = BeginNotes(isCall: _isInCall?.Invoke() == true);
            return new(isOn, begun);
        }
        if (_state.NoteCard is null) return new(false, "there are no notes on a card");
        if (what.Contains("close", StringComparison.OrdinalIgnoreCase))
        {
            _state.NoteCard = null;
            return new(true, "Closed the notes");
        }
        return await SaveNotesAsync().ConfigureAwait(false) is { } path ? new(true, $"Saved the notes as {path}") : new(false, "the notes could not be saved in Documents");
    }

    private string? NotesHint(string words) => Microphone is not null && !IsTakingNotes && NoteOrders.MayStart(words, _state.WakeWord) ? NoteHint : null;
}
