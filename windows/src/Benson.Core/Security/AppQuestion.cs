using Benson.Core.Abstractions;
using Benson.Core.Models;

namespace Benson.Core.Security;

/// <summary>
/// What an app wants answered before it closes or leaves something: "Leave site? Changes you made may not be saved." The same
/// rules as <c>AppQuestion</c> on the Mac.
/// </summary>
/// <param name="Text">Its texts, one per line.</param>
/// <param name="Buttons">The names of its buttons, in their order.</param>
public sealed record AppQuestion(string Text, IReadOnlyList<string> Buttons)
{
    /// <param name="Goes">The button that goes on.</param>
    /// <param name="Stays">The one that stays.</param>
    internal sealed record Ways(string Goes, string Stays);

    public bool Equals(AppQuestion? other) => other is not null && Text == other.Text && Buttons.SequenceEqual(other.Buttons);
    public override int GetHashCode() => HashCode.Combine(Text, Buttons.Count);

    private List<string> Named => [.. Buttons.Where(static b => b.Length > 0)];

    /// <summary>
    /// The button that goes on and the one that stays, when there is nothing else to choose. Whether to save as well is for the
    /// user to say.
    /// </summary>
    internal Ways? Choice
    {
        get
        {
            var named = Named;
            // The X of a window can be called "Close", and only puts the question away.
            return Between(named) ?? (named.Count == 3 && named.FindAll(IsCross) is [var cross] ? Between([.. named.Where(b => b != cross)]) : null);
        }
    }

    private static Ways? Between(List<string> named) =>
        named.Count == 2 && named.FindAll(GoesOn) is [var goes] && named.Find(static b => !GoesOn(b)) is { } stays && DialogConsequencePolicy.LeadsOut(stays) ? new Ways(goes, stays) : null;

    private static bool IsCross(string button) => DialogConsequencePolicy.Words(button) is ["close"];

    private static bool GoesOn(string button) => DialogConsequencePolicy.IsUnclear(button) || DialogConsequencePolicy.LosesWork(button);

    /// <summary>A window that picks a file or prints has a way out too, and asks nothing.</summary>
    public bool IsAsked => HasMark(Text) || DialogConsequencePolicy.AnnouncementIn(Text) is not null;

    private static bool HasMark(string text) => text.AsSpan().ContainsAny('?', '？', '؟');

    /// <summary>The question itself, and what else the app says about it.</summary>
    internal (string Question, string More) Parts
    {
        get
        {
            var lines = Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (lines.Count == 0) return (string.Empty, string.Empty);
            int at = Math.Max(0, lines.FindIndex(HasMark));
            string question = lines[at];
            lines.RemoveAt(at);
            return (question, string.Join('\n', lines));
        }
    }

    /// <summary>"Do you want to keep this new document “Plan”? Delete, Cancel or Save?"</summary>
    internal string InWords
    {
        get
        {
            var named = Named;
            string list = named.Count > 1 ? $"{string.Join(", ", named.SkipLast(1))} or {named[^1]}" : named.FirstOrDefault() ?? string.Empty;
            return string.Join(' ', new[] { Parts.Question, list.Length > 0 ? $"{list}?" : string.Empty }.Where(static p => p.Length > 0));
        }
    }

    /// <summary>
    /// Whether the user has to say yes first. Not when their command asked for exactly this ("close it without saving"), nor when
    /// the app only wants to hear once more what it was told ("Are you sure you want to quit?").
    /// </summary>
    /// <param name="command">Empty when it was not their own.</param>
    internal bool NeedsYes(Ways choice, string command)
    {
        bool loses = DialogConsequencePolicy.LosesWork(choice.Goes);
        if (loses && !DialogConsequencePolicy.CommandLosesWork(command, choice.Goes)) return true;
        if (DialogConsequencePolicy.AnnouncementIn(Text) is { } announced) return !DialogConsequencePolicy.CommandAsksFor(announced, choice.Goes, command);
        return command.Length == 0 || (!loses && (!DialogConsequencePolicy.Leaves(choice.Goes) || Parts.More.Length > 0));
    }

    /// <summary>The same question on Benson's card, with the app's own words and buttons.</summary>
    internal SafetyRisk Risk(Ways choice)
    {
        var (question, more) = Parts;
        return new SafetyRisk(
            DialogConsequencePolicy.AnnouncementIn(Text) is { } announced ? $"Agrees to a dialog that {announced.Consequence}" : "The app asks this before it goes on",
            question.Length > 200 ? question[..200] : question,
            more.Length > 400 ? more[..400] : more,
            AutoProceedSeconds: null) { Control = choice.Goes, Stays = choice.Stays };
    }

    /// <summary>Steps that an app may ask something about before it does them: closing, quitting, loading a page again and going to another.</summary>
    /// <param name="control">What was pressed.</param>
    internal static bool MayFollow(ActionStep step, string? control = null)
    {
        if (SafetyGate.ShortcutByShortcut(step).Exists(static s => s.Op is "key" or "hotkey" && MayFollow(SafetyGate.KeyTokens(s)))) return true;
        // "File > Close Tab"
        return step.Op is "press" or "ax_press" or "ocr_click" or "click" or "double_click" or "right_click" or "ax_menu" &&
            new[] { control, step.Target, step.Label }.Any(static name => name?.Split('>', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() is { } last && DialogConsequencePolicy.Leaves(last));
    }

    private static bool MayFollow(List<string> keys)
    {
        var pressed = keys.Where(static k => k != "shift").ToList();
        if (pressed is ["f5"]) return true;
        if (pressed.Count != 2) return false;
        return pressed.Exists(static k => k is "ctrl" or "control") ? pressed.Exists(static k => k is "w" or "f4" or "q" or "r" or "f5")
            : pressed.Exists(static k => k is "alt" or "option") && pressed.Exists(static k => k is "f4" or "left" or "right");
    }
}
