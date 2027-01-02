using System.Text;
using System.Text.Json;

namespace Benson.Core.Brain;

/// <summary>Something to do that came up. <paramref name="Who"/> is null when it is the user's own.</summary>
public sealed record NoteTask(string Text, string? Who = null);

/// <summary>What the model made of the notes, and what the card shows: a short summary, what to do, and what is still open.</summary>
public sealed record NoteSummary(string Title, string Summary, IReadOnlyList<NoteTask> Plan, IReadOnlyList<string> Questions)
{
    /// <summary>Null when the answer is no summary. The notes are shown as they are then: nothing said is lost.</summary>
    public static NoteSummary? Read(string answer)
    {
        int from = answer.IndexOf('{'), to = answer.LastIndexOf('}');
        if (from < 0 || to <= from) return null;
        try
        {
            using var json = JsonDocument.Parse(answer[from..(to + 1)], new() { AllowTrailingCommas = true });
            var all = json.RootElement;
            string summary = Text(all, "summary");
            List<NoteTask> plan =
            [
                .. Words(all, "mine").Select(static text => new NoteTask(text)),
                .. Items(all, "others").Select(static item => new NoteTask(Text(item, "task"), Name(Text(item, "who")))).Where(static task => task.Text.Length > 0)
            ];
            var questions = Words(all, "open").ToList();
            if (summary.Length == 0 && plan.Count == 0 && questions.Count == 0) return null;
            return new(Text(all, "title") is { Length: > 0 } title ? title : "Notes", summary, plan, questions);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>For Copy and Save.</summary>
    public string InWords(string? notes = null)
    {
        var text = new StringBuilder($"# {Title}\n");
        if (Summary.Length > 0) text.Append($"\n{Summary}\n");
        if (Plan.Count > 0) text.Append("\n## To do\n\n").AppendJoin('\n', Plan.Select(static t => t.Who is null ? $"- {t.Text}" : $"- {t.Who}: {t.Text}")).Append('\n');
        if (Questions.Count > 0) text.Append("\n## Still open\n\n").AppendJoin('\n', Questions.Select(static q => $"- {q}")).Append('\n');
        if (!string.IsNullOrWhiteSpace(notes)) text.Append($"\n## What was said\n\n{notes.Replace("\n", "\n\n")}\n");
        return text.ToString();
    }

    private static IEnumerable<string> Words(JsonElement from, string name) =>
        Items(from, name).Select(static item => item.ValueKind == JsonValueKind.String ? item.GetString()!.Trim() : string.Empty).Where(static text => text.Length > 0);

    /// <summary>The model writes "the other person" where the notes have no name.</summary>
    private static string Name(string who) => who.Length == 0 || who.ToLowerInvariant() is "others" or "other" or "the others" or "the other person" or "other person" or "the other speaker" or "the caller" ? NoteBook.Others : char.ToUpperInvariant(who[0]) + who[1..];

    private static string Text(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : string.Empty;

    private static IEnumerable<JsonElement> Items(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];
}
