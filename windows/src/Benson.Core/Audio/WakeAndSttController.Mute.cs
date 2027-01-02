namespace Benson.Core.Audio;

/// <summary>"Mute yourself" counts as soon as it was said, as "stop" does, and not after the sentence was sent off.</summary>
public sealed partial class WakeAndSttController
{
    private bool _isWaitingToMute;
    /// <summary>What the voice pack heard of this command so far, without the name.</summary>
    private string _packHeard = string.Empty;
    /// <summary>When the command began whose "mute" is not about Benson.</summary>
    private double? _mutesSomethingElse;

    /// <summary>Mutes Benson. Set by <see cref="OnOff"/>, like the next one.</summary>
    internal Action? MuteItself { get; set; }
    /// <summary>Whether another app plays something, also into headphones.</summary>
    internal Func<bool>? IsSomethingPlaying { get; set; }
    /// <summary>Whether it moves the guide that is on the screen: a whole command, though it is one word.</summary>
    internal Func<string, bool>? MovesGuide { get; set; }

    private bool HearsWithVoicePack => !_appState.UsesSystemSpeechForCommands && _parakeet.IsModelDownloaded;

    /// <summary>Whether anything may happen on the words so far. What plays may be what is heard.</summary>
    private bool MayActOnLiveWordsLocked(bool isHeld, bool isAnswering) =>
        _capturedViaManualTrigger || _capturedViaPushToTalk || ((!isHeld || IsRestOfCommandLocked) && (_capturedViaWakeWord || !isAnswering));

    private void MuteOnceSaid()
    {
        lock (_stateLock)
        {
            if (_isWaitingToMute || MuteItself is null || SaidMuteLocked() is null) return;
            _isWaitingToMute = true;
        }
        _ = Task.Run(async () =>
        {
            try { await MuteWhenQuietAsync().ConfigureAwait(false); }
            catch (Exception ex) { _appState.AppendLog($"Muting by voice failed: {ex.Message}"); }
            finally { lock (_stateLock) _isWaitingToMute = false; }
        });
    }

    private async Task MuteWhenQuietAsync()
    {
        double? began = null;
        while (true)
        {
            bool isHeld = IsHeldForMedia, isAnswering = IsTtsSpeaking?.Invoke() == true;
            MuteOrder order;
            double unchangedMs, quietMs = 0;
            bool isHeardWell;
            lock (_stateLock)
            {
                began ??= _captureBeganAt;
                if (began != _captureBeganAt || !MayActOnLiveWordsLocked(isHeld, isAnswering) || SaidMuteLocked() is not { } said) return;
                order = said;
                unchangedMs = (NowSeconds() - _lastCommandChangedAt) * 1000;
                isHeardWell = _packHeard.Length > 0 || !HearsWithVoicePack;
            }
            lock (_audioLock)
                if (_vad.HasSpeech) quietMs = (NowSeconds() - _vad.LastSpeechAtSeconds) * 1000;
            // Where others talk or a fan runs it never gets quiet.
            if (quietMs < order.QuietMs() && unchangedMs < order.QuietMs() * 3)
            {
                await Task.Delay(30).ConfigureAwait(false);
                continue;
            }
            if (order == MuteOrder.Alone)
            {
                // One short word: the small model alone may have got it wrong, and with music on it is about the music.
                if (!isHeardWell && await HearWithVoicePackAsync(began.Value).ConfigureAwait(false)) continue;
                if (!isHeardWell || IsSomethingPlaying?.Invoke() == true)
                {
                    lock (_stateLock) _mutesSomethingElse = began;
                    return;
                }
            }
            lock (_stateLock)
                if (began != _captureBeganAt || SaidMuteLocked() is null) return;
            _appState.AppendLog($"Voice: told to mute, done {(quietMs > 0 ? Math.Min(quietMs, unchangedMs) : unchangedMs):0} ms after the last word");
            // Those words were the order: no command, and nothing for the task that is running.
            CancelPendingCaptureForExternalCommand();
            _brain?.VoiceHoldHeardNothingForBenson();
            MuteItself?.Invoke();
            return;
        }
    }

    /// <summary>The words so far, by the model that hears best. False when it heard none, or is not in memory yet.</summary>
    private async Task<bool> HearWithVoicePackAsync(double began)
    {
        if (!_parakeet.IsLoadedInRam) return false;
        var clip = SnapshotCommandAudio();
        if (clip.Length < MinSpeechClipSamples) return false;
        string heard = (await _parakeet.TranscribeWordsAsync(clip, CancellationToken.None).ConfigureAwait(false)).Text;
        lock (_stateLock)
        {
            if (began != _captureBeganAt) return false;
            _packHeard = CleanRefinedTranscript(heard, _appState.WakeWord, _capturedViaWakeWord);
            return _packHeard.Length > 0;
        }
    }

    /// <summary>
    /// How loud the user usually is, to compare these words with. Null where that tells nothing: "mute yourself" is said softly
    /// on purpose, in a meeting or on a call, so there only the voice can speak against it, or somebody who is still talking.
    /// </summary>
    internal static float? LoudnessToCompare(float? usual, string said, string wakeWord) => MuteOrders.Read(said, wakeWord) is null ? usual : null;

    /// <summary>Whether the words so far are the order to mute itself, and not in somebody else's voice. The small model and the voice pack have to agree.</summary>
    private MuteOrder? SaidMuteLocked()
    {
        if (_disposed || !_isCommandActive || _isCommittingCommand || _isLiveDictating || _capturedViaPushToTalk || _mutesSomethingElse == _captureBeganAt) return null;
        var order = MuteOrders.Read(_latestCommandText, _appState.WakeWord);
        if (order is null || IsSomebodyElseTalkingLocked(usual: null)) return null;
        if (_packHeard.Length == 0) return order;
        return MuteOrders.Read(_packHeard, _appState.WakeWord) is not { } heardWell ? null
            : heardWell == MuteOrder.Alone ? heardWell : order;
    }
}
