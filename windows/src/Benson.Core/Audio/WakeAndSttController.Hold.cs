using Benson.Core.Brain;
using Benson.Core.Models;

namespace Benson.Core.Audio;

/// <summary>Speech while a task runs. It holds new steps until it is clear who it is for, see <see cref="VoiceHoldPolicy"/>.</summary>
public sealed partial class WakeAndSttController
{
    private JarvisOrchestrator? _brain;
    /// <summary>When speech last began, and how much was written down by then. Null once it can no longer start a hold.</summary>
    private (double At, int WrittenBefore)? _freshSpeech;
    /// <summary>How long the live transcript is.</summary>
    private int _writtenLength;
    /// <summary>Where in the live transcript the words begin that new steps wait for.</summary>
    private int _heldFrom;
    private double _lastCommitAt = double.NegativeInfinity;

    private bool IsHeldForMedia => _appState.RequireWakeWordDuringMedia && (IsOpenMicHeldForMedia?.Invoke() ?? false);

    /// <summary>The user's words are still coming in, or their last ones for the task are still being written down.</summary>
    private bool IsStillHearingWords()
    {
        lock (_stateLock) return (_isCommandActive && _latestCommandText.Length > 0) || !_steeringRefine.IsCompleted;
    }

    /// <summary>The same, but only for words that are the user's as far as anyone can tell: not what a video says.</summary>
    private bool IsHearingUser()
    {
        bool mayBeVideo = IsHeldForMedia;
        lock (_stateLock)
        {
            if (_isCommandActive && !_capturedViaWakeWord && !_capturedViaManualTrigger && !_capturedViaPushToTalk &&
                ((mayBeVideo && !IsRestOfCommandLocked) || !IsVoiceIdOn && IsSomebodyElseTalkingLocked())) return false;
            if (TalkingByVoiceIdLocked == RoomVoices.Voice.SomeoneElse) return false;
        }
        return IsStillHearingWords();
    }

    /// <summary>A command is being made out or handed over. A question that came up now would throw it away.</summary>
    private bool IsTakingWords()
    {
        lock (_stateLock) return _isCommittingCommand || _commandsBeingTaken > 0;
    }

    /// <summary>
    /// Speech began. By itself it holds nothing: noise, a cough and the end of the command's own last word open the voice
    /// detector too, so the first word that is written down decides.
    /// </summary>
    private void NoteSpeechBegan()
    {
        bool isHeld = _brain?.IsVoiceHoldActive == true, isAnswering = IsTtsSpeaking?.Invoke() == true;
        lock (_stateLock)
        {
            if (!isHeld) _freshSpeech = isAnswering ? null : (NowSeconds(), _writtenLength);
        }
    }

    /// <summary>Whether words from the open mic say too little to be for the task. What is noise lets the task go on.</summary>
    private bool IsNoiseForTask(string words, bool fromOpenSession)
    {
        if (!fromOpenSession || !VoiceTurnPolicy.IsNoiseMidTask(words, _appState.WakeWord)) return false;
        _brain?.VoiceHoldHeardNothingForBenson();
        return true;
    }

    /// <summary>The live transcript begins anew.</summary>
    private void BeginTranscriptLocked()
    {
        _writtenLength = _heldFrom = 0;
        if (_freshSpeech is { } speech) _freshSpeech = (speech.At, 0);
    }

    /// <summary>Tells the task about words that are said while it runs, from the first one on.</summary>
    /// <param name="written">The live transcript.</param>
    private void HearDuringTask(string written)
    {
        if (_brain is not { } brain) return;
        if (brain.IsVoiceHoldActive)
        {
            int from;
            lock (_stateLock)
            {
                _writtenLength = written.Length;
                if (written.Length < _heldFrom) _heldFrom = 0;
                from = _heldFrom;
            }
            brain.UpdateVoiceHold(written[from..]);
            return;
        }

        bool isWorking = brain.HasRunningTask && _appState.Phase != JarvisPhase.Confirming && IsTtsSpeaking?.Invoke() != true;
        bool isHeld = IsHeldForMedia;
        string heard;
        bool continues;
        lock (_stateLock)
        {
            _writtenLength = written.Length;
            if (!isWorking || _freshSpeech is not { } speech) return;
            bool needsName = !_appState.IsSessionAwake || (isHeld && !IsRestOfCommandLocked);
            int from = speech.WrittenBefore <= written.Length ? speech.WrittenBefore : 0;
            heard = written[from..];
            continues = !_isSomebodyElse && (_continues ?? CommandStillOpenLocked()) is not null;
            int? msAfterCommand = double.IsFinite(_lastCommitAt) ? (int)Math.Round((speech.At - _lastCommitAt) * 1000) : null;
            if (!VoiceHoldPolicy.ShouldStartHold(heard, msAfterCommand, _appState.WakeWord, needsName, continues)) return;
            // In a busy room the words wait until it is clear whose they are.
            if (MayBeTheRoomLocked) return;
            _freshSpeech = null;
            _heldFrom = from;
        }
        brain.BeginVoiceHold(continues);
        brain.UpdateVoiceHold(heard);
    }
}
