using System.Text;
using Benson.Core.Accessibility;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

/// <summary>The screen as Benson reads it while the user shows it a task.</summary>
internal interface IShownScreen
{
    RunningAppInfo Front();
    HitTestResult? At(PointD point);
    bool IsBenson(int pid);
    /// <summary>An app or a site that Benson does not look at, or one that belongs to the system's security.</summary>
    bool IsHidden(string? app, string? process, int pid);
    /// <summary>The keyboard is in a password field.</summary>
    bool IsPrivateField();
    FocusedField? Field();
    /// <summary>What stands in the address bar of a browser while the keyboard is in it.</summary>
    AddressField? AddressBar(RunningAppInfo app);
    string Window(RunningAppInfo app);
    /// <summary>The address of the page in front. Null when this is no browser.</summary>
    string? Address(RunningAppInfo app);
    AccessibilitySnapshot Controls();
    /// <summary>The words on the screen at this point, for an app that does not name what it draws. Null when there are none.</summary>
    string? WordsAt(PointD point);
}

/// <summary>One line of the notes: something the user did, or said meanwhile.</summary>
internal sealed record ShownLine
{
    public string App { get; init; } = string.Empty;
    public string Window { get; init; } = string.Empty;
    public string Page { get; init; } = string.Empty;
    /// <summary>What was done, as a skill repeats it. Null for a remark.</summary>
    public SemanticStep? Step { get; init; }
    /// <summary>So often in a row.</summary>
    public int Times { get; init; } = 1;
    public string? Said { get; init; }
    /// <summary>What the step alone does not tell: that the end of a text may be missing, what was pasted.</summary>
    public string? Note { get; init; }
}

/// <summary>
/// The notes of a task that the user shows Benson: each thing they do in one line, with the name of what they pressed and the
/// app and page it was in. There is no video and no picture in them, no key by itself and nothing from a password field: a text
/// is read out of its field once it has been typed. The notes stay in memory until the user has seen them.
/// </summary>
/// <remarks>It is told what happens in the order it happens, by one caller at a time, and reads the screen in between.</remarks>
internal sealed class ShownTask(IShownScreen screen, Func<long> now)
{
    public const int MostLines = 200;
    /// <summary>After the last key a field has what was typed.</summary>
    internal const int ReadAfterMs = 60;
    /// <summary>While somebody types on and on, the field is read now and then: Enter may empty it before the next reading.</summary>
    internal const int ReadEveryMs = 400;
    /// <summary>What a press brings up has mostly come by then.</summary>
    internal const int LookAfterMs = 300;
    /// <summary>So long a page may take to show its address.</summary>
    internal const int AddressWaitMs = 5_000;
    private const int DoublePressMs = 500;
    private const double SameSpot = 6;
    private const int LongestFill = 200;

    private readonly List<ShownLine> _lines = [];

    /// <summary>The user is typing: what the field held before, and what has been read of it since.</summary>
    private sealed class Typing(FocusedField? before)
    {
        public FocusedField? Before => before;
        public FocusedField? Read { get; set; }
        public string? Address { get; set; }
        public long ReadAt { get; set; } = long.MinValue / 2;
        public bool IsPrivate { get; set; }
        public bool IsHidden { get; set; }
        public RunningAppInfo? App { get; set; }
    }

    private Typing? _typing;
    private long _lastMoveAt;
    private bool _hasLooked;
    private RunningAppInfo? _front;
    private string _window = string.Empty, _page = string.Empty;
    private bool _isHidden;
    private AccessibilitySnapshot? _controls;
    private FocusedField? _field;
    private (PointD At, long Time, int Line)? _lastPress;
    /// <summary>A line whose address is not known yet: the page is still coming.</summary>
    private (int Line, string Before, long Until)? _asked;
    /// <summary>A line that pasted something, and what the field held before.</summary>
    private (int Line, string Before)? _pasted;

    public IReadOnlyList<ShownLine> Lines => _lines;
    public int Count => _lines.Count(static l => l.Step is not null);
    public bool IsFull => _lines.Count >= MostLines;

    // ---------------- what comes in ----------------

    /// <summary>How long nothing has to be looked at. Null when there is nothing to look at until something happens.</summary>
    public int? NextLookIn()
    {
        long at = now();
        if (_typing is { } typing)
            return typing.ReadAt >= _lastMoveAt ? null : (int)Math.Max(0, Math.Min(_lastMoveAt + ReadAfterMs, typing.ReadAt + ReadEveryMs) - at);
        if (!_hasLooked) return (int)Math.Max(0, _lastMoveAt + LookAfterMs - at);
        return _asked is null ? null : LookAfterMs;
    }

    /// <summary>Nothing has happened for as long as <see cref="NextLookIn"/> said.</summary>
    public void Look()
    {
        if (_typing is { } typing) ReadTyped(typing);
        else LookAround();
    }

    /// <summary>The user begins: where they are now.</summary>
    public void Begin()
    {
        _lastMoveAt = now();
        LookAround();
        _start = _isHidden ? (string.Empty, string.Empty, string.Empty) : (_front?.AppName ?? string.Empty, _window, _page);
    }

    private (string App, string Window, string Page) _start;

    public void Say(string words)
    {
        string said = PrivacyRedactor.RedactText(words.Trim());
        if (said.Length > 0) Add(new ShownLine { Said = SkillText.Short(said, SkillText.LongestWords) });
    }

    public void Take(HandMove move)
    {
        if (move.Kind == HandMoveKind.Typed)
        {
            _typing ??= new Typing(_hasLooked ? _field : null);
            _lastMoveAt = move.Time;
            return;
        }
        EndTyping();
        switch (move.Kind)
        {
            case HandMoveKind.Press or HandMoveKind.RightPress: Press(move); break;
            case HandMoveKind.Drag: Drag(move); break;
            case HandMoveKind.Keys when move.Keys is { Count: > 0 } keys: Press(keys); break;
            case HandMoveKind.Scroll: Scroll(move.Turns); break;
        }
        _lastMoveAt = move.Time;
        _hasLooked = false;
    }

    /// <summary>The user is done: what was typed last still counts.</summary>
    public void End()
    {
        EndTyping();
        if (_asked is not null) LookAround();
        (_asked, _pasted, _controls, _field) = (null, null, null, null);
    }

    // ---------------- the mouse ----------------

    private void Press(HandMove move)
    {
        var hit = screen.At(move.At);
        if (hit is not null && screen.IsBenson(hit.Pid)) return;
        if (hit is null ? _isHidden : screen.IsHidden(hit.AppName, hit.ProcessName, hit.Pid))
        {
            AddHidden();
            return;
        }
        bool isRight = move.Kind == HandMoveKind.RightPress;
        if (!isRight && _lastPress is { } last && move.Time - last.Time <= DoublePressMs && move.At.DistanceTo(last.At) <= SameSpot && last.Line == _lines.Count - 1 &&
            _lines[last.Line].Step is { } once)
        {
            // The third press of three marks a paragraph: nothing more to note.
            if (once.Op == "press") _lines[last.Line] = _lines[last.Line] with { Step = once with { Op = "double_click", State = null } };
            _lastPress = last with { Time = move.Time };
            return;
        }
        string app = hit?.AppName ?? _front?.AppName ?? string.Empty;
        var (step, note) = StepAt(isRight ? "right_click" : "press", move.At, hit, app);
        // In a window that was behind, it is that app from now on.
        bool isElsewhere = hit is not null && _front is { } front && hit.Pid != front.Pid;
        Add(new ShownLine { App = app, Window = isElsewhere ? string.Empty : _window, Page = isElsewhere ? string.Empty : _page, Step = step, Note = note });
        _lastPress = isRight ? null : (move.At, move.Time, _lines.Count - 1);
    }

    private (SemanticStep Step, string? Note) StepAt(string op, PointD at, HitTestResult? hit, string app)
    {
        string? note = null;
        var context = new SkillStepBuilder.Context { App = app };
        var node = _controls is { } list && (hit is null || list.Pid == hit.Pid) ? ScreenWatch.ControlAt(list, at) : null;
        bool isNamed = hit is { IsContainer: false, HasName: true };
        // A page that has gone on already leaves nothing there: then it is what was there before the press.
        if (isNamed) context = context with { Label = hit!.Title.Trim(), Role = string.IsNullOrEmpty(hit.Role) ? node?.Role : hit.Role };
        else if (node is { } known && known.Title is { Length: > 0 } title && title != "(unlabeled)") (isNamed, context) = (true, context with { Label = title, Role = known.Role });
        if (isNamed)
        {
            if (_controls is { } before && (hit is null || before.Pid == hit.Pid) && SkillTargetFinder.Find(new SkillTarget(context.Label, context.Role), before.Nodes) is SkillSighting.Several)
            {
                string? near = node is null ? null : SkillTargetFinder.Neighbour(node, before.Nodes);
                context = context with { Near = near, IsAmbiguous = near is null };
                note = node is null ? null : Row(node, before.Nodes);
            }
        }
        else if (hit is { IsContainer: false } && SkillStepBuilder.IsField(hit.Role)) context = context with { Role = hit.Role };
        // Apps that draw their own buttons name nothing: the words on the button are then its name, as in a skill's replay.
        else if (screen.WordsAt(at) is { Length: > 0 } words) context = context with { Label = words, Role = "text" };
        return (Built(new ActionStep { Op = op }, context), note);
    }

    /// <summary>What stands beside one of several buttons of the same name: which order, whose message.</summary>
    private static string? Row(AXNodeSnapshot node, IReadOnlyList<AXNodeSnapshot> elements)
    {
        string own = node.Title.Trim();
        var beside = elements.Where(n => n.Title is { Length: > 0 and <= 80 } && n is { W: > 0, H: > 0 } && n.H <= node.H * 2.5 && n.Title.Trim() != own && n.Title != "(unlabeled)" && Math.Abs(n.Center.Y - node.Center.Y) <= node.H / 2)
            .OrderBy(static n => n.X).Select(static n => PrivacyRedactor.RedactText(n.Title.Trim())).Distinct(StringComparer.Ordinal).Take(6).ToList();
        return beside.Count == 0 ? null : $"in the row {string.Join(", ", beside.Select(static t => Quoted(t, string.Empty)))}";
    }

    private static SemanticStep Built(ActionStep action, SkillStepBuilder.Context context) => SkillStepBuilder.Build(action, context) switch
    {
        SkillStepBuilder.Built.Step { Value: var step } => step,
        SkillStepBuilder.Built.Look { Why: var why } => new("look") { App = context.App, Note = why },
        _ => new("look") { App = context.App, Note = "it has no name" }
    };

    private void Drag(HandMove move)
    {
        if (_lastPress is not { } from || from.Line != _lines.Count - 1 || from.At.DistanceTo(move.At) > SameSpot) return;
        _lastPress = null;
        var start = _lines[from.Line];
        var end = screen.At(move.To);
        if (end is not null && screen.IsHidden(end.AppName, end.ProcessName, end.Pid)) return;
        string? what = start.Step?.Label, where = end is { IsContainer: false, HasName: true } ? end.Title.Trim() : null;
        bool isText = end is not null && (SkillStepBuilder.IsField(end.Role) || TargetResolver.NormalizedRole(end.Role) is "document" or "text" or "statictext" or "paragraph") && (where is null || where == what || start.Step?.Role == end.Role);
        string words = isText ? $"select text in {Quoted(what ?? where, "the page")}" : $"drag {Quoted(what, "something")} to {Quoted(where, end?.AppName is { Length: > 0 } app ? $"an empty place in {app}" : "another place")}";
        _lines[from.Line] = start with { Step = new("look") { App = start.App, Command = PrivacyRedactor.RedactText(words) } };
    }

    private static string Quoted(string? name, string without) => string.IsNullOrWhiteSpace(name) ? without : $"\u201C{SkillText.Short(name, 60)}\u201D";

    private void Scroll(int turns)
    {
        if (_isHidden || turns == 0) return;
        if (_lines is [.., { Step: { Op: "scroll" } before } line] && Math.Sign(before.Dy ?? 0) == Math.Sign(turns))
            _lines[^1] = line with { Step = before with { Dy = Math.Clamp((before.Dy ?? 0) + turns, -30, 30) } };
        else Add(Here(new("scroll") { App = _front?.AppName, Dy = Math.Clamp(turns, -30, 30) }));
    }

    // ---------------- the keyboard ----------------

    private void Press(IReadOnlyList<string> keys)
    {
        // Enter in the address bar is part of going there.
        if (_asked is not null && keys is ["enter"]) return;
        if (_asked is { } given && keys is ["escape"])
        {
            _lines.RemoveAt(given.Line);
            _asked = null;
            return;
        }
        if (_isHidden)
        {
            AddHidden();
            return;
        }
        var action = keys.Count == 1 ? new ActionStep { Op = "key", Key = keys[0] } : new ActionStep { Op = "hotkey", Keys = [.. keys] };
        var step = Built(action, new() { App = _front?.AppName });
        if (_lines is [.., { Step: { } before } line] && before.Op == step.Op && before.Key == step.Key && (before.Keys ?? []).SequenceEqual(step.Keys ?? []))
        {
            _lines[^1] = line with { Times = line.Times + 1 };
            return;
        }
        Add(Here(step));
        if (keys is ["ctrl" or "cmd", "v"] or ["ctrl" or "cmd", "shift", "v"] or ["shift", "insert"]) _pasted = (_lines.Count - 1, _hasLooked ? _field?.Value ?? string.Empty : string.Empty);
    }

    private void ReadTyped(Typing typing)
    {
        long at = now();
        var app = screen.Front();
        typing.App = app;
        if (screen.IsBenson(app.Pid) || typing.IsPrivate || typing.IsHidden)
        {
            typing.ReadAt = at;
            return;
        }
        if (screen.IsHidden(app.AppName, app.ProcessName, app.Pid)) typing.IsHidden = true;
        else if (screen.IsPrivateField()) (typing.IsPrivate, typing.Read, typing.Address) = (true, null, null);
        else if (screen.AddressBar(app) is { } bar) (typing.Address, typing.Read) = (bar.Value, null);
        else if (screen.Field() is { } field) (typing.Read, typing.Address) = (field, null);
        typing.ReadAt = at;
    }

    /// <summary>The user has gone on to something else: what they typed is one line.</summary>
    private void EndTyping()
    {
        if (_typing is not { } typing) return;
        bool isWhole = typing.ReadAt >= _lastMoveAt + ReadAfterMs / 2;
        if (!isWhole)
        {
            // Too fast for the last reading. Whatever ended it may have emptied the field already: only a longer text counts.
            var (read, address) = (typing.Read, typing.Address);
            ReadTyped(typing);
            string? old = read?.Value ?? address, fresh = typing.Read?.Value ?? typing.Address;
            isWhole = fresh is { Length: > 0 } && (old is null || fresh.Length > old.Length && fresh.StartsWith(old.TrimEnd('\n'), StringComparison.Ordinal));
            if (!isWhole && old is not null && !typing.IsPrivate && !typing.IsHidden) (typing.Read, typing.Address) = (read, address);
        }
        _typing = null;
        var front = typing.App ?? _front;
        if (front is not null && screen.IsBenson(front.Pid)) return;
        if (typing.IsHidden || (typing.App is null && _isHidden))
        {
            AddHidden();
            return;
        }
        string? app = front?.AppName;
        string? note = isWhole ? null : "the last letters may be missing";
        if (typing.IsPrivate)
        {
            Add(Here(new("secret") { App = app }));
            return;
        }
        if (typing.Address is { Length: > 0 } typed)
        {
            Add(Here(Going(typed.Trim(), app)) with { Note = note });
            _asked = (_lines.Count - 1, _page, now() + AddressWaitMs);
            return;
        }
        // The press that chose the field may know its name when the field itself does not.
        string? pressed = _lines is [.., { Step: { } press }] && SkillStepBuilder.IsField(press.Role) ? press.Label : null;
        if (typing.Read is not { } field)
        {
            Add(Here(new("look") { App = app, Note = pressed is null ? "it typed something that Benson can't read there" : $"it typed something in {Quoted(pressed, "a field")} that Benson can't read" }));
            return;
        }
        string label = field.Label.Trim() is { Length: > 0 } own ? own : pressed ?? string.Empty;
        var (text, isAll) = Written(typing.Before, field);
        if (text.Length == 0)
        {
            if (field.Value.Trim().Length == 0 && typing.Before is { Value.Length: > 0 }) Add(Here(new("look") { App = app, Command = $"empty {Quoted(label, "the text box")}" }));
            return;
        }
        var action = isAll && label.Length > 0 ? new ActionStep { Op = "ax_set_value", Label = label, Text = text } : new ActionStep { Op = "type_text", Text = text };
        Add(Here(Built(action, new() { App = app, Label = label.Length > 0 ? label : null, Role = "field", HadTextFocus = true })) with { Note = note });
    }

    /// <summary>What was typed into a field, and whether that is all it holds now.</summary>
    internal static (string Text, bool IsAll) Written(FocusedField? before, FocusedField after)
    {
        string old = before is not null && before.Label == after.Label ? before.Value : string.Empty, text = after.Value.Replace("\r\n", "\n");
        old = old.Replace("\r\n", "\n");
        if (before is null && (text.Length > LongestFill || text.TrimEnd('\n').Contains('\n')))
        {
            // Nobody knows what stood in this long text before. The line at its end is the likeliest.
            string last = text.TrimEnd('\n');
            return (last[(last.LastIndexOf('\n') + 1)..].Trim(), false);
        }
        if (old.Trim().Length == 0) return (text.Trim('\n'), text.Length <= LongestFill && !text.TrimEnd('\n').Contains('\n'));
        int start = 0, most = Math.Min(old.Length, text.Length);
        while (start < most && old[start] == text[start]) start++;
        int end = 0;
        while (end < most - start && old[^(end + 1)] == text[^(end + 1)]) end++;
        string added = text[start..(text.Length - end)];
        // Nearly all of a short value is new: it was written over.
        bool isShort = text.Length <= LongestFill && !text.Contains('\n');
        if (isShort && start + end < old.Length) return (text.Trim(), true);
        return (added.Trim('\n'), false);
    }

    private SemanticStep Going(string typed, string? app)
    {
        bool isAddress = !typed.Any(char.IsWhiteSpace) && (typed.Contains('.') || typed.Contains("://", StringComparison.Ordinal) || typed.StartsWith("localhost", StringComparison.Ordinal));
        return isAddress ? Built(new ActionStep { Op = "open_url", Url = typed }, new() { App = app, SiteWasAsked = true })
            : new("look") { App = app, Command = $"search the web for {Quoted(PrivacyRedactor.RedactText(typed), "something")}" };
    }

    // ---------------- looking around ----------------

    private void LookAround()
    {
        _hasLooked = true;
        var front = screen.Front();
        if (screen.IsBenson(front.Pid)) return;
        bool isNew = _front is { } old && old.Pid != front.Pid;
        _front = front;
        _isHidden = screen.IsHidden(front.AppName, front.ProcessName, front.Pid);
        (_controls, _field) = (null, null);
        if (_isHidden)
        {
            (_window, _page, _asked, _pasted) = (string.Empty, string.Empty, null, null);
            return;
        }
        string page = screen.Address(front) is { Length: > 0 } address ? SkillSecrets.WithoutSecrets(address) ?? string.Empty : string.Empty;
        if (_asked is { } asked)
        {
            if (page.Length > 0 && page != asked.Before)
            {
                _lines[asked.Line] = _lines[asked.Line] with { Step = Built(new ActionStep { Op = "open_url", Url = page }, new() { App = front.AppName, SiteWasAsked = true }), Note = null };
                _asked = null;
            }
            else if (now() >= asked.Until) _asked = null;
        }
        _window = PrivacyRedactor.RedactText(screen.Window(front));
        _page = page;
        // A press in the task bar, a shortcut or something outside brought it to the front.
        if (isNew && LastDone() is { } last && !SkillRunner.IsSameApp(last.App, front.AppName, front.ProcessName))
            Add(Here(Built(new ActionStep { Op = "open_app", Target = front.AppName }, new() { App = front.AppName })));
        _controls = screen.Controls();
        _field = screen.IsPrivateField() ? null : screen.Field();
        if (_pasted is { } paste)
        {
            _pasted = null;
            if (_field is { } holds && Written(new FocusedField(paste.Before, holds.Label), holds).Text is { Length: > 0 } text && PrivacyRedactor.RedactText(text) == text && !SkillSecrets.MentionsSecret(holds.Label))
                _lines[paste.Line] = _lines[paste.Line] with { Note = $"this put in \u201C{SkillText.Short(text, 200)}\u201D" };
        }
    }

    private ShownLine? LastDone() => _lines.FindLast(static l => l.Step is not null);

    private ShownLine Here(SemanticStep step) => new() { App = step.App ?? _front?.AppName ?? string.Empty, Window = _window, Page = _page, Step = step };

    private const string Hidden = "something was done where Benson does not look";

    private void AddHidden()
    {
        if (_lines is [.., { Step: { Op: "look", Note: Hidden } }]) return;
        Add(new ShownLine { Step = new("look") { Note = Hidden } });
    }

    private void Add(ShownLine line)
    {
        if (!IsFull) _lines.Add(line);
    }

    // ---------------- the notes ----------------

    /// <summary>What was done, as a skill that repeats exactly that would hold it.</summary>
    public IReadOnlyList<SemanticStep> Steps => SkillRecorder.Tidied([.. _lines.Where(static l => l.Step is not null).SelectMany(static l => Enumerable.Repeat(l.Step!, l.Times))]);

    /// <summary>What the user said meanwhile.</summary>
    public IReadOnlyList<string> Remarks => [.. _lines.Select(static l => l.Said).OfType<string>()];

    /// <summary>The notes in plain words. The user reads them before they go anywhere.</summary>
    public string InWords()
    {
        var text = new StringBuilder();
        string app = string.Empty;
        int number = 0;
        foreach (var line in _lines)
        {
            if (line.Said is { } said)
            {
                text.Append("You said: \u201C").Append(said).Append("\u201D\n");
                continue;
            }
            if (line.App.Length > 0 && line.App != app)
            {
                app = line.App;
                text.Append("In ").Append(app).Append(":\n");
            }
            text.Append(++number).Append(". ").Append(line.Step is { Op: "look", Note: { } why } ? char.ToUpperInvariant(why[0]) + why[1..] : SkillText.Describe(line.Step!));
            if (line.Times > 1) text.Append(" (").Append(line.Times).Append(" times)");
            if (line.Note is { } note) text.Append(" (").Append(note).Append(')');
            text.Append('\n');
        }
        return text.ToString().TrimEnd();
    }

    private const int LongestForModel = 24_000;

    /// <summary>The notes for the model: each step in the form that it sends back, and where it was done.</summary>
    public string ForModel()
    {
        var text = new StringBuilder();
        var (app, window, page) = _start;
        text.Append("It began in ").Append(Place(app, window, page)).Append(".\n");
        int number = 0;
        foreach (var line in _lines)
        {
            if (text.Length > LongestForModel) break;
            if (line.Said is { } said)
            {
                text.Append("the user said: ").Append(SkillMaker.Json(said)).Append('\n');
                continue;
            }
            if (line.App.Length > 0 && (line.App != app || (line.Window.Length > 0 && line.Window != window) || (line.Page.Length > 0 && line.Page != page)))
            {
                (app, window, page) = (line.App, line.Window.Length > 0 ? line.Window : window, line.Page);
                text.Append("(in ").Append(Place(line.App, line.Window, line.Page)).Append(")\n");
            }
            text.Append(++number).Append(". ").Append(SkillMaker.Json([line.Step!])[1..^1]);
            if (line.Times > 1) text.Append(" x").Append(line.Times);
            if (line.Note is { } note) text.Append(" (").Append(note).Append(')');
            text.Append('\n');
        }
        return OrchestratorHelpers.SanitizeUntrustedPayload(text.ToString().TrimEnd());
    }

    private static string Place(string app, string window, string page) =>
        (app.Length > 0 ? app : "an app that Benson does not look at") + (window.Length > 0 && window != app ? $", window {SkillMaker.Json(SkillText.Short(window, 80))}" : string.Empty) + (page.Length > 0 ? $", page {SkillText.Short(page, 200)}" : string.Empty);
}
