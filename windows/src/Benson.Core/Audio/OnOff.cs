using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Audio;

/// <summary>
/// Turning Benson on and off, and muting it. "Off" is the same switch as Listening in Settings: the microphone is off, for
/// the name too, and the bar is gone. Muted, only the microphone is off: a task goes on, a command that was just said is
/// still done, the bar stays and you can type.
/// </summary>
public sealed class OnOff
{
    /// <summary>What it needs of the app around it.</summary>
    public sealed record Surroundings
    {
        public required Func<bool> HasMicrophone { get; init; }
        public required Func<bool> IsSpeaking { get; init; }
        public required Func<bool> IsTyping { get; init; }
        /// <summary>Opens or closes the bar to type in. Closed, the app it was opened over gets the keyboard back.</summary>
        public required Action<bool> ShowTyping { get; init; }
        /// <summary>Whether another app plays something, also into headphones. False where nobody can tell.</summary>
        public Func<bool> IsSomethingPlaying { get; init; } = () => false;
        /// <summary>The mute key is only taken from other apps while Benson is on.</summary>
        public Action<bool>? SetMuteKeyActive { get; init; }
    }

    /// <param name="IsListeningOn">The Listening switch in Settings.</param>
    /// <param name="IsAwake">Listening without the name.</param>
    /// <param name="IsBusy">Hearing a command, thinking, working, answering or asking something.</param>
    public readonly record struct Situation(bool IsListeningOn = true, bool IsAwake = false, bool IsBusy = false, bool IsMuted = false);

    private readonly AppState _state;
    private readonly WakeAndSttController _voice;
    private readonly JarvisOrchestrator _brain;
    private readonly Surroundings _around;
    /// <summary>Muted when it was turned off, so muted when the key turns it on again. The switch in Settings starts anew.</summary>
    private bool _comesBackMuted;

    public OnOff(AppState state, WakeAndSttController voice, JarvisOrchestrator brain, Surroundings around)
    {
        (_state, _voice, _brain, _around) = (state, voice, brain, around);
        (brain.MuteMicrophone, brain.UnmuteMicrophone, brain.IsSomethingPlaying) = (Mute, Unmute, around.IsSomethingPlaying);
        (voice.MuteItself, voice.IsSomethingPlaying, voice.MovesGuide) = (Mute, around.IsSomethingPlaying, said => brain.ReadGuideOrder(said) is not null);
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppState.IsWakeListeningEnabled)) _comesBackMuted = false;
            if (e.PropertyName is nameof(AppState.Phase) or nameof(AppState.IsSessionAwake) or nameof(AppState.IsMuted) or nameof(AppState.IsWakeListeningEnabled)
                or nameof(AppState.PendingConfirmation) or nameof(AppState.IsListeningPausedForLock)) SyncMuteKey();
        };
        brain.TaskFinished += _ => SyncMuteKey();
        SyncMuteKey();
    }

    /// <summary>Waiting for its name is off: the key then starts it.</summary>
    public static bool IsOnIn(Situation now) => now.IsBusy || now.IsMuted || (now.IsListeningOn && now.IsAwake);

    /// <summary>What the key does now. Without a microphone "on" is the bar to type in, and the same key closes that.</summary>
    public static bool TurnsOff(Situation now, bool isTyping, bool hasMicrophone) => IsOnIn(now) || (isTyping && !hasMicrophone);

    private Situation Now => new(
        IsListeningOn: _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock,
        IsAwake: _state.IsSessionAwake,
        IsBusy: _brain.HasRunningTask || _state.PendingConfirmation is not null || _around.IsSpeaking()
                || _state.Phase is JarvisPhase.Listening or JarvisPhase.Thinking or JarvisPhase.Acting or JarvisPhase.Confirming,
        IsMuted: _state.IsMuted);

    public bool IsOn => IsOnIn(Now);

    private void SyncMuteKey() => _around.SetMuteKeyActive?.Invoke(IsOn);

    public void OnOffPressed()
    {
        bool isTyping = _around.IsTyping();
        if (IsOn || TurnsOff(Now, isTyping, _around.HasMicrophone())) TurnOff(isTyping);
        else TurnOn();
    }

    public void MutePressed()
    {
        if (!IsOn) return;
        if (_state.IsMuted) Unmute();
        else Mute();
    }

    /// <summary>Listens at once, and until it is turned off. Muted, it does all of that but listen.</summary>
    private void TurnOn()
    {
        bool staysMuted = _comesBackMuted;
        _state.IsMuted = false;
        _state.BarNote = null;
        if (staysMuted)
        {
            _state.IsListeningPausedForLock = false;
            _state.IsWakeListeningEnabled = true;
            _state.IsSessionAwake = true;
            _state.StaysOn = true;
            Mute();
            return;
        }
        if (!_around.HasMicrophone())
        {
            // As it is on a computer that never had one: the bar stays, and it listens as soon as there is one.
            _state.IsWakeListeningEnabled = true;
            _around.ShowTyping(true);
            return;
        }
        Listen(staysOn: true);
    }

    /// <summary>Everything stops: the task, a question (that is a No) and the microphone.</summary>
    private void TurnOff(bool isTyping)
    {
        if (isTyping) _around.ShowTyping(false);
        _state.AppendLog("Turned off with the keyboard");
        _brain.SleepListening();
        _brain.Desk.End();
        _brain.Errands?.StopAll();
        bool wasMuted = _state.IsMuted;
        _state.IsMuted = false;
        _state.IsWakeListeningEnabled = false;
        _comesBackMuted = wasMuted;
        _voice.Stop();
        _voice.ClearMicFailure();
        _voice.ForgetCaller();
        _state.ShowBarNote(_state.OnOffKeys is { } keys ? $"Off. Press {keys.Name} to turn on" : "Off");
    }

    /// <summary>Also what "mute yourself" does (<see cref="MuteOrders"/>, and <c>mute_self</c> for all that is said another way).</summary>
    public void Mute()
    {
        if (_state.IsMuted) return;
        _state.IsMuted = true;
        _voice.StopAfterCommand();
        _state.AppendLog("Microphone muted");
    }

    /// <summary>Listens again, without the name. With a question open, for the answer.</summary>
    public void Unmute()
    {
        bool staysOn = _state.StaysOn;
        _state.IsMuted = false;
        _state.AppendLog("Microphone on again");
        if (_state.PendingConfirmation is null)
        {
            Listen(staysOn);
            return;
        }
        Open(() =>
        {
            _voice.Start();
            _voice.ResetForConfirmation();
        });
    }

    /// <summary>Benson's mark on the bar was clicked while it does not listen.</summary>
    public void VoiceTapped()
    {
        if (_state.IsMuted) Unmute();
        else Open(_voice.TriggerManualListen);
    }

    private void Listen(bool staysOn) => Open(() => _voice.Listen(staysOn));

    private void Open(Action listen)
    {
        // The bar says what is wrong with the microphone.
        try { listen(); }
        catch (Exception ex) { _state.AppendLog($"Audio capture start failed: {ex.Message}"); }
    }
}
