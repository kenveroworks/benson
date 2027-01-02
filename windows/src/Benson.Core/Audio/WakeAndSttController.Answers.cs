using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Audio;

/// <summary>What is said while a card waits for an answer: heard early, and shown on the card.</summary>
public sealed partial class WakeAndSttController
{
    /// <summary>Words nothing came of go after this long.</summary>
    private const double CardWordsStayMs = 3_000;

    private CancellationTokenSource? _cardWordsCts;

    /// <summary>
    /// The live words come from a small, quick model that is late and often takes a lone "allow" for another word. So as soon
    /// as the voice pauses, all that was said since the question is heard again: by the speech engine for whole sentences, and
    /// at a card also as one of the expected answers (<see cref="SpokenAnswer"/>). A clear yes turns the button green there and
    /// then, and counts once nothing has followed it for a moment. An answer the live words already gave has closed the card by
    /// then. What else is said about a message has its own way (<see cref="TakeAnswerOnceSaidLocked"/>).
    /// </summary>
    private void HearSpokenAnswer()
    {
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        lock (_stateLock) _spokenAnswerCts = cts;
        var pause = new AnswerPause(NowSeconds());
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(ConfirmationArmDelaySeconds), token).ConfigureAwait(false);
                if (_appState.PendingConfirmation is not { } question) return;
                while (IsStillAsked(question))
                {
                    await Task.Delay(pause.IsQuiet ? 80 : 20, token).ConfigureAwait(false);
                    long asked;
                    string live;
                    double loudAt, now;
                    bool isMuted;
                    lock (_stateLock) (asked, live) = (_messageAnswerStart, _messageAnswer);
                    lock (_audioLock) (now, loudAt, isMuted) = (NowSeconds(), LastSaidAtLocked, _isMutedForTts);
                    // Benson reading its own question out says "allow" too.
                    if (isMuted || IsTtsSpeaking?.Invoke() == true)
                    {
                        pause.Skip(Math.Max(loudAt, now));
                        _appState.YesIsComing(false);
                        continue;
                    }
                    double wordSeconds = now - (pause.Began ?? now) + 0.6;
                    var step = pause.Next(now, loudAt, live);
                    switch (step)
                    {
                        case AnswerPause.Step.WentOn:
                            _appState.YesIsComing(false);
                            break;
                        case AnswerPause.Step.CountYes:
                            TakeYes(question, token);
                            return;
                        case AnswerPause.Step.Hear or AnswerPause.Step.Count:
                            bool isHeld = IsHeldForMedia;
                            var (heard, isSecondHearing) = await HearAnswerAsync(question, asked, live, wordSeconds, isHeld, token).ConfigureAwait(false);
                            if (!IsStillAsked(question)) return;
                            bool isYes = IsClearYes(heard, question.IsMessage, isHeld, _appState.WakeWord, VoiceLexicon.Active, PlainYesNeedsName);
                            if (step == AnswerPause.Step.Hear)
                            {
                                if (isYes) pause.IsYes(isSecondHearing && question.IsMessage ? AnswerPause.MessageMs : AnswerPause.CountMs);
                                bool wentOn;
                                lock (_audioLock) wentOn = LastSaidAtLocked > loudAt;
                                if (!isYes || !wentOn) _appState.YesIsComing(isYes);
                            }
                            else if (question.IsMessage)
                            {
                                if (!isYes || isSecondHearing) break;
                                TakeYes(question, token);
                                return;
                            }
                            else if (await TakeSpokenAnswerAsync(heard, loudAt, isHeld, question, asked, token).ConfigureAwait(false)) return;
                            break;
                    }
                }
            }
            catch (OperationCanceledException) { }
        }, CancellationToken.None);
    }

    /// <summary>When something was last loud enough for speech, or zero.</summary>
    private double LastSaidAtLocked => _vad.HasSpeech ? _vad.LastSpeechAtSeconds : 0;

    /// <summary>What was said since the question. <paramref name="wordSeconds"/>: how far back the last thing said reaches.</summary>
    private async Task<(string Text, bool IsSecondHearing)> HearAnswerAsync(
        PendingConfirmation question, long asked, string live, double wordSeconds, bool isHeld, CancellationToken token)
    {
        short[] all, word;
        lock (_audioLock)
        {
            // From the question on, so that "I would not" before "allow it" still counts.
            long end = _ring.WriteCursor;
            all = _ring.ReadRange(Math.Max(asked, end - (question.IsMessage ? 20 : 8) * 16_000), end, _muteEndCursor);
            word = _ring.ReadRange(Math.Max(asked, end - (long)(wordSeconds * 16_000)), end, _muteEndCursor);
        }
        string? heard = await HearAgainAsync(all, token).ConfigureAwait(false);
        var lexicon = VoiceLexicon.Active;
        async Task<bool> IsAllow() => !_appState.UsesSystemSpeechForCommands && await SpokenLeadIn.IsAllowAsync(word, lexicon, clip => HearAgainAsync(clip, token)).ConfigureAwait(false);
        (string, bool) Allow()
        {
            _appState.AppendLog($"Heard {VoiceTurnPolicy.AnswerForLog(heard ?? string.Empty)} at the question, and \"allow\" when it was heard again");
            return ("Allow", true);
        }
        if (question.IsMessage)
        {
            // Without a speech engine for whole sentences, the live words are all there is.
            if (heard is null) return (live, false);
            // What else is said goes into the message or changes it, so only the strict way of hearing it again counts here. Where a
            // yes needs Benson's name, it would not count.
            return isHeld || PlainYesNeedsName || !IsStillAsked(question) || !SpokenLeadIn.MayBeAtAMessage(heard, word.Length / 16_000.0) ||
                MessageAnswer.Read(heard, _appState.WakeWord, lexicon).Kind is MessageAnswerKind.Yes or MessageAnswerKind.No ||
                !await IsAllow().ConfigureAwait(false) ? (heard, false) : Allow();
        }
        if (isHeld || !_usingEarlybird || word.Length > (SpokenAnswer.LongestSeconds + 1) * 16_000 ||
            question.ButtonNamedIn(heard, _appState.WakeWord) is not null || VoiceTurnPolicy.ConfirmationAnswer(heard, lexicon) is not null ||
            VoiceTurnPolicy.IsPlainYes(heard, _appState.WakeWord, lexicon) || _earlybird.SharedModel() is not { } model) return (heard ?? string.Empty, false);
        (string text, bool isAnswer) = SpokenAnswer.Hear(word, model, lexicon);
        if (isAnswer) return (text, false);
        return !IsStillAsked(question) || SpokenLeadIn.Agree(text, heard ?? string.Empty) || !await IsAllow().ConfigureAwait(false) ? (heard ?? string.Empty, false) : Allow();
    }

    /// <summary>
    /// "Send it" at a message, "allow" or "go ahead" at a card: a yes that nobody starts another sentence with, as they do
    /// with "yes".
    /// </summary>
    internal static bool IsClearYes(string heard, bool isMessage, bool isHeldForMedia, string wakeWord, VoiceLexicon.Resolved lexicon, bool yesNeedsName = false) =>
        isMessage
            ? !isHeldForMedia && MessageAnswer.IsGoAhead(heard, wakeWord, lexicon, yesNeedsName)
            : VoiceTurnPolicy.ConfirmationAnswer(heard, lexicon) == true && VoiceTurnPolicy.IsClearGoAhead(heard, wakeWord, lexicon) &&
              (!isHeldForMedia || VoiceTurnPolicy.ApprovesWhileMediaPlays(heard, wakeWord, lexicon));

    private void TakeYes(PendingConfirmation question, CancellationToken token)
    {
        bool running;
        lock (_stateLock)
        {
            if (token.IsCancellationRequested || !IsStillAsked(question)) return;
            CancelAndDispose(ref _plainYesCts);
            CancelAndDispose(ref _messageAnswerCts);
            _messageAnswer = string.Empty;
            _lastProcessedTranscriptLength = 0;
            running = _isRunning;
        }
        ApproveAsHeard();
        if (running) BeginRecognitionSession();
    }

    /// <summary>
    /// What is said while a card waits shows on the card, word by word, as the words of a command do in the bar: otherwise
    /// nothing tells the user that they are heard before they have finished. The answer itself is taken elsewhere.
    /// </summary>
    private void ShowWordsOnCard()
    {
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        lock (_stateLock)
        {
            if (_disposed || !HearsWithVoicePack) return;
            _cardWordsCts = cts;
        }
        _ = Task.Run(async () =>
        {
            try { await ShowWordsOnCardAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _appState.AppendLog($"Words on the card stopped: {ex.Message}"); }
        }, CancellationToken.None);
    }

    private void StopCardWordsLocked()
    {
        CancelAndDispose(ref _cardWordsCts);
        if (!_isCommandActive) _appState.LiveCaption.Clear();
    }

    private async Task ShowWordsOnCardAsync(CancellationToken token)
    {
        await Task.Delay(TimeSpan.FromSeconds(ConfirmationArmDelaySeconds), token).ConfigureAwait(false);
        var text = new LivePreviewText();
        double lastStart = double.NegativeInfinity, lastPassMs = 0;
        // Where what is being said begins, and where the last thing said was taken.
        long? from = null, taken = null;
        while (true)
        {
            await Task.Delay(40, token).ConfigureAwait(false);
            double begun = NowSeconds(), silenceMs;
            long asked, start, end, onset;
            bool isMuted;
            lock (_stateLock)
            {
                if (token.IsCancellationRequested) return;
                if (_appState.Phase != JarvisPhase.Confirming)
                {
                    StopCardWordsLocked();
                    return;
                }
                asked = _messageAnswerStart;
            }
            lock (_audioLock)
            {
                start = Math.Max(asked, Math.Max(_muteEndCursor, _ring.LastCommittedCursor));
                (end, onset, isMuted) = (_ring.WriteCursor, _lastSpeechOnsetCursor, _isMutedForTts);
                silenceMs = _vad.HasSpeech ? (begun - _vad.LastSpeechAtSeconds) * 1000 : double.PositiveInfinity;
            }
            if (start != taken || silenceMs > CardWordsStayMs)
            {
                (taken, from, text) = (start, null, new LivePreviewText());
                _appState.LiveCaption.Clear();
            }
            // Loading the voice pack takes seconds. Neither Benson's own voice shows nor what a video says.
            if (!_parakeet.IsLoadedInRam || isMuted || IsTtsSpeaking?.Invoke() == true ||
                !LivePreviewPolicy.ShouldStart(
                    (begun - lastStart) * 1000, _appState.LiveCaption.HasText, silenceMs,
                    speechMs: (end - Math.Max(start, onset)) / 16.0, CurrentPowerPolicy().IsConstrained, lastPassMs) ||
                IsHeldForMedia) continue;
            lastStart = begun;
            from ??= Math.Max(start, onset);
            short[] clip;
            lock (_audioLock) clip = _ring.ReadRange(from.Value, end, start);
            if (clip.Length < MinSpeechClipSamples) continue;
            var pass = await _parakeet.TranscribeWordsAsync(clip, token).ConfigureAwait(false);
            lastPassMs = (NowSeconds() - begun) * 1000;
            double seconds = clip.Length / 16_000.0;
            lock (_stateLock)
            {
                if (token.IsCancellationRequested) return;
                if (_appState.Phase != JarvisPhase.Confirming || _messageAnswerStart != asked) continue;
                var words = text.Add(pass.Words.Count > 0 ? pass.Words : WordsOf(pass.Text), seconds);
                _appState.LiveCaption.Update(words.Confirmed, words.Uncertain);
            }
            // On a slow computer the words are left out, and the answer has the voice pack to itself.
            if (lastPassMs > LivePreviewPolicy.LongestPassMs) return;
            if (text.Advance(seconds) is { } dropped) from = end - clip.Length + (long)(dropped * 16_000);
        }
    }

    /// <summary>For a voice pack that gives no times.</summary>
    private static IReadOnlyList<RecognizedWord> WordsOf(string text) =>
        [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => new RecognizedWord(w, 0, 0))];
}
