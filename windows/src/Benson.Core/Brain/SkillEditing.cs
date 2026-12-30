using Benson.Core.Browser;

namespace Benson.Core.Brain;

/// <summary>What the Skills page of Settings works with, the same on both systems.</summary>
/// <param name="browser">What the default browser is called.</param>
/// <param name="installedApp">What an app is called that the user names like this. Null when there is none.</param>
public sealed class SkillEditing(SkillStore store, Func<string> browser, Func<string, string?> installedApp)
{
    public SkillStore Store => store;
    public Func<string> WakeWord { get; init; } = static () => "benson";
    public Func<IReadOnlyList<string>> ShortcutTriggers { get; init; } = static () => [];

    /// <summary>"vs code" as the app calls itself, so that its steps are recognised when it is in front.</summary>
    private string AppName(string said) => installedApp(said) ?? BrowserUrlHelpers.CanonicalAppName(said);
    private bool HasApp(string name) => DesktopCommand.IsDesktopTarget(name) || installedApp(name) is not null;

    /// <summary>Puts it in the store, or tells the first thing that has to be put right.</summary>
    public SkillDraftProblem? Save(SkillDraft draft) => draft.SaveTo(store, browser(), AppName, HasApp, WakeWord(), ShortcutTriggers());

    /// <summary>See <see cref="SkillDraft.Elsewhere"/>.</summary>
    public IReadOnlyDictionary<Guid, string> Elsewhere(SkillDraft draft) => draft.Elsewhere(browser(), AppName);
}
