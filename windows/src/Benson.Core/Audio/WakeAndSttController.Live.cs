using Benson.Core.Abstractions;
using Benson.Core.Live;

namespace Benson.Core.Audio;

/// <summary>The ear in a live talk (<see cref="LiveDesk"/>): it hears the user as ever, also over the voice of Live.</summary>
public sealed partial class WakeAndSttController
{
    private LiveDesk? _live;
    /// <summary>Who keeps the microphone closed: Benson's own voice, the one of Live, or both.</summary>
    private volatile bool _voiceSpeaks, _liveSpeaks;
    /// <summary>The page has moved already for the command that was said last.</summary>
    private volatile bool _hasScrolledForCommand;

    private bool IsLive => _live?.IsOn == true;
    private bool IsLiveSpeaking => _live?.IsSpeaking == true;

    private void FollowLive(LiveDesk live)
    {
        _live = live;
        live.Speaks = MuteForLive;
        live.ListenOver = ListenOver;
        live.AlsoPlaysTo = new LivePlays(_talkOver.Played, _talkOver.OutputOpened);
        live.KeepListening = OpenMicUsed;
    }

    /// <summary>Hiding a reply that is not being spoken opens the microphone as well. The voice of Live may be speaking all the same.</summary>
    public void SetOutputSpeechMuted(bool muted)
    {
        _voiceSpeaks = muted;
        if (muted || !_liveSpeaks) MuteForSpeech(muted);
        _live?.BensonSpeaks(muted);
    }

    /// <returns>True at the end when somebody spoke over it, whose words are heard from the first one.</returns>
    private bool MuteForLive(bool speaks)
    {
        bool wasMuted;
        lock (_audioLock) wasMuted = _isMutedForTts;
        _liveSpeaks = speaks;
        return (speaks || wasMuted && !_voiceSpeaks) && MuteForSpeech(speaks);
    }

    /// <summary>Something said while Live is on: whether anything is to be done about it is decided there.</summary>
    private bool LeftToLive(string said, bool fromOpenSession) => _brain?.LeavesToLive(said, fromOpenSession, _hasScrolledForCommand) == true;

    /// <summary>What the voice of Live plays, for <see cref="TalkOver.TalkOverMonitor"/>.</summary>
    private sealed class LivePlays(LivePlays.Plays played, Action outputOpened) : IReplyListener
    {
        public delegate void Plays(ReadOnlySpan<float> samples, double seconds);

        public void Speaking(string sentence) { }
        public void OutputOpened() => outputOpened();
        public void Played(ReadOnlySpan<float> samples, double seconds) => played(samples, seconds);
    }
}
