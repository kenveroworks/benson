using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Brain;

/// <summary>
/// Pure helper accessors over <see cref="AppSettings"/> for the agent's feature flags. Most used to be settings and
/// are now automatic: each returns the fixed value, or follows the setting it now depends on.
/// </summary>
public static class AgentCoreSettings
{
    /// <summary>"Terminal and script commands". Benson's own app and tab shortcuts never depend on it.</summary>
    public static bool AllowShellCommands(AppSettings settings) =>
        settings?.AllowShellCommands ?? true;

    /// <summary>Sending a message asks first exactly when risky actions do.</summary>
    public static bool ConfirmSends(AppSettings settings) =>
        settings?.RequireVoiceConfirmation ?? true;

    /// <summary>Always on.</summary>
    public static bool GuardUnrequestedLinks(AppSettings settings) => true;

    /// <summary>Always on.</summary>
    public static bool ScreenshotEveryTurn(AppSettings settings) => true;

    public static bool UseOpenAITerraForVision(AppSettings settings) =>
        settings?.UseOpenAITerraForVision ?? false;

    public static bool EnableAnthropicWebSearch(AppSettings settings) =>
        settings?.EnableAnthropicWebSearch ?? false;

    /// <summary>Off: numbered marks are never drawn on screenshots.</summary>
    public static bool NumberedMarksForCustomModels(AppSettings settings) => false;

    /// <summary>Always on.</summary>
    public static bool UseLocalAddresseeFilter(AppSettings settings) => true;

    /// <summary>Always on.</summary>
    public static bool RequireWakeWordDuringMedia(AppSettings settings) => true;

    /// <summary>Always on.</summary>
    public static bool PauseListeningWhenLocked(AppSettings settings) => true;

    public static bool ListeningEnabled(AppSettings settings) =>
        settings?.ListeningEnabled ?? true;

    public static StatusPillPlacement GetStatusPillPlacement(AppSettings settings) =>
        StatusPillPolicy.ParsePlacement(settings?.StatusPillPlacement);
}
