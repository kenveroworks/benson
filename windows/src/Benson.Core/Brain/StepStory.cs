using System.Globalization;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>
/// The steps of a task in few words, as the model wrote them: what it is told in later turns, so that it neither repeats
/// what worked nor believes that a failed step did.
/// </summary>
public static class StepStory
{
    /// <summary>As many finished steps as are told again in every turn.</summary>
    public const int MaxCompleted = 12;
    private const int MaxName = 60;
    private const int MaxDetail = 160;

    /// <summary>"press Save", "type_text Hello Anna", "click 412,220".</summary>
    public static string InWords(ActionStep step) => InWords(step, OneLine(step.Text, MaxName));

    /// <summary>The same where it matters what exactly was written: up to that many characters of it, its line breaks as "\n".</summary>
    public static string InFullWords(ActionStep step, int longestText) => InWords(step, WithLines(step.Text, longestText));

    private static string InWords(ActionStep step, string text)
    {
        var parts = new List<string> { step.Op };
        if (step.Id is { } id) parts.Add($"#{id}");
        string keys = step.Keys is { Count: > 0 } all ? string.Join('+', all) : string.Empty;
        string[] words = [Name(step.Label), Name(step.Target), text, Name(step.Url), Name(step.Query), Name(step.Path), Name(step.Destination), Name(step.Layout), Name(step.Command), Name(step.Key), Name(keys)];
        foreach (string word in words)
            if (word.Length > 0 && !parts.Contains(word)) parts.Add(word);
        if (step.X is { } x && step.Y is { } y) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{x:0.###},{y:0.###}"));
        if (step is { Op: "zoom", Width: { } w, Height: { } h }) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{w:0.###}x{h:0.###}"));
        if (step.Op == "scroll") parts.Add($"{(step.Dy ?? -6).ToString(CultureInfo.InvariantCulture)} lines");
        return string.Join(' ', parts);
    }

    /// <summary>Which steps were taken, for the log: only their names, never what they pressed or wrote.</summary>
    public static string Names(IEnumerable<ActionStep> steps)
    {
        var all = new List<(string Op, int Times)>();
        foreach (var step in steps)
            if (all.Count > 0 && all[^1].Op == step.Op) all[^1] = (step.Op, all[^1].Times + 1);
            else all.Add((step.Op, 1));
        return string.Join(", ", all.Select(s => (s.Op.Length > 24 ? s.Op[..24] : s.Op) + (s.Times > 1 ? $" x{s.Times}" : string.Empty)));
    }

    /// <summary>What the reply did, for the place of the model's own message in the conversation.</summary>
    public static string Ran(IReadOnlyList<StepOutcome> steps) =>
        steps.Count == 0 ? string.Empty
            : "Ran: " + string.Join("; ", steps.Select(s => $"{InWords(s.Step)} -> {(s.Ok ? "OK" : $"FAILED: {OneLine(s.Detail, MaxDetail)}")}"));

    /// <summary>The steps that worked so far in this task, the newest last. Null when there are none.</summary>
    public static string? Completed(IReadOnlyList<string> done) =>
        done.Count == 0 ? null
            : "COMPLETED STEPS (they worked, do not repeat them):\n" + string.Join('\n', done.TakeLast(MaxCompleted).Select(d => $"- {d}"));

    private static string Name(string? text) => OneLine(text, MaxName);

    /// <summary>The same, but the line breaks can be seen: "milk\neggs".</summary>
    private static string WithLines(string? text, int max)
    {
        string flat = string.Join("\\n", PrivacyRedactor.RedactText((text ?? string.Empty).Trim()).ReplaceLineEndings("\n").Split('\n').Select(line => OneLine(line, max)));
        return flat.Length <= max ? flat : flat[..(char.IsHighSurrogate(flat[max - 1]) ? max - 1 : max)] + "…";
    }

    /// <summary>One line without secrets and without anything that could pass for a block of its own.</summary>
    private static string OneLine(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string flat = string.Join(' ', PrivacyRedactor.RedactText(text).Replace('<', ' ').Replace('>', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= max ? flat : flat[..max] + "…";
    }
}

/// <summary>A step that was taken and how it went.</summary>
public sealed record StepOutcome(ActionStep Step, bool Ok, string Detail);
