using Benson.Core.Models;

namespace Benson.Core.Security;

/// <summary>
/// A step that is never done the way it is written, although it reaches for nothing that is protected: an address that is no
/// public web page, or an app by its path. That is a mistake in one step and says nothing about the task. It is still not
/// done, but the model hears what to do instead, and the task goes on. The same rule as on the Mac. A file without its whole
/// path is told before anything is judged.
/// </summary>
public static class StepMistake
{
    public const string NotPublic = "not read: `fetch_url` is only for public web pages. What a page in the browser says is on the screen: scroll there, or use `read_text`";
    public const string NoAppName = "not opened: give only the name of the app, without a path or an option";

    /// <summary>What the model hears. Null for every other block, which ends the task.</summary>
    public static string? Note(SafetyRisk risk, string op) => UnsafeUrlRecoveryPolicy.IsSchemeOnlyBlock(risk, op) ? UnsafeUrlRecoveryPolicy.CorrectiveNote : !risk.HardBlocked ? null : (op, risk.Reason) switch
    {
        ("fetch_url", "Blocked unsafe or non-public fetch_url target") => NotPublic,
        ("open_app" or "arrange_window", "Blocked unsafe app path or flag") => NoAppName,
        _ => null
    };
}
