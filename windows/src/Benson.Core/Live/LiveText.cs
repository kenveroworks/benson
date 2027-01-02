using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Live;

/// <summary>What Settings and the menu say about Live, the same on every system.</summary>
public static class LiveText
{
    public const string Title = "Live (Beta)";
    public const string Voice = "Voice";
    public const string NeedsKey = "Needs an OpenRouter key. You can add one under Model.";
    public static string Detail =>
        $"Talk back and forth without saying its name. {AssistantName.Current} does what you ask for, answers what you ask, and still checks with you before anything risky.";

    /// <summary>On its card in Settings.</summary>
    public static string OnCard(bool isOn) => isOn ? SettingsFeature.Live.Say() : $"{SettingsText.Off} \u00B7 Beta";
    public static string Choice(LiveModel model) => $"{model.Name()}, {model.Strength()}";
    /// <param name="pro">What is left of the month, with Benson Pro.</param>
    public static string Price(AppState state, BensonPro.Plan? pro = null) => state.LiveOffer.Price(pro?.Live);

    /// <summary>The row in the menu. Null: there is none.</summary>
    public static string? InMenu(AppState state) => !state.UsesLive || !state.LiveOffer.IsThere ? null : state.Live is null ? "Start Live" : "End Live";
    public static string MenuHelp(AppState state) => state.Live is null ? $"Talk while it sees your screen. {Price(state)}" : "It hears you and sees your screen.";
}
