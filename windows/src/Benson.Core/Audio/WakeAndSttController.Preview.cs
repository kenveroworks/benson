namespace Benson.Core.Audio;

/// <summary>The words in the bar while they are being said (<see cref="LivePreviewText"/>).</summary>
public sealed partial class WakeAndSttController
{
    private CancellationTokenSource? _previewCts;
    /// <summary>When the words in the bar changed last. The voice pack hears words that the engine that listens all the time misses.</summary>
    private double _packHeardAt = double.NegativeInfinity;

    private void StartLivePreviewLocked()
    {
        StopLivePreviewLocked();
        if (_disposed || !HearsWithVoicePack) return;
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        // Taken now: a command that is over at once has disposed of the source before the task begins.
        var ct = cts.Token;
        _ = Task.Run(async () =>
        {
            try { await PreviewAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _appState.AppendLog($"Live words stopped: {ex.Message}"); }
        }, CancellationToken.None);
    }

    /// <summary>The command is over, and its words with it.</summary>
    private void StopLivePreviewLocked()
    {
        CancelAndDispose(ref _previewCts);
        _packHeard = string.Empty;
        _packHeardAt = double.NegativeInfinity;
        _appState.LiveCaption.Clear();
    }

    private async Task PreviewAsync(CancellationToken token)
    {
        var text = new LivePreviewText();
        double lastStart = double.NegativeInfinity, lastPassMs = 0;
        // Where the window starts, past the name once it was found and past settled words of a long command.
        long? from = null;
        bool foundName = false;
        while (true)
        {
            await Task.Delay(40, token).ConfigureAwait(false);
            // Loading it takes seconds, and the first command loads it anyway.
            if (!_parakeet.IsLoadedInRam) continue;
            bool isHeld = IsHeldForMedia;
            bool isAnswering = IsTtsSpeaking?.Invoke() == true;
            bool viaName, mayShow;
            lock (_stateLock)
            {
                if (token.IsCancellationRequested || !_isCommandActive) return;
                if (_isLiveDictating || _isLiveScrollingPure) continue;
                viaName = _capturedViaWakeWord;
                // Not until the voice pack heard the name too, otherwise.
                mayShow = MayActOnLiveWordsLocked(isHeld, isAnswering);
            }
            if (!mayShow && !viaName) continue;

            short[] clip;
            long end;
            double begun = NowSeconds();
            lock (_audioLock)
            {
                end = _ring.WriteCursor;
                long start = from ?? _commandStartCursor;
                if (!LivePreviewPolicy.ShouldStart(
                        (begun - lastStart) * 1000, _appState.LiveCaption.HasText,
                        silenceMs: _vad.HasSpeech ? (begun - _vad.LastSpeechAtSeconds) * 1000 : double.PositiveInfinity,
                        speechMs: (end - Math.Max(start, _lastSpeechOnsetCursor)) / 16.0,
                        CurrentPowerPolicy().IsConstrained, lastPassMs)) continue;
                clip = _ring.ReadRange(start, end, Math.Max(_muteEndCursor, _ring.LastCommittedCursor));
            }
            lastStart = begun;
            if (clip.Length < MinSpeechClipSamples) continue;

            var pass = await _parakeet.TranscribeWordsAsync(clip, token).ConfigureAwait(false);
            lastPassMs = (NowSeconds() - begun) * 1000;
            long clipStart = end - clip.Length;
            string wakeWord = _appState.WakeWord;
            if (lastPassMs <= LivePreviewPolicy.LongestPassMs && !foundName && from is null && WakeWordAudioCut.CutSamples(pass.Words, wakeWord, clip.Length, leadingOnly: !viaName) is { } cut)
            {
                // Heard with the name in front, the first word comes out wrong ("switched to Slack").
                foundName = true;
                clipStart += cut;
                from = clipStart;
                clip = clip[cut..];
                double again = NowSeconds();
                pass = clip.Length < MinSpeechClipSamples ? HeardSpeech.Nothing : await _parakeet.TranscribeWordsAsync(clip, token).ConfigureAwait(false);
                lastPassMs = Math.Max(lastPassMs, (NowSeconds() - again) * 1000);
            }
            double seconds = clip.Length / 16_000.0;
            var said = pass.Text.Length == 0 ? null : WordsWithoutName(pass, wakeWord, viaName, foundName);
            string before = text.Said;
            var shown = said is null ? (LivePreviewText.Display?)null : text.Add(said, seconds);
            lock (_stateLock)
            {
                if (token.IsCancellationRequested || !_isCommandActive) return;
                if (said is not null) _packHeard = string.Join(' ', said.Select(w => w.Text));
                if (text.Said != before) _packHeardAt = NowSeconds();
                if (shown is { } words && (mayShow || foundName)) _appState.LiveCaption.Update(words.Confirmed, words.Uncertain);
            }
            if (mayShow) ActEarly(text.Said);
            MuteOnceSaid();
            if (lastPassMs > LivePreviewPolicy.LongestPassMs) return;
            if (text.Advance(seconds) is { } dropped) from = clipStart + (long)(dropped * 16_000);
        }
    }

    /// <summary>The pass's words without a name the cut did not find (nothing said after it yet, or an odd spelling).</summary>
    private static IReadOnlyList<RecognizedWord> WordsWithoutName(HeardSpeech pass, string wakeWord, bool viaName, bool isCut)
    {
        // A voice pack that gives no times.
        var words = pass.Words.Count > 0 ? pass.Words : WordsOf(pass.Text);
        if (isCut) return words;
        int left = CleanRefinedTranscript(pass.Text, wakeWord, viaName).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return [.. words.Skip(Math.Max(0, words.Count - left))];
    }
}
