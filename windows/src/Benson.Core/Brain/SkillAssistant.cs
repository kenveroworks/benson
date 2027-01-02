using Benson.Core.Audio;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>
/// Answers everything the user says about their skills: making, running, listing, renaming and deleting them. It only ever sees
/// the user's own words. Text from a page, a message or a file never gets here.
/// </summary>
public sealed partial class SkillAssistant(SkillStore store, SkillRecorder recorder)
{
    public SkillStore Store => store;
    public SkillRecorder Recorder => recorder;

    /// <summary>Replaced in tests.</summary>
    internal Func<DateTimeOffset> Now { get; set; } = static () => DateTimeOffset.Now;
    /// <summary>Shows a card and returns whether the user said yes. Until there is one, the answer is no.</summary>
    public Func<SafetyRisk, Task<bool>> Confirm { get; set; } = static _ => Task.FromResult(false);
    public Func<IReadOnlyList<string>> ShortcutTriggers { get; set; } = static () => [];
    public Func<string, bool> IsInstalledApp { get; set; } = static _ => false;

    /// <summary>Benson asked for a name and waits a short while for it: for a skill to save, or a new one for a saved skill.</summary>
    private sealed record Question(SkillSelection? ToSave, string? ToRename, DateTimeOffset Until, string? ToTry = null);
    private volatile Question? _question;
    public const int AnswerSeconds = 45;

    /// <summary>The skill that was last saved, run or changed, for "rename it" and "delete that skill".</summary>
    private volatile string? _lastSkill;

    /// <summary>The user is describing a skill, until this moment. "You open X" is then no order to open it.</summary>
    /// <param name="Name">The name the user gave for the skill they are about to describe.</param>
    /// <param name="HasAsked">Benson's last words asked about that skill, so the next words are the answer.</param>
    /// <param name="IsAnswer">The words being worked on are that answer.</param>
    private sealed record Talk(DateTimeOffset Until, string? Name = null, bool HasAsked = false, bool IsAnswer = false);
    private static readonly Talk NoTalk = new(DateTimeOffset.MinValue);
    private volatile Talk _talk = NoTalk;
    public const int TalkSeconds = 90;

    /// <summary>Skills made or changed by describing them, and when: these change again without a question.</summary>
    private readonly Dictionary<Guid, DateTimeOffset> _described = [];
    private const int DescribedSeconds = 900;

    /// <summary>Whether Benson has just asked for a name, so that the next words are the answer.</summary>
    public bool IsWaitingForName => _question is { } asked && Now() < asked.Until;

    private SkillIntent? Read(string raw, string wakeWord) => SkillLanguage.Parse(raw, store.Names(), wakeWord);

    /// <summary>Whether these words are about skills. Changes nothing.</summary>
    public bool IsAboutSkills(string raw, string wakeWord = "benson") => IsWaitingForName || Read(raw, wakeWord) is not null || store.AutoMatch(raw) is not null;

    /// <summary>
    /// The words for later that start a saved skill as if the user said them then. Null unless the user named that skill
    /// themselves, so nothing a page or a message says can plan one.
    /// </summary>
    public static string? CallIn(string command, IEnumerable<string> said, SkillStore store)
    {
        if (!store.IsOn) return null;
        static string Spaced(string text) => $" {string.Join(' ', SkillText.Words(text))} ";
        string asked = Spaced(command);
        List<string> heard = [.. said.Select(Spaced)];
        bool Names(string text, string name) => text.Contains(Spaced(name), StringComparison.Ordinal);
        if (store.Names().Where(n => Names(asked, n) && heard.Exists(h => Names(h, n))).MaxBy(static n => n.Length) is not { } name) return null;
        if (heard.Exists(h => h.Contains(asked, StringComparison.Ordinal))) return command;
        // In other words than the user's, only when it is no more than "run" and the name.
        return SkillText.Words(command).Count() <= SkillText.Words(name).Count() + 3 ? name : null;
    }

    private SkillNameProblem? ProblemWith(string name, string wakeWord) => SkillNamePolicy.Problem(name, IsInstalledApp, wakeWord, ShortcutTriggers());

    /// <summary>Benson's reply, or null when the words are an ordinary command. An empty reply means there is nothing to say.</summary>
    public async Task<string?> HandleAsync(string raw, Func<BensonSkill, Task<string>> run, bool fromOpenSession = false, string wakeWord = "benson")
    {
        if (!store.IsOn)
        {
            _question = null;
            // A saved name is an ordinary command now; only words that are plainly about skills get an answer.
            return SkillLanguage.SaysSkill(raw) && Read(raw, wakeWord) is not null ? Off : null;
        }
        bool answers = IsTalking && _talk.HasAsked;
        _talk = _talk with { HasAsked = false, IsAnswer = false };
        var intent = Read(raw, wakeWord);

        if (_question is { } asked)
        {
            _question = null;
            if (intent is null && Now() < asked.Until && await (asked.ToTry is { } made ? TryAnswerAsync(raw, made, run) : AnswerAsync(raw, asked, wakeWord)).ConfigureAwait(false) is { } reply) return reply;
        }
        if (intent is null)
        {
            if (!answers) return store.AutoMatch(raw) is { } meant ? await StartAsync(meant, run).ConfigureAwait(false) : null;
            if (IsNo(raw))
            {
                StopTalking();
                return "OK, no new skill.";
            }
            if (SkillLanguage.WorkPointedAt(raw, wakeWord) is { } scope) return await SaveAsync(_talk.Name, scope, wakeWord).ConfigureAwait(false);
            _talk = _talk with { IsAnswer = true };
            return null;
        }

        var names = store.Names();
        switch (intent)
        {
            case SkillIntent.Run { Name: var name }:
            {
                if (store.Lookup(name) is not { } skill) return null;
                int words = SkillText.Words(raw).Count;
                // An older skill named like a command never takes that command over: it needs "run" or "skill".
                if (words <= SkillText.Words(name).Count + 1 && SkillNamePolicy.IsOrdinaryCommand(name, IsInstalledApp, wakeWord)) return null;
                // One stray word in open conversation is not a request.
                return fromOpenSession && words == 1 ? null : await StartAsync(skill, run).ConfigureAwait(false);
            }
            case SkillIntent.Unknown { Name: var name }: return $"You have no skill called {Quoted(name)}. {(names.Count == 0 ? HowTo : $"You have {Listed(names)}.")}";
            case SkillIntent.Which: return names.Count == 0 ? NoSkillsYet : $"Which one? You have {Listed(names)}.";
            case SkillIntent.List: return names.Count == 0 ? NoSkillsYet : $"{(names.Count == 1 ? "You have one skill" : "Your skills")}: {Listed(names)}.";
            case SkillIntent.Describe { Name: var name }:
            {
                if (store.Lookup(name) is not { } skill) return null;
                _lastSkill = skill.Name;
                return $"{Quoted(skill.Name)}: {SkillText.Summary(skill.Steps, 8)}.";
            }
            case SkillIntent.Help: return HowTo;
            // What it should do is in the user's own words: the model turns them into steps (SaveDescribedAsync).
            case SkillIntent.DoItFirst: return null;
            case SkillIntent.Edit { Name: var name }:
                _lastSkill = name;
                return null;
            // "Save that" is then what the user described. Had Benson done anything since, they would not be talking about it any more.
            case SkillIntent.Save { Name: var name, Scope: var what }: return IsTalking && !answers ? null : await SaveAsync(name ?? _talk.Name, what, wakeWord).ConfigureAwait(false);
            // Something was described already: the model knows what this one is about.
            case SkillIntent.Start { Name: var name }: return IsTalking && !answers ? null : Begin(name ?? _talk.Name, wakeWord);
            case SkillIntent.Add { To: var name }: return IsTalking ? null : AddTo(name);
            case SkillIntent.Rename { Old: var old, To: var to }: return Rename(old, to, wakeWord);
            case SkillIntent.Delete { Name: var name, Sure: var sure }: return await DeleteAsync(name, sure).ConfigureAwait(false);
            case SkillIntent.DeleteAll: return await DeleteAllAsync(names).ConfigureAwait(false);
            case SkillIntent.Automatic { Name: var name, Enabled: var enabled }:
            {
                if ((name ?? _lastSkill) is not { } which || store.SetUseAutomatically(which, enabled) is null) return names.Count == 0 ? NoSkillsYet : $"Which skill? You have {Listed(names)}.";
                _lastSkill = which;
                return enabled ? $"{Quoted(which)} can now start when what you say is close to its name." : $"{Quoted(which)} now runs only when you ask for it by name.";
            }
            default: return null;
        }
    }

    internal const string Off = "Skills are off. You can turn them on in Settings, under Skills.";
    internal const string HowTo = "Say \u201Cwatch me do this\u201D and show me, or tell me its name and what it should do. After that, just say its name.";
    private const string NoSkillsYet = "You have no skills yet. " + HowTo;

    private static string Quoted(string name) => $"\u201C{SkillText.Short(name, 40)}\u201D";

    private static string Listed(IReadOnlyList<string> names, int max = 10)
    {
        List<string> shown = [.. names.Take(max).Select(Quoted)];
        int more = names.Count - shown.Count;
        if (more > 0) return $"{string.Join(", ", shown)} and {more} more";
        return shown.Count < 2 ? string.Concat(shown) : $"{string.Join(", ", shown.SkipLast(1))} and {shown[^1]}";
    }

    private async Task<string> StartAsync(BensonSkill skill, Func<BensonSkill, Task<string>> run)
    {
        _lastSkill = skill.Name;
        StopTalking();
        return await run(skill).ConfigureAwait(false);
    }

    // ---------------- names ----------------

    private string AskForName(SkillSelection toSave, string text) => Ask(new(toSave, null, Now().AddSeconds(AnswerSeconds)), text);
    private string AskForNewName(string toRename, string text) => Ask(new(null, toRename, Now().AddSeconds(AnswerSeconds)), text);

    private string Ask(Question question, string text)
    {
        _question = question;
        return text;
    }

    private static bool IsNo(string raw)
    {
        var words = SkillText.Words(raw);
        string said = string.Join(' ', words);
        return said.Length > 0 && (VoiceLexicon.Active.DenyWords.Contains(said) || said is "never mind" or "nevermind" or "forget it" or "cancel" or "stop" or "no" or "nothing" ||
               (words[0] is "no" or "nope" or "nah" or "don't" or "dont" || said.StartsWith("not now", StringComparison.Ordinal)) &&
               words.TrueForAll(static w => w is "no" or "nope" or "nah" or "not" or "now" or "thanks" or "thank" or "you" or "please" or "don't" or "dont" or "it" or "it's" or "i'm" or "im" or "fine" or "good" or "okay" or "ok"));
    }

    private static bool IsYes(string raw)
    {
        var words = SkillText.Words(raw);
        return words.Count is > 0 and <= 4 && words.TrueForAll(static w => w is "yes" or "yeah" or "yep" or "yup" or "sure" or "ok" or "okay" or "please" or "do" or "it" or "that" or "save" or "sounds" or "good" or "great") || IsYesInWords(words);
    }

    /// <summary>"Yeah, I do want that as a skill": a yes with nothing in it that could be a name.</summary>
    private static bool IsYesInWords(List<string> words) => words.Count is > 1 and <= 12 && words[0] is "yes" or "yeah" or "yep" or "yup" or "sure" or "ok" or "okay" or "definitely" or "absolutely" &&
        words.TrueForAll(static w => w is "yes" or "yeah" or "yep" or "yup" or "sure" or "ok" or "okay" or "definitely" or "absolutely" or "please" or "i" or "we" or "you" or "do" or "would" or "want" or "like" or
            "love" or "need" or "that" or "this" or "it" or "as" or "a" or "to" or "be" or "have" or "make" or "save" or "keep" or "can" or "should" or "skill" or "skills" or "one" or "good" or "great" or "nice" or "idea" or "s" or "let" or "go" or "ahead");

    /// <summary>What the user does again and again. Null where nothing is suggested.</summary>
    public SkillHabits? Habits { get; init; }

    /// <summary>
    /// The task that just ended was done a few times now, so Benson asks once whether it should be a skill. The next words are
    /// its name, or no. Null when there is nothing to ask; the habit is noted in any case.
    /// </summary>
    /// <param name="canAsk">Nothing else is being said to the user.</param>
    internal string? Suggestion(bool canAsk)
    {
        if (!store.IsOn || Habits is not { IsOn: true } habits || recorder.Entries.LastOrDefault() is not { Completed: true, SkillName: null } ||
            recorder.Selection(new SkillScope(Last: 1)) is not { } selection || !habits.Note(selection.Steps) ||
            !canAsk || _question is not null || IsTalking || store.IsFull) return null;
        habits.Settle(selection.Steps);
        return AskForName(selection, $"You\u2019ve done this {SkillHabits.Times} times now. Want it as a skill? Give it a name, or say no.");
    }

    private async Task<string?> AnswerAsync(string raw, Question asked, string wakeWord)
    {
        if (IsNo(raw)) return asked.ToSave is null ? "OK, the name stays." : "OK, not saved.";
        if (asked.ToSave is { } wanted && IsYes(raw)) return AskForName(wanted, "What should I call it?");
        // "Open Slack" is the next command, not a name.
        if (SkillLanguage.NameAnswer(raw, wakeWord) is not { } name || ProblemWith(name, wakeWord) is not null) return null;
        return asked.ToSave is { } selection ? await SaveAsync(selection, name, wakeWord).ConfigureAwait(false) : Rename(asked.ToRename, name, wakeWord);
    }

    // ---------------- describing ----------------

    /// <summary>Asks what a new skill should do. The answer is the start of its description.</summary>
    private string Begin(string? name, string wakeWord)
    {
        _talk = new(Now().AddSeconds(TalkSeconds), HasAsked: true);
        if (name is null) return "What should I call it, and what should it do?";
        if (store.Lookup(name) is { } old)
        {
            _talk = _talk with { Name = old.Name };
            return $"You already have {Quoted(old.Name)}. What should it do instead?";
        }
        if (ProblemWith(name, wakeWord) is { } problem) return problem.Message(name);
        _talk = _talk with { Name = name };
        return $"What should {Quoted(name)} do? Tell me the steps{(recorder.Selection(SkillScope.Recent) is null ? "." : ", or say \u201Cwhat we just did\u201D.")}";
    }

    /// <summary>
    /// Benson asked what a new skill should do and waits for the answer, or is reading it now. It is no side talk then, however
    /// little it sounds like a request ("Good morning.").
    /// </summary>
    public bool IsBeingAnswered => IsTalking && _talk is { HasAsked: true } or { IsAnswer: true };

    /// <summary>People stop to think while they say what a skill should do, so a pause ends their turn later than usual.</summary>
    public const int PauseWhileDescribingMs = 1_500;

    public bool NeedsTime(string partial, string wakeWord = "benson") => IsDescribing(partial) && Read(partial, wakeWord) switch
    {
        SkillIntent.Start { Name: null } or SkillIntent.DoItFirst or SkillIntent.Edit => true,
        null => !IsNo(partial) && !ShortAnswerWindow.IsShortAnswer(partial) && !SkillRecorder.IsAboutBenson(partial) && SkillLanguage.WorkPointedAt(partial, wakeWord) is null,
        _ => false
    };

    /// <summary>Whether the user has just been talking about a skill.</summary>
    public bool IsTalking => Now() < _talk.Until;

    /// <summary>These words are about making or changing a skill, or follow such words, so the model gets <see cref="SkillMaker.Note"/>.</summary>
    public bool IsDescribing(string raw) => store.IsOn && (IsTalking || SkillLanguage.SaysSkill(raw));

    /// <summary>What the model has to know when the user describes a skill. Changes nothing.</summary>
    public string? NoteFor(string raw) => !IsDescribing(raw) ? NamedNote(raw)
        : LessonNote is { } lesson ? $"{SkillMaker.Note(store.All(), _talk.Name, namesOnly: true)}\n{lesson}" : SkillMaker.Note(store.All(), IsTalking ? _talk.Name : null);

    /// <summary>
    /// "Meeting note for Tom": the name of a skill with more around it. Only the model can tell whether they want it done, and what
    /// Tom has to do with it.
    /// </summary>
    private string? NamedNote(string raw)
    {
        if (!store.IsOn) return null;
        var said = SkillText.Words(raw);
        var named = store.All().Select(s => (Skill: s, Name: SkillText.Words(s.Name)))
            .Where(s => s.Name.Count > 0 && s.Name.Count < said.Count && Enumerable.Range(0, said.Count - s.Name.Count + 1).Any(i => said.Skip(i).Take(s.Name.Count).SequenceEqual(s.Name)))
            .OrderByDescending(static s => s.Name.Count).FirstOrDefault().Skill;
        return named is null ? null : $"{NamedRules}\n\"{named.Name}\": {SkillText.Short(SkillMaker.Json(named.Steps), 6_000)}";
    }

    private const string NamedRules =
        "SAVED SKILL: these words hold the name of a skill the user has made. If they want it done, do its steps now, in this order, with what they say now in place " +
        "of what changes (a name, a day, an amount). A `look` step tells you what to work out there: it is no `op`. Ask only for what a step needs and they " +
        "did not say. If they mean something else, take no notice of it.";

    /// <summary>The user's words are on their way to the model.</summary>
    public void Heard(string raw)
    {
        if (IsDescribing(raw)) _talk = _talk with { Until = Now().AddSeconds(_lesson is null ? TalkSeconds : LessonSeconds) };
    }

    /// <summary>
    /// While a skill is being described, what sounds like an instant command may be one of its steps. Only a few words for Benson
    /// itself ("new session", "stop listening") are still taken at once.
    /// </summary>
    public bool LeavesToModel(string raw, string wakeWord = "benson")
    {
        if (!IsDescribing(raw)) return false;
        string said = WakeWordMatcher.StripLeadingWakeWord(raw, wakeWord) ?? raw;
        return SkillText.Words(said).Count > 4 || !SkillRecorder.IsAboutBenson(said);
    }

    /// <summary>The user went on to something else: Benson did a task, or the session ended.</summary>
    public void StopTalking() => (_talk, _lesson) = (NoTalk, null);

    /// <param name="Reply">What Benson says: what was saved, or a question about it. Null when the model has to send it again.</param>
    /// <param name="Detail">For the model.</param>
    public sealed record Made(string? Reply, string Detail);

    /// <summary>Saves what the user described.</summary>
    /// <param name="said">The user's own words of this session.</param>
    public async Task<Made> SaveDescribedAsync(string? rawName, string? json, IReadOnlyList<string> said, string browser, string wakeWord = "benson", Func<string, string>? appName = null)
    {
        if (!store.IsOn) return new(Off, "not saved: skills are off");
        string wanted = IsTalking ? _talk.Name ?? string.Empty : string.Empty;
        string name = string.IsNullOrWhiteSpace(rawName) ? wanted : rawName.Trim();
        var lesson = IsTalking ? _lesson : null;
        if (lesson is not null) said = [.. said, .. lesson.Words];
        IReadOnlyList<SemanticStep>? known = store.Lookup(name)?.Steps;
        var (steps, problem) = SkillMaker.StepsFrom(json ?? string.Empty, browser, lesson is null ? known : [.. known ?? [], .. lesson.Steps], said, appName);
        if (problem is not null) return new(null, problem);
        var selection = new SkillSelection(steps, [], null, []);
        // The name comes from the user. One they never said may come from a page, so they see it first.
        // What Benson learned by watching they always see: they never put it in words themselves.
        if (name.Length > 0 && (lesson is not null || !SkillMaker.IsNamed(name, [.. said, wanted])) &&
            !await Confirm(NewName(name, steps, lesson is not null)).ConfigureAwait(false))
            return lesson is null ? new("OK, not saved.", "not saved: the user said no")
                : new("OK, not saved. Tell me what to change, or say \u201Cnever mind\u201D.", "not saved: the user wants something changed, and says what next");
        string reply = name.Length == 0 ? AskForName(selection, "What should I call it?") : await SaveAsync(selection, name, wakeWord).ConfigureAwait(false);
        bool isSaved = _question is null && store.Lookup(name)?.Steps.SequenceEqual(steps) == true;
        if (isSaved) _talk = _talk with { Name = null };
        if (isSaved && lesson is not null)
        {
            _lesson = null;
            // They have just read the steps on the card.
            string its = store.Lookup(name)!.Name;
            reply = OfferTry(its, $"Saved {Quoted(its)}.");
        }
        return new(reply, isSaved ? $"saved \"{name}\" with {steps.Count} steps; none of them was run" : $"not saved yet: {reply}");
    }

    private static SafetyRisk NewName(string name, IReadOnlyList<SemanticStep> steps, bool isLearned) => isLearned
        ? new("This is what I learned.", $"Save the skill {Quoted(name)}?", SkillText.List(steps), FullPayload: SkillText.List(steps), IgnoresGlobalToggle: true) { Goes = "Save it", Stays = "Not yet" }
        : new("You have not said this name.", $"Save the skill \"{SkillText.Short(name, 40)}\"", SkillText.Summary(steps, 8), IgnoresGlobalToggle: true);

    // ---------------- making ----------------

    private async Task<string> SaveAsync(string? name, SkillScope scope, string wakeWord)
    {
        if (recorder.Selection(scope) is not { } selection) return "There is nothing to save yet. " + Begin(name, wakeWord);
        if (selection.Steps.All(static s => s.Op is "look" or "secret"))
            return $"I can't make a skill from that: {selection.Steps.FirstOrDefault()?.Note ?? "nothing in it stays the same"}.";
        // It is what was done, not something the user will describe.
        StopTalking();
        return name is null ? AskForName(selection, "What should I call it?") : await SaveAsync(selection, name, wakeWord).ConfigureAwait(false);
    }

    private async Task<string> SaveAsync(SkillSelection selection, string name, string wakeWord)
    {
        // Nothing was done for a skill that was described.
        bool isDescribed = selection.Numbers.Count == 0;
        var old = store.Lookup(name);
        if (old is null)
        {
            if (ProblemWith(name, wakeWord) is { } problem) return AskForName(selection, problem.Message(name));
            if (store.IsFull) return $"You have {SkillStore.MaxSkills} skills, the most I can keep. Delete one first.";
        }
        // One that was described a moment ago is still being told what it should be.
        else if (!(isDescribed && WasJustDescribed(old.Id)) && !await Confirm(new(
            "You already have this skill. The new steps take the place of the old ones.", $"Replace the skill \"{SkillText.Short(old.Name, 40)}\"",
            $"New: {SkillText.Summary(selection.Steps, 6)}", IgnoresGlobalToggle: true)).ConfigureAwait(false))
        {
            return $"Kept {Quoted(old.Name)} as it was.";
        }
        if (store.Save(name, selection.Steps, commands: selection.Commands, replaceExisting: old is not null) is not { } skill) return $"I couldn't save {Quoted(name)}.";
        _lastSkill = skill.Name;
        if (isDescribed)
        {
            lock (_described) _described[skill.Id] = Now();
            return $"{(old is null ? $"Saved {Quoted(skill.Name)}" : $"{Quoted(skill.Name)} is now")}: {SkillText.Summary(skill.Steps, 8)}.{Warnings(skill.Steps)}{(old is null ? $" Say {Quoted(skill.Name)} to run it." : string.Empty)}";
        }
        recorder.MarkSaved(selection);
        return $"Saved {Quoted(skill.Name)}: {SkillText.Summary(skill.Steps)}.{Warnings(skill.Steps)}{(selection.LeftOut is { } left ? $" Not in it, because it didn't finish: {Quoted(left)}." : string.Empty)}";
    }

    private bool WasJustDescribed(Guid id)
    {
        lock (_described) return _described.TryGetValue(id, out var at) && (Now() - at).TotalSeconds < DescribedSeconds;
    }

    /// <summary>What a replay can't do by itself, said when the skill is saved.</summary>
    internal static string Warnings(IReadOnlyList<SemanticStep> steps)
    {
        // A step the user put in words is looked at by its nature: nothing to warn about.
        List<int> looks = [.. Enumerable.Range(0, steps.Count).Where(i => steps[i] is { Op: "look", Note: not null })];
        string warning = looks.Count switch
        {
            0 => string.Empty,
            1 => $" I can't repeat step {looks[0] + 1} exactly, because {steps[looks[0]].Note}, so I'll look at the screen for that one.",
            _ => $" I can't repeat {looks.Count} of the steps exactly, so I'll look at the screen for those."
        };
        return steps.Any(static s => s.Op == "secret") ? warning + " I didn't keep the private text, so you type that part each time." : warning;
    }

    private string AddTo(string name)
    {
        if (store.Lookup(name) is not { } skill) return $"You have no skill called {Quoted(name)}.";
        if (recorder.Selection(SkillScope.Recent) is not { } selection) return "There is nothing to add yet. Do the task first.";
        if (store.Save(skill.Name, [.. skill.Steps, .. selection.Steps], skill.TriggerPhrases, commands: [.. skill.Commands ?? [], .. selection.Commands], replaceExisting: true) is null)
            return $"I couldn't change {Quoted(skill.Name)}.";
        recorder.MarkSaved(selection);
        _lastSkill = skill.Name;
        return $"Added to {Quoted(skill.Name)}: {SkillText.Summary(selection.Steps)}.{Warnings(selection.Steps)}";
    }

    // ---------------- changing ----------------

    private string Rename(string? old, string? to, string wakeWord)
    {
        if ((old ?? _lastSkill) is not { } which || store.Lookup(which) is not { } skill) return store.Names() is { Count: > 0 } names ? $"Which skill? You have {Listed(names)}." : NoSkillsYet;
        if (to is null) return AskForNewName(skill.Name, $"What should I call {Quoted(skill.Name)}?");
        if (SkillStore.NormalizeName(to) != SkillStore.NormalizeName(skill.Name) && ProblemWith(to, wakeWord) is { } problem) return AskForNewName(skill.Name, problem.Message(to));
        switch (store.Rename(skill.Name, to))
        {
            case SkillRenameResult.Renamed:
                _lastSkill = to;
                return $"{Quoted(skill.Name)} is now {Quoted(to)}.";
            case SkillRenameResult.NameTaken: return AskForNewName(skill.Name, $"You already have {Quoted(to)}. What else should I call it?");
            default: return $"I couldn't rename {Quoted(skill.Name)}.";
        }
    }

    private async Task<string> DeleteAsync(string? name, bool sure)
    {
        if ((name ?? _lastSkill) is not { } which || store.Lookup(which) is not { } skill) return store.Names() is { Count: > 0 } names ? WhichSkill(names) : NoSkills;
        return !sure && !await Confirm(DeleteQuestion(skill)).ConfigureAwait(false) ? $"Kept {Quoted(skill.Name)}." : Delete(skill);
    }

    private static SafetyRisk DeleteQuestion(BensonSkill skill) =>
        new("This can't be undone.", $"Delete the skill \"{SkillText.Short(skill.Name, 40)}\"", SkillText.Summary(skill.Steps, 6), IgnoresGlobalToggle: true);

    private string Delete(BensonSkill skill)
    {
        if (!store.Delete(skill.Name)) return $"I couldn't delete {Quoted(skill.Name)}.";
        if (_lastSkill == skill.Name) _lastSkill = null;
        return $"Deleted {Quoted(skill.Name)}.";
    }

    private async Task<string> DeleteAllAsync(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return NoSkills;
        return await Confirm(DeleteAllQuestion(names)).ConfigureAwait(false) ? DeleteAll(names) : "Kept your skills.";
    }

    private static SafetyRisk DeleteAllQuestion(IReadOnlyList<string> names) =>
        new("This can't be undone.", names.Count == 1 ? "Delete your only skill" : $"Delete all {names.Count} skills", string.Join(", ", names), IgnoresGlobalToggle: true);

    private string DeleteAll(IReadOnlyList<string> names)
    {
        foreach (string name in names) store.Delete(name);
        _lastSkill = null;
        return "Deleted all your skills.";
    }

    internal const string NoSkills = "You have no skills to delete.";

    /// <summary>What to ask before `forget` of the model: about all skills, and about one that the user has not called by its name.</summary>
    internal SafetyRisk? QuestionBeforeForgetting(string name, bool all, IReadOnlyList<string> said)
    {
        if (all) return store.Names() is { Count: > 0 } names ? DeleteAllQuestion(names) : null;
        return store.Lookup(name) is { } skill && !SkillMaker.IsNamed(name, said) ? DeleteQuestion(skill) : null;
    }

    /// <summary>`forget` of the model, after its question.</summary>
    internal Forgetting.Outcome Forget(string name, bool all)
    {
        var names = store.Names();
        if (names.Count == 0) return new(NoSkills, IsFound: false);
        if (all) return new(DeleteAll(names));
        return store.Lookup(name) is { } skill ? new(Delete(skill), IsFound: store.Lookup(name) is null) : new(WhichSkill(names), IsFound: false);
    }

    private static string WhichSkill(IReadOnlyList<string> names) => $"Which skill? You have {Listed(names)}.";
}
