using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Benson.Core.Networking;

/// <summary>
/// The actions a model is told about. One that is switched off is left out: while it was offered it was tried, turned
/// down, and cost the user a turn.
/// </summary>
internal static class OfferedActions
{
    private static readonly HashSet<string> None = [];
    private static readonly ConcurrentDictionary<string, JsonNode> Schemas = new(StringComparer.Ordinal);

    /// <summary>How a skill is saved.</summary>
    internal const string SkillNote = " `save_skill {target: its name, arguments_json: \"[all its steps, each like an action here]\"}` saves what the user describes as a skill and runs none of it; " +
        "a step that needs a look then is {\"op\":\"look\",\"text\":\"what to do\"}.";

    /// <summary>What is said of the actions that can be missing: skills are switched off, or the system has no web view. In the same words as on the Mac.</summary>
    internal static readonly (string Op, string Note)[] Notes =
    [
        ("save_skill", SkillNote),
        ("mini_app", " `mini_app {label: its name, text: all the user wants of it}` makes a small app in a window of its own (a calculator, a timer, a list) or changes the one of that name, and is done at once: it is written in the background. It is sealed off and knows nothing of the computer, its files or the internet. Without `text` it opens it, or with `kind` does that: `keep`, `close`, `delete`, `delete_all`."),
        ("background", " `background {label: a short name, text: the whole task, url?}` does a task on websites in a browser of your own in the corner of the screen, while the user goes on: take it when they say in the background, or when finding something out takes several pages. It is not signed in like their browser. It is done at once: say that it is on its way. With `kind` `show` (tells you what it found), `stop` or `answer` (`text`: their words) it is about the one of that `label`."),
        ("image", " `image {text: all it should show}` makes an image (a photo, a logo, art, a wallpaper) that comes under the bar when it is ready: every image they want made or generated is one. With `kind` it is about the one that shows: `change` (`text`: only what should be different), `large`, `full`, `small`, `back` (the one before), `save` or `close`.")
    ];

    /// <summary>Fields that only these actions have.</summary>
    private static readonly (string Name, string[] Of)[] Fields = [("command", ["shell"]), ("script", ["applescript", "cdp_eval"]), ("arguments_json", ["save_skill"])];

    /// <param name="hasMiniApps">False where the system has no web view that can be sealed off.</param>
    /// <param name="hasBackgroundBrowser">False where it has none for Benson's own browser.</param>
    /// <param name="hasImages">False where Benson can't show the images it has made.</param>
    internal static IReadOnlySet<string> SwitchedOff(bool commandsAreOn, bool browserScriptsAreOn, bool skillsAreOn = true, bool hasMiniApps = true, bool hasBackgroundBrowser = true, bool hasImages = true)
    {
        var off = new HashSet<string>(StringComparer.Ordinal);
        if (!commandsAreOn) off.UnionWith(["shell", "applescript"]);
        if (!browserScriptsAreOn) off.Add("cdp_eval");
        if (!skillsAreOn) off.Add("save_skill");
        if (!hasMiniApps) off.Add("mini_app");
        if (!hasBackgroundBrowser) off.Add("background");
        if (!hasImages) off.Add("image");
        return off;
    }

    /// <summary>The schema without the actions in <paramref name="off"/>. Built once for each set of switches, so it stays the same from request to request.</summary>
    internal static JsonNode Schema(JsonNode whole, IReadOnlySet<string> off) =>
        off.Count == 0 ? whole : Schemas.GetOrAdd(string.Join(',', off.Order(StringComparer.Ordinal)), _ => Trimmed(whole, off));

    private static JsonNode Trimmed(JsonNode whole, IReadOnlySet<string> off)
    {
        var schema = whole.DeepClone();
        var fields = schema["properties"]!["actions"]!["items"]!["properties"]!.AsObject();
        var op = fields["op"]!.AsObject();
        op["enum"] = new JsonArray(op["enum"]!.AsArray().Select(name => (string)name!).Where(name => !off.Contains(name)).Select(name => (JsonNode?)name).ToArray());
        string about = ((string)op["description"]!).Replace(ScriptNote(None), ScriptNote(off), StringComparison.Ordinal);
        foreach (var (_, note) in Notes.Where(n => off.Contains(n.Op))) about = about.Replace(note, string.Empty, StringComparison.Ordinal);
        op["description"] = about;
        fields["label"]!["description"] = ((string)fields["label"]!["description"]!).Replace(LabelNote(None), LabelNote(off), StringComparison.Ordinal);
        fields["at"]!["description"] = ((string)fields["at"]!["description"]!).Replace(LaterNote(None), LaterNote(off), StringComparison.Ordinal);
        foreach (var field in Fields.Where(f => f.Of.All(off.Contains))) fields.Remove(field.Name);
        return schema;
    }

    /// <summary>When the scripts are for.</summary>
    internal static string ScriptNote(IReadOnlySet<string> off) => Named(["applescript", "shell", "cdp_eval"], off) is { Length: > 0 } scripts
        ? $" Look, click and type first: {scripts} are only for what that cannot do, or what would take many repeated steps." : string.Empty;

    internal static string LabelNote(IReadOnlySet<string> off) => Named(["shell", "applescript", "cdp_eval"], off) is { Length: > 0 } scripts
        ? $"For {scripts}, always: what it does, for the user to read before they allow it. In their language, no technical words, at most 12 words, starting with a verb (\"Move the two PDFs into Receipts\"). Otherwise the name"
        : "The name";

    internal static string LaterNote(IReadOnlySet<string> off) => off.Contains("shell") ? string.Empty : ", never a waiting `shell` command";

    /// <summary>"`a`, `b` and `c`", without those in <paramref name="off"/>.</summary>
    internal static string Named(IEnumerable<string> ops, IReadOnlySet<string> off)
    {
        var names = ops.Where(op => !off.Contains(op)).Select(op => $"`{op}`").ToList();
        return names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";
    }
}
