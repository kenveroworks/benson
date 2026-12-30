using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Watching;

namespace Benson.Core.Brain;

/// <summary>What a new skill is made from.</summary>
/// <param name="LeftOut">A recent command that is not in the skill because it did not finish.</param>
/// <param name="Numbers">The commands it came from. None for a skill that was only described.</param>
public sealed record SkillSelection(IReadOnlyList<SemanticStep> Steps, IReadOnlyList<string> Commands, string? LeftOut, IReadOnlyList<int> Numbers);

/// <summary>
/// Remembers, in memory only, what the last commands did, so that "save that as a skill" knows what to save. Every finished
/// command is one entry, whether a model planned it or it was an instant one ("open Slack"). Nothing here is written to disk; a
/// skill is made only when the user asks for one.
/// </summary>
public sealed class SkillRecorder(Func<bool>? isOn = null)
{
    /// <param name="Completed">False when the task was stopped or failed on the way.</param>
    /// <param name="SkillName">Set when the command ran a saved skill.</param>
    public sealed record Entry(string Command, IReadOnlyList<SemanticStep> Steps, DateTimeOffset Start, DateTimeOffset End, bool Completed, string? SkillName, int Number);

    /// <summary>Commands closer together than this belong to one thing the user was doing.</summary>
    public const int MaxGapSeconds = 180;
    public const int MaxCommands = 15;
    public const int MaxSteps = 60;
    private const int MaxEntries = 60;

    private readonly object _lock = new();
    private readonly Func<bool> _isOn = isOn ?? (static () => true);
    private readonly List<Entry> _entries = [];
    private Entry? _current;
    private bool _lookedSomethingUp;
    private int _lastNumber;
    private SkillSelection? _saved;

    /// <summary>Replaced in tests.</summary>
    internal Func<DateTimeOffset> Now { get; set; } = static () => DateTimeOffset.Now;

    public IReadOnlyList<Entry> Entries { get { lock (_lock) return [.. _entries]; } }

    // ---------------- recording ----------------

    /// <summary>A planned task starts. Tasks that did not come from the user are never recorded.</summary>
    /// <param name="done">The steps a saved skill did before the model took over, so that the whole of it can be saved again.</param>
    public void Begin(string command, bool fromUser = true, string? skill = null, IReadOnlyList<SemanticStep>? done = null)
    {
        lock (_lock)
        {
            FinishNow(completed: false);
            if (!fromUser || !_isOn()) return;
            _lookedSomethingUp = false;
            _current = new(command, done ?? [], Now(), Now(), false, skill, ++_lastNumber);
        }
    }

    /// <summary>One step of the running task worked.</summary>
    public void Record(ActionStep action, SkillStepBuilder.Context? about = null)
    {
        lock (_lock)
        {
            if (_current is not { } running) return;
            var context = (about ?? new()) with { Command = running.Command, AfterLookup = _lookedSomethingUp };
            _lookedSomethingUp |= SkillStepBuilder.LookupOps.Contains(action.Op);
            if (StepOf(action, context) is { } step) _current = running with { Steps = [.. running.Steps, step] };
        }
    }

    private static SemanticStep? StepOf(ActionStep action, SkillStepBuilder.Context context) => SkillStepBuilder.Build(action, context) switch
    {
        SkillStepBuilder.Built.Step step => step.Value,
        SkillStepBuilder.Built.Look look => new("look") { App = context.App, Command = SafeCommand(context.Command), Note = look.Why },
        _ => null
    };

    public void Record(SemanticStep step)
    {
        lock (_lock)
            if (_current is { } running) _current = running with { Steps = [.. running.Steps, step] };
    }

    public void Finish(bool completed)
    {
        lock (_lock) FinishNow(completed);
    }

    private void FinishNow(bool completed)
    {
        if (_current is not { } ended) return;
        _current = null;
        if (ended.Steps.Count > 0) Add(ended with { End = Now(), Completed = completed });
    }

    /// <summary>The task that was finished last goes on after all, so what follows belongs to the same entry.</summary>
    internal void GoOn(string command)
    {
        lock (_lock)
        {
            if (_current is not null || _entries is not [.., { Completed: true } last] || last.Command != command) return;
            _entries.RemoveAt(_entries.Count - 1);
            _current = last;
        }
    }

    /// <summary>
    /// An instant command finished. <paramref name="actions"/> are its exact steps when they are known; otherwise the words
    /// themselves are repeated, unless they were about Benson or were answered with text.
    /// </summary>
    public void NoteInstant(string command, string reply, IReadOnlyList<ActionStep> actions, string? app)
    {
        if (!_isOn()) return;
        if (actions.Count > 0)
        {
            var context = new SkillStepBuilder.Context { App = app, SiteWasAsked = true, Command = command };
            List<SemanticStep> steps = [.. actions.Select(a => StepOf(a, context)).OfType<SemanticStep>()];
            if (steps.Count > 0) Ran(command, steps, null);
            return;
        }
        if (reply.Length > 0 || IsAboutBenson(command)) return;
        if (IsAboutTheComputer(command)) app = null;
        Ran(command, [SafeCommand(command) is null
            ? new("look") { App = app, Note = "it had something private in it" }
            : new("instant") { App = app, Command = command }], null);
    }

    /// <summary>The same with the steps as they are.</summary>
    internal void NoteInstant(string command, IReadOnlyList<SemanticStep> steps)
    {
        if (steps.Count > 0 && _isOn()) Ran(command, steps, null);
    }

    /// <summary>A saved skill ran by itself, from start to end.</summary>
    public void SkillRan(BensonSkill skill, string command) => Ran(command, skill.Steps, skill.Name);

    private void Ran(string command, IReadOnlyList<SemanticStep> steps, string? skill)
    {
        lock (_lock) Add(new(command, steps, Now(), Now(), true, skill, ++_lastNumber));
    }

    /// <summary>Commands for Benson itself (sleep, a new session, its drawings, recording) are not part of a task.</summary>
    internal static bool IsAboutBenson(string command)
    {
        string low = SkillStore.NormalizeName(command);
        return VoiceCommandParsers.IsDirectSleepCommand(low, "benson") || VoiceLexicon.Active.SleepExact.Contains(low)
            || VoiceCommandParsers.ParseScreenRecordingCommand(low) is not null || WatchOrder.IsStop(low)
            || JarvisMemoryStore.ParseVoiceCommand(low) is not null || VoiceShortcutStore.ParseVoiceCommand(low) is not null
            || PausePolicy.IsResumeCommand(low, "benson")
            || SkillText.Words(low).Exists(static w => w is "session" or "listening" or "listen" or "drawings" or "drawing" or "background" or "effort" or "numbers" or "benson" or "rewind")
            || low is "show last reply" or "repeat that" or "clear screen" or "stop" or "cancel" or "abort";
    }

    /// <summary>Volume, music and the like work in every app.</summary>
    internal static bool IsAboutTheComputer(string command) => SkillText.Words(command).Exists(static w => w is
        "volume" or "mute" or "unmute" or "louder" or "quieter" or "brightness" or "brighter" or "dimmer" or "play" or "pause" or "music" or "song" or "track" or
        "screenshot" or "dark" or "light" or "wifi" or "bluetooth" or "lock" or "desktop" or "mission" or "sound");

    /// <summary>The user took a task back ("undo all of that").</summary>
    public void Forget(string? command)
    {
        lock (_lock)
            if (_entries.FindLastIndex(e => e.Command == command) is >= 0 and var at) _entries.RemoveAt(at);
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _current = null;
            _saved = null;
        }
    }

    private void Add(Entry entry)
    {
        _entries.Add(entry);
        if (_entries.Count > MaxEntries) _entries.RemoveRange(0, _entries.Count - MaxEntries);
    }

    private static string? SafeCommand(string command) =>
        SkillSecrets.IsSecret(command, null, null, string.Empty) || SkillSecrets.MentionsSecret(command) ? null : SkillText.Short(command, 200);

    // ---------------- what belongs in a skill ----------------

    /// <summary>
    /// The commands a new skill is made from. "What we just did" is the run of commands up to now, back to the first longer
    /// pause, the last skill that was saved or the last skill that ran. "The last two things" and "everything we did today" say
    /// it themselves.
    /// </summary>
    public SkillSelection? Selection(SkillScope scope)
    {
        lock (_lock)
        {
            List<Entry> done = [.. _entries.Where(static e => e.Completed)];
            if (done is not [.., var last]) return null;
            string? Unfinished(int after) => _entries.FindLast(e => !e.Completed && e.Number > after) is { } left ? SafeCommand(left.Command) : null;
            bool isRecent = scope is { IsEverything: false, Last: 0 };
            // Right after saving, the same thing can be saved again (another name, a misheard one).
            if (isRecent && _saved is { Numbers: [.., var newest] } again && newest == last.Number) return again with { LeftOut = Unfinished(last.Number) };

            List<Entry> picked;
            if (scope.IsEverything)
            {
                picked = [.. done.Where(static e => e.SkillName is null)];
                if (picked.Count == 0) picked = [last];
            }
            else if (!isRecent)
            {
                picked = [.. done.TakeLast(Math.Max(1, scope.Last))];
            }
            else
            {
                picked = [last];
                for (int i = done.Count - 2; i >= 0 && last.SkillName is null; i--)
                {
                    var entry = done[i];
                    if (entry.SkillName is not null || _saved?.Numbers.Contains(entry.Number) == true || picked.Count >= MaxCommands ||
                        (picked[0].Start - entry.End).TotalSeconds > MaxGapSeconds) break;
                    picked.Insert(0, entry);
                }
            }
            return new(Tidied([.. picked.SelectMany(static e => e.Steps)]), [.. picked.Select(static e => SafeCommand(e.Command)).OfType<string>()],
                Unfinished(picked[0].Number), [.. picked.Select(static e => e.Number)]);
        }
    }

    /// <summary>These commands are in a skill now, so the next one starts after them.</summary>
    public void MarkSaved(SkillSelection selection)
    {
        lock (_lock) _saved = selection;
    }

    /// <summary>
    /// Leaves out what a replay does not need: the same thing twice in a row, and waiting for text when the next step waits for
    /// its own target anyway.
    /// </summary>
    internal static IReadOnlyList<SemanticStep> Tidied(IReadOnlyList<SemanticStep> steps)
    {
        var kept = new List<SemanticStep>();
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step.Op == "wait_for" && !(i + 1 < steps.Count && steps[i + 1].Op is "key" or "hotkey" or "type_text" or "scroll" or "instant")) continue;
            if (step.Op is "open_app" or "open_url" or "arrange_window" or "focus_window" or "look" or "open_system_settings" && kept is [.., var before] && before == step) continue;
            kept.Add(step);
        }
        return kept;
    }
}
