using System.Text.Json;
using System.Text.Json.Serialization;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>One step that a skill repeats, taken from what a task did: by name, address or shortcut, never by position.</summary>
public sealed record SemanticStep(string Op)
{
    public string? Label { get; init; }
    public string? Role { get; init; }
    public string? Near { get; init; }
    public string? Target { get; init; }
    public string? Url { get; init; }
    public string? Text { get; init; }
    public string? Key { get; init; }
    public IReadOnlyList<string>? Keys { get; init; }
    public string? Expect { get; init; }
    public string? Layout { get; init; }
    /// <summary>The app that was in front when the step was recorded, so that a replay acts in the same place.</summary>
    public string? App { get; init; }
    /// <summary><c>open_url</c>: the user asked for this site themselves, as they do again by asking for the skill.</summary>
    public bool? Asked { get; init; }
    /// <summary>A switch or checkbox: what it was set to. Already like that means there is nothing to press.</summary>
    public string? State { get; init; }
    /// <summary><c>scroll</c></summary>
    public int? Dx { get; init; }
    public int? Dy { get; init; }
    /// <summary><c>instant</c>: a built-in command in the user's words. <c>shell</c>: the command. <c>look</c>: what the step was part of.</summary>
    public string? Command { get; init; }
    /// <summary><c>applescript</c></summary>
    public string? Script { get; init; }
    /// <summary><c>type_text</c>: a text field had the keyboard when this was typed, so a replay waits for one.</summary>
    public bool? NeedsFocus { get; init; }
    /// <summary><c>look</c>: why the step can't be repeated by itself, in plain words.</summary>
    public string? Note { get; init; }

    private (object, object, object, object) Values =>
        ((Op, Label, Role, Near, Target, Url, Text), (Key, Expect, Layout, App, Asked, State), (Dx, Dy, Command, Script, NeedsFocus, Note), Keys is null);

    /// <summary>Two lists of keys are the same when they hold the same keys.</summary>
    public bool Equals(SemanticStep? other) => other is not null && Values.Equals(other.Values) && (Keys ?? []).SequenceEqual(other.Keys ?? []);

    public override int GetHashCode() => Values.GetHashCode();

    /// <summary>
    /// The repeatable form of a step that was done, or null when it has none (a click on something without a name).
    /// <see cref="SkillStepBuilder"/> says why, so the user can be told.
    /// </summary>
    public static SemanticStep? From(ActionStep action, string? resolvedLabel = null) =>
        (SkillStepBuilder.Build(action, new() { Label = resolvedLabel }) as SkillStepBuilder.Built.Step)?.Value;

    /// <param name="expecting">False leaves out what should be on screen afterwards, so a slow page is not taken for a failed step.</param>
    public ActionStep ToActionStep(bool expecting = true) => new()
    {
        Op = Op,
        Dx = Dx,
        Dy = Dy,
        Text = Text,
        Key = Key,
        Keys = Keys is null ? null : [.. Keys],
        Target = Target,
        Url = Url,
        Script = Script,
        Command = Op == "shell" ? Command : null,
        Label = Label,
        Role = Role,
        Near = Near,
        Expect = expecting ? Expect : null,
        Path = Op == "show_in_folder" ? Target : null,
        Layout = Layout
    };
}

/// <summary>
/// A task that was taught once and runs by its name. <see cref="UseAutomatically"/> is always off at first: a skill runs only
/// when its name is said, until the user switches that on for this very skill.
/// </summary>
public sealed record BensonSkill
{
    public const int FailureFlagThreshold = 3;

    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; init; }
    public IReadOnlyList<string> TriggerPhrases { get; init; } = [];
    public required IReadOnlyList<SemanticStep> Steps { get; init; }
    public bool UseAutomatically { get; init; }
    public int FailureCount { get; init; }
    public bool FlaggedNeedsReview { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
    /// <summary>What the user said when the skill was made, for the model if a step can't be found.</summary>
    public IReadOnlyList<string>? Commands { get; init; }

    /// <summary>How many steps Benson has to look at the screen for.</summary>
    [JsonIgnore] public int LookSteps => Steps.Count(static s => s.Op == "look");
}

public enum SkillRenameResult { Renamed, NotFound, NameTaken }

public enum SkillEditResult { Saved, NameTaken, Full, Failed }

/// <summary>
/// The user's skills, in one file only they can read.
/// <para>
/// Every new skill runs by its name only; there is no switch for all of them at once. A skill never gets past
/// <see cref="SafetyGate"/>: each step runs as an ordinary <see cref="ActionStep"/> (<see cref="SkillRunner"/>), and the model
/// takes over when something on the screen can't be found.
/// </para>
/// Only the user's own words make, change or run a skill (<see cref="SkillLanguage"/>), never text from a page or a message.
/// </summary>
public sealed class SkillStore
{
    public const int MaxSkills = 200;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true
    };

    private static readonly char[] AroundNames = ['.', ',', '!', '?', ';', ':', '"', '\''];
    private static readonly char[] AroundNewNames = ['"', '\'', '.', '!', '?'];

    private readonly object _lock = new();
    private readonly Func<bool> _isOn;
    private bool _isLoaded;
    private List<BensonSkill> _skills = [];

    /// <param name="isOn">The switch in Settings. Off: no skill runs and none is made; the saved ones are kept.</param>
    public SkillStore(string? path = null, Func<bool>? isOn = null)
    {
        FilePath = path ?? BensonPaths.SkillsFilePath;
        _isOn = isOn ?? (static () => true);
    }

    public string FilePath { get; }
    public bool IsOn => _isOn();

    /// <summary>After every change, on the thread that made it, so that an open Settings page follows.</summary>
    public event Action? Changed;

    public static string NormalizeName(string raw) =>
        string.Join(' ', Trimmed(raw, AroundNames).ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Trimmed(string raw, char[] marks)
    {
        int start = 0, end = raw.Length;
        bool IsAround(char c) => char.IsWhiteSpace(c) || marks.Contains(c);
        while (start < end && IsAround(raw[start])) start++;
        while (end > start && IsAround(raw[end - 1])) end--;
        return raw[start..end];
    }

    private static string CleanName(string raw) => Trimmed(PrivacyRedactor.RedactText(raw), AroundNewNames);

    private static string[] Triggers(IEnumerable<string> phrases) =>
        [.. phrases.Select(NormalizeName).Where(static p => p.Length > 0).Distinct().Order(StringComparer.Ordinal)];

    private int IndexOf(string normalized) => _skills.FindIndex(s => NormalizeName(s.Name) == normalized);

    // ---------------- saving, finding, changing ----------------

    public IReadOnlyList<BensonSkill> All()
    {
        lock (_lock)
        {
            LoadIfNeeded();
            return [.. _skills];
        }
    }

    public IReadOnlyList<string> Names() => [.. All().Select(static s => s.Name)];

    public bool IsFull => All().Count >= MaxSkills;

    /// <summary>
    /// Saves a new skill, or replaces the one with the same name when <paramref name="replaceExisting"/> is set (whoever calls
    /// this asks the user first). Null when nothing was saved: no steps, the name is taken, or the list is full.
    /// </summary>
    public BensonSkill? Save(string name, IReadOnlyList<SemanticStep> steps, IReadOnlyList<string>? triggerPhrases = null, bool useAutomatically = false,
        IReadOnlyList<string>? commands = null, bool replaceExisting = false)
    {
        string clean = CleanName(name), wanted = NormalizeName(clean);
        if (wanted.Length == 0 || steps.Count == 0) return null;
        return Changing(() =>
        {
            string[] triggers = Triggers([clean, .. triggerPhrases ?? []]);
            if (IndexOf(wanted) is >= 0 and var at)
            {
                if (!replaceExisting) return null;
                _skills[at] = _skills[at] with { Name = clean, Steps = steps, TriggerPhrases = triggers, Commands = commands, FailureCount = 0, FlaggedNeedsReview = false };
                return _skills[at];
            }
            if (_skills.Count >= MaxSkills) return null;
            var added = new BensonSkill { Name = clean, TriggerPhrases = triggers, Steps = steps, UseAutomatically = useAutomatically, Commands = commands };
            _skills.Add(added);
            return added;
        });
    }

    /// <summary>Gives a skill another name, never one that another skill has.</summary>
    public SkillRenameResult Rename(string oldName, string newName)
    {
        string old = NormalizeName(oldName), clean = CleanName(newName), wanted = NormalizeName(clean);
        if (old.Length == 0 || wanted.Length == 0) return SkillRenameResult.NotFound;
        var result = SkillRenameResult.NotFound;
        Changing(() =>
        {
            if (IndexOf(old) is not (>= 0 and var at)) return null;
            if (_skills.Where((s, i) => i != at && NormalizeName(s.Name) == wanted).Any())
            {
                result = SkillRenameResult.NameTaken;
                return null;
            }
            result = SkillRenameResult.Renamed;
            return _skills[at] = _skills[at] with { Name = clean, TriggerPhrases = Triggers([.. _skills[at].TriggerPhrases.Where(p => p != old), wanted]) };
        }, keepsWhatFailed: true);
        return result;
    }

    /// <summary>Saves a skill written in Settings: a new one, or the one with this id under the name and steps it has now.</summary>
    public (SkillEditResult Result, BensonSkill? Skill) Keep(Guid? id, string name, IReadOnlyList<SemanticStep> steps)
    {
        string clean = CleanName(name), wanted = NormalizeName(clean);
        if (wanted.Length == 0 || steps.Count == 0) return (SkillEditResult.Failed, null);
        var refused = SkillEditResult.Failed;
        var saved = Changing(() =>
        {
            int at = _skills.FindIndex(s => s.Id == id);
            if (_skills.Where((s, i) => i != at && NormalizeName(s.Name) == wanted).Any())
            {
                refused = SkillEditResult.NameTaken;
                return null;
            }
            if (at < 0)
            {
                // A new one, or one that was deleted while it was being changed.
                if (_skills.Count >= MaxSkills)
                {
                    refused = SkillEditResult.Full;
                    return null;
                }
                var added = new BensonSkill { Name = clean, TriggerPhrases = [wanted], Steps = steps };
                _skills.Add(added);
                return added;
            }
            string old = NormalizeName(_skills[at].Name);
            var changed = _skills[at] with { Name = clean, TriggerPhrases = Triggers([.. _skills[at].TriggerPhrases.Where(p => p != old), wanted]) };
            // What was said when it was made may name steps that are gone.
            if (!changed.Steps.SequenceEqual(steps)) changed = changed with { Steps = steps, Commands = null, FailureCount = 0, FlaggedNeedsReview = false };
            return _skills[at] = changed;
        });
        return saved is null ? (refused, null) : (SkillEditResult.Saved, saved);
    }

    public BensonSkill? SetUseAutomatically(string name, bool enabled) => Change(name, s => enabled
        ? s with { UseAutomatically = true, FlaggedNeedsReview = false, FailureCount = 0 }
        : s with { UseAutomatically = false });

    public bool Delete(string name)
    {
        string wanted = NormalizeName(name);
        return wanted.Length > 0 && Changing(() =>
        {
            if (IndexOf(wanted) is not (>= 0 and var at)) return null;
            var gone = _skills[at];
            _skills.RemoveAll(s => NormalizeName(s.Name) == wanted);
            return gone;
        }, keepsWhatFailed: true) is not null;
    }

    /// <summary>The skill with this name, whether or not it may run by itself.</summary>
    public BensonSkill? Lookup(string name)
    {
        string wanted = NormalizeName(name);
        return wanted.Length == 0 ? null : All().FirstOrDefault(s => NormalizeName(s.Name) == wanted);
    }

    /// <summary>The skill that a command asks for without naming it. Only one the user lets run by itself, and only while it works.</summary>
    public BensonSkill? AutoMatch(string command)
    {
        if (!IsOn) return null;
        string said = NormalizeName(command);
        HashSet<string> words = [.. said.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        // "Cancel my morning check" names the skill but asks for something else.
        if (words.Count == 0 || words.Overlaps(SkillLanguage.WordsAgainstRunning)) return null;
        List<BensonSkill> able = [.. All().Where(static s => s.UseAutomatically && !s.FlaggedNeedsReview)];
        if (able.Find(s => NormalizeName(s.Name) == said || s.TriggerPhrases.Any(p => NormalizeName(p) == said)) is { } exact) return exact;
        // Every word of the phrase, and at most two others.
        return able.Find(s => s.TriggerPhrases.Prepend(s.Name).Any(phrase =>
        {
            HashSet<string> wanted = [.. NormalizeName(phrase).Split(' ', StringSplitOptions.RemoveEmptyEntries)];
            return wanted.Count >= 2 && wanted.IsSubsetOf(words) && words.Count <= wanted.Count + 2;
        }));
    }

    /// <summary>Counts a run that went wrong. After a few in a row the skill is marked as one to look at.</summary>
    public BensonSkill? RecordFailure(Guid id) => Change(s => s.Id == id, static s => s with
    {
        FailureCount = s.FailureCount + 1,
        FlaggedNeedsReview = s.FlaggedNeedsReview || s.FailureCount + 1 >= BensonSkill.FailureFlagThreshold
    });

    public void RecordSuccess(Guid id) => Change(s => s.Id == id && (s.FailureCount != 0 || s.FlaggedNeedsReview), static s => s with { FailureCount = 0, FlaggedNeedsReview = false });

    public void Clear()
    {
        lock (_lock)
        {
            _skills = [];
            _isLoaded = true;
            try { File.Delete(FilePath); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Changed?.Invoke();
    }

    private BensonSkill? Change(string name, Func<BensonSkill, BensonSkill> to)
    {
        string wanted = NormalizeName(name);
        return wanted.Length == 0 ? null : Change(s => NormalizeName(s.Name) == wanted, to);
    }

    private BensonSkill? Change(Func<BensonSkill, bool> which, Func<BensonSkill, BensonSkill> to) => Changing(() =>
    {
        int at = _skills.FindIndex(s => which(s));
        return at < 0 ? null : _skills[at] = to(_skills[at]);
    }, keepsWhatFailed: true);

    /// <summary>One change and its place in the file. Null from <paramref name="change"/> means there was nothing to change.</summary>
    /// <param name="keepsWhatFailed">The change stays for as long as Benson runs, even when the file can't be written.</param>
    private BensonSkill? Changing(Func<BensonSkill?> change, bool keepsWhatFailed = false)
    {
        BensonSkill? changed;
        lock (_lock)
        {
            LoadIfNeeded();
            List<BensonSkill> before = [.. _skills];
            changed = change();
            if (changed is null) return null;
            if (!Write() && !keepsWhatFailed)
            {
                _skills = before;
                return null;
            }
        }
        Changed?.Invoke();
        return changed;
    }

    // ---------------- the file ----------------

    private void LoadIfNeeded()
    {
        if (_isLoaded) return;
        _isLoaded = true;
        try
        {
            if (!File.Exists(FilePath)) return;
            if (JarvisMemoryStore.IsReparsePoint(FilePath)) return;
            using var saved = JsonDocument.Parse(File.ReadAllText(FilePath));
            bool isWhole = true;
            foreach (var entry in saved.RootElement.EnumerateArray())
            {
                // One damaged entry must not take the others with it.
                try { if (entry.Deserialize<BensonSkill>(Json) is { } skill) _skills.Add(skill); else isWhole = false; }
                catch (JsonException) { isWhole = false; }
            }
            if (!isWhole) SetAside();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException) { SetAside(); }
    }

    /// <summary>Keeps a copy of a file that can't be read in full, so that the next save does not wipe it.</summary>
    private void SetAside()
    {
        try { JarvisMemoryStore.WriteAtomic(File.ReadAllText(FilePath), Path.ChangeExtension(FilePath, ".unreadable.json")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private bool Write()
    {
        try
        {
            JarvisMemoryStore.WriteAtomic(JsonSerializer.Serialize(_skills, Json), FilePath);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
