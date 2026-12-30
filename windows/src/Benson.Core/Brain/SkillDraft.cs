using System.Globalization;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Brain;

/// <summary>What a step written by hand does.</summary>
public enum SkillStepKind
{
    OpenApp, OpenSite, Words, Click, Type, Keys, Arrange, CloseApp,
    // Only shown for steps that Benson recorded.
    DoubleClick, RightClick, Fill, WaitFor, GoToWindow,
    /// <summary>It can be moved or removed, but there is nothing in it to write.</summary>
    Fixed
}

/// <summary>Where a window goes. A website can also stay a tab of the window in front.</summary>
public enum SkillPlace { Tab, Left, Right, Full, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight, FullScreen }

/// <summary>The words of the Skills page in Settings, the same on both systems.</summary>
public static class SkillSettingsText
{
    public static string SwitchDetail(bool isOn, bool hasSkills) => isOn
        ? $"A few steps under one name. Say the name and {AssistantName.Current} does them all."
        : hasSkills ? "Off. Your saved skills are kept, but none of them runs." : "Off. No task is kept or saved.";

    public const string PageTitle = "Skills";
    public const string Switch = "Use skills";
    public const string Suggests = "Suggest skills";
    public static string SuggestsDetail => $"Once you\u2019ve done the same thing three times, {AssistantName.Current} asks if it should be a skill.";
    public const string Heading = "Your skills";
    public const string EmptyTitle = "No skills yet";
    public static string EmptyDetail => $"Make one here, or by talking to {AssistantName.Current}.";
    public const string Footer = "Say a skill\u2019s name to run it, or say what to change. Skills stay on your computer, and risky steps still ask you first.";
    public const string New = "New Skill\u2026";
    public const string TalkHeading = "Or make one by talking";

    public static readonly IReadOnlyList<(string Title, string Detail)> Examples =
    [
        ("Describe it", "\u201CMake a skill called morning setup. Open Slack on the left and my calendar on the right.\u201D"),
        ("Or show it once", "Do the task by voice, then say \u201Csave that as a skill called morning setup\u201D.")
    ];

    public const string AutomaticTitle = "Start by itself";
    public const string AutomaticDetail = "Also runs when what you say is close to its name. Off means only when you ask for it by name.";
    public static string DeleteQuestion(string name) => $"Delete \u201C{name}\u201D?";
    public const string DeleteDetail = "This can\u2019t be undone.";

    public const string EditorFooter = "Steps in your words use your AI model. The others run by themselves.";
    public const string NameExample = "Morning setup";

    /// <summary>The line below a skill's name.</summary>
    public static string Detail(BensonSkill skill)
    {
        List<string> parts = [skill.Steps.Count == 1 ? "1 step" : $"{skill.Steps.Count} steps"];
        if (skill.LookSteps > 0) parts.Add($"looks at the screen for {(skill.LookSteps == 1 ? "one" : skill.LookSteps.ToString(CultureInfo.InvariantCulture))} of them");
        if (skill.UseAutomatically) parts.Add("starts by itself");
        if (skill.FlaggedNeedsReview) parts.Add("needed help the last few times, so check its steps");
        return string.Join(", ", parts);
    }

    public static readonly IReadOnlyList<SkillStepKind> Choices =
    [
        SkillStepKind.OpenApp, SkillStepKind.OpenSite, SkillStepKind.Click, SkillStepKind.Type, SkillStepKind.Keys, SkillStepKind.Arrange, SkillStepKind.CloseApp, SkillStepKind.Words
    ];

    public static string Title(this SkillStepKind kind) => kind switch
    {
        SkillStepKind.OpenApp => "Open app",
        SkillStepKind.OpenSite => "Open website",
        SkillStepKind.Words => "In your words",
        SkillStepKind.Click => "Click",
        SkillStepKind.Type => "Type",
        SkillStepKind.Keys => "Press keys",
        SkillStepKind.Arrange => "Put the window",
        SkillStepKind.CloseApp => "Close app",
        SkillStepKind.DoubleClick => "Double-click",
        SkillStepKind.RightClick => "Right-click",
        SkillStepKind.Fill => "Fill in",
        SkillStepKind.WaitFor => "Wait for",
        SkillStepKind.GoToWindow => "Go to window",
        _ => "Step"
    };

    /// <summary>What the empty field shows.</summary>
    public static string Example(this SkillStepKind kind) => kind switch
    {
        SkillStepKind.OpenApp or SkillStepKind.CloseApp => "Slack",
        SkillStepKind.OpenSite => "chess.com",
        SkillStepKind.Words => "Play the newest video from my subscriptions",
        SkillStepKind.Click or SkillStepKind.DoubleClick or SkillStepKind.RightClick => "Name of the button or link",
        SkillStepKind.Type or SkillStepKind.Fill => "Text",
        SkillStepKind.Keys => "Ctrl + T",
        SkillStepKind.WaitFor => "Text on the screen",
        SkillStepKind.GoToWindow => "Its title",
        _ => string.Empty
    };

    public static bool HasText(this SkillStepKind kind) => kind is not (SkillStepKind.Arrange or SkillStepKind.Fixed);

    /// <summary>More than a few words fit in it.</summary>
    public static bool IsLong(this SkillStepKind kind) => kind is SkillStepKind.Words or SkillStepKind.Type or SkillStepKind.Fill;

    internal static WindowTileLayout? Layout(this SkillPlace place) => place switch
    {
        SkillPlace.Left => WindowTileLayout.LeftHalf,
        SkillPlace.Right => WindowTileLayout.RightHalf,
        SkillPlace.Full => WindowTileLayout.Maximize,
        SkillPlace.Top => WindowTileLayout.TopHalf,
        SkillPlace.Bottom => WindowTileLayout.BottomHalf,
        SkillPlace.TopLeft => WindowTileLayout.TopLeft,
        SkillPlace.TopRight => WindowTileLayout.TopRight,
        SkillPlace.BottomLeft => WindowTileLayout.BottomLeft,
        SkillPlace.BottomRight => WindowTileLayout.BottomRight,
        SkillPlace.FullScreen => WindowTileLayout.FullScreen,
        _ => null
    };

    internal static SkillPlace PlaceOf(string? layout) => WindowArranger.LayoutOf(layout) is { } known ? Enum.GetValues<SkillPlace>().First(p => p.Layout() == known) : SkillPlace.Tab;

    /// <summary>The places a step of this kind can have. Only a website can stay a tab.</summary>
    public static IReadOnlyList<SkillPlace> PlacesFor(SkillStepKind kind) => [.. Enum.GetValues<SkillPlace>().Where(p => kind == SkillStepKind.OpenSite || p != SkillPlace.Tab)];

    /// <summary>In the list of places a step can have.</summary>
    public static string Title(this SkillPlace place, bool isSite) => place.Layout() switch
    {
        null => "in a tab",
        WindowTileLayout.Maximize => isSite ? "own window, full" : "across the screen",
        { } layout => isSite ? $"own window, {WindowArranger.Key(layout).Replace('_', ' ')}" : SkillText.Side(layout)
    };
}

/// <summary>One row of the editor: a kind of step and what the user wrote for it.</summary>
public sealed class SkillDraftStep
{
    public SkillDraftStep(SkillStepKind kind, string text = "", SkillPlace? place = null) =>
        (Kind, Text, Place) = (kind, text, place ?? (kind == SkillStepKind.Arrange ? SkillPlace.Left : SkillPlace.Tab));

    public SkillDraftStep(SemanticStep saved)
    {
        Saved = saved;
        (Kind, Text, Place) = Shown(saved);
    }

    public Guid Id { get; } = Guid.NewGuid();
    public SkillStepKind Kind { get; private set; }
    public string Text { get; set; }
    public SkillPlace Place { get; set; }
    /// <summary>The saved step this row began as.</summary>
    public SemanticStep? Saved { get; }

    /// <summary>The kind it was saved as, so an edit keeps the app it belongs to.</summary>
    public SkillStepKind? SavedKind => Saved is null ? null : Shown(Saved).Kind;

    /// <summary>The kinds to choose from: those a new step can have, and those this row was or is.</summary>
    public IReadOnlyList<SkillStepKind> Kinds =>
        [.. SkillSettingsText.Choices.Concat(new[] { SavedKind, Kind }.OfType<SkillStepKind>().Where(static k => k != SkillStepKind.Fixed)).Distinct()];

    /// <summary>What the empty field shows. For a step Benson could not repeat, it says why.</summary>
    public string Hint => Kind == SkillStepKind.Words && Saved?.Note is { } why ? $"Say what to do here: {why}" : Kind.Example();

    /// <summary>How a saved step looks as a row.</summary>
    internal static (SkillStepKind Kind, string Text, SkillPlace Place) Shown(SemanticStep step)
    {
        static (SkillStepKind, string, SkillPlace) Row(SkillStepKind kind, string? text, SkillPlace place = SkillPlace.Tab) => text is null ? (SkillStepKind.Fixed, string.Empty, SkillPlace.Tab) : (kind, text, place);
        return step.Op switch
        {
            "open_app" => Row(SkillStepKind.OpenApp, step.Target),
            "close_app" => Row(SkillStepKind.CloseApp, step.Target),
            "open_url" => Row(SkillStepKind.OpenSite, step.Url?.StartsWith("https://", StringComparison.Ordinal) == true ? step.Url[8..] : step.Url, SkillSettingsText.PlaceOf(step.Layout)),
            // "Turn on Wi-Fi" is more than a click, and the only text box in a window has no name to write.
            "press" => Row(SkillStepKind.Click, step.State is null ? step.Label : null),
            "double_click" => Row(SkillStepKind.DoubleClick, step.Label),
            "right_click" => Row(SkillStepKind.RightClick, step.Label),
            "type_text" => Row(SkillStepKind.Type, step.Text),
            "fill" => Row(SkillStepKind.Fill, step.Text),
            "key" => Row(SkillStepKind.Keys, step.Key is null ? null : SkillText.KeyNames([step.Key])),
            "hotkey" => Row(SkillStepKind.Keys, step.Keys is null ? null : SkillText.KeyNames(step.Keys)),
            "wait_for" => Row(SkillStepKind.WaitFor, step.Text),
            "focus_window" => Row(SkillStepKind.GoToWindow, step.Target),
            "arrange_window" when step.Target is null && WindowArranger.LayoutOf(step.Layout) is not null => (SkillStepKind.Arrange, string.Empty, SkillSettingsText.PlaceOf(step.Layout)),
            // One Benson could not repeat: an empty row that says why and can be put in words.
            "look" => (SkillStepKind.Words, step.Command ?? string.Empty, SkillPlace.Tab),
            _ => (SkillStepKind.Fixed, string.Empty, SkillPlace.Tab)
        };
    }

    internal bool IsAsSaved => Saved is not null && Shown(Saved) == (Kind, Text, Place);

    /// <summary>Changing the kind starts a new step in this row.</summary>
    public void Become(SkillStepKind kind)
    {
        if (kind == Kind) return;
        if (Saved is not null && SavedKind == kind)
        {
            (Kind, Text, Place) = Shown(Saved);
            return;
        }
        Place = kind == SkillStepKind.Arrange ? SkillPlace.Left : SkillPlace.Tab;
        if (!kind.HasText() || Kind == SkillStepKind.Keys || kind == SkillStepKind.Keys) Text = string.Empty;
        Kind = kind;
    }
}

/// <param name="Step">The row it is about. Null for the name or the whole skill.</param>
public sealed record SkillDraftProblem(Guid? Step, string Text);

/// <summary>
/// A skill as it is written by hand in Settings. A step that is left as it was keeps everything Benson learned when it did it. A
/// changed or new one gets the same form as a step Benson recorded, through the same checks, so nothing written here can hold a
/// password or skip a question.
/// </summary>
public sealed class SkillDraft
{
    public SkillDraft() => Steps = [new(SkillStepKind.OpenApp)];

    public SkillDraft(BensonSkill skill) => (Name, Steps, Id) = (skill.Name, [.. skill.Steps.Select(static s => new SkillDraftStep(s))], skill.Id);

    public string Name { get; set; } = string.Empty;
    public List<SkillDraftStep> Steps { get; }
    /// <summary>The skill being changed, null for a new one.</summary>
    public Guid? Id { get; }
    public string Title => Id is null ? "New Skill" : "Edit Skill";
    public bool IsFull => Steps.Count >= SkillRecorder.MaxSteps;

    public void Move(Guid id, int by)
    {
        int from = Steps.FindIndex(s => s.Id == id), to = from + by;
        if (from >= 0 && to >= 0 && to < Steps.Count) (Steps[from], Steps[to]) = (Steps[to], Steps[from]);
    }

    /// <summary>For each row, the app its step belongs to (when Benson knows one) and the app the rows before it leave in front.</summary>
    private List<(string? App, string? Front)> Places(string browser, Func<string, string> appName)
    {
        var places = new List<(string?, string?)>();
        string? front = null;
        // "Open Slack" became "Open Discord": what was done in Slack after it belongs in Discord now.
        var instead = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Steps)
        {
            string? app = row.Kind == row.SavedKind ? row.Saved?.App : null;
            if (app is not null && instead.TryGetValue(app, out string? now)) app = now;
            places.Add((app, front));
            switch (row.Kind)
            {
                case SkillStepKind.OpenApp:
                    front = appName(row.Text.Trim());
                    if (row.SavedKind != SkillStepKind.OpenApp || row.Saved?.Target is not { } old) break;
                    if (front.Length == 0 || front.Equals(old, StringComparison.OrdinalIgnoreCase)) instead.Remove(old);
                    else instead[old] = front;
                    break;
                case SkillStepKind.OpenSite: front = browser; break;
                default: front = app ?? front; break;
            }
        }
        return places;
    }

    /// <summary>The app a row happens in when that is not the one the rows before it leave in front, so that the list never hides it.</summary>
    public IReadOnlyDictionary<Guid, string> Elsewhere(string browser, Func<string, string>? appName = null)
    {
        var places = Places(browser, appName ?? (static n => n));
        return Steps.Zip(places).Where(static x => !string.IsNullOrEmpty(x.Second.App) && !(x.Second.Front is { } front && IsSame(x.Second.App, front))).ToDictionary(static x => x.First.Id, static x => x.Second.App!);
    }

    /// <summary>Pages open in the default browser, which may be another one by now.</summary>
    private static bool IsSame(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase) || (SafetyGate.IsBrowserApp(a) && SafetyGate.IsBrowserApp(b));

    // ---------------- saving ----------------

    /// <summary>Puts it in the store, or tells the first thing that has to be put right.</summary>
    public SkillDraftProblem? SaveTo(SkillStore store, string browser, Func<string, string> appName, Func<string, bool> hasApp, string wakeWord = "benson", IReadOnlyList<string>? shortcutTriggers = null)
    {
        string name = Name.Trim();
        if (name.Length == 0) return new(null, "Give it a name. You say it to run the skill.");
        string? was = Id is { } id ? store.All().FirstOrDefault(s => s.Id == id)?.Name : null;
        if ((was is null || SkillStore.NormalizeName(was) != SkillStore.NormalizeName(name)) && SkillNamePolicy.Problem(name, hasApp, wakeWord, shortcutTriggers) is { } problem) return new(null, problem.Message(name));
        var (steps, wrong) = Built(browser, appName, hasApp);
        if (wrong is not null) return wrong;
        return store.Keep(Id, name, steps).Result switch
        {
            SkillEditResult.Saved => null,
            SkillEditResult.NameTaken => new(null, "You already have a skill with that name."),
            SkillEditResult.Full => new(null, $"You have {SkillStore.MaxSkills} skills, the most there can be. Delete one first."),
            _ => new(null, "This could not be saved. Try again.")
        };
    }

    /// <summary>The steps as the skill keeps them, or the first thing that has to be put right.</summary>
    internal (IReadOnlyList<SemanticStep> Steps, SkillDraftProblem? Problem) Built(string browser, Func<string, string>? appName = null, Func<string, bool>? hasApp = null)
    {
        if (Steps.Count == 0) return ([], new(null, "Add at least one step."));
        var named = appName ?? (static n => n);
        var built = new List<SemanticStep>();
        var places = Places(browser, named);
        for (int i = 0; i < Steps.Count; i++)
        {
            var row = Steps[i];
            (IReadOnlyList<SemanticStep>, SkillDraftProblem?) Wrong(string text) => ([], new(row.Id, $"Step {i + 1} {text}"));
            string words = row.Text.Trim();
            string? app = places[i].App ?? places[i].Front;
            if (row.IsAsSaved)
            {
                built.Add(row.Saved! with { App = places[i].App });
                continue;
            }
            if (row.Kind.HasText() && words.Length == 0) return Wrong("is empty. Fill it in or remove it.");

            ActionStep action;
            var context = new SkillStepBuilder.Context { App = app };
            switch (row.Kind)
            {
                case SkillStepKind.OpenApp or SkillStepKind.CloseApp:
                    string wanted = named(words);
                    if (hasApp?.Invoke(wanted) == false)
                        return Wrong($"needs an app on this computer: there is none called \u201C{SkillText.Short(words, 30)}\u201D. For a site, choose \u201C{SkillStepKind.OpenSite.Title()}\u201D.");
                    action = new() { Op = row.Kind == SkillStepKind.OpenApp ? "open_app" : "close_app", Target = wanted };
                    break;
                case SkillStepKind.OpenSite:
                    if (Address(words) is not { } url) return Wrong("needs a web address, such as chess.com.");
                    action = new() { Op = "open_url", Url = url, Layout = row.Place.Layout() is { } side ? WindowArranger.Key(side) : null };
                    context = context with { SiteWasAsked = true };
                    break;
                case SkillStepKind.Words:
                    if (PrivacyRedactor.RedactText(words) != words) return Wrong(IsPrivate);
                    if (words.Length > SkillText.LongestWords) return Wrong("is too long. Split it into two steps.");
                    built.Add(new("look") { App = app, Command = words });
                    continue;
                case SkillStepKind.Click or SkillStepKind.DoubleClick or SkillStepKind.RightClick:
                    action = new() { Op = row.Kind == SkillStepKind.Click ? "press" : row.Kind == SkillStepKind.DoubleClick ? "double_click" : "right_click", Label = words };
                    // It may also be found by reading the screen.
                    context = context with { Label = words, Role = row.Kind == SkillStepKind.Click ? "text" : null };
                    break;
                case SkillStepKind.Type:
                    action = new() { Op = "type_text", Text = row.Text };
                    context = context with { HadTextFocus = row.SavedKind == SkillStepKind.Type ? row.Saved?.NeedsFocus : null };
                    break;
                case SkillStepKind.Fill:
                    action = new() { Op = "ax_set_value", Text = row.Text, Label = row.Saved?.Label };
                    context = context with { Label = row.Saved?.Label, Near = row.Saved?.Near, Role = row.Saved?.Role };
                    break;
                case SkillStepKind.Keys:
                    if (KeysIn(words) is not { } keys) return Wrong("needs a key or a shortcut, such as Enter or Ctrl + T.");
                    action = keys.Count == 1 ? new() { Op = "key", Key = keys[0] } : new() { Op = "hotkey", Keys = keys };
                    break;
                case SkillStepKind.WaitFor: action = new() { Op = "wait_for", Text = words }; break;
                case SkillStepKind.GoToWindow: action = new() { Op = "focus_window", Target = words }; break;
                case SkillStepKind.Arrange: action = new() { Op = "arrange_window", Layout = WindowArranger.Key(row.Place.Layout() ?? WindowTileLayout.Maximize) }; break;
                default: continue;
            }
            if (SkillStepBuilder.Build(action, context) is not SkillStepBuilder.Built.Step { Value: { Op: not "secret" } step }) return Wrong(IsPrivate);
            built.Add(step);
        }
        return (built, null);
    }

    private const string IsPrivate = "looks private, such as a password or a code, and those are never saved. Remove it.";

    /// <summary>"chess.com" as a full address, null when it is none.</summary>
    internal static string? Address(string text)
    {
        if (text.Any(char.IsWhiteSpace)) return null;
        string full = SkillRunner.WithScheme(text);
        return Uri.TryCreate(full, UriKind.Absolute, out var parts) && parts.Scheme is "http" or "https" &&
            (parts.Host == "localhost" || (parts.Host.Contains('.') && parts.Host[0] != '.' && parts.Host[^1] != '.')) ? full : null;
    }

    private static readonly (string Said, string Key)[] SaidKeys =
    [
        ("page up", "pageup"), ("page down", "pagedown"), ("up arrow", "up"), ("down arrow", "down"), ("left arrow", "left"), ("right arrow", "right"),
        ("arrow up", "up"), ("arrow down", "down"), ("arrow left", "left"), ("arrow right", "right"), ("space bar", "space")
    ];

    /// <summary>"Ctrl Shift T" or "ctrl+t" as the keys Benson presses: the held ones first, then the one key. Null when it is no shortcut.</summary>
    internal static List<string>? KeysIn(string text)
    {
        string spaced = SaidKeys.Aggregate(text.ToLowerInvariant(), static (said, k) => said.Replace(k.Said, k.Key, StringComparison.Ordinal));
        var parts = new List<string>();
        foreach (string word in spaced.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length == 1)
            {
                parts.Add(word);
                continue;
            }
            parts.AddRange(word.Split(['+', '-'], StringSplitOptions.RemoveEmptyEntries));
            // "ctrl++" and "ctrl+-": the last sign is the key.
            if (word[^1] is '+' or '-') parts.Add(word[^1].ToString());
        }
        var held = new List<string>();
        string? key = null;
        for (int i = 0; i < parts.Count; i++)
        {
            string part = parts[i];
            if (part == "key" || (i < parts.Count - 1 && part is "and" or "plus" or "+" or "-")) continue;
            string? modifier = part switch
            {
                "ctrl" or "control" => "ctrl",
                "alt" or "option" or "opt" => "alt",
                "shift" => "shift",
                "win" or "windows" or "super" or "meta" => "win",
                _ => null
            };
            if (modifier is not null)
            {
                if (!held.Contains(modifier)) held.Add(modifier);
                continue;
            }
            string named = part switch { "return" => "enter", "escape" => "esc", "del" => "delete", _ => part };
            if (key is not null || KeyCombo.Of(KeyModifiers.None, named) is null) return null;
            key = named;
        }
        return key is null ? null : [.. held, key];
    }
}
