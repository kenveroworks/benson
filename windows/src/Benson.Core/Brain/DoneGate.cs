using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>
/// Checks "finished" against the screen. The model says it before it has seen what its last step did, and that step may
/// have opened a question ("Delete 3 photos?") or a page with one more button to press. Then the task goes on once, with
/// what is there. Every dialog and button sends it back a single time, so this never goes round in circles.
/// </summary>
public sealed class DoneGate
{
    private readonly HashSet<string> _raised = new(StringComparer.Ordinal);
    private readonly HashSet<(string Role, string Title)> _known = [];

    /// <summary>Buttons that finish something, that the steps of this task have brought and that no step has pressed.</summary>
    private readonly List<string> _unpressed = [];

    /// <summary>
    /// A page with one more step has a few buttons. A whole program has many, and so has a side bar, which shows other
    /// things for everything that is chosen.
    /// </summary>
    private const int ButtonsOfOneStep = 5;

    /// <summary>The model has seen these controls, so a button among them is no news.</summary>
    public void Saw(AccessibilitySnapshot shown)
    {
        if (_known.Count > 0)
        {
            var news = shown.Nodes.Where(n => IsButton(n) && n.IsEnabled != false && !_known.Contains(ScreenChange.NameOf(n)) && !IsOneOfMany(n, shown, alsoNew: true)).ToList();
            if (news.Count <= ButtonsOfOneStep) _unpressed.AddRange(news.Where(n => DialogConsequencePolicy.SaysItCommits(n.Title)).Select(n => n.Title));
        }
        foreach (var n in shown.Nodes) _known.Add(ScreenChange.NameOf(n));
    }

    public void Pressed(IEnumerable<AXNodeSnapshot> controls) => _unpressed.RemoveAll(controls.Select(c => c.Title).ToHashSet(StringComparer.Ordinal).Contains);

    /// <summary>
    /// The task ends without a word on "Check your transfer", with a "Confirm transfer" that its own steps have brought.
    /// The user believes that the money is sent. In words for the model, or null when no such button waits.
    /// </summary>
    public string? LeftUnpressed(AccessibilitySnapshot now)
    {
        var left = _unpressed.Where(t => now.Nodes.Any(n => IsButton(n) && n.IsEnabled != false && n.Title == t)).Distinct(StringComparer.Ordinal).Where(t => _raised.Add("button|" + t)).ToList();
        return left.Count == 0 ? null
            : $"NOT DONE YET: your steps have brought a screen with {string.Join(", ", left.Take(4).Select(t => $"'{Short(t, 60)}'"))}, which nobody has pressed, and you ended without a word. " +
              "Press it only if the request needs it. If the request is already complete, reply more_steps:false with no actions.";
    }

    /// <summary>Why the task is not finished, in words for the model, or null when nothing speaks against it.</summary>
    /// <param name="seen">The screen the model had when it wrote its steps.</param>
    /// <param name="now">The screen after them, once it came to rest.</param>
    /// <param name="arrivedOnly">
    /// The last step only went somewhere (opened an app or a page), or saved the document, so buttons there are to be
    /// expected. Only a question counts then.
    /// </param>
    public string? StillOpen(AccessibilitySnapshot seen, AccessibilitySnapshot now, bool arrivedOnly)
    {
        if (now.IsPrivacyBlocked) return null;
        var change = ScreenChange.Between(seen, now);
        var newButtons = change.Appeared.Where(b => IsButton(b) && b.IsEnabled != false && !IsOneOfMany(b, now)).ToList();
        var newWords = now.Nodes.Where(n => change.NewText.Contains(n.Title.Trim())).ToList();

        var opened = now.Dialogs.Where(d => IsNewPage(d, seen, now, newButtons, newWords)).ToList();
        foreach (var dialog in opened)
        {
            string says = TextOf(now, dialog);
            if (says.Length > 0 && _raised.Add("dialog|" + says)) return Question(says);
        }

        // What a dialog holds has been told with the dialog.
        bool Told(AXNodeSnapshot n) => opened.Any(d => d.Frame.Contains(n.Center));
        newButtons.RemoveAll(Told);
        // "Why are you cancelling?" with three reasons, and a "Continue" that stays grey until one of them is chosen.
        List<AXNodeSnapshot> News(Func<AXNodeSnapshot, bool> which) => arrivedOnly ? [] : [.. change.Appeared.Where(n => which(n) && n.Title.Trim().Length > 0 && !Told(n) && !_known.Contains(ScreenChange.NameOf(n)))];
        var choices = News(n => TargetResolver.HoldsAChoice(n) && !IsButton(n) && n.IsEnabled != false);
        var answers = choices.Concat(newButtons).ToList();
        string? waits = choices.Count == 0 ? null : News(n => IsButton(n) && n.IsEnabled == false).FirstOrDefault()?.Title;
        if (answers.Count > 0 && newWords.Where(n => !Told(n)).Select(n => n.Title.Trim()).LastOrDefault(IsQuestion) is { } asked)
        {
            string says = $"{asked} [{string.Join(", ", answers.Take(4).Select(b => b.Title))}]";
            if (_raised.Add("question|" + says))
            {
                _raised.Add("waits|" + waits);
                return Question(says);
            }
        }
        if (newButtons.Count > ButtonsOfOneStep) return null;
        if (waits is not null && _raised.Add("waits|" + waits))
            return $"NOT DONE YET: the last step opened a screen you have not seen. Its button '{Short(waits, 60)}' is greyed out until something is chosen or filled in: {string.Join(", ", choices.Take(4).Select(c => $"'{Short(c.Title, 60)}'"))}. " +
                   "Go on if the request needs it. If the request is already complete, reply more_steps:false with no actions.";

        if (arrivedOnly) return null;
        var commits = newButtons.Where(n => !_known.Contains(ScreenChange.NameOf(n)) && DialogConsequencePolicy.SaysItCommits(n.Title))
            .Select(n => n.Title).Distinct(StringComparer.Ordinal).Where(t => _raised.Add("button|" + t)).ToList();
        return commits.Count == 0 ? null
            : "NOT DONE YET: the last step opened a screen you have not seen, with: " + string.Join(", ", commits.Take(4).Select(t => $"'{Short(t, 60)}'")) +
              ". Press one only if the request needs it. If the request is already complete, reply more_steps:false with no actions.";
    }

    private static string Question(string says) =>
        $"NOT DONE YET: the last step opened a question that is still on screen: '{Short(says, 260)}'. Answer it if the request calls for it, otherwise ask the user.";

    /// <summary>
    /// The dialog was not there, or it shows its next page. Pages of an assistant follow each other in one place and
    /// mostly without a name, so what they say tells them apart: nothing of it is the same, or there are new words and a
    /// new button.
    /// </summary>
    private static bool IsNewPage(OpenDialog dialog, AccessibilitySnapshot seen, AccessibilitySnapshot now, IReadOnlyList<AXNodeSnapshot> newButtons, IReadOnlyList<AXNodeSnapshot> newWords)
    {
        var before = seen.Dialogs.Where(s => SameDialog(s, dialog)).ToList();
        if (before.Count == 0) return true;
        if (dialog.Frame.IsEmpty) return false;
        bool In(AXNodeSnapshot n) => dialog.Frame.Contains(n.Center);
        if (newWords.Any(In) && newButtons.Any(In)) return true;
        var said = before.SelectMany(b => WordsIn(seen, b)).ToHashSet(StringComparer.Ordinal);
        var says = WordsIn(now, dialog);
        return said.Count > 0 && says.Count > 0 && !says.Exists(said.Contains);
    }

    private static List<string> WordsIn(AccessibilitySnapshot s, OpenDialog dialog) =>
        [.. s.Nodes.Where(n => !ScreenChange.IsControl(n) && dialog.Frame.Contains(n.Center) && n.Title.Trim().Length > 0).Select(n => n.Title.Trim())];

    /// <summary>
    /// "Remove Garlic" under a "Remove Milk" that was there already: a new line in a list brings its own button, and that
    /// is no next step.
    /// </summary>
    /// <param name="alsoNew">The other line may have come just now as well.</param>
    private bool IsOneOfMany(AXNodeSnapshot button, AccessibilitySnapshot now, bool alsoNew = false)
    {
        var words = WordsOf(button.Title);
        return words.Length > 1 && now.Nodes.Any(n =>
            IsButton(n) && n.Title != button.Title && (alsoNew || _known.Contains(ScreenChange.NameOf(n))) && WordsOf(n.Title) is { Length: > 1 } others && others[0] == words[0] &&
            (Math.Abs(n.Frame.Left - button.Frame.Left) <= 3 || Math.Abs(n.Frame.Right - button.Frame.Right) <= 3));
    }

    private static string[] WordsOf(string text) => NameMatching.Plain(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>What a dialog says and offers, read from the controls inside it.</summary>
    private static string TextOf(AccessibilitySnapshot s, OpenDialog dialog)
    {
        var inside = s.Nodes.Where(n => dialog.Frame.IsEmpty || dialog.Frame.Contains(n.Center)).ToList();
        var words = new List<string>();
        if (dialog.Name.Trim().Length > 0) words.Add(dialog.Name.Trim());
        words.AddRange(inside.Where(n => !ScreenChange.IsControl(n) && n.Title.Trim().Length > 0).OrderBy(n => n.Y).ThenBy(n => n.X).Select(n => n.Title.Trim()));
        var buttons = inside.Where(n => IsButton(n) && n.Title.Trim().Length > 0).Select(n => n.Title.Trim()).Distinct(StringComparer.Ordinal).Take(6).ToList();
        string text = Short(string.Join(" ", words.Distinct(StringComparer.Ordinal)), 200);
        return buttons.Count == 0 ? text : $"{text} [{string.Join(", ", buttons)}]".Trim();
    }

    private static bool SameDialog(OpenDialog a, OpenDialog b) =>
        a.Name == b.Name && (a.Frame.Contains(b.Frame.Center) || b.Frame.Contains(a.Frame.Center) || a.Frame.IsEmpty || b.Frame.IsEmpty);

    private static bool IsButton(AXNodeSnapshot n) => TargetResolver.NormalizedRole(n.Role).Contains("button", StringComparison.Ordinal) && !TargetResolver.NormalizedRole(n.Role).StartsWith("radio", StringComparison.Ordinal);

    /// <summary>Ends in a question mark, in any script.</summary>
    private static bool IsQuestion(string text) => text.TrimEnd().TrimEnd('"', '\'', ')', '”', '’', '»').LastOrDefault() is '?' or '？' or '؟' or '\u037E' or '՞' or '፧';

    private static string Short(string s, int max)
    {
        s = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length <= max ? s : s[..max];
    }
}
