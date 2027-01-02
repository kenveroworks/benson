namespace Benson.Core.Audio;

/// <summary>
/// The rest of a request while something plays. Speech needs Benson's name then, but not in the middle of a sentence: whoever
/// began with the name and pauses goes on without it, when it can only be them (<see cref="OthersSound.WhereUserGoesOn"/>).
/// </summary>
public sealed partial class WakeAndSttController
{
    /// <summary>Where in the recording something was found to play (guarded by _audioLock).</summary>
    private readonly Queue<long> _playedAt = new();
    private long _lookedWhatPlaysAt;
    /// <summary>What is being heard goes on with a command that was said to Benson by name, and it is the user who says it.</summary>
    private bool _isRest;

    private bool IsRestOfCommandLocked => _isCommandActive ? _isRest && _continues is not null : WhereUserGoesOnLocked() is not null;

    /// <summary>
    /// Asks the system whether something plays when speech begins, and once a second while it goes on: never in a quiet room.
    /// Not on the thread that brings the sound, because it takes a moment.
    /// </summary>
    private void LookWhatPlays(bool speechBegan)
    {
        if (IsOpenMicHeldForMedia is null || IsInCall is null) return;
        long now;
        lock (_audioLock)
        {
            now = _ring.WriteCursor;
            if (!speechBegan && (!_vad.IsFrameSpeech || now - _lookedWhatPlaysAt < 16_000)) return;
            _lookedWhatPlaysAt = now;
        }
        _ = Task.Run(() =>
        {
            if (!IsHeldForMedia) return;
            lock (_audioLock)
            {
                _playedAt.Enqueue(now);
                if (_playedAt.Count > 8) _playedAt.Dequeue();
            }
        });
    }

    /// <summary>Something was found to play in the last four seconds.</summary>
    private bool PlaysNowLocked => _playedAt.Any(at => at >= _ring.WriteCursor - 64_000);

    /// <summary>
    /// How loud what plays is at the microphone, by the seconds before the command that began here. Null when nothing was
    /// found to play by then. A command given in those seconds only makes it seem louder.
    /// </summary>
    private float? PlayedLoudnessLocked(long start)
    {
        // Also from before the place where listening started afresh, because the user is louder than what plays.
        long from = Math.Max(0, start - 64_000);
        // Speech begins a little after the place where its command does.
        return start - from >= 32_000 && _playedAt.Any(at => at >= from && at <= start + 16_000)
            ? SpeechLoudness.Of(_ring.ReadRange(from, start)) : null;
    }

    /// <summary>While something plays: where in the recording the user went on with the command that was just taken.</summary>
    private long? WhereUserGoesOnLocked()
    {
        if (_lastCommitted is not { FromOpenSession: false, Played: { } played } command || Joining is not { } joining ||
            IsInCall?.Invoke() != false || !joining.CanJoin(command.TaskId)) return null;
        double within = joining.WaitsForMore?.Invoke(command.TaskId) == true ? double.PositiveInfinity : CommandJoining.WindowSeconds;
        long from;
        short[] after;
        lock (_audioLock)
        {
            from = Math.Max(command.Cursor, _muteEndCursor);
            after = _ring.ReadRange(from, _ring.WriteCursor);
        }
        return OthersSound.WhereUserGoesOn(after, played, command.Loudness, within) is { } at ? from + at : null;
    }
}
