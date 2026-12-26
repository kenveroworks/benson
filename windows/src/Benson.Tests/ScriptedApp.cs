using Benson.Core.Abstractions;
using Benson.Core.Accessibility;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.Vision;

namespace Benson.Tests;

internal interface ITestClock : IWaitClock
{
    /// <summary>Something takes this long, such as a reading of the screen.</summary>
    void Pass(int ms);
}

/// <summary>The real time, for tests in which a model on the network has its own pace.</summary>
internal sealed class WallClock : ITestClock
{
    public long NowMs => Environment.TickCount64;
    public Task SleepAsync(int ms, CancellationToken ct) => Task.Delay(ms, ct);
    public void Pass(int ms) => Thread.Sleep(ms);
}

/// <summary>A clock that jumps ahead instead of waiting, so a test of a two-second wait takes no time.</summary>
internal sealed class JumpClock : ITestClock
{
    public long NowMs { get; private set; } = 1000;
    public Task SleepAsync(int ms, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        NowMs += Math.Max(1, ms);
        return Task.CompletedTask;
    }
    public void Pass(int ms) => NowMs += ms;
}

/// <summary>An app whose window changes by a timetable. Every reading takes the time a real one takes.</summary>
internal sealed class ScriptedApp(ITestClock clock) : IAccessibilityEngine
{
    private readonly List<(long At, Action Change)> _later = [];
    private readonly long _started = clock.NowMs;

    public List<AXNodeSnapshot> Controls { get; private set; } = [];
    public List<OpenDialog> Dialogs { get; } = [];
    /// <summary>Where the password fields are.</summary>
    public List<RectD> Secrets { get; set; } = [];
    public List<AXNodeSnapshot> Below { get; } = [];
    /// <summary>What the app tells of its drop-downs while they are closed, by their keys.</summary>
    public Dictionary<string, List<AXNodeSnapshot>> Options { get; } = [];
    public IReadOnlyList<AXNodeSnapshot> OptionsOf(AXNodeSnapshot dropDown) => Options.GetValueOrDefault(dropDown.Key ?? "") ?? [];
    public string Title { get; set; } = "Window";
    public int Pid { get; set; } = 7;
    public string AppName { get; set; } = "App";
    public RectD? PageFrame { get; set; }
    public string? DocumentFile { get; set; }
    public bool Busy { get; set; }
    public bool? KeyboardTakes { get; set; }
    public RectD? FocusFrame { get; set; }
    public bool TellsOneControl { get; set; } = true;
    public int ReadingMs { get; set; } = 40;
    public int Readings { get; private set; }
    public List<string> Pressed { get; } = [];
    /// <summary>When each control was pressed first, by the clock of the test.</summary>
    public Dictionary<string, long> PressedAt { get; } = [];
    public List<WindowOnScreen> Windows { get; } = [];
    public Func<PointD, DialogFacts?>? DialogUnder { get; set; }
    public List<string> Scrolled { get; } = [];
    public Action<AXNodeSnapshot>? WhenPressed { get; set; }
    /// <summary>The cells of a sheet by their address.</summary>
    public Dictionary<string, AXNodeSnapshot> Cells { get; } = [];
    /// <summary>The sheet goes to a cell by itself, without a click.</summary>
    public bool GoesToCells { get; set; }
    public long WentAt { get; private set; }
    public Action<string>? WhenGoneTo { get; set; }
    public AXNodeSnapshot? FindCell(string address) => Cells.GetValueOrDefault(address);
    /// <summary>What the app tells of the sheet as a whole.</summary>
    public string? Grid { get; set; }
    public bool? CellChosen { get; set; } = false;
    public bool? IsCellChosen() => CellChosen;

    /// <summary>The texts that were typed and are all that their field should hold.</summary>
    public List<string> Kept { get; } = [];
    public void KeepOnlyTyped(AXNodeSnapshot field, string text) => Kept.Add(text);

    /// <summary>Whether a control takes a value when the app is asked to set it.</summary>
    public Func<AXNodeSnapshot, bool>? TakesValues { get; set; }
    /// <summary>Some apps list a control but cannot press it when asked to.</summary>
    public HashSet<string> OnlyByMouse { get; } = [];
    public List<MenuCommand> Menus { get; } = [];
    public Action<MenuCommand>? WhenChosen { get; set; }
    /// <summary>Something for the eye only: raise it and the picture has changed.</summary>
    public int Picture { get; set; }

    public static AXNodeSnapshot Button(string name, int x, int y, int w = 80, int h = 24, bool? enabled = true) => new(0, "Button", name, null, x, y, w, h, IsEnabled: enabled) { Key = $"{name}#{x},{y}" };
    public static AXNodeSnapshot Text(string words, int x, int y) => new(0, "Text", words, null, x, y, words.Length * 7, 16) { Key = $"text@{x},{y}" };
    public static AXNodeSnapshot Field(string name, int x, int y, string? value = null) => new(0, "Edit", name, value, x, y, 200, 24, IsEnabled: true) { Key = $"field {name}" };
    /// <summary>An entry of a list for which one would have to open the list or scroll in it.</summary>
    public static AXNodeSnapshot Unseen(string name, string role = "MenuItem") => new(0, role, name, null, 100, 100, 120, 24, IsEnabled: true) { Key = $"unseen {name}", InPopup = true, IsOutOfView = true };
    public static AXNodeSnapshot Box(string name, int x, int y, bool on = false) => new(0, "CheckBox", name, on ? "on" : "off", x, y, 120, 20, IsEnabled: true) { Key = $"box {name}" };

    /// <summary>Runs a change so many milliseconds after the start of the test, or after now.</summary>
    public void At(int ms, Action change) { lock (_later) _later.Add((_started + ms, change)); }
    public void In(int ms, Action change) { lock (_later) _later.Add((clock.NowMs + ms, change)); }

    public void Set(params AXNodeSnapshot[] nodes) => Controls = [.. nodes];
    public void Add(params AXNodeSnapshot[] nodes) => Controls = [.. Controls, .. nodes];
    public void Remove(string name) => Controls = [.. Controls.Where(c => c.Title != name)];
    public void Change(string name, Func<AXNodeSnapshot, AXNodeSnapshot> how) => Controls = [.. Controls.Select(c => c.Title == name ? how(c) : c)];

    private void CatchUp()
    {
        lock (_later)
        {
            while (_later.Where(l => l.At <= clock.NowMs).OrderBy(l => l.At).FirstOrDefault() is { Change: not null } due)
            {
                _later.Remove(due);
                due.Change();
            }
        }
    }

    public AccessibilitySnapshot CaptureFrontmostSnapshot(int maxElements = 90, int maxDepth = 9, IReadOnlySet<string>? excludedAppNames = null)
    {
        CatchUp();
        Readings++;
        var list = new AccessibilitySnapshot(Pid, AppName, "app", Title, new RectD(0, 0, 1000, 800), [.. Controls.Take(maxElements).Select((c, i) => c with { Id = i + 1 })], [.. Secrets])
        {
            Dialogs = [.. Dialogs],
            PageFrame = PageFrame,
            DocumentFile = DocumentFile,
            Grid = Grid,
            IsIncomplete = Busy
        };
        clock.Pass(ReadingMs);
        return list;
    }

    public ControlNow Refresh(AXNodeSnapshot node)
    {
        if (!TellsOneControl) return ControlNow.Unknown;
        CatchUp();
        clock.Pass(3);
        return Controls.FirstOrDefault(c => c.Key == node.Key) is { } now && (AskedAlone is null ? now : AskedAlone(now)) is { } says ? new ControlNow(true, says) : ControlNow.Gone;
    }

    /// <summary>What a control says that is asked by itself, when that is not what the list says of it.</summary>
    public Func<AXNodeSnapshot, AXNodeSnapshot?>? AskedAlone { get; set; }

    public bool ScrollIntoView(AXNodeSnapshot node)
    {
        Scrolled.Add(node.Title);
        Below.RemoveAll(b => b.Key == node.Key);
        Add(node with { Y = 300 });
        return true;
    }

    public ScreenPrint? Print()
    {
        CatchUp();
        var pixels = new byte[400 * 300 * 4];
        // A square in the corner stands for whatever only the eye can see.
        for (int y = 200; y < 280; y++) for (int x = 300; x < 380; x++) pixels.AsSpan((y * 400 + x) * 4, 3).Fill((byte)(Picture * 60));
        return ScreenPrint.Of(pixels, 400, 300, 1600, new RectD(0, 0, 400, 300));
    }

    public IReadOnlyList<AXNodeSnapshot> FurtherDown(int atMost = 60) => Below;
    public bool? KeyboardTakesText() { CatchUp(); return KeyboardTakes; }
    /// <summary>How long the text in a field is, new lines included. Its value is read without those at the end.</summary>
    public Func<AXNodeSnapshot, int?>? Length { get; set; }
    public int? TextLength(AXNodeSnapshot field) { CatchUp(); return Length?.Invoke(field); }
    public RectD? GetFocusedElementBounds(IReadOnlySet<string>? excludedAppNames = null, bool privacyShieldEnabled = true) { CatchUp(); return FocusFrame; }
    public ToolExecResult Press(AXNodeSnapshot node, bool backgroundOnly = false)
    {
        CatchUp();
        if (GoesToCells && node.Role == "Cell")
        {
            WentAt = Environment.TickCount64;
            WhenGoneTo?.Invoke(node.Title);
            return new ToolExecResult(true, $"Went to cell {node.Title}");
        }
        // A page that drew itself anew no longer knows the control that was found in it before.
        if ((node.IsOutOfView ? Below.Concat(Options.Values.SelectMany(o => o)) : Controls).All(c => c.Key != node.Key)) return new ToolExecResult(false, $"{node.Role} \"{node.Title}\" is gone");
        if (OnlyByMouse.Contains(node.Title)) return new ToolExecResult(false, "cannot be pressed that way");
        Pressed.Add(node.Title);
        PressedAt.TryAdd(node.Title, clock.NowMs);
        WhenPressed?.Invoke(node);
        return new ToolExecResult(true, $"Pressed {node.Role} \"{node.Title}\"");
    }

    /// <summary>The pointer clicks whatever is there by now.</summary>
    public void Click(PointD at)
    {
        CatchUp();
        if (Controls.LastOrDefault(c => c.Frame.Contains(at)) is { } hit) Press(hit);
    }

    public IReadOnlyList<WindowOnScreen> WindowsFromTop() => Windows;
    public DialogFacts? DialogAt(PointD globalPoint) => DialogUnder?.Invoke(globalPoint);

    public ScreenWatch Watch(Func<bool>? interrupted = null, bool withPicture = true, Func<string, DateTime?>? writtenAt = null, Func<IReadOnlyList<RectD>>? ownDrawing = null)
    {
        var watch = new ScreenWatch(this, withPicture ? Print : () => null, () => new HashSet<string>(), interrupted ?? (() => false), clock, writtenAt, ownDrawing);
        watch.Show(CaptureFrontmostSnapshot(ControlList.Most), Below, ControlList.Most);
        return watch;
    }

    public bool HasPermission => true;
    public bool IsSecureInputEnabled() => false;
    public RunningAppInfo GetFrontmostApp() => new(Pid, AppName, "app");
    public string FocusedWindowHint(int pid) => Title;
    public AXNodeSnapshot? CachedNode(int id) => null;
    /// <summary>What the app says is on top at a point.</summary>
    public Func<PointD, HitTestResult?>? OnTop { get; set; }
    public HitTestResult? HitTestElement(PointD globalPoint) => OnTop?.Invoke(globalPoint);
    public string? ReadSelectedTextIfSafe() => null;
    public bool IsFocusedElementTextInput() => KeyboardTakes == true;
    public IReadOnlyList<MenuCommand> MenuCommands(int pid) => pid == Pid ? Menus : [];
    /// <summary>The app fills a menu only when it opens.</summary>
    public bool MenusUntold { get; set; }
    public ToolExecResult InvokeMenuItem(string query, int pid)
    {
        if (MenusUntold) return new(false, "the menus say nothing while they are closed") { MenusUntold = true };
        var (index, problem) = MenuCommand.Find(query, Menus);
        if (problem is not null) return new(false, problem);
        WhenChosen?.Invoke(Menus[index]);
        return new(true, $"Chose '{Menus[index].FullPath}'");
    }
    public PressOutcome BackgroundPress(PointD globalPoint) => PressOutcome.NotPressed;
    public ToolExecResult Press(int id, bool backgroundOnly = false) => new(false, "a control is pressed by itself, not by a number");
    public ToolExecResult SetValue(int id, string value, bool backgroundOnly = false) => new(false, "");
    public ToolExecResult SetValue(AXNodeSnapshot node, string value, bool backgroundOnly = false)
    {
        CatchUp();
        if (TakesValues?.Invoke(node) != true || Controls.All(c => c.Key != node.Key)) return new(false, "does not accept a value");
        Controls = [.. Controls.Select(c => c.Key == node.Key ? c with { Value = value } : c)];
        return new(true, $"Set {node.Role} \"{node.Title}\"");
    }
    public AXNodeSnapshot? FindBestMatch(string query, AccessibilitySnapshot? snapshot = null) => null;
    public AXNodeSnapshot? FindBestTextField(string query, AccessibilitySnapshot? snapshot = null) => null;
    public ToolExecResult ArrangeFrontmostWindow(WindowTileLayout layout) => new(true, "");
    public bool FillFrontmostWindowIfCompact(int pid) => false;
    public void ActivateWindow(IntPtr hwnd, string? processName = null) { }
}
