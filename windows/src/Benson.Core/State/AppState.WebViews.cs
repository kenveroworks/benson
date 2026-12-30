using Benson.Core.Errands;

namespace Benson.Core.State;

/// <summary>What is kept of the background browser and the mini apps.</summary>
public sealed partial class AppState
{
    /// <summary>Where the user has put the cards of the background tasks.</summary>
    public ErrandSpot BackgroundTaskCard
    {
        get => ErrandSpot.Read(_settings.BackgroundTaskCard);
        set
        {
            if (_settings.BackgroundTaskCard == value.Written) return;
            _settings.BackgroundTaskCard = value.Written;
            Persist();
        }
    }

    internal string MiniAppSealHeld
    {
        get => _settings.MiniAppSealHeld;
        set
        {
            if (_settings.MiniAppSealHeld == value) return;
            _settings.MiniAppSealHeld = value;
            Persist();
        }
    }
}
