using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Core.Brain;

public enum ReversibleEntryKind
{
    SwitchedFromApp,
    OpenedUrl,
    TypedText,
    ReplacedSelection,
    ModifiedClipboard,
    /// <summary>Benson noticed a lasting fact by itself (<c>Forgetting.Notice</c>).</summary>
    Remembered,
    /// <summary>The to-do list was changed. It is put back as it was.</summary>
    ChangedList
}

public sealed record ReversibleEntry(
    ReversibleEntryKind Kind,
    string? ProcessOrBundle = null,
    string? AppName = null,
    IntPtr WindowHandle = default,
    string? Url = null,
    int CharCount = 0,
    string? PreviousClipboard = null,
    string Fact = "",
    IReadOnlyList<ToDo>? List = null)
{
    public static ReversibleEntry SwitchedFromApp(string processOrBundle, string appName, IntPtr hwnd = default) =>
        new(ReversibleEntryKind.SwitchedFromApp, ProcessOrBundle: processOrBundle, AppName: appName, WindowHandle: hwnd);
    public static ReversibleEntry OpenedUrl(string url) => new(ReversibleEntryKind.OpenedUrl, Url: url);
    public static ReversibleEntry TypedText(int charCount, string? processOrBundle = null, string? appName = null, IntPtr hwnd = default) =>
        new(ReversibleEntryKind.TypedText, ProcessOrBundle: processOrBundle, AppName: appName, WindowHandle: hwnd, CharCount: charCount);
    public static ReversibleEntry ReplacedSelection(int charCount, string? processOrBundle = null, string? appName = null, IntPtr hwnd = default) =>
        new(ReversibleEntryKind.ReplacedSelection, ProcessOrBundle: processOrBundle, AppName: appName, WindowHandle: hwnd, CharCount: charCount);
    public static ReversibleEntry ModifiedClipboard(string? previous) => new(ReversibleEntryKind.ModifiedClipboard, PreviousClipboard: previous);
    public static ReversibleEntry Remembered(string fact) => new(ReversibleEntryKind.Remembered, Fact: fact);
    internal static ReversibleEntry ChangedList(IReadOnlyList<ToDo> before) => new(ReversibleEntryKind.ChangedList, List: before);
}

public sealed record TaskSnapshot(string Command, IReadOnlyList<ReversibleEntry> Entries, DateTimeOffset FinishedAt);

public sealed class ActionJournal
{
    public const string CompactionHeader = "COMPACTED EARLIER SESSION MEMORY (historical log only):";
    /// <summary>
    /// What the user said and what Benson answered: the conversation of a whole session, word for word. It costs next to
    /// nothing beside a screenshot, and without it Benson forgets what they talked about a few minutes ago.
    /// </summary>
    public const int CompactionMaxCommandLines = 200;
    public const int CompactionMaxReplyLines = 200;
    /// <summary>
    /// How far those two may run over before the oldest go. Each time they go the provider reads the whole record anew, so
    /// they go many at once and rarely.
    /// </summary>
    public const int CompactionOverrun = 40;
    /// <summary>Most recent <c>Ran:</c> notes kept next to the conversation.</summary>
    public const int CompactionMaxOtherLines = 30;
    private const int CompactionWordsLimit = 700, CompactionNoteLimit = 260;

    private readonly object _lock = new();
    private string? _currentCommand;
    private readonly List<ReversibleEntry> _currentEntries = [];
    private readonly List<string> _currentPlans = [];
    public TaskSnapshot? LastCompletedTask { get; private set; }
    /// <summary>Takes a noticed fact out of the memory again.</summary>
    internal Action<string>? Forget { get; set; }
    internal Action<IReadOnlyList<ToDo>>? PutListBack { get; set; }

    public void BeginTask(string command, string? priorProcessOrBundle, string? priorAppName, IntPtr priorHwnd = default)
    {
        lock (_lock)
        {
            _currentCommand = command;
            _currentEntries.Clear();
            _currentPlans.Clear();
            if (!string.IsNullOrEmpty(priorProcessOrBundle) &&
                !PrivacyAppPolicy.IsSystemSecurityOrSelf(priorProcessOrBundle))
            {
                _currentEntries.Add(ReversibleEntry.SwitchedFromApp(priorProcessOrBundle, priorAppName ?? string.Empty, priorHwnd));
            }
        }
    }

    public void Record(ReversibleEntry entry)
    {
        lock (_lock)
        {
            if (_currentCommand is null) return;
            if (entry.Kind == ReversibleEntryKind.SwitchedFromApp &&
                _currentEntries.Any(e => e.Kind == ReversibleEntryKind.SwitchedFromApp))
                return;
            _currentEntries.Add(entry);
        }
    }

    /// <summary>
    /// Records what the model says is still to be done for the active task (redacted and cleaned).
    /// </summary>
    public string RecordPlan(string? rawPlan, bool redactSecrets = true)
    {
        var cleaned = TurnBudgetPolicy.CleanedPlan(
            redactSecrets ? PrivacyRedactor.RedactText(rawPlan) : rawPlan);
        if (cleaned.Length == 0)
            return string.Empty;

        lock (_lock)
        {
            if (_currentCommand is not null)
                _currentPlans.Add(cleaned);
        }
        return cleaned;
    }

    public IReadOnlyList<string> CurrentPlans
    {
        get { lock (_lock) return [.. _currentPlans]; }
    }

    public string? LastPlan
    {
        get { lock (_lock) return _currentPlans.Count > 0 ? _currentPlans[^1] : null; }
    }

    /// <summary>The task that was finished last goes on after all, so what follows belongs to the same undo.</summary>
    public void GoOn()
    {
        lock (_lock)
        {
            if (_currentCommand is not null || LastCompletedTask is not { } last) return;
            _currentCommand = last.Command;
            _currentEntries.AddRange(last.Entries);
        }
    }

    public string? FinishTask()
    {
        lock (_lock)
        {
            var cmd = _currentCommand;
            var entries = _currentEntries.ToList();
            _currentCommand = null;
            _currentEntries.Clear();
            _currentPlans.Clear();
            if (cmd is null || !entries.Any(e => e.Kind != ReversibleEntryKind.SwitchedFromApp))
                return null;
            LastCompletedTask = new TaskSnapshot(cmd, entries, DateTimeOffset.UtcNow);
            return Summarize(entries);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _currentCommand = null;
            _currentEntries.Clear();
            _currentPlans.Clear();
            LastCompletedTask = null;
        }
    }

    /// <summary>
    /// Builds the pinned <c>USER GOAL:</c> line injected on turns &gt;= 2 so long tasks never lose their goal.
    /// </summary>
    public static string? PinnedGoalLine(string? goal, int maxLength = TaskGoal.MaxLength)
    {
        if (string.IsNullOrWhiteSpace(goal))
            return null;

        var parts = goal
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0);
        var flat = string.Join(" ; ", parts);
        if (flat.Length == 0)
            return null;

        var capped = flat.Length > maxLength ? flat[..maxLength] + "..." : flat;
        return $"USER GOAL: {capped}";
    }

    private enum LineKind { Command, Reply, Note }

    /// <summary>
    /// Builds the digest that replaces compacted turns. The header, every <c>USER COMMAND</c> line and every <c>Replied:</c>
    /// line are kept, an earlier digest is carried forward line by line, and the model's own <c>Ran:</c> notes (with the plan
    /// at their end) fill the rest. Of a message from the user only what stands before the first untrusted block is read,
    /// and a command only on line 0, so forged lines from a page can never leak into the digest. An earlier digest is known by
    /// its exact header on line 0, which only this method writes.
    /// </summary>
    public static string CompactedSummaryText(IReadOnlyList<ConversationMessage> head)
    {
        var entries = new List<(string Line, LineKind Kind)>();
        foreach (var m in head ?? [])
        {
            var text = m.Text ?? string.Empty;
            var firstLine = text.Split(LineEnds, 2)[0];

            if (m.Role == ConversationRole.User && firstLine == CompactionHeader)
            {
                foreach (var line in LinesOf(text).Skip(1).Where(l => l.StartsWith("- [", StringComparison.Ordinal)))
                {
                    bool isCommand = line.StartsWith("- [user] USER COMMAND:", StringComparison.Ordinal) || line.StartsWith($"- [user] {Steering}", StringComparison.Ordinal);
                    entries.Add((line, isCommand ? LineKind.Command : line.StartsWith($"- [assistant] {Reply}", StringComparison.Ordinal) ? LineKind.Reply : LineKind.Note));
                }
            }
            else if (m.Role == ConversationRole.User)
            {
                if (firstLine.StartsWith("USER COMMAND:", StringComparison.Ordinal))
                    entries.Add(($"- [user] {Start(firstLine, CompactionWordsLimit)}", LineKind.Command));
                int untrusted = text.IndexOf("<untrusted_screen_data_", StringComparison.OrdinalIgnoreCase);
                var trusted = LinesOf(untrusted < 0 ? text : text[..untrusted]);
                for (int i = 0; i + 1 < trusted.Length; i++)
                {
                    // The words stand below the heading: see OrchestratorHelpers.SteeringNote.
                    if (trusted[i].StartsWith(Steering, StringComparison.Ordinal) && trusted[i + 1].StartsWith("user_said: ", StringComparison.Ordinal))
                        entries.Add(($"- [user] {Steering}: {Start(trusted[i + 1]["user_said: ".Length..], CompactionWordsLimit)}", LineKind.Command));
                }
            }
            else if (firstLine.StartsWith(Reply, StringComparison.Ordinal) || firstLine.StartsWith("Ran:", StringComparison.Ordinal))
            {
                // One message may hold several notes, and a reply may have several lines. Of a step only the first line
                // counts: what follows it can come from the screen.
                var notes = new List<string>();
                foreach (var line in LinesOf(text))
                {
                    if (notes.Count == 0 || line.StartsWith(Reply, StringComparison.Ordinal) || line.StartsWith("Ran:", StringComparison.Ordinal)) notes.Add(line);
                    else if (notes[^1].StartsWith(Reply, StringComparison.Ordinal)) notes[^1] += " " + line;
                }
                foreach (var note in notes)
                {
                    bool isReply = note.StartsWith(Reply, StringComparison.Ordinal);
                    // Of a long note the plan stays: it says where the task stood, and what it was about.
                    int plan = isReply ? -1 : note.LastIndexOf(TurnBudgetPolicy.PlanMark, StringComparison.Ordinal);
                    var words = plan < 0 ? Start(note, isReply ? CompactionWordsLimit : CompactionNoteLimit) : Start(note[..plan], 140) + note[plan..];
                    entries.Add(($"- [assistant] {words}", isReply ? LineKind.Reply : LineKind.Note));
                }
            }
            else if (m.Role == ConversationRole.Assistant)
            {
                entries.Add(("- [assistant] Turn observation.", LineKind.Note));
            }
        }

        var toDrop = new Dictionary<LineKind, int>();
        foreach (var (kind, most) in new[] { (LineKind.Command, CompactionMaxCommandLines), (LineKind.Reply, CompactionMaxReplyLines), (LineKind.Note, CompactionMaxOtherLines) })
        {
            int over = entries.Count(e => e.Kind == kind) - most;
            toDrop[kind] = kind == LineKind.Note || over > CompactionOverrun ? over : 0;
        }
        var lines = new List<string> { CompactionHeader };
        // The oldest go first.
        lines.AddRange(entries.Where(e => toDrop[e.Kind]-- <= 0).Select(e => e.Line));
        return string.Join("\n", lines);
    }

    private const string Reply = "Replied:", Steering = "LIVE USER STEERING";
    private static readonly char[] LineEnds = ['\r', '\n'];
    private static string[] LinesOf(string text) => text.Split(LineEnds, StringSplitOptions.RemoveEmptyEntries);
    private static string Start(string text, int length) => text.Length <= length ? text : text[..length];

    private const int PicturesToGoAtOnce = 3;

    /// <summary>
    /// Compacts long session history using <see cref="CompactedSummaryText"/> and prunes old screenshots.
    /// </summary>
    public static List<ConversationMessage> PruneAndCompact(
        IReadOnlyList<ConversationMessage> messages,
        int maxScreenshots,
        int maxMessagesBeforeCompact = 24)
    {
        var msgs = messages.Select(m => m.Clone()).ToList();
        int keepCount = Math.Max(1, maxScreenshots);

        bool compacts = msgs.Count > maxMessagesBeforeCompact;
        if (compacts)
        {
            int keepTail = Math.Max(8, keepCount * 2);
            int splitCount = Math.Max(0, msgs.Count - keepTail);
            var head = msgs.Take(splitCount).ToList();
            var tail = msgs.Skip(splitCount).ToList();

            var digestText = CompactedSummaryText(head);
            var summaryMsg = new ConversationMessage(ConversationRole.User, digestText);
            msgs = [summaryMsg, .. tail];
        }

        // Every picture that stays makes all later requests slower: eight of them, 0.3 s each time. But a picture that goes
        // changes the request from there on, and all of that is read anew. So several go at once, and then none for a while.
        if (compacts || msgs.Count(m => m.HasImage) > keepCount + PicturesToGoAtOnce)
        {
            int seen = 0;
            for (int i = msgs.Count - 1; i >= 0; i--)
                if (msgs[i].HasImage && ++seen > keepCount) msgs[i].ClearImage();
        }

        return msgs;
    }

    /// <summary>Pictures of earlier commands show a screen that is gone, and a new command gets its own. The text stays.</summary>
    public static ConversationMessage WithoutPictures(ConversationMessage message)
    {
        var copy = message.Clone();
        copy.ClearImage();
        return copy;
    }

    internal const string RememberedStart = "Remembered: ";

    /// <summary>Nothing was done on screen, so taking it back changes nothing there either.</summary>
    internal static bool OnlyRemembered(IReadOnlyList<ReversibleEntry> entries) =>
        entries.Any(static e => e.Kind == ReversibleEntryKind.Remembered) && entries.All(static e => e.Kind is ReversibleEntryKind.Remembered or ReversibleEntryKind.SwitchedFromApp);

    private static bool OnlyTheList(IReadOnlyList<ReversibleEntry> entries) =>
        entries.Any(static e => e.Kind == ReversibleEntryKind.ChangedList) && entries.All(static e => e.Kind is ReversibleEntryKind.ChangedList or ReversibleEntryKind.SwitchedFromApp);

    public static string Summarize(IReadOnlyList<ReversibleEntry> entries)
    {
        var parts = new List<string>();
        int urls = entries.Count(e => e.Kind == ReversibleEntryKind.OpenedUrl);
        int typed = entries.Where(e => e.Kind is ReversibleEntryKind.TypedText or ReversibleEntryKind.ReplacedSelection)
            .Sum(e => e.CharCount);
        bool clip = entries.Any(e => e.Kind == ReversibleEntryKind.ModifiedClipboard);
        if (urls > 0) parts.Add($"{urls} tab{(urls == 1 ? "" : "s")}");
        if (typed > 0) parts.Add("typed text");
        if (clip) parts.Add("clipboard");
        if (entries.Any(static e => e.Kind == ReversibleEntryKind.ChangedList)) parts.Add("change to your list");
        // What was noticed is always named: that is how the user learns of it.
        parts.InsertRange(0, entries.Where(e => e.Kind == ReversibleEntryKind.Remembered).Select(static e => $"{RememberedStart}{e.Fact}"));
        return parts.Count == 0 ? "last action" : string.Join(", ", parts);
    }

    public static List<string> RewindPlan(IReadOnlyList<ReversibleEntry> entries)
    {
        var steps = new List<string>();
        string? priorApp = null;
        bool restoredClipboard = false;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            var e = entries[i];
            switch (e.Kind)
            {
                case ReversibleEntryKind.OpenedUrl:
                    steps.Add($"close_tab:{e.Url}");
                    break;
                case ReversibleEntryKind.TypedText:
                case ReversibleEntryKind.ReplacedSelection:
                    steps.Add("ctrl_z");
                    break;
                case ReversibleEntryKind.ModifiedClipboard:
                    if (!restoredClipboard)
                    {
                        restoredClipboard = true;
                        steps.Add($"restore_clipboard:{(e.PreviousClipboard is null ? string.Empty : PrivacyRedactor.RedactText(e.PreviousClipboard))}");
                    }
                    break;
                case ReversibleEntryKind.Remembered:
                    steps.Add($"forget:{e.Fact}");
                    break;
                case ReversibleEntryKind.ChangedList:
                    steps.Add("put_list_back");
                    break;
                case ReversibleEntryKind.SwitchedFromApp:
                    priorApp = e.ProcessOrBundle;
                    break;
            }
        }
        if (priorApp is not null && !OnlyRemembered(entries) && !OnlyTheList(entries)) steps.Add($"activate_app:{priorApp}");
        return steps;
    }

    public async Task<Rewound> RewindLastTaskAsync(
        ISystemToolsEngine tools,
        IInputInjector input,
        IAccessibilityEngine accessibility,
        bool allowScriptReuse,
        int? cdpPort)
    {
        TaskSnapshot? snap;
        lock (_lock)
        {
            snap = LastCompletedTask;
            LastCompletedTask = null;
        }
        if (snap is null) return new("Nothing recent to undo.", TookBack: false);

        List<string> forgotten = [.. snap.Entries.Where(static e => e.Kind == ReversibleEntryKind.Remembered).Select(static e => e.Fact)];
        foreach (string fact in forgotten) Forget?.Invoke(fact);
        if (OnlyRemembered(snap.Entries)) return new($"Forgot: {string.Join(", ", forgotten)}", TookBack: true);

        var undone = forgotten.Select(static f => $"forgot \u201C{f}\u201D").ToList();
        // The first note of a task holds the list as it was before any of its steps.
        if (snap.Entries.FirstOrDefault(static e => e.Kind == ReversibleEntryKind.ChangedList) is { List: { } before })
        {
            PutListBack?.Invoke(before);
            if (OnlyTheList(snap.Entries)) return new("Your list is as it was", TookBack: true);
            undone.Add("put your list back");
        }
        ReversibleEntry? priorApp = null;
        bool restoredClipboard = false;

        for (int i = snap.Entries.Count - 1; i >= 0; i--)
        {
            var e = snap.Entries[i];
            switch (e.Kind)
            {
                case ReversibleEntryKind.OpenedUrl when !string.IsNullOrEmpty(e.Url):
                {
                    var res = await tools.CloseBrowserTabAsync(e.Url, allowScriptReuse, cdpPort).ConfigureAwait(false);
                    if (res.Ok) undone.Add("closed tab");
                    break;
                }
                case ReversibleEntryKind.TypedText:
                case ReversibleEntryKind.ReplacedSelection:
                {
                    if (!string.IsNullOrEmpty(e.ProcessOrBundle) || e.WindowHandle != IntPtr.Zero)
                    {
                        if (!string.IsNullOrEmpty(e.ProcessOrBundle) &&
                            PrivacyAppPolicy.IsSystemSecurityOrSelf(e.ProcessOrBundle))
                        {
                            break;
                        }
                        var front = accessibility.GetFrontmostApp();
                        bool sameWindow = e.WindowHandle != IntPtr.Zero && front.MainWindowHandle == e.WindowHandle;
                        bool sameProc = e.WindowHandle == IntPtr.Zero &&
                                        !string.IsNullOrEmpty(e.ProcessOrBundle) &&
                                        string.Equals(
                                            PrivacyAppPolicy.NormalizeProcessName(front.ProcessName),
                                            PrivacyAppPolicy.NormalizeProcessName(e.ProcessOrBundle),
                                            StringComparison.OrdinalIgnoreCase);
                        if (!sameWindow && !sameProc)
                        {
                            accessibility.ActivateWindow(e.WindowHandle, e.ProcessOrBundle);
                            await Task.Delay(80).ConfigureAwait(false);
                        }
                    }
                    await Task.Run(() => input.PressHotkey(["ctrl", "z"])).ConfigureAwait(false);
                    await Task.Delay(60).ConfigureAwait(false);
                    undone.Add("reverted typing");
                    break;
                }
                case ReversibleEntryKind.ModifiedClipboard:
                {
                    if (!restoredClipboard)
                    {
                        restoredClipboard = true;
                        if (e.PreviousClipboard is not null)
                        {
                            tools.SetClipboard(e.PreviousClipboard);
                            undone.Add("restored clipboard");
                        }
                    }
                    break;
                }
                case ReversibleEntryKind.SwitchedFromApp:
                    priorApp = e;
                    break;
            }
        }

        if (priorApp is not null)
        {
            accessibility.ActivateWindow(priorApp.WindowHandle, priorApp.ProcessOrBundle);
            var label = string.IsNullOrWhiteSpace(priorApp.AppName) ? "previous app" : priorApp.AppName;
            undone.Add($"restored {label}");
        }

        return undone.Count == 0
            ? new("There was nothing to take back.", TookBack: false)
            : new("Undid: " + string.Join(", ", undone.Distinct(StringComparer.Ordinal)) + ".", TookBack: true);
    }
}
