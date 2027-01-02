using System.Globalization;
using System.Text;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Vision;

namespace Benson.Core.Brain;

/// <summary>
/// The model ends a task together with its last steps, and at times a part of the request is still missing then: "pick the
/// cheapest flight and continue" ends with the flight picked. The user would hear "Done" and see it go on a few seconds later.
/// So it is asked once more in words only, with nothing but the request and the steps, while the last steps still run. "Done"
/// waits for that answer, which hardly takes longer than the steps.
///
/// Two are asked at the same time, and the first clear answer counts: Jev, a small model that says how likely it is in a third of
/// a second, and the model in use. Jev alone took more than one in four complete long texts for unfinished, though never with
/// certainty, and the other one needs twice as long and at times doesn't answer.
///
/// Where a part is missing, or a button has come that the request names and nobody has pressed, both are asked again with what
/// the last steps have brought on screen, and that answer counts. Of 551 recorded tasks that were not used to write this, 46 had
/// left out a part, and 45 or 46 of them were found. Of the 505 that were right, about one in seventeen was looked at once more for
/// nothing. The same as <c>PartCheck.swift</c>.
/// </summary>
internal static class PartCheck
{
    /// <summary>The model in use thinks a little first.</summary>
    public const int Tokens = 400;
    /// <summary>
    /// Whether the model in use is asked beside Jev: only one that answers in well under a second, or "Done" would come too late.
    /// Claude Haiku 5.5 took twice as long in the same test, found 12 of the 16 parts that were missing, and half of the time
    /// called a part missing that the user was only told about.
    /// </summary>
    public static bool IsFor(string? modelId) =>
        OpenRouterCatalog.QuickPicks.Any(p => p.OnFastestService && p.Id.Equals(modelId?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>"Done" does not wait longer than this for an answer.</summary>
    public const int WaitsMs = 1_500;
    private const int Longest = 160;
    private const int LongestName = 50;
    private const int LongestNews = 700;
    private const int LongestText = 600;
    /// <summary>More new buttons than this are another page, and one of them has the name by chance.</summary>
    private const int ButtonsOfOneStep = 8;

    private const string Start = "An assistant was asked to do something on the user's computer. You see the request";
    private const string End = "Count what the steps show as done; a step may do a thing under another name.\nAnswer with one word: \"missing\" when a part of the request was clearly never done, otherwise \"complete\".";

    /// <summary>Asked when the last answer has come.</summary>
    public const string Instructions = Start + " and every step it has taken, in order, and nothing of the screen. It now says that it is finished.\n" +
        "Is there a part of the request that no step has carried out, or a step that only opened the place where the work is to be done? " + End;

    /// <summary>Asked after the last step, where there is doubt.</summary>
    public const string AgainInstructions = Start + ", every step it has taken, in order, and which controls its last steps have brought on screen. It now says that it is finished.\n" +
        "Is there a part of the request that no step has carried out, a step that only opened the place where the work is to be done, or a button that still has to be pressed for the request? " + End;

    private const string Judge = "An assistant was asked to do something on the user's computer. The state holds the request and every step the assistant has taken, in order, and nothing of the screen. The assistant now says that it is finished. Determine whether a part of the request was clearly never done: no step has carried it out, or a step has only opened the place where the work is to be done. What the steps show counts as done, and a step may do a thing under another name. It is false when every part of the request was carried out by some step." +
        " The state also holds what the user is told with the last steps, if anything: a request to be told, shown or reminded of something is carried out by telling it, but a claim there that a step was done is not a step." +
        " A text the assistant wrote may use its own words: it is carried out when it says what was asked, in any words or language, and it need not repeat the request.";

    /// <summary>What Jev is asked when the last answer has come.</summary>
    public const string Question = Judge;

    /// <summary>What Jev is asked after the last step, where there is doubt.</summary>
    public const string AgainQuestion = Judge +
        " The state also lists the controls that the last steps have brought on screen: a button among them that still has to be pressed for the request means that a part was never done.";

    /// <summary>
    /// What Jev's likelihood comes to. Between the two it is no answer: complete long texts stayed below 0.9, and where a
    /// part of one was really left out it said 0.96 or more.
    /// </summary>
    public static bool? IsMissing(double? likelihood) => likelihood switch { < 0.3 => false, >= 0.9 => true, _ => null };

    /// <summary>The first answer that says something. Null when none does.</summary>
    public static async Task<bool?> FirstClearAsync(params Task<bool?>[] asked)
    {
        var open = asked.ToList();
        while (open.Count > 0)
        {
            var next = await Task.WhenAny(open).ConfigureAwait(false);
            if (await next.ConfigureAwait(false) is { } clear) return clear;
            open.Remove(next);
        }
        return null;
    }

    /// <summary>What the model is told when a part is missing.</summary>
    public const string Note =
        "NOT DONE YET: going by your steps, a part of the request may be missing. Compare the request with the screen. If something it asks for is still missing, do only that and leave everything else as it is. If nothing is missing, reply more_steps:false with no actions. Take no step only to check or to improve: the result is looked at once more after this anyway.";

    /// <param name="before">The steps of the replies before.</param>
    /// <param name="last">Those of the last reply, which may still run.</param>
    /// <param name="seen">The list that they were written for. A number means nothing to somebody who has not seen it.</param>
    /// <param name="says">What the user is told with them.</param>
    public static string Words(string request, IEnumerable<StepOutcome> before, IEnumerable<ActionStep> last, IReadOnlyList<AXNodeSnapshot> seen, string? says = null)
    {
        string Name(ActionStep step) =>
            step.Id is { } id && seen.FirstOrDefault(c => c.Number == id) is { Title: { } title } && title.Trim().Length > 0 ? $" '{Short(title, Longest)}'" : string.Empty;
        return Written(request, [.. before.Select(Told), .. last.Select(s => $"{InWords(s)}{Name(s)} -> OK")], says);
    }

    /// <param name="news">What the last steps have brought, see <see cref="DoneGate.Brought"/>.</param>
    public static string WordsAfter(string request, IEnumerable<StepOutcome> steps, IReadOnlyList<AXNodeSnapshot> news, string? says = null)
    {
        string names = string.Join(", ", news.Select(n => $"{TargetResolver.NormalizedRole(n.Role)} '{Short(n.Title, LongestName)}'").Distinct(StringComparer.Ordinal));
        return $"{Written(request, [.. steps.Select(Told)], says)}\n\nNEW ON SCREEN SINCE THE LAST STEPS: {(names.Length == 0 ? "no new controls" : Short(names, LongestNews))}";
    }

    /// <summary>A button or link has come that is called what the user said: "… and continue".</summary>
    public static bool IsNamed(string request, IReadOnlyList<AXNodeSnapshot> news)
    {
        var buttons = news.Where(n => DoneGate.IsButton(n) || TargetResolver.NormalizedRole(n.Role).Contains("link", StringComparison.Ordinal)).ToList();
        if (buttons.Count is 0 or > ButtonsOfOneStep) return false;
        var said = WordsOf(request).ToHashSet(StringComparer.Ordinal);
        // Where nothing stands between two words, the name is looked for inside the sentence.
        bool IsSaid(string word) => word.Any(OnScreenLabelSearch.IsUnspacedScript) ? said.Any(s => s.Contains(word, StringComparison.Ordinal)) : said.Contains(word);
        return buttons.Exists(b => WordsOf(b.Title).Where(w => w.Length > 2 || w.Any(OnScreenLabelSearch.IsUnspacedScript)).ToList() is { Count: > 0 } words && words.TrueForAll(IsSaid));
    }

    /// <summary>Only a clear "missing" is one.</summary>
    public static bool IsMissing(string answer) => answer.Contains("missing", StringComparison.OrdinalIgnoreCase) && !answer.Contains("complete", StringComparison.OrdinalIgnoreCase);

    private static string Written(string request, IReadOnlyList<string> steps, string? says)
    {
        var words = new StringBuilder($"THE REQUEST: {request}\n\nTHE STEPS:");
        for (int i = 0; i < steps.Count; i++) words.Append($"\n{i + 1}. {steps[i]}");
        if (!string.IsNullOrWhiteSpace(says)) words.Append($"\n\nWITH THE LAST STEPS IT TELLS THE USER (telling counts as done, claims about steps do not): {Short(says, LongestNews)}");
        return words.ToString();
    }

    /// <summary>What was written is told whole, with its line breaks: "one on each line" can't be judged otherwise, nor whether the end is there.</summary>
    internal static string InWords(ActionStep step) => StepStory.InFullWords(step, LongestText);

    private static string Told(StepOutcome step) => $"{InWords(step.Step)} -> {(step.Ok ? "OK" : "FAILED")}: {Short(step.Detail, Longest)}";

    private static string[] WordsOf(string text) =>
        string.Concat(text.Normalize(NormalizationForm.FormC).ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark ? c : ' '))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static string Short(string? text, int most)
    {
        string flat = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length <= most) return flat;
        return flat[..(char.IsHighSurrogate(flat[most - 1]) ? most - 1 : most)];
    }
}
