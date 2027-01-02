using System.Diagnostics;
using Benson.Core.Live;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;

namespace Benson.Core.State;

public sealed partial class AppState
{
    private LiveSign? _live;

    /// <summary>The user talks with Benson live (<see cref="LiveDesk"/>).</summary>
    public LiveSign? Live { get => _live; set => SetField(ref _live, value); }

    /// <summary>"Live". Off unless the user turns it on.</summary>
    public bool UsesLive { get => _settings.UsesLive; set { if (_settings.UsesLive != value) { _settings.UsesLive = value; Persist(); OnPropertyChanged(); } } }

    public LiveModel LiveModel
    {
        get => LiveModels.Parse(_settings.LiveModel);
        set { if (LiveModel != value) { _settings.LiveModel = value.Id(); Persist(); OnPropertyChanged(); } }
    }

    /// <summary>Which voices there are, and what the picked one goes through.</summary>
    public LiveOffer LiveOffer => new(UsesPro, HasOpenRouterKey, LiveModel);

    /// <summary>Asked about everything Benson has to say. True: Live tells it, so Benson itself does not speak.</summary>
    internal Func<string, bool, bool>? LiveTells { get; set; }

    /// <summary>What Benson itself speaks with. In a talk with a live model that one has the voice, and with Voxtral it is Voxtral's.</summary>
    public DarianVoiceChoice SpokenVoice => Live is { } live ? live.Voice ?? DarianVoiceChoice.Off : VoiceReplyChoice;

    /// <summary>What is said while something is done. In Live, not when the user sees what comes of it.</summary>
    public bool SpeaksAloud => SpokenVoice != DarianVoiceChoice.Off && Live?.IsQuiet != true;

    /// <summary>A reply is heard, from Benson or from the live model, and need not be read as well.</summary>
    private bool HasVoice => SpokenVoice != DarianVoiceChoice.Off || Live?.Tells == true;

    internal string? OpenRouterKey() => HasOpenRouterKey && _secrets.Load(SecretAccount.OpenRouter) is { Length: > 0 } key ? key : null;

    private string? ProKey() => HasPro && _secrets.Load(SecretAccount.Pro) is { Length: > 0 } key ? key : null;

    /// <summary>What a talk with this model goes through.</summary>
    internal string? LiveKey(LiveModel model) => LiveOffer.IsIncluded(model) ? ProKey() : OpenRouterKey();

    /// <summary>Who says what is to come of something that was said in Live. Always asked where Live runs anyway.</summary>
    internal JevAccess? LiveDecisionAccess() => JevKey() is { } jev ? JevAccess.TypeSafe(jev) : (UsesPro ? ProKey() : OpenRouterKey()) is { } key ? JevAccess.OpenRouter(key) : null;

    /// <summary>All of a live talk is time together.</summary>
    /// <param name="tells">A live model tells what Benson has to say.</param>
    internal void BeginLive(bool tells = false)
    {
        TurnLive(isLive: true);
        Live = new(Tells: tells);
    }

    internal void EndLive()
    {
        TurnLive(isLive: false);
        Live = null;
    }

    private void TurnLive(bool isLive)
    {
        double seconds;
        lock (_usageLock)
        {
            seconds = _together.Turned(Phase, Stopwatch.GetElapsedTime(0).TotalSeconds);
            _together.IsLive = isLive;
        }
        if (seconds > 0) KeepTime(seconds, 0);
        if (!isLive) Persist();
    }
}
