using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Audio;

/// <summary>
/// Voice ID: where it is on, only the voice that was set up is acted on, with Benson's name or without it. "Stop" and "go to
/// sleep" count from anybody, and so do a key and push-to-talk. The same as on the Mac.
/// </summary>
public sealed partial class WakeAndSttController
{
    private VoiceId VoiceId => _appState.VoiceId;
    private bool IsVoiceIdOn => _appState.UseVoiceId && VoiceId.IsReady;

    /// <summary>Whose voice was heard when. Guarded by _stateLock, as all in here.</summary>
    private readonly RoomVoices _roomVoices = new();
    private bool _followsVoices;
    private bool _recordsVoice;
    /// <summary>The capture, by when it began, whose voice is known to be the user's while they still speak.</summary>
    private double _voiceKnownIn = double.NaN;
    private int _writtenAtLook;
    /// <summary>What was said at the open question and was too short to know the voice by.</summary>
    private (PendingConfirmation Question, List<short[]> Sounds)? _unsureYeses;
    private PendingConfirmation? _checksYesTo;

    private const int VoiceLookMs = 250;
    /// <summary>More of a long sentence than this is not needed to know who says it.</summary>
    private const int VoiceLookSamples = 4 * 16_000;
    private const int MostUnsureYeses = 2;

    private bool DecidesVoiceIdLocked => !_capturedViaManualTrigger && !_capturedViaPushToTalk && IsVoiceIdOn;

    private (long Start, long Now) CommandSpan() { lock (_audioLock) return (_commandStartCursor, _ring.WriteCursor); }

    /// <summary>
    /// Nothing may be done for words that are still being said until the voice is known: anybody can say Benson's name. Where
    /// others talk too, the words so far are partly theirs, and wait for the user's own stretch.
    /// </summary>
    private bool WaitsForVoiceLocked =>
        DecidesVoiceIdLocked && (_voiceKnownIn != _captureBeganAt || _roomVoices.HeardSomeoneElse(CommandSpan().Start));

    /// <summary>Who is talking right now, by Voice ID. Null when it is off or cannot tell.</summary>
    private RoomVoices.Voice? TalkingByVoiceIdLocked => IsVoiceIdOn ? _roomVoices.Talking(CommandSpan().Now) : null;

    /// <summary>Someone else was heard moments ago, and it is not the user who talks now.</summary>
    private bool MayBeTheRoomLocked =>
        IsVoiceIdOn && _roomVoices.HeardSomeoneElse(CommandSpan().Now - 10 * RoomVoices.Window) && TalkingByVoiceIdLocked != RoomVoices.Voice.User;

    // MARK: While somebody is talking

    private bool MustFollowVoicesLocked =>
        !_disposed && _isRunning && !_recordsVoice && IsVoiceIdOn && ((_isCommandActive && !_capturedViaPushToTalk) || _hasRunningTask());

    /// <summary>Runs while there is something that the wrong voice could disturb: words being heard as a command, or a task.</summary>
    private void FollowVoices()
    {
        lock (_stateLock)
        {
            if (_followsVoices || !MustFollowVoicesLocked) return;
            _followsVoices = true;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                for (int look = 0; ; look++)
                {
                    lock (_stateLock)
                    {
                        if (!MustFollowVoicesLocked) return;
                    }
                    CheckVoiceSoFar();
                    if (look % (RoomVoices.EveryMs / VoiceLookMs) == 0) LookWhoIsTalking();
                    await Task.Delay(VoiceLookMs).ConfigureAwait(false);
                }
            }
            catch (Exception ex) { _appState.AppendLog($"Voice ID stopped looking: {ex.Message}"); }
            finally { lock (_stateLock) _followsVoices = false; }
        });
    }

    /// <summary>Whose voice it is, while the words are still being said. Only a clear yes counts here: a word or two wait for the end of the sentence.</summary>
    private void CheckVoiceSoFar()
    {
        double capture;
        lock (_stateLock)
        {
            if (!_isCommandActive || !DecidesVoiceIdLocked || _voiceKnownIn == _captureBeganAt) return;
            capture = _captureBeganAt;
        }
        var said = SnapshotCommandAudio();
        if (VoiceId.Check(said.Length > VoiceLookSamples ? said.AsSpan(^VoiceLookSamples..) : said).Is != VoiceIdCheck.Answer.Yes) return;
        lock (_stateLock)
        {
            if (_isCommandActive && _captureBeganAt == capture) _voiceKnownIn = capture;
        }
    }

    private void LookWhoIsTalking()
    {
        long start, end;
        short[] second;
        lock (_audioLock)
        {
            end = _ring.WriteCursor;
            start = end - RoomVoices.Window;
            if (start <= 0 || end - _lastSpeechCursor >= RoomVoices.Window / 4 || _isMutedForTts) return;
            second = _ring.ReadRange(start, end, _muteEndCursor);
        }
        if (IsTtsSpeaking?.Invoke() == true) return;
        var check = VoiceId.Check(second);
        if (check.Score is not { } score || check.Seconds < RoomVoices.LeastSpeech) return;
        bool isOver = false, isElse = false;
        lock (_stateLock)
        {
            var before = _roomVoices.TalkedLast(end);
            int written = _writtenAtLook;
            _writtenAtLook = _writtenLength;
            _roomVoices.Add(new(start, end, score, check.Seconds));
            switch (_roomVoices.Talking(end))
            {
                case RoomVoices.Voice.SomeoneElse:
                    isElse = true;
                    isOver = _isCommandActive && !_capturedViaPushToTalk && _latestCommandText.Length > 0 && _roomVoices.UserHasStopped(CommandSpan().Start);
                    break;
                case RoomVoices.Voice.User when before == RoomVoices.Voice.SomeoneElse && _brain?.HasRunningTask == true:
                    // The voice detector never closed between them, so this is where the user's words begin.
                    _freshSpeech = (NowSeconds() - 1, Math.Min(written, _writtenLength));
                    break;
            }
        }
        // "Wait" from across the room is not for Benson.
        if (isElse && _brain?.IsVoiceHoldActive == true) _brain.VoiceHoldHeardNothingForBenson();
        if (!isOver) return;
        _appState.AppendLog("Voice ID: you stopped, and others go on talking");
        CommitCommand();
    }

    // MARK: A command

    /// <summary>The user's own stretch of a command that others talked before or after. Null: all of it, as far as one can tell.</summary>
    private short[]? UsersPartOfCommand()
    {
        var (start, now) = CommandSpan();
        (long From, long To)? part;
        lock (_stateLock) part = _roomVoices.UsersPart(start, now);
        if (part is not { } own) return null;
        short[] Audio(long from, long to) { lock (_audioLock) return _ring.ReadRange(from, to, _muteEndCursor); }
        own = RoomVoices.ToPauses(own, (start, now), Audio);
        _appState.AppendLog(FormattableString.Invariant($"Voice ID: others were talking too, {(own.To - own.From) / 16_000.0:0.0} s are yours"));
        return Audio(own.From, own.To);
    }

    /// <summary>Whether a command is in the voice that was set up. The log and the bar say when it is not.</summary>
    private bool IsUsersVoice(short[] said, CallerVoice.Heard? heard, out bool isCertain)
    {
        double? known = VoiceId.SecondsSinceKnown;
        var check = VoiceId.Check(said, heard, learns: true);
        isCertain = check.Is == VoiceIdCheck.Answer.Yes;
        bool isAllowed = check.AllowsCommand(known);
        _appState.AppendLog(check.Summary + (isAllowed && !isCertain ? ", goes on from before" : ""));
        // Somebody else talking in the room needs no answer. One that may have been the user does.
        if (!isAllowed && check.MayHaveBeenTheUser) _appState.ShowBarNote(check.Note, 6);
        return isAllowed;
    }

    private void LeaveOutOtherVoice(bool isRunning)
    {
        lock (_stateLock) DropFinalPassLocked();
        MarkCommandCommitted();
        SpeculativeDraftCancelled?.Invoke();
        OpenMicHeardSideTalk();
        _brain?.VoiceHoldHeardNothingForBenson();
        ResetPhaseToSleepingIfIdle();
        if (isRunning) BeginRecognitionSession();
    }

    // MARK: A yes at a card

    /// <summary>
    /// A spoken yes. With Voice ID on, it counts only in the voice that was set up; otherwise the card stays, says why, and
    /// listens on. A word or two that could be anybody's have to be said again or clicked, unless the question is a small one.
    /// </summary>
    private void ApproveAsHeard()
    {
        if (!IsVoiceIdOn || _appState.PendingConfirmation is not { } question)
        {
            ConfirmationResolved?.Invoke(true);
            return;
        }
        long asked, end, onset;
        lock (_stateLock)
        {
            // Both ways of hearing an answer may have heard this one.
            if (ReferenceEquals(_checksYesTo, question)) return;
            _checksYesTo = question;
            asked = _messageAnswerStart;
        }
        short[] said;
        lock (_audioLock)
        {
            end = _ring.WriteCursor;
            asked = Math.Max(asked, end - 8 * 16_000);
            onset = Math.Max(asked, _lastSpeechOnsetCursor);
            said = _ring.ReadRange(asked, end, _muteEndCursor);
        }
        _ = Task.Run(async () =>
        {
            bool isUsers = false;
            try { isUsers = await IsUsersYesAsync(question, said, lastWords: (int)Math.Min(said.Length, end - onset)).ConfigureAwait(false); }
            catch (Exception ex) { _appState.AppendLog($"Voice ID could not check the answer: {ex.Message}"); }
            lock (_stateLock) if (ReferenceEquals(_checksYesTo, question)) _checksYesTo = null;
            if (!IsStillAsked(question)) return;
            if (isUsers)
            {
                ConfirmationResolved?.Invoke(true);
                return;
            }
            _appState.YesIsComing(false);
            _appState.SoundsLikeYes(false);
            ResetForConfirmation();
        });
    }

    private async Task<bool> IsUsersYesAsync(PendingConfirmation question, short[] said, int lastWords)
    {
        double? known = VoiceId.SecondsSinceKnown;
        // Somebody else may have asked "okay?" just before, so only the words that say yes are looked at.
        var heard = _parakeet.IsLoadedInRam ? await _parakeet.TranscribeWordsAsync(said, CancellationToken.None).ConfigureAwait(false) : HeardSpeech.Nothing;
        var yes = YesWords.In(heard.Words, said.Length, words => SaysYes(words, question));
        short[] sound = yes.Count > 0 ? [.. yes.SelectMany(part => said[part])] : said[^lastWords..];

        var check = VoiceId.Check(sound);
        bool othersTalked = true;
        if (known is { } ago)
            lock (_stateLock) othersTalked = _roomVoices.HeardSomeoneElseTalking(CommandSpan().Now - (long)(ago * 16_000));
        bool counts = check.AllowsApproval(question.IsMinor, known, othersTalked);
        _appState.AppendLog(check.Summary + (counts && check.Is != VoiceIdCheck.Answer.Yes ? ", enough for a small question" : ""));
        if (counts) return true;

        List<short[]> before;
        lock (_stateLock)
        {
            if (_unsureYeses is not { } unsure || !ReferenceEquals(unsure.Question, question)) _unsureYeses = (question, []);
            before = [.. _unsureYeses!.Value.Sounds];
        }
        if (check.Score >= VoiceIdCheck.SurelyNot)
        {
            // With what was said before, there is more to know the voice by.
            foreach (var together in VoiceId.Together(sound, before))
            {
                var all = VoiceId.Check(together);
                if (all.Is != VoiceIdCheck.Answer.Yes) continue;
                _appState.AppendLog(all.Summary + ", together with what was said before");
                return true;
            }
            lock (_stateLock)
            {
                if (_unsureYeses is { } unsure && ReferenceEquals(unsure.Question, question))
                {
                    unsure.Sounds.Add(sound);
                    if (unsure.Sounds.Count > MostUnsureYeses) unsure.Sounds.RemoveAt(0);
                }
            }
        }
        if (IsStillAsked(question))
            _appState.CardTalk = _appState.CardTalk with { Note = check.Is is VoiceIdCheck.Answer.No ? CardTalk.NotKnownByVoiceId : CardTalk.TooShortForVoiceId };
        return false;
    }

    private bool SaysYes(string words, PendingConfirmation question)
    {
        string wakeWord = _appState.WakeWord;
        var lexicon = VoiceLexicon.Active;
        if (question.IsMessage) return MessageAnswer.Read(words, wakeWord, lexicon).Kind == MessageAnswerKind.Yes || MessageAnswer.IsGoAhead(words, wakeWord, lexicon);
        return question.ButtonNamedIn(words, wakeWord) ?? (VoiceTurnPolicy.IsClearGoAhead(words, wakeWord, lexicon) || VoiceTurnPolicy.IsPlainYes(words, wakeWord, lexicon));
    }

    /// <summary>Whoever else is talking changes no message and closes no card. With Voice ID on, a yes among the words needs a voice that is surely the user's.</summary>
    private (bool IsSomebodyElse, bool MayMeanYes) WhoAnswered(short[] pcm, bool hasName, bool mayMeanYes)
    {
        if (!IsVoiceIdOn) return (!hasName && IsSomebodyElse(pcm), mayMeanYes);
        var check = VoiceId.Check(pcm);
        _appState.AppendLog(check.Summary);
        return check.Is switch
        {
            VoiceIdCheck.Answer.Yes => (false, mayMeanYes),
            VoiceIdCheck.Answer.No => (true, false),
            _ => (!hasName && IsSomebodyElse(pcm), false)
        };
    }

    // MARK: Recording the voice

    /// <summary>What is said from now on is read aloud for Voice ID, and no command. False when the microphone is not open.</summary>
    public bool BeginVoiceRecording()
    {
        bool isListening;
        lock (_audioLock) isListening = !_isMutedForTts;
        lock (_stateLock)
        {
            if (_disposed || !_isRunning || _recordsVoice || !isListening || _appState.IsMuted || !_capture.IsRunning) return false;
            _recordsVoice = true;
            if (_isCommandActive) ResetCaptureFieldsLocked();
        }
        ResetPhaseToSleepingIfIdle();
        return true;
    }

    public void EndVoiceRecording()
    {
        lock (_stateLock)
        {
            if (!_recordsVoice) return;
            _recordsVoice = false;
        }
        MarkCommandCommitted();
        BeginRecognitionSession();
    }

    public long RecordingCursor { get { lock (_audioLock) return _ring.WriteCursor; } }

    public short[] RecordedSince(long cursor) { lock (_audioLock) return _ring.ReadRange(cursor, _ring.WriteCursor); }
}

/// <summary>Where in what was said at a card the yes is.</summary>
internal static class YesWords
{
    /// <summary>The times of the words are not exact, and a soft first sound comes before the first of them.</summary>
    private const double SecondsBefore = 0.2, SecondsAfter = 0.3;
    /// <summary>In a longer pause between two words somebody else may have talked.</summary>
    private const double LongestPause = 0.5;

    /// <summary>
    /// The last words that say yes and nothing else, or else the last thing said. A question before them is no part of the
    /// yes, also when it ends in "okay?". Empty when nothing tells where the words are.
    /// </summary>
    internal static IReadOnlyList<Range> In(IReadOnlyList<RecognizedWord> words, int samples, Func<string, bool> isYes)
    {
        int from = 0;
        for (int i = 0; i < words.Count - 1; i++)
            if (words[i].Text.IndexOfAny(['?', '\uFF1F', '\u061F']) >= 0) from = i + 1;
        for (int i = from; i < words.Count; i++)
            if (isYes(string.Join(' ', words.Skip(i).Select(w => w.Text)))) return Pieces(words, i, samples);
        return [.. Pieces(words, 0, samples).TakeLast(1)];
    }

    private static List<Range> Pieces(IReadOnlyList<RecognizedWord> words, int first, int samples)
    {
        var said = new List<(double From, double To)>();
        foreach (var word in words.Skip(first))
            if (said.Count > 0 && word.Start - said[^1].To <= LongestPause) said[^1] = (said[^1].From, Math.Max(said[^1].To, word.End));
            else said.Add((word.Start, Math.Max(word.Start, word.End)));
        var pieces = new List<Range>();
        // What was said before the first of them is not part of it.
        double earliest = first > 0 ? words[first - 1].End : 0;
        foreach (var (start, end) in said)
        {
            int from = (int)(Math.Min(start, Math.Max(earliest, start - SecondsBefore)) * 16_000), to = (int)Math.Min(samples, (end + SecondsAfter) * 16_000);
            from = Math.Max(0, from);
            earliest = end;
            if (from < to) pieces.Add(from..to);
        }
        return pieces;
    }
}
