using Benson.Core.Audio;
using Benson.Core.Models;

namespace Benson.Core.State;

/// <summary>The language picked in Settings by who is not understood well (<see cref="SpokenLanguageSetup"/>).</summary>
public sealed partial class AppState
{
    private SpokenLanguageSetup? _languages;
    private SpokenLanguage? _spokenLanguageInUse;

    public SpokenLanguageSetup Languages => _languages ??= new(this, BensonPaths.LanguagesDirectory);

    /// <summary>The code of the picked language, also while its file is on its way. Empty: the computer's own.</summary>
    public string SpokenLanguage
    {
        get => _settings.SpokenLanguage;
        internal set
        {
            if (_settings.SpokenLanguage == value) return;
            _settings.SpokenLanguage = value;
            Persist();
            OnPropertyChanged();
        }
    }

    /// <summary>The same once it can be used.</summary>
    public SpokenLanguage? SpokenLanguageInUse
    {
        get => _spokenLanguageInUse;
        internal set
        {
            if (!SetField(ref _spokenLanguageInUse, value)) return;
            OnSpeechPlanChanged();
        }
    }

    private SpokenLanguage? _offeredLanguage;
    /// <summary>The computer's own language, while a card asks whether Benson should learn it (<see cref="LanguageOffer"/>).</summary>
    public SpokenLanguage? OfferedLanguage { get => _offeredLanguage; internal set => SetField(ref _offeredLanguage, value); }

    /// <summary>The language that card was about.</summary>
    internal string LanguageAskedAbout
    {
        get => _settings.LanguageAskedAbout;
        set
        {
            _settings.LanguageAskedAbout = value;
            Persist();
        }
    }

    /// <summary>How its download is going. Null when there is nothing to say.</summary>
    public string? SpokenLanguageNote { get; private set; }
    public bool SpokenLanguageFailed { get; private set; }

    internal void ShowSpokenLanguage(string? note, bool isFailed)
    {
        if (SpokenLanguageNote == note && SpokenLanguageFailed == isFailed) return;
        (SpokenLanguageNote, SpokenLanguageFailed) = (note, isFailed);
        OnPropertyChanged(nameof(SpokenLanguageNote));
    }
}
