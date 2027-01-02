using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>
/// Makes a skill out of what the user says it should do, without doing any of it. The model turns the description into steps
/// (<c>save_skill</c>); everything else happens here: each step gets the same form as one that Benson recorded while doing a task,
/// and Benson itself says what was saved, so it never claims more than there is.
/// </summary>
internal static class SkillMaker
{
    /// <summary>For the model, so that it sends the steps again.</summary>
    public const string Unreadable = "not saved: `arguments_json` must be a JSON array of steps, each like an entry of `actions`";
    public const string NoSteps = "not saved: there are no steps. Ask what the skill should do.";

    private static readonly JsonSerializerOptions AsWritten = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The steps the model wrote, as a skill repeats them, or what was wrong with them.</summary>
    /// <param name="old">The steps of the skill that is being changed, which keep what Benson learned about them when it did them.</param>
    /// <param name="said">The user's own words of this session.</param>
    public static (IReadOnlyList<SemanticStep> Steps, string? Problem) StepsFrom(
        string json, string browser, IReadOnlyList<SemanticStep>? old = null, IReadOnlyList<string>? said = null, Func<string, string>? appName = null)
    {
        old ??= [];
        said ??= [];
        var named = appName ?? (static n => n);
        List<JsonNode?> list;
        try
        {
            switch (JsonNode.Parse(json))
            {
                case JsonArray array: list = [.. array]; break;
                case JsonObject one: list = (one["steps"] ?? one["actions"]) is JsonArray inside ? [.. inside] : [one]; break;
                default: return ([], Unreadable);
            }
        }
        catch (Exception e) when (e is JsonException or ArgumentException) { return ([], Unreadable); }

        var steps = new List<SemanticStep>();
        // What is in front at this point of the skill, as far as its steps say.
        string? front = null;
        foreach (var item in list.Take(SkillRecorder.MaxSteps))
        {
            if (item is not JsonObject raw || TextOf(raw["op"])?.Trim() is not { } op) return ([], Unreadable);
            if (op == "look")
            {
                string words = TextOf(raw["text"] ?? raw["label"] ?? raw["target"]) ?? string.Empty;
                if (words.Length == 0 || PrivacyRedactor.RedactText(words) != words) continue;
                steps.Add(old.FirstOrDefault(s => InWords(s) == words) ?? new("look") { App = front, Command = SkillText.Short(words, SkillText.LongestWords) });
                continue;
            }
            raw["op"] = op;
            if (!JarvisPrompts.TryDecodeActionStep(raw.ToJsonString(), out var action) || action is null || action.Op == "save_skill") return ([], Unreadable);

            var context = new SkillStepBuilder.Context { App = front, Command = string.Join(' ', said) };
            switch (action.Op)
            {
                case "open_app":
                    front = action.Target is { } opened ? named(opened) : front;
                    break;
                case "open_url":
                    front = browser;
                    context = context with { SiteWasAsked = IsAsked(action.Url ?? action.Target, said) };
                    break;
                case "arrange_window" when action.Target is { Length: > 0 } target && !WindowArranger.IsOnlyAPlace(target):
                    front = DesktopCommand.IsDesktopTarget(target) ? "Desktop" : named(target);
                    context = context with { App = front };
                    break;
                case "press" or "double_click" or "right_click" or "hover" or "ax_set_value":
                    // Without a kind, it may also be found by reading the screen.
                    context = context with { Label = action.Label ?? action.Target, Role = action.Role ?? (action.Op == "press" ? "text" : null) };
                    break;
            }
            switch (SkillStepBuilder.Build(action, context))
            {
                case SkillStepBuilder.Built.Step { Value: var step }:
                    if (step is { Op: "open_app" or "close_app", Target: { } app }) step = step with { Target = named(app) };
                    steps.Add(old.FirstOrDefault(s => IsSame(s, step)) ?? step);
                    break;
                case SkillStepBuilder.Built.Look { Why: var why }:
                    steps.Add(old.FirstOrDefault(s => s.Op == "look" && s.Note == why) ?? new("look") { App = front, Note = why });
                    break;
            }
        }
        var tidied = SkillRecorder.Tidied(steps);
        return tidied.Count == 0 ? ([], NoSteps) : (tidied, null);
    }

    private static string? TextOf(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    /// <summary>The same step apart from what only doing it can tell (its app, its row, how a switch was left).</summary>
    private static bool IsSame(SemanticStep a, SemanticStep b)
    {
        static bool Alike(string? x, string? y) => string.Equals(x ?? string.Empty, y ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        return a.Op == b.Op && Alike(a.Target, b.Target) && a.Url == b.Url && Alike(a.Label, b.Label) && a.Text == b.Text && a.Key == b.Key
            && (a.Keys ?? []).SequenceEqual(b.Keys ?? []) && Alike(a.Layout, b.Layout) && a.Command == b.Command && a.Script == b.Script && a.Dy == b.Dy && a.Dx == b.Dx
            && (a.Op != "arrange_window" || Alike(a.App, b.App));
    }

    /// <summary>The user named this site, or it is just a site's front page, which can carry nothing out.</summary>
    private static bool IsAsked(string? url, IReadOnlyList<string> said)
    {
        if (url is null || SkillRunner.Host(url) is not { } host) return false;
        HashSet<string> words = [.. said.SelectMany(SkillText.Words)];
        if (host.Split('.').SkipLast(1).Any(part => part != "www" && words.Contains(part))) return true;
        return Uri.TryCreate(SkillRunner.WithScheme(url), UriKind.Absolute, out var parts) && parts.Query.Length == 0 && parts.Fragment.Length == 0 && !url.Contains('?') && !url.Contains('#') &&
            parts.AbsolutePath.Length <= 1 && host.Length <= 40;
    }

    // ---------------- for the model ----------------

    /// <summary>A step that is not an action of its own, in words: one that Benson looks at the screen for, or a built-in command.</summary>
    private static string? InWords(SemanticStep step) => step.Op switch
    {
        "look" or "instant" => step.Command ?? step.Note ?? "look at the screen",
        "secret" => "the user types something private",
        _ => null
    };

    /// <summary>A text in quotation marks, with what is special in it marked.</summary>
    public static string Json(string text) => JsonSerializer.Serialize(text, AsWritten);

    /// <summary>The steps in the form the model sends them, so that it can change them.</summary>
    public static string Json(IReadOnlyList<SemanticStep> steps)
    {
        var list = new JsonArray();
        foreach (var step in steps)
        {
            var fields = new SortedDictionary<string, JsonNode?>(StringComparer.Ordinal);
            if (InWords(step) is { } words)
            {
                fields["op"] = "look";
                fields["text"] = words;
            }
            else
            {
                // `fill` is what a saved skill calls it; the model's action has another name.
                fields["op"] = step.Op == "fill" ? "ax_set_value" : step.Op;
                fields["target"] = step.Op == "arrange_window" ? step.Target ?? step.App : step.Target;
                fields["url"] = step.Url;
                fields["label"] = step.Label;
                fields["role"] = step.Role == "text" ? null : step.Role;
                fields["near"] = step.Near;
                fields["text"] = step.Text;
                fields["key"] = step.Key;
                fields["keys"] = step.Keys is null ? null : new JsonArray([.. step.Keys.Select(static k => (JsonNode?)k)]);
                fields["layout"] = step.Layout;
                fields["dy"] = step.Dy;
                fields["dx"] = step.Dx;
                fields["command"] = step.Command;
                fields["script"] = step.Script;
            }
            list.Add(new JsonObject(fields.Where(static f => f.Value is not null)));
        }
        return list.ToJsonString(AsWritten);
    }

    /// <summary>Goes with what the user says while they talk about a skill.</summary>
    /// <param name="namesOnly">They have just shown how it is done: what an older skill does would only get mixed up with it.</param>
    public static string Note(IReadOnlyList<BensonSkill> skills, string? name = null, bool namesOnly = false)
    {
        const string rules =
            "SKILLS: the user is talking about a skill: steps Benson repeats later when its name is said. Telling you what it does or should do " +
            "(\"you open X, then you...\") is no order to do it now: run none of it. As soon as you know its name and steps, send one `save_skill`, " +
            "and again with all its steps after each change. If its name or steps are missing, or you can't tell what they mean, ask. Nothing is " +
            "saved without `save_skill`, so never say that it is. Leave `say` empty with it: Benson reads out what was saved. What has to be found, " +
            "picked or judged each time it runs (\"the newest message\", \"that song from the film\") is one `look` step that says what to do in full, " +
            "with what you know about it: never a guessed address, nor their words as a search. Pages open as tabs of one window; one that goes " +
            "beside another gets its own: `open_url` with `layout`. A plain request to do something now is done as usual.";
        string text = name is null ? rules : $"{rules}\nThe user gave the new skill's name: \"{name}\".";
        // The newest ones are the likeliest to be changed.
        return skills.Count == 0 ? $"{text}\nSAVED SKILLS: none."
            : namesOnly ? $"{text}\nNAMES OF THE SAVED SKILLS: {string.Join(", ", skills.TakeLast(40).Select(static s => $"\"{s.Name}\""))}."
            : $"{text}\nSAVED SKILLS:\n{string.Join('\n', skills.TakeLast(12).Select(static s => $"\"{s.Name}\": {SkillText.Short(Json(s.Steps), 1_200)}"))}";
    }

    /// <summary>Whether the user said this name themselves, however it was written down ("morning set up").</summary>
    public static bool IsNamed(string name, IEnumerable<string> said)
    {
        static string Letters(string text) => string.Concat(text.ToLowerInvariant().Where(SkillText.IsInWord));
        string wanted = Letters(name);
        return wanted.Length > 0 && said.Any(s => Letters(s).Contains(wanted, StringComparison.Ordinal));
    }
}
