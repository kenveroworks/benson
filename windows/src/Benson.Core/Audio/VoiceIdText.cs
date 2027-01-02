using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Audio;

/// <summary>The words of Voice ID in Settings, in the menu and in its setup, the same on Windows and Linux as on the Mac.</summary>
public static class VoiceIdText
{
    public const string Title = "Voice ID", KeyTitle = "Turn Voice ID on or off", Experimental = "Experimental";
    public const string NowOn = "Voice ID on", NowOff = "Voice ID off", NotSetUp = "Not set up";
    public const string SetUp = "Set Up\u2026", Edit = "Edit", SetUpAgain = "Set Up Again\u2026", Delete = "Delete My Voice", DeleteSurely = "Delete It for Good?", Loading = "Getting it ready\u2026";
    public const string NoModel = "The voice model could not be loaded. Check your internet connection, then try again.";
    public const string Limits = "It can miss you, or let someone else through, most of all in a noisy room. Don\u2019t rely on it to keep others out.";

    private static string Kept => $"{AssistantName.Current} only acts on your voice. Fully local: it keeps a small voiceprint on this computer, never the audio.";

    /// <summary>Below the name of the switch.</summary>
    public static string Detail(AppState state)
    {
        if (state.VoiceIdProblem is { } problem) return problem;
        int recordings = state.VoiceId.Recordings;
        if (recordings > 0) return $"Set up with {recordings} recordings. {Kept}";
        return state.VoiceId.HasVoice ? $"Set up with another microphone. It works best when you set it up with this one too. {Kept}" : Kept;
    }

    /// <summary>On its card.</summary>
    public static string Status(AppState state) => !state.VoiceId.IsReady ? NotSetUp : state.UseVoiceId ? SettingsText.On : SettingsText.Off;

    /// <summary>In the menu of Benson's icon.</summary>
    public static string InMenu(AppState state) => !state.VoiceId.IsReady ? "Set Up Voice ID\u2026" : state.UseVoiceId ? "Turn Voice ID Off" : "Turn Voice ID On";

    public const string AddRecording = "Add a Recording\u2026";
    public static bool CanAdd(AppState state) => state.VoiceId.Recordings is > 0 and < VoiceId.Most;
    /// <summary>With the microphone in use. Another one may have been set up.</summary>
    public static bool IsSetUpHere(AppState state) => state.VoiceId.IsReady && state.VoiceId.Recordings > 0;
}
