using Benson.Core.State;

namespace Benson.Core.Brain;

/// <summary>
/// For the model, when the words name something of Benson's own that has a switch ("turn on call notes"). Without it, the
/// model takes that for something on the computer and goes looking for it.
/// </summary>
internal static class OwnFeatures
{
    /// <summary>Anything longer is a task of its own, in which the name means something else.</summary>
    private const int MostWords = 14;

    /// <param name="isOn">
    /// The features that have a switch, and what each is set to. <c>IsRunning</c>: for one that only runs now and then once it is
    /// switched on, whether it does now.
    /// </param>
    internal static string? Note(string said, params (SettingsFeature Feature, bool IsOn, bool? IsRunning)[] isOn)
    {
        var words = Words(said);
        if (words.Count > MostWords) return null;
        foreach (var (feature, on, runs) in isOn)
        {
            if (!Words(feature.Title()).All(words.Contains)) continue;
            string now = (on, runs) switch
            {
                (true, true) => "switched on, and running now",
                (true, false) => "switched on in Settings, but NOT running now: it hears and sees nothing until it is started, and while it runs the bar at the top says so",
                _ => on ? "on now" : "off now"
            };
            return $"YOUR OWN FEATURE: {feature.Title()}, {now}. {feature.Summary()} If the user wants it switched on or off, only they can do that, under Settings > Features in the Benson menu: "
                + "say so and take no step. If they mean something else by these words, ignore this.";
        }
        return null;
    }

    internal static string? Note(string said, AppState state) =>
        Note(said, (SettingsFeature.Phone, state.PhoneRemoteOn, null), (SettingsFeature.CallNotes, state.TakesNotesInCalls, state.Notes is not null), (SettingsFeature.VoiceId, state.IsVoiceIdOn, null), (SettingsFeature.Live, state.UsesLive, state.Live is not null), (SettingsFeature.Memory, state.UsesMemory, null));

    /// <summary>"Call notes" and "notes in my calls" name the same.</summary>
    private static List<string> Words(string text) =>
        [.. new string([.. text.ToLowerInvariant().Select(static c => char.IsLetter(c) ? c : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(static w => w.Length > 3 && w.EndsWith('s') ? w[..^1] : w)];
}
