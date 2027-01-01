using Benson.Core.Accessibility;
using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.Vision;

namespace Benson.Core.Brain;

/// <summary>Time as the waiting code sees it. Tests put a clock in its place that needs no waiting.</summary>
public interface IWaitClock
{
    long NowMs { get; }
    Task SleepAsync(int ms, CancellationToken ct);
}

/// <summary>What a step leads one to expect on screen.</summary>
public enum Expected
{
    /// <summary>Nothing to wait for: a field that got the focus, text that was typed, a copy.</summary>
    Nothing,
    /// <summary>A press or key: something shows, or it did nothing.</summary>
    Change,
    /// <summary>A key that closes or marks something, as Escape and "select all" do: it shows right away, or there was nothing to close.</summary>
    AtOnce,
    /// <summary>An app was opened: its window has to come first, which can take seconds.</summary>
    Window,
    /// <summary>A page was opened.</summary>
    Page
}

/// <summary>What became of a command that was waited for.</summary>
public enum CommandState { Ended, ShowsWindow, GoesOn }

/// <summary>A control that was looked for: found, or why not in words for the model.</summary>
/// <param name="NotThere">Nothing in the list answers to it at all, so it may still be found in the picture.</param>
public sealed record FoundControl(AXNodeSnapshot? Node, string? Problem = null, bool NotThere = false)
{
    /// <summary>What was read from the picture instead, when the app's own list does not have it.</summary>
    public OcrHit? InPicture { get; init; }
    /// <summary>The first cell of these, and all of them are meant.</summary>
    public CellRange? Cells { get; init; }
    /// <summary>It was given up because nothing moved any more, not because its time was over. A slow app may still bring it.</summary>
    public bool MayStillCome { get; init; }
}

/// <summary>What a search in an open list came to.</summary>
/// <param name="Offered">Without the option, the entries there are.</param>
/// <param name="GoesOn">There are more than these, and going through all of them took too long.</param>
/// <param name="HasClosed">The list is not open any more.</param>
public sealed record FoundOption(AXNodeSnapshot? Option, IReadOnlyList<string> Offered, bool GoesOn = false, bool HasClosed = false);

/// <summary>
/// Follows the window in front while Benson works: what the model saw, what is there now, and what came and went in
/// between. All waiting goes through here. It ends on what is seen on screen, and the limits are only for when nothing
/// comes. The numbers were measured on practice tasks; the reasons are in the speed and accuracy review.
/// </summary>
public sealed partial class ScreenWatch(
    IAccessibilityEngine ax,
    Func<ScreenPrint?> takePrint,
    Func<IReadOnlySet<string>> excludedApps,
    Func<bool> interrupted,
    IWaitClock? clock = null,
    Func<string, DateTime?>? writtenAt = null,
    Func<IReadOnlyList<RectD>>? ownDrawing = null)
{
    /// <summary>A named control may take this long to appear.</summary>
    public const int NameMs = 2500;
    /// <summary>A control the model saw may take this long to stop moving, or to turn up again.</summary>
    public const int SpotMs = 1200;
    /// <summary>A press may take this long to show.</summary>
    public const int EffectMs = 1200;
    /// <summary>
    /// The same when the next control is already known and still in its place: digits on a calculator. Long enough for a
    /// menu or dialog to open, because the next step could be meant for that.
    /// </summary>
    public const int KnownNextMs = 300;
    /// <summary>A press that has shown nothing by now is taken to do nothing.</summary>
    public const int NoChangeMs = 650;
    /// <summary>The same for a step that often shows nothing: a command, text that was typed, a list that is at its end.</summary>
    public const int QuietNoChangeMs = 180;
    /// <summary>After the last press of a request. A server that needs a second may still come back with a question.</summary>
    public const int LastAnswerMs = 1500;
    public const int SettleMs = 1800;
    public const int LoadingMs = 2500;
    public const int WindowMs = 8000;
    public const int PageMs = 5000;
    /// <summary>When nothing has come or moved for this long, a control that is not there yet will not come by itself.</summary>
    public const int QuietMs = 500;
    /// <summary>A list may take this long to close and to show what was chosen in it.</summary>
    public const int ChosenMs = 800;
    /// <summary>Going through a long list with the wheel may take this long.</summary>
    private const int ScrollMs = 8000;
    /// <summary>A list that the wheel has not moved by now is at its end.</summary>
    private const int WheelMs = 200;
    /// <summary>How far a click of the wheel is taken to move a list, until it was seen.</summary>
    private const int WheelStep = 100;
    /// <summary>After Enter, a field may take this long to say what the app made of its text.</summary>
    public const int EnteredMs = 300;
    /// <summary>Typed text shows in its field within this time, when the app tells what the field holds.</summary>
    public const int TypedMs = 300;
    /// <summary>A field that took the value it was given shows it within this time.</summary>
    private const int SetMs = 100;
    /// <summary>A field shows within this time what it has made of the keys.</summary>
    private const int MadeMs = 500;
    /// <summary>A field that was pressed has the keyboard within this time. After that it is pressed another way.</summary>
    public const int KeyboardMs = 250;
    /// <summary>The same for a field in a program, where a click does no more than that. On a page it could open a list.</summary>
    public const int BringMs = 120;
    /// <summary>The button that Enter stands for may stay grey this long after something was typed.</summary>
    public const int EnterMs = 1000;
    /// <summary>Two readings this far apart that are the same mean the screen is at rest.</summary>
    private const int StillMs = 80;
    private const int SamePlaceMs = 50;
    /// <summary>A list that is being redrawn may hold everything twice for this long.</summary>
    private const int RedrawMs = 120;
    private const int PollMs = 20;
    /// <summary>A place that moves again after this long, with nothing done in between, moves by itself.</summary>
    private const int OwnMovementMs = 500;
    /// <summary>Once it has stood still for this long it no longer does.</summary>
    private const int OwnMovementLastsMs = 6000;
    /// <summary>What changes this soon after a step may still be its work.</summary>
    private const int LateMs = 4000;
    private const int RestOfAnswerMs = 800;
    private const int PictureAfterMs = 300;
    private const int NewBoxMs = 300;
    private const int OpenBoxMs = 500;
    private const int CommandPollMs = 100;
    private const int PictureAgainMs = 500;
    /// <summary>Below this many controls the list says too little about the window to go by it alone.</summary>
    private const int ThinList = 8;
    private const int MostWindows = 4;

    private readonly IWaitClock _clock = clock ?? RealTime;
    internal static IWaitClock RealTime { get; } = new RealClock();
    internal IWaitClock Clock => _clock;
    private readonly List<(AXNodeSnapshot Spot, int Times)> _ownSpots = [];
    private readonly Dictionary<RectD, (long First, long Last, int Times)> _busyTiles = [];
    private readonly List<(string Name, AXNodeSnapshot Node)> _came = [];
    private readonly HashSet<string> _pressedSwitches = new(StringComparer.Ordinal);
    private readonly List<AXNodeSnapshot> _used = [];
    private readonly HashSet<RectD> _playing = [];
    private readonly Dictionary<RectD, (long Last, int Times)> _ownTiles = [];

    private AccessibilitySnapshot _seen = Empty, _now = Empty, _before = Empty;
    private IReadOnlyList<AXNodeSnapshot> _furtherDown = [];
    private int _maxElements = ControlList.Most;
    private long _nowAt, _inputAt;
    private Expected _expected;
    private AXNodeSnapshot? _pressed, _field;
    /// <summary>What has been there in every reading since the last step.</summary>
    private HashSet<(string Role, string Title)> _stayed = [];
    private (string Name, string? Role, string? Near)? _awaited, _cameBack;
    private List<RectD> _quietAreas = [];
    private ScreenPrint? _lastPrint;
    private long _movedAt = long.MinValue, _listAt = long.MinValue, _changedAt = long.MinValue / 2;
    private bool _movedSinceInput, _mayHaveOpened, _mayStillOpen, _hasActed;
    /// <summary>The screen before the first of the menus that opened one after another.</summary>
    private AccessibilitySnapshot? _underMenus;
    private (AccessibilitySnapshot Seen, IReadOnlyList<AXNodeSnapshot> FurtherDown, (string, AXNodeSnapshot)[] Came, DateTime? FileAt, DateTime ShownAt)? _earlier;
    private readonly Func<string, DateTime?> _writtenAt = writtenAt ?? WrittenAt;
    private DateTime? _fileAt;
    private DateTime _shownAt = DateTime.MaxValue;
    private ScreenPrint? _printBeforeTyping;
    private AccessibilitySnapshot _listBeforeTyping = new(0, "", "", "", RectD.Empty, [], []);
    /// <summary>The windows that were in front before this one, the last one last.</summary>
    private readonly List<AccessibilitySnapshot> _windows = [];

    private static readonly AccessibilitySnapshot Empty = new(0, "", "", "", null, [], []);

    /// <summary>The list that went to the model with its last request.</summary>
    public AccessibilitySnapshot Seen => _seen;
    /// <summary>The newest reading.</summary>
    public AccessibilitySnapshot Now => _now;
    public IReadOnlyList<AXNodeSnapshot> FurtherDown => _furtherDown;
    /// <summary>Milliseconds since the newest reading was taken.</summary>
    public long Age => _clock.NowMs - _nowAt;
    /// <summary>Whether the last step showed on screen. Null when that is not known, because nothing was waited for.</summary>
    public bool? Answered { get; private set; }
    /// <summary>A step was meant for something that the step before it did not bring, such as a question that the app did not ask.</summary>
    public bool WaitedForNothing { get; private set; }

    // ---------------- looks ----------------

    /// <summary>The model gets this list next. Everything from here on is told as a change to it.</summary>
    /// <param name="ageMs">How long ago it was read: a request that began while the user was still speaking.</param>
    public void Show(AccessibilitySnapshot shown, IReadOnlyList<AXNodeSnapshot> furtherDown, int maxElements, long ageMs = 0)
    {
        NoteMenus();
        _earlier = (_seen, _furtherDown, [.. _came], _fileAt, _shownAt);
        RememberWindow(_now, shown);
        NoteWhatOpened(shown);
        // Steps of a reply that was never used have saved nothing.
        (_fileAt, _shownAt) = (shown.DocumentFile is { } file ? _writtenAt(file) : null, DateTime.UtcNow);
        _seen = _now = _before = shown;
        _stayed = [.. shown.Nodes.Select(ScreenChange.NameOf)];
        _furtherDown = furtherDown;
        _maxElements = maxElements;
        _nowAt = _clock.NowMs - ageMs;
        _expected = Expected.Nothing;
        _pressed = _field = _filled = null;
        _filledBox = null;
        Answered = null;
        _hasActed = WaitedForNothing = false;
        _came.Clear();
        _pressedSwitches.Clear();
        _used.Clear();
        _met.Clear();
        _wroteInNew = _asksInDialog = false;
        _askedFor.Clear();
        _playing.Clear();
        _lastPrint = null;
        if (_earlier is { } last && !ScreenChange.IsSameWindow(last.Seen, shown))
        {
            _ownTiles.Clear();
            _ownSpots.Clear();
        }
    }

    /// <summary>
    /// The model never answered to the list it was last shown, because the screen changed first. What happened is told
    /// as a change to the list before it.
    /// </summary>
    public void TakeBack()
    {
        if (_earlier is not { } earlier) return;
        (_seen, _furtherDown, _fileAt, _shownAt) = (earlier.Seen, earlier.FurtherDown, earlier.FileAt, earlier.ShownAt);
        _came.InsertRange(0, earlier.Came);
        _earlier = null;
    }

    /// <summary>What the steps since the last look did, compared with the list that is about to be shown.</summary>
    public string Receipt(AccessibilitySnapshot fresh)
    {
        Note(_now, fresh);
        var change = ScreenChange.Between(_seen, fresh, MovesByItself);
        var there = fresh.Nodes.Select(ScreenReceipt.NameFor).ToHashSet(StringComparer.Ordinal);
        return ScreenReceipt.Write(change, [.. _came.Where(c => !there.Contains(c.Name) && !MovesByItself(c.Node)).Select(c => c.Name).TakeLast(3)], (_seen.WindowTitle, fresh.WindowTitle));
    }

    // ---------------- the pointer ----------------

    /// <summary>
    /// The last step brought up controls beside what was there, as a menu does. Some of them are only there while the pointer
    /// is over them. A page or a window that took the place of another does not need it. A menu that took the place of the menu
    /// before it does, and what an unfinished reading leaves out may still be there.
    /// </summary>
    public bool BroughtMore
    {
        get
        {
            if (!ScreenChange.IsSameWindow(_before, _now) || ScreenChange.Between(_before, _now, MovesByItself).Appeared.Count == 0) return false;
            var old = IsPressedInMenu ? _before : _underMenus ?? _before;
            return _now.IsIncomplete || ScreenChange.Between(old, _now, MovesByItself).Gone.Count < ScreenChange.ManyGone;
        }
    }

    /// <summary>What was pressed had come with the menu. What takes the menu's place then is no other menu, but what was chosen in it.</summary>
    private bool IsPressedInMenu => _pressed is { } pressed && _underMenus is { } under && !under.Nodes.Any(n => n.Role == pressed.Role && n.Title == pressed.Title);

    /// <summary>To be called before the screen "before" moves on to the next step or look.</summary>
    private void NoteMenus()
    {
        if (_hasActed) _underMenus = BroughtMore ? _underMenus ?? _before : null;
    }

    // ---------------- the document's file ----------------

    private static DateTime? WrittenAt(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    private string? DocumentFile => _now.DocumentFile ?? _seen.DocumentFile;

    /// <summary>The name of the document in front, when it is known where its file is.</summary>
    public string? Document => DocumentFile is { } path && _writtenAt(path) is not null ? Path.GetFileName(path) : null;

    /// <summary>
    /// The document's file was written since the model looked. No app shows that reliably, and a model that cannot see it
    /// saves again and again, or waits for a question that the app did not ask.
    /// </summary>
    public bool IsSaved => DocumentFile is { } path && _writtenAt(path) is { } at && (path == _seen.DocumentFile && _fileAt is not null ? at != _fileAt : at >= _shownAt);

    public ScreenChange ChangeSinceLook() => ScreenChange.Between(_seen, _now, MovesByItself);

    private AccessibilitySnapshot Read()
    {
        _listAt = _nowAt = _clock.NowMs;
        var last = _now;
        _now = ax.Reread(last, _maxElements, excludedApps());
        if (HashOf(_now) != HashOf(last)) _changedAt = _nowAt;
        NoteWhatStayed();
        RememberWindow(last, _now);
        Note(last, _now);
        return _now;
    }

    /// <summary>Another window is in front now. The one before may come back when that one closes.</summary>
    private void RememberWindow(AccessibilitySnapshot left, AccessibilitySnapshot now)
    {
        if (left.Pid <= 0 || left.IsPrivacyBlocked || left.IsIncomplete || ScreenChange.IsSameWindow(left, now)) return;
        _windows.RemoveAll(w => ScreenChange.IsSameWindow(w, left));
        _windows.Add(left);
        if (_windows.Count > MostWindows) _windows.RemoveAt(0);
    }

    /// <summary>
    /// Remembers messages that were not there at the last look, so that the model hears of one that has gone again: "Not
    /// found", said by a window that the next step closed. A message is a text that comes into a window or dialog that is
    /// open already, and nearly alone. What comes with many others is a page, a window or a side bar that was passed through.
    /// </summary>
    private void Note(AccessibilitySnapshot before, AccessibilitySnapshot now)
    {
        if (now.IsPrivacyBlocked || _came.Count > 60 || !ScreenChange.IsSameWindow(before, now)) return;
        var known = _seen.Nodes.Concat(before.Nodes).Select(ScreenReceipt.NameFor).Concat(_came.Select(c => c.Name)).ToHashSet(StringComparer.Ordinal);
        var came = now.Nodes.Select(n => (Name: ScreenReceipt.NameFor(n), Node: n)).Where(c => c.Name.Any(char.IsLetterOrDigit) && known.Add(c.Name)).ToList();
        if (came.Count > MostWithAMessage) return;
        _came.AddRange(came.Where(c => !ScreenChange.IsControl(c.Node) && (!c.Node.InPopup || now.Dialogs.LastOrDefault(d => d.Frame.Contains(c.Node.Center)) is { } around && before.Dialogs.Contains(around))));
    }

    private const int MostWithAMessage = 4;

    // ---------------- what moves by itself ----------------

    private static IEnumerable<string> PlacesOf(AXNodeSnapshot n)
    {
        if (n.Key is not null) yield return n.Key;
        yield return $"{n.Role}@{n.X / 4},{n.Y / 4}";
    }

    /// <summary>The same line, and one mostly over the other: a text that counts gets wider and narrower, and moves with that.</summary>
    internal static bool SameSpot(AXNodeSnapshot a, AXNodeSnapshot b) =>
        (a.Key is not null && a.Key == b.Key) ||
        (a.Role == b.Role && Math.Abs(a.Y - b.Y) <= 4 && Math.Abs(a.H - b.H) <= 4 && Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X) >= 0.5 * Math.Min(a.W, b.W));

    private bool MovesByItself(AXNodeSnapshot n) => _ownSpots.Exists(s => s.Times >= 2 && SameSpot(s.Spot, n));

    /// <summary>Something else stands in the same place although nothing was done: a clock, a counter, a changing advert.</summary>
    private void NoteOwnMovement(AccessibilitySnapshot before, AccessibilitySnapshot now)
    {
        static (string, string, string?) Says(AXNodeSnapshot n) => (n.Role, n.Title, n.Value);
        var said = before.Nodes.Select(Says).ToHashSet();
        var says = now.Nodes.Select(Says).ToHashSet();
        var went = before.Nodes.Where(n => !says.Contains(Says(n))).ToList();
        foreach (var n in now.Nodes.Where(n => !said.Contains(Says(n)) && went.Exists(w => SameSpot(w, n))))
        {
            int i = _ownSpots.FindIndex(s => SameSpot(s.Spot, n));
            if (i < 0) _ownSpots.Add((n, 1));
            else _ownSpots[i] = (n, _ownSpots[i].Times + 1);
        }
    }

    // ---------------- one glance ----------------

    /// <summary>
    /// Looks at the pixels, which costs little, and reads the list when they moved or when it is time to. Returns whether
    /// the list was read.
    /// </summary>
    private bool Glance(int listEveryMs, int listWhenMovingMs)
    {
        long now = _clock.NowMs;
        bool movedNow = false, canSee = false;
        if (takePrint() is { } print)
        {
            canSee = true;
            if (_lastPrint is { } last)
            {
                var own = ownDrawing?.Invoke() ?? [];
                foreach (var tile in print.MovedSince(last))
                {
                    if (own.Any(o => o.Intersects(tile))) continue;
                    if (IsOwnMovement(tile))
                    {
                        _ownTiles[tile] = (now, 2);
                        continue;
                    }
                    var busy = _busyTiles.GetValueOrDefault(tile, (First: now, Last: now, Times: 0));
                    if (now - busy.Last > 700) busy = (now, now, 0);
                    _busyTiles[tile] = busy = (busy.First, now, busy.Times + 1);
                    // A place that keeps moving for this long plays something. Waiting for it to stop would take forever.
                    if (busy.Times >= 6 && busy.Last - busy.First >= 400) continue;
                    if (!_quietAreas.Any(q => q.Intersects(tile))) movedNow = true;
                }
            }
            _lastPrint = print;
        }
        if (movedNow)
        {
            _movedAt = now;
            _movedSinceInput = true;
        }
        long age = _listAt == long.MinValue ? long.MaxValue : now - _listAt;
        if (age < (canSee ? movedNow ? listWhenMovingMs : listEveryMs : listWhenMovingMs)) return false;
        Read();
        return true;
    }

    private bool IsOwnMovement(RectD tile) => _ownTiles.TryGetValue(tile, out var own) && own.Times >= 2 && _clock.NowMs - own.Last < OwnMovementLastsMs;

    /// <summary>
    /// Nothing is being done while the model thinks, so a place that moves again and again then moves by itself: a video,
    /// an advert that changes every second. Later on it says nothing about a step.
    /// </summary>
    private void NoteOwnTiles()
    {
        foreach (var (tile, busy) in _busyTiles)
        {
            var own = _ownTiles.GetValueOrDefault(tile, (Last: long.MinValue / 2, Times: 0));
            if (busy.Last - own.Last >= OwnMovementLastsMs) own.Times = 0;
            if (busy.Last - own.Last >= OwnMovementMs) _ownTiles[tile] = (busy.Last, own.Times + 1);
        }
    }

    private bool IsStillLoading => _now.IsIncomplete || _now.IsPageLoading || (!BroughtSomething && ScreenChange.IsStillLoading(_seen, _now, MovesByItself));

    private long SinceInput => _clock.NowMs - _inputAt;
    private bool PixelsAtRest(int ms) => _movedAt == long.MinValue || _clock.NowMs - _movedAt >= ms;

    /// <summary>A place keeps moving that stood still before the last step: something turns there while the app works.</summary>
    private bool IsAtWork => _busyTiles.Any(t => t.Value.Times >= 6 && _clock.NowMs - t.Value.Last < 300 && !_playing.Contains(t.Key));

    /// <summary>
    /// The button that was pressed is still there and cannot be pressed any more, and nothing has come: the app is working
    /// on it, however long that takes.
    /// </summary>
    public bool IsWorkingOnIt =>
        _pressed is { IsEnabled: not false } pressed && _now.Nodes.FirstOrDefault(n => SameControl(n, pressed)) is { IsEnabled: false } && !BroughtSomething;

    /// <summary>
    /// The last step brought controls or words: they were not there before it, or they were gone in between, as in a list
    /// that is loaded again.
    /// </summary>
    public bool BroughtSomething => _now.Nodes.Any(n =>
        n.Title.Trim().Length > 0 && !_stayed.Contains(ScreenChange.NameOf(n)) && !MovesByItself(n) && !(IsAroundPage(n) && _before.Nodes.Any(b => b.Role == n.Role && SameSpot(b, n))));

    /// <summary>The last step opened a dialog, a list or a bubble over the window.</summary>
    public bool OpenedSomething => _now.Dialogs.Any(d => !_before.Dialogs.Contains(d)) || _now.Nodes.Any(n => n.InPopup && ScreenChange.IsControl(n) && IsNew(n));

    /// <summary>Since the last step things only went away. What the step brings is still to come.</summary>
    private bool OnlyClosed =>
        ScreenChange.OnlyCameBack(_before, _now, _windows, MovesByItself) ||
        (!BroughtSomething && (OnlyAroundPage || ScreenChange.OnlyClosed(_before, _now, n => MovesByItself(n) || IsAroundPage(n), n => SameControl(n, _pressed))));

    /// <summary>
    /// The page was used, and all that is different is around it: a tab that shows that it is loading, a bubble that closed.
    /// The page has not answered yet.
    /// </summary>
    private bool OnlyAroundPage =>
        _before.PageFrame is not null && !ScreenChange.Between(_before, _now, MovesByItself).IsEmpty && ScreenChange.Between(_before, _now, n => MovesByItself(n) || IsAroundPage(n)).IsEmpty;

    private bool IsAroundPage(AXNodeSnapshot n) =>
        (_now.PageFrame ?? _before.PageFrame) is { } page && !page.Contains(n.Center) && _pressed is { } pressed && page.Contains(pressed.Center);

    private void NoteWhatStayed()
    {
        if (!_now.IsIncomplete) _stayed.IntersectWith(_now.Nodes.Select(ScreenChange.NameOf));
    }

    /// <summary>The last step has shown what it does, or has had the time to, and the list has been the same for a moment.</summary>
    private bool IsSettled =>
        _clock.NowMs - _changedAt >= StillMs && (SinceInput >= NoChangeMs || (HashOf(_now) != HashOf(_before) && !OnlyClosed));

    /// <summary>
    /// The app has done what the last step asked for, and has been still since. Nothing more comes of it, so waiting
    /// longer for a control that is not there is of no use.
    /// </summary>
    private bool IsQuiet =>
        _clock.NowMs - Math.Max(Math.Max(_changedAt, _movedAt), _inputAt) >= QuietMs && !IsAtWork && !_now.IsIncomplete && !ScreenChange.IsStillLoading(_before, _now, MovesByItself);

    // ---------------- input ----------------

    /// <summary>Reads again when the newest reading is old, so that later changes are not taken for the work of the next step.</summary>
    public void EnsureFresh(int maxAgeMs)
    {
        if (Age > maxAgeMs) Read();
    }

    /// <summary>To be called right before a step touches the app, so that what it does can be told from what was there.</summary>
    /// <param name="at">Where the pointer goes. The control lights up there, which is not yet an answer from the app.</param>
    public void BeforeInput(Expected expected, AXNodeSnapshot? pressed = null, PointD? at = null, PointD? pointerNow = null)
    {
        NoteWhatOpened(_now);
        if (_asksInDialog) _askedFor.UnionWith(NewDialogs.Where(d => !_before.Dialogs.Contains(d)).Select(d => d.Name));
        _asksInDialog = false;
        NoteMenus();
        _before = _now;
        _stayed = [.. _now.Nodes.Select(ScreenChange.NameOf)];
        _met.UnionWith(_now.Nodes.Where(TargetResolver.HoldsAChoice).Select(ScreenChange.NameOf));
        _expected = expected;
        _mayHaveOpened = expected == Expected.Change;
        _hasActed = true;
        _pressed = pressed;
        if (pressed is not null) WasUsed(pressed);
        else if (at is null) NoteKeys();
        _awaited = _cameBack = null;
        _writing = null;
        (_filled, _filledBox) = (null, null);
        Answered = null;
        _quietAreas = [];
        if (pressed is not null) _quietAreas.Add(pressed.Frame.InsetBy(-8, -8));
        // The field that loses the keyboard loses its cursor and its colour with it.
        foreach (var field in _now.Nodes.Where(n => n.IsFocused).Append(_field))
            if (field is { H: <= TargetResolver.OneLineHeight }) _quietAreas.Add(field.Frame.InsetBy(-8, -8));
        foreach (var p in new[] { at, pointerNow })
            if (p is { } spot) _quietAreas.Add(new RectD(spot.X - 24, spot.Y - 24, 48, 48));
        _lastPrint = takePrint();
        _movedAt = _listAt = long.MinValue;
        _movedSinceInput = false;
        // What was moving already before this step is a video or an advert, and says nothing about the step.
        _playing.UnionWith(_busyTiles.Where(t => t.Value.Times >= 6 && _clock.NowMs - t.Value.Last < 1500).Select(t => t.Key));
        _busyTiles.Clear();
        _inputAt = _clock.NowMs;
    }

    private (AXNodeSnapshot Field, int Length)? _writing;
    private long? _longerSince;

    /// <summary>To be called right before Enter, in a field that a step has just written in.</summary>
    public void BeforeEnter(AXNodeSnapshot field)
    {
        _writing = ax.TextLength(field) is { } length ? (field, length) : null;
        _longerSince = null;
    }

    /// <summary>
    /// Enter began a new line in that field, as in a letter. It has sent nothing, and nothing more comes of it. Seen twice
    /// only, because a page may add the line and send the text a moment later.
    /// </summary>
    private bool BeganNewLine()
    {
        if (_writing is not { } w) return false;
        if (ax.TextLength(w.Field) is not { } now || now <= w.Length)
        {
            _longerSince = null;
            return false;
        }
        _longerSince ??= _clock.NowMs;
        return _clock.NowMs - _longerSince >= PollMs * 2;
    }

    /// <summary>The control that a list or menu was opened from, and what is in it.</summary>
    private (AXNodeSnapshot By, List<AXNodeSnapshot> Entries)? _opened;

    private void NoteWhatOpened(AccessibilitySnapshot now)
    {
        if (_pressed is { } by && now.Nodes.Where(n => n.InPopup && ScreenChange.IsControl(n) && !SameControl(n, by) && IsNew(n)).ToList() is { Count: > 0 } entries) _opened = (by, entries);
    }

    /// <summary>What can be chosen from this control's list when it is open already. Another press would close it, or hit what lies over the control.</summary>
    public bool IsListOpen(AXNodeSnapshot control) => OpenEntries(control).Count > 0;

    private List<AXNodeSnapshot> OpenEntries(AXNodeSnapshot? control) =>
        _opened is { } o && SameControl(o.By, control) ? _now.Nodes.Where(n => n.InPopup && o.Entries.Exists(e => SameControl(e, n))).ToList() : [];

    /// <summary>The step is done, and waiting for what it does counts from here.</summary>
    /// <param name="instead">What it turned out to be: a tab or an app that was open already is there at once.</param>
    public void AfterInput(Expected? instead = null)
    {
        _inputAt = _clock.NowMs;
        if (instead is { } other) _expected = other;
    }

    /// <summary>
    /// The step that was just done has a name that says that a dialog asks for more, as "Character…" does. What the same
    /// reply gives a point for after that is in this dialog, and not behind it.
    /// </summary>
    public void AsksInDialog() => _asksInDialog = true;

    private bool _asksInDialog;
    private readonly HashSet<string> _askedFor = [];

    private IEnumerable<OpenDialog> NewDialogs => _now.Dialogs.Where(d => !_seen.Dialogs.Any(s => s.Name == d.Name && s.Frame == d.Frame));

    private bool IsInDialogAskedFor(PointD at) => NewDialogs.Any(d => d.Frame.Contains(at) && (_asksInDialog || _askedFor.Contains(d.Name)));

    /// <summary>The point lies in a dialog that a step of this reply has asked for. It comes a moment after the menu has closed, and has to be at rest.</summary>
    public async Task<bool> IsForDialogAskedForAsync(PointD at, CancellationToken ct)
    {
        while (_asksInDialog && !OpenedSomething && !OtherWindow() && SinceInput < EffectMs && !interrupted())
        {
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
            Glance(listEveryMs: StillMs, listWhenMovingMs: 60);
        }
        if (IsInDialogAskedFor(at)) await RestAsync((int)SinceInput + 600, 0, ct).ConfigureAwait(false);
        return IsInDialogAskedFor(at);
    }

    /// <summary>
    /// Waits until the last press shows, so that the next step meets the screen it leads to. Ends at once when there is
    /// nothing to wait for.
    /// </summary>
    /// <param name="next">The control the next step is for, when the model has seen it.</param>
    /// <param name="typesNext">
    /// The next step writes or presses keys. After a click on no control, as in the middle of an editor, the cursor is all
    /// that moves then, which shows nothing to wait for: it is enough that the keyboard is in something that takes text.
    /// The same goes for a number field, unless the press met one of its arrows.
    /// </param>
    public async Task EffectAsync(AXNodeSnapshot? next, CancellationToken ct, bool typesNext = false)
    {
        var expected = _expected;
        _expected = Expected.Nothing;
        IsAtCursor = false;
        bool isNumber = TargetResolver.IsNumberField(_pressed?.Role);
        bool putsCursor = typesNext && expected == Expected.Change && (_pressed is null || isNumber || !ScreenChange.IsControl(_pressed));
        if (expected == Expected.Nothing) return;
        int limit = expected switch
        {
            Expected.Window => WindowMs,
            Expected.Page => PageMs,
            Expected.AtOnce => KnownNextMs,
            _ => next is not null && _pressed is not null && !SameControl(next, _pressed) ? KnownNextMs : EffectMs
        };
        // What has begun to move by then is a dialog on its way out.
        while (SinceInput < (expected == Expected.AtOnce && _movedSinceInput ? EffectMs : limit) && !interrupted())
        {
            ct.ThrowIfCancellationRequested();
            Glance(listEveryMs: 120, listWhenMovingMs: 40);
            bool shows = Shows(expected) || BeganNewLine();
            if (putsCursor && (shows || SinceInput >= KnownNextMs) && HashOf(_now) == HashOf(_before) && (ax.KeyboardTakesText() ?? isNumber)) IsAtCursor = true;
            if (shows) Answered = true;
            if (shows || IsAtCursor) return;
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
        }
        if (SinceInput >= EffectMs) Answered = false;
    }

    private bool Shows(Expected expected)
    {
        if (_now.IsPrivacyBlocked) return true;
        if (_now.IsIncomplete) return false;
        switch (expected)
        {
            case Expected.Window:
                // A start picture or an empty window comes first. It is the app's own once it has something to press, or has stood still for a while.
                return OtherWindow() && (_now.Nodes.Any(ScreenChange.IsControl) || (SinceInput > 1000 && PixelsAtRest(800)));
            case Expected.Page:
                if (!OtherWindow() && HashOf(_now) == HashOf(_before)) return false;
                return _now.PageFrame is null ? PixelsAtRest(300) : !ScreenChange.IsStillLoading(_before, _now, MovesByItself);
            default:
                if (HashOf(_now) != HashOf(_before)) return true;
                // The pressed button taking the focus is no answer yet. The focus going anywhere else is.
                if (Focused(_now) is { } focus && !SameControl(focus, Focused(_before)) && !SameControl(focus, _pressed)) return true;
                return _movedSinceInput && PixelsAtRest(120);
        }
    }

    private bool OtherWindow() =>
        !ScreenChange.IsSameWindow(_now, _before) || (_now.WindowFrame is { } a && _before.WindowFrame is { } b && a != b);

    private static AXNodeSnapshot? Focused(AccessibilitySnapshot s) => s.Nodes.FirstOrDefault(n => n.IsFocused);

    // ---------------- before the next look ----------------

    /// <summary>A command has ended, and a window may still come of it. Until the next look that is waited for.</summary>
    public void MayStillOpen() => _mayStillOpen = true;

    /// <summary>
    /// Waits until the screen has answered the last step and is at rest, so that the next picture shows the result and
    /// not the way there.
    /// </summary>
    /// <param name="isEnd">Nothing comes after this. An answer that is late may be a question, and is worth waiting for.</param>
    /// <param name="saves">A step was to save the document. Its file says when that is done.</param>
    public async Task SettleAsync(CancellationToken ct, int limit = SettleMs, bool isEnd = false, bool saves = false)
    {
        if (_expected is Expected.Window or Expected.Page)
        {
            await EffectAsync(null, ct).ConfigureAwait(false);
            _inputAt = _clock.NowMs;
        }
        _expected = Expected.Nothing;
        saves &= Document is not null;
        bool isLastPress = isEnd && _mayHaveOpened;
        await RestAsync(limit, saves || isLastPress ? LastAnswerMs : _mayHaveOpened || _mayStillOpen ? NoChangeMs : QuietNoChangeMs, ct, saves, onlyByList: isLastPress).ConfigureAwait(false);

        _mayStillOpen = false;

        // Controls went away and nothing has come: a page that is being replaced. Or nothing has come yet and something has
        // begun to turn: the server has not answered. What comes next is what the model needs.
        long until = _clock.NowMs + LoadingMs;
        bool loading = false;
        while (_clock.NowMs < until && !interrupted() && (IsWorkingOnIt || IsStillLoading || (IsAtWork && (HashOf(_now) == HashOf(_before) || OnlyClosed))))
        {
            loading = true;
            await _clock.SleepAsync(50, ct).ConfigureAwait(false);
            Glance(listEveryMs: 0, listWhenMovingMs: 0);
        }
        if (loading)
        {
            _inputAt = _clock.NowMs;
            await RestAsync(600, 0, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Waits until something changes on screen, at most this long, for whoever looks again after each change. Whether something did.</summary>
    public async Task<bool> ChangesWithinAsync(int atMostMs, CancellationToken ct)
    {
        ulong before = HashOf(_now);
        long until = _clock.NowMs + atMostMs, movedBefore = _movedAt;
        while (_clock.NowMs < until && !interrupted())
        {
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
            Glance(listEveryMs: 120, listWhenMovingMs: 40);
            // An app that lists next to nothing only shows in the picture that it goes on.
            if (HashOf(_now) != before || (IsThin(_now) && _movedAt != movedBefore)) return true;
        }
        return false;
    }

    /// <summary>
    /// For what takes longer than a step: waits until something has come since the last step and is at rest. False when
    /// nothing did in that time.
    /// </summary>
    public async Task<bool> AwaitSomethingAsync(int atMostMs, CancellationToken ct)
    {
        Answered = null;
        await RestAsync(SettleMs, atMostMs, ct).ConfigureAwait(false);
        return Answered != false;
    }

    /// <summary>
    /// For a command: waits until it has ended. A program that shows a window ends only when somebody closes it, so its
    /// window, once it is there and at rest, will do as well.
    /// </summary>
    public async Task<CommandState> AwaitEndAsync(Task end, int atMostMs, CancellationToken ct)
    {
        var before = _now;
        for (long start = _clock.NowMs; !end.IsCompleted && _clock.NowMs - start < atMostMs && !interrupted();)
        {
            await Task.WhenAny(end, _clock.SleepAsync(CommandPollMs, ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (end.IsCompleted) break;
            Glance(listEveryMs: 400, listWhenMovingMs: 200);
            if (_now.Pid > 0 && _now.Pid != before.Pid && !_now.IsIncomplete && !_now.IsPageLoading && _clock.NowMs - _changedAt >= QuietMs) return CommandState.ShowsWindow;
        }
        return end.IsCompleted ? CommandState.Ended : CommandState.GoesOn;
    }

    /// <summary>The button of the front window that Enter stands for. A page has its own forms, and more than one of them.</summary>
    private AXNodeSnapshot? EnterPresses => _now.PageFrame is null && _now.Nodes.Where(n => n.IsDefault && n.Behind is null).Take(2).ToList() is [var only] ? only : null;

    /// <summary>
    /// A file dialog keeps "Open" grey until it has looked up the name that was typed, and an Enter before that does
    /// nothing. Waits until the button that Enter stands for can be pressed.
    /// </summary>
    public async Task EnterCountsAsync(CancellationToken ct)
    {
        if (EnterPresses is not { } button) return;
        long start = _clock.NowMs;
        while (ax.Refresh(button) is { Known: true, Node.IsEnabled: false } && _clock.NowMs - start < EnterMs && !interrupted())
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// After OK or Enter in a dialog, keys still go to that dialog while it is on its way out. Waits until it is gone and
    /// the window behind it is there, or until it plainly stays.
    /// </summary>
    public async Task LeaveDialogAsync(CancellationToken ct)
    {
        if (_before.Dialogs.Count == 0 || IsKeyboardOutside(_before.Dialogs)) return;
        while (SinceInput < EffectMs && _now.Dialogs.Count >= _before.Dialogs.Count && !interrupted())
        {
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
            Read();
        }
        await SettleAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Before the fresh eyes look, when the user has already heard "done". An app may answer in two parts: the tick at
    /// once, and the row that then leaves the list a moment later. With the picture from in between, they call that a gap.
    /// </summary>
    public async Task AwaitRestOfAnswerAsync(CancellationToken ct)
    {
        if (RestOfAnswerMs - SinceInput is > 0 and var left) await _clock.SleepAsync((int)left, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Two readings in a row that are the same, after something has come or once nothing has for <paramref name="noChange"/>.
    /// A menu that closes is not enough: the dialog it opens comes a moment later.
    /// </summary>
    /// <param name="onlyByList">
    /// A button that looks pressed, or a ring that turns, is no answer to the last press yet. Not for apps that list so
    /// little that the picture is all there is.
    /// </param>
    private async Task RestAsync(int limit, int noChange, CancellationToken ct, bool untilSaved = false, bool onlyByList = false)
    {
        ulong? held = null;
        long heldAt = 0;
        bool hasCome = false;
        while (!interrupted())
        {
            ct.ThrowIfCancellationRequested();
            if (Glance(listEveryMs: StillMs, listWhenMovingMs: 60) && !_now.IsIncomplete)
            {
                ulong hash = HashOf(_now);
                bool changed = _movedSinceInput || hash != HashOf(_before);
                if (changed) Answered = true;
                if (onlyByList && !IsThin(_now)) changed = hash != HashOf(_before);
                hasCome = changed && !OnlyClosed && (!untilSaved || BroughtSomething) || (untilSaved && IsSaved);
                if (held == hash && _listAt - heldAt >= StillMs && PixelsAtRest(StillMs) && (SinceInput >= noChange || hasCome))
                {
                    if (noChange > 0) Answered ??= false;
                    return;
                }
                if (held != hash) (held, heldAt) = (hash, _listAt);
            }
            if (SinceInput >= (hasCome ? limit : Math.Max(limit, noChange)))
            {
                if (noChange > 0 && !_now.IsIncomplete) Answered ??= false;
                return;
            }
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
        }
    }

    // ---------------- finding what a step means ----------------

    /// <summary>
    /// The control called <paramref name="name"/>, once it is there, can be used and stands still. Nothing else is ever
    /// chosen in its place: when it does not come, or several answer to it, the model is told what there is.
    /// </summary>
    /// <param name="orLonger">A name that begins with these words will do: the model has just seen this screen, or the user said it.</param>
    /// <param name="inPicture">Looks for the words in the picture, for controls the app does not list.</param>
    public async Task<FoundControl> FindAsync(
        string name, string? role, string? near, bool orLonger, int limit,
        Func<CancellationToken, Task<OcrHit?>>? inPicture, CancellationToken ct)
    {
        long start = _clock.NowMs;
        // What the eye sees comes before the app's list of it: a list read in that moment can still be the old page.
        if (_movedSinceInput && _nowAt - _movedAt < SamePlaceMs)
        {
            if (_clock.NowMs - _movedAt is var since and < SamePlaceMs) await _clock.SleepAsync(SamePlaceMs - (int)since, ct).ConfigureAwait(false);
            Read();
        }
        // In a sheet "C2" is the cell, also while the box with the address of the chosen cell says the same. A size of
        // paper in a list that lies over the sheet can be called "A4".
        if (!_now.Nodes.Any(n => n.InPopup) && InSheet(name, CellRange.Parse(name)) is { } called) return called;

        AXNodeSnapshot? moving = null, otherwise = null;
        string? problem = null, choice = null;
        long choiceAt = 0;
        bool scrolled = false, last = false;
        Task<OcrHit?>? picture = null;
        // After a press the word is meant for what that opened. The same word may stand elsewhere in the picture, and
        // reading the picture can be faster than the app's list.
        long pictureAt = start + (orLonger && !(_hasActed && _mayHaveOpened) ? 0 : PictureAfterMs), pictureFrom = long.MinValue;
        bool isNew = Age <= SamePlaceMs;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var match = MeantBy(name, role, near, orLonger);
            if (InOpenDropDown(name, near) is { } entry)
            {
                if (entry.IsOutOfView) return new FoundControl(entry);
                match = new TargetMatch(entry, NameFit.Same, [entry]);
            }
            moving = null;
            // Plain text of that name, or a longer one that nobody asked for, will do once nothing better can come.
            if (match is not null && !IsFirm(match, orLonger) && !(MayBeALabel(match) ? IsQuiet : IsSettled) && !last)
            {
                last = _clock.NowMs - start >= limit || interrupted();
                if (!last) await LookAgainAsync(ct).ConfigureAwait(false);
                isNew |= !last;
                continue;
            }
            if (match is null)
            {
                problem = choice = null;
                if (InSheet(name, CellRange.Parse(name) ?? CellRange.ParseLines(name)) is { } cell) return cell;
                if (OutOfViewIn(name, role) is { } hidden && (hidden.Fit == NameFit.Same || IsSettled))
                {
                    string? not = hidden.Ties > 0 ? TooMany(name, hidden) : NotNow(hidden.Node);
                    return not is null ? new FoundControl(hidden.Node) : new FoundControl(null, not);
                }
                if (!scrolled && (TargetResolver.BestMatch(name, _furtherDown, role, null, orLonger) ?? TargetResolver.DifferingInSigns(name, _furtherDown, role)) is { } below)
                {
                    scrolled = true;
                    if (below is { Node.IsOutOfView: true, Ties: 0 }) return new FoundControl(below.Node);
                    if (ax.ScrollIntoView(below.Node)) await _clock.SleepAsync(SamePlaceMs, ct).ConfigureAwait(false);
                    _changedAt = _clock.NowMs;
                }
                else if (picture is null && inPicture is not null && isNew && _clock.NowMs >= pictureAt)
                {
                    pictureFrom = _clock.NowMs;
                    picture = inPicture(ct);
                }
            }
            else if (NotNow(match.Node) is { } notNow)
            {
                (problem, choice) = (notNow, null);
            }
            else if (match.Ties > 0 && !TargetResolver.IsOnScreen(near, _now.Nodes))
            {
                // Two of one name for a moment is a list that is being redrawn. Two that stay are a choice for the model.
                string many = TooMany(name, match);
                if (choice != many) (choice, choiceAt) = (many, _clock.NowMs);
                else if (_clock.NowMs - choiceAt >= RedrawMs) return new FoundControl(null, many);
                problem = many;
            }
            else
            {
                problem = choice = null;
                // It is where the model saw it, so nothing is moving here.
                if (isNew && _seen.Nodes.Any(n => SameControl(n, match.Node) && SamePlace(n, match.Node))) return new FoundControl(match.Node);
                if (Age < SamePlaceMs) await _clock.SleepAsync(SamePlaceMs - (int)Age, ct).ConfigureAwait(false);
                var there = ax.Refresh(match.Node);
                if (!there.Known)
                {
                    // The app does not say where one control is, so everything is read again.
                    Read();
                    if (MeantBy(name, role, near, orLonger) is { } again && again.Node.CanBeUsed && SamePlace(again.Node, match.Node))
                        return new FoundControl(again.Node);
                }
                else if (there.Node is { } node)
                {
                    // A row that stands for another line by now has the other name in the next reading too. One that keeps
                    // its name there only says less about itself than the list does.
                    bool isCalledSo = SameName(node, match.Node) || NameMatching.DiffersOnlyInSigns(node.Title, match.Node.Title) || (otherwise is not null && otherwise.Title == node.Title && SameControl(otherwise, node));
                    otherwise = isCalledSo ? null : node;
                    if (isCalledSo)
                    {
                        node = node with { Title = match.Node.Title };
                        if (NotNow(node) is { } not) problem = not;
                        else if (SamePlace(node, match.Node)) return new FoundControl(node);
                        else moving = node;
                    }
                }
            }

            if (picture is { IsCompleted: true })
            {
                if (match is null && picture.Result is { } hit) return new FoundControl(null) { InPicture = hit };
                picture = null;
                pictureAt = _clock.NowMs + PictureAgainMs;
            }
            // Nothing more comes by itself, and the picture as it is now does not have it either.
            bool looked = match is not null || inPicture is null || (pictureFrom > long.MinValue && pictureFrom >= Math.Max(_changedAt, _movedAt));
            bool isGivenUp = moving is null && otherwise is null && picture is null && choice is null && looked && isNew && IsQuiet;
            if (isGivenUp || _clock.NowMs - start >= limit || interrupted())
            {
                if (moving is not null) return new FoundControl(moving);
                if (match is null && picture is not null && !interrupted() && await picture.ConfigureAwait(false) is { } late) return new FoundControl(null) { InPicture = late };
                if (isGivenUp) _awaited = (name, role, near);
                WaitedForNothing |= problem is null && _hasActed && _mayHaveOpened && !BroughtSomething;
                return new FoundControl(null, problem ?? Missing(name), NotThere: problem is null) { MayStillCome = isGivenUp };
            }
            await LookAgainAsync(ct).ConfigureAwait(false);
            isNew = true;
        }
    }

    private (long InputAt, ulong List, IReadOnlyList<AXNodeSnapshot> Entries) _ofDropDown = (long.MinValue, 0, []), _outOfView = (long.MinValue, 0, []);

    /// <summary>
    /// The entry of exactly this name in a drop-down that is open. Its list lies over everything, so nothing else of that
    /// name can be meant. A browser does not always say where an entry is, and then the app chooses it.
    /// </summary>
    private AXNodeSnapshot? InOpenDropDown(string name, string? near)
    {
        if (_now.Nodes.FirstOrDefault(n => n.IsExpanded == true && TargetResolver.NormalizedRole(n.Role) == "combobox") is not { } open || NameMatching.Fit(name, open.Title) == NameFit.Same) return null;
        if (!string.IsNullOrWhiteSpace(near) && NameMatching.Fit(near, ScreenReceipt.NameFor(open)) == NameFit.None) return null;
        var entries = OfThisReading(ref _ofDropDown, () => ax.OptionsOf(open));
        return TargetResolver.OptionCalled(name, entries) is { Ties: 0, Fit: NameFit.Same, Node: { CanBeUsed: true } entry } ? _now.Nodes.FirstOrDefault(n => SameControl(n, entry)) ?? entry : null;
    }

    /// <summary>What this name means among the entries that one would have to scroll to, in a list that a step has opened since the look.</summary>
    private TargetMatch? OutOfViewIn(string name, string? role) =>
        _hasActed && _now.Nodes.Any(n => (n.InPopup && ScreenChange.IsControl(n)) || n.IsExpanded == true)
            ? TargetResolver.OptionCalled(name, OfThisReading(ref _outOfView, () => [.. ax.FurtherDown(MostEntries).Where(n => n.IsOutOfView)]), role: role) : null;

    /// <summary>The app is asked once for each step and for each change after it.</summary>
    private IReadOnlyList<AXNodeSnapshot> OfThisReading(ref (long InputAt, ulong List, IReadOnlyList<AXNodeSnapshot> Entries) known, Func<IReadOnlyList<AXNodeSnapshot>> ask)
    {
        ulong list = HashOf(_now);
        if (known.InputAt != _inputAt || known.List != list) known = (_inputAt, list, ask());
        return known.Entries;
    }

    /// <summary>The cell of that address, or the first of several.</summary>
    private FoundControl? InSheet(string name, CellRange? several) =>
        ax.FindCell(several?.First.ToString() ?? name) is { } cell ? new FoundControl(cell) { Cells = several } : null;

    /// <summary>An old reading that does not have something says little; after a new one it is worth a moment's wait.</summary>
    private async Task LookAgainAsync(CancellationToken ct)
    {
        if (Age <= PollMs * 2) await _clock.SleepAsync(PollMs * 2, ct).ConfigureAwait(false);
        Glance(listEveryMs: 0, listWhenMovingMs: 0);
    }

    /// <summary>
    /// The control that was given up last is in this list after all, and can be pressed. One that is listed and still cannot
    /// be found would bring the same steps back for ever, so that counts once until something else has been done.
    /// </summary>
    public bool HasCome(AccessibilitySnapshot list) => _awaited is { } a && a != _cameBack && Has(list, a.Name, a.Role, a.Near);

    /// <summary>The steps that were left for the lack of it go on.</summary>
    public void GoesOn() => _cameBack = _awaited;

    /// <summary>A control of this name is there and can be pressed.</summary>
    public bool IsThere(string name, string? role, string? near) => Has(_now, name, role, near);

    private bool Has(AccessibilitySnapshot list, string name, string? role, string? near) =>
        BestIn(list, name, role, near, orLonger: false) is { Ties: 0, Node.CanBeUsed: true } match && IsFirm(match, orLonger: false);

    /// <summary>
    /// The control that a name means now. When nothing is called so, here or further down, the signs in the name are left out
    /// of it. Where the model saw this one beside the one it asks for, the other one is meant, and that has gone: "Save!" is
    /// not "Save".
    /// </summary>
    private TargetMatch? MeantBy(string name, string? role, string? near, bool orLonger) =>
        BestIn(_now, name, role, near, orLonger) ??
        (TargetResolver.DifferingInSigns(name, _now.Nodes, role, near) is { } match && !IsAnotherThanMeant(match, name, role, near, orLonger) &&
         OutOfViewIn(name, role) is null && TargetResolver.BestMatch(name, _furtherDown, role, null, orLonger) is null ? match : null);

    /// <summary>
    /// The control that a name means in a list. A menu or list that the last press opened lies over everything else, so
    /// the next press is meant for it; what comes up while the user types is not. What a dialog says comes before the same
    /// name behind it, also when it is only words there, as the folders often are to which something can be moved. For
    /// what has come since the model looked, a whole part of its name will do: nobody can know that "Options for Oslo"
    /// goes on with ", Norway".
    /// </summary>
    private TargetMatch? BestIn(AccessibilitySnapshot list, string name, string? role, string? near, bool orLonger)
    {
        // GTK opens the first submenu together with the menu. To press its entry then brings nothing new.
        bool isInMenu = _pressed is { InPopup: true } or { OpensMenu: true };
        if (_mayHaveOpened && list.Nodes.Where(n => n.InPopup && n.Behind is null).ToList() is var open && TargetResolver.OptionCalled(name, [.. open.Where(n => isInMenu || IsNew(n))], role: role) is { } option)
        {
            // Words that have come are often the label of a control that was listed a moment before, still without its name.
            return !ScreenChange.IsControl(option.Node) && TargetResolver.OptionCalled(name, open, role: role) is { } control && ScreenChange.IsControl(control.Node) ? control : option;
        }
        if (MatchIn(list, name, role, near, orLonger) is not { } match || IsAnotherThanMeant(match, name, role, near, orLonger)) return null;
        return match.Ties == 0 && !ScreenChange.IsControl(match.Node) && TargetResolver.ControlAround(match.Node, list.Nodes) is { } around ? match with { Node = around, Rivals = [around] } : match;
    }

    /// <summary>
    /// The model saw two of this name and meant the one in front. While that is gone, maybe only to be drawn anew, the
    /// other one is not it: the "Close" of a panel, and the one that closes the whole window.
    /// </summary>
    private bool IsAnotherThanMeant(TargetMatch match, string name, string? role, string? near, bool orLonger) =>
        match.Ties == 0 && _seen.Nodes.Any(n => SameControl(n, match.Node)) &&
        MatchIn(_seen, name, role, near, orLonger, wasShown: true) is { Ties: 0 } meant && !SameControl(meant.Node, match.Node);

    /// <param name="wasShown">The list is what the model saw, so nothing in it is new.</param>
    private TargetMatch? MatchIn(AccessibilitySnapshot list, string name, string? role, string? near, bool orLonger, bool wasShown = false)
    {
        var inDialog = string.IsNullOrWhiteSpace(near) && list.Dialogs.LastOrDefault(d => !d.Frame.IsEmpty) is { } dialog
            ? TargetResolver.BestMatch(name, [.. list.Nodes.Where(n => !n.IsCovered && dialog.Frame.Contains(n.Center))], role) : null;
        var match = inDialog ??
                    TargetResolver.BestMatch(name, list.Nodes, role, near, orLonger) ??
                    (TargetResolver.BestMatch(name, [.. list.Nodes.Where(n => ScreenChange.IsControl(n) && !WasSeen(n))], role, near, orLonger: true) is { Ties: 0, Fit: NameFit.Part } part ? part : null);
        return match is { Ties: > 0 } && string.IsNullOrWhiteSpace(near) && InFront(list, match, wasShown) is { } one ? match with { Node = one, Rivals = [one] } : match;
    }

    /// <summary>
    /// Beyond doubt what the name means, so it is pressed as soon as it stands still. With a longer name it is only when
    /// the model had it in front of it, because the very name may still come.
    /// </summary>
    private bool IsFirm(TargetMatch match, bool orLonger) =>
        ScreenChange.IsControl(match.Node) && (match.Fit == NameFit.Same || match.Node.InPopup || ((orLonger || (match.Fit == NameFit.Part && TargetResolver.IsTab(match.Node.Role))) && (WasSeen(match.Node) || WasSeenWithOtherSigns(match.Node))));

    /// <summary>
    /// On a page any words can be there to be pressed. In a program's own window, words that have just come mostly belong to
    /// a control, and that can be listed after them.
    /// </summary>
    private bool MayBeALabel(TargetMatch match) => !ScreenChange.IsControl(match.Node) && _now.PageFrame is null && !WasSeen(match.Node);

    /// <summary>It was not there before the last step.</summary>
    private bool IsNew(AXNodeSnapshot node) => !_before.Nodes.Any(b => SameControl(b, node));

    /// <summary>The model had it in front of it, maybe drawn anew since.</summary>
    private bool WasSeen(AXNodeSnapshot node) => _seen.Nodes.Any(s => SameControl(s, node) || (s.Role == node.Role && SameName(s, node)));

    /// <summary>The model had it in front of it under a name with other signs: a program that works turns the small one in front of it.</summary>
    private bool WasSeenWithOtherSigns(AXNodeSnapshot node) => _seen.Nodes.Any(s => s.Role == node.Role && NameMatching.DiffersOnlyInSigns(s.Title, node.Title));

    /// <summary>
    /// Of several with one name, the one in an open menu or list, which lies over everything else, else the one in the
    /// dialog that is open, else the one that the last press brought, else the one on the page and not in the browser
    /// around it: "Close" is not the window or the tab then. Else the one that the model was told the place of, when the
    /// others did not fit in its list. Null when that does not leave exactly one.
    /// </summary>
    /// <param name="wasShown">The list is what the model saw, so nothing in it is new.</param>
    private AXNodeSnapshot? InFront(AccessibilitySnapshot list, TargetMatch match, bool wasShown = false)
    {
        AXNodeSnapshot? OnlyOne(Func<AXNodeSnapshot, bool> where) => match.Rivals.Where(where).Take(2).ToList() is [var one] ? one : null;
        return OnlyOne(n => n is { InPopup: true, IsCovered: false })
            ?? OnlyOne(n => list.Dialogs.Any(d => !d.Frame.IsEmpty && d.Frame.Contains(n.Center)))
            ?? (wasShown ? null : OnlyOne(IsNew))
            ?? (list.PageFrame is { } page ? OnlyOne(n => page.Contains(n.Center)) : null)
            ?? (DidNotFit() is { Count: > 0 } others ? OnlyOne(n => !others.Exists(o => SameControl(o, n))) : null);
    }

    /// <summary>The controls that the window had at the last look and that got no line of their own.</summary>
    private List<AXNodeSnapshot> DidNotFit()
    {
        if (_seen.Nodes.Count <= ControlList.Lines) return [];
        var inFull = ControlList.InFull(_seen.Nodes).Select(n => n.Id).ToHashSet();
        return [.. _seen.Nodes.Where(n => !inFull.Contains(n.Id))];
    }

    /// <summary>Why this control cannot be used as things are. Null when it can.</summary>
    private static string? NotNow(AXNodeSnapshot n) =>
        n.IsEnabled == false ? $"'{Short(ScreenReceipt.NameFor(n))}' is greyed out, so it cannot be pressed yet" :
        n.Behind is { } dialog ? $"'{Short(ScreenReceipt.NameFor(n))}' is behind {InWords(dialog)}, which has to be closed first" : null;

    /// <summary>Looks once more, as long as the last step may still take a dialog away. False when there is nothing to wait for.</summary>
    public async Task<bool> MayStillCloseAsync(CancellationToken ct)
    {
        if (!_hasActed || SinceInput >= SpotMs || interrupted()) return false;
        await LookAgainAsync(ct).ConfigureAwait(false);
        return true;
    }

    public static string InWords(string dialog) => dialog.Length > 0 ? $"'{Short(dialog)}'" : "a dialog";

    /// <summary>The dialog that has to be closed before anything behind it can be used. One that the last step closes gets the time for it.</summary>
    public async Task<string?> BlockedByAsync(CancellationToken ct)
    {
        while (_now.Dialogs.LastOrDefault(d => d.Blocks) is { } open)
        {
            if (!await MayStillCloseAsync(ct).ConfigureAwait(false)) return InWords(open.Name);
        }
        return null;
    }

    /// <summary>The control the model saw, where it is now. A control of another name in its place is not it.</summary>
    public async Task<FoundControl> FollowAsync(AXNodeSnapshot seen, CancellationToken ct)
    {
        long start = _clock.NowMs;
        AXNodeSnapshot? last = null;
        string? problem = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var now = Locate(seen) ?? InItsPlace(seen);
            if (now is null) (last, problem) = (null, $"'{Short(ScreenReceipt.NameFor(seen))}' is gone");
            else if (NotNow(now) is { } not) (last, problem) = (null, not);
            else if (SamePlace(now, last ?? seen)) return new FoundControl(now);
            else (last, problem) = (now, null);

            if (_clock.NowMs - start >= SpotMs || interrupted() || (last is null && IsQuiet))
                return last is not null ? new FoundControl(last) : new FoundControl(null, problem);
            await _clock.SleepAsync(SamePlaceMs, ct).ConfigureAwait(false);
            // Whether anything still moves is only known by looking.
            if (last is null) Glance(listEveryMs: 0, listWhenMovingMs: 0);
        }
    }

    private AXNodeSnapshot? Locate(AXNodeSnapshot seen)
    {
        var known = ax.Refresh(seen);
        if (known.Known)
        {
            // Whether something has come over it since is in the newest list, not in what the control says of itself.
            if (known.Node is { } node && (SameName(node, seen) || NameMatching.DiffersOnlyInSigns(node.Title, seen.Title)))
                return _now.Nodes.FirstOrDefault(n => SameControl(n, node)) is { } listed ? node with { IsCovered = listed.IsCovered, InPopup = listed.InPopup, Behind = listed.Behind }
                    : _now.Dialogs.Any(d => d.Blocks) ? node : node with { Behind = null };
            // The app may have drawn the same control anew, as pages do; then it has another key.
        }
        var same = Read().Nodes.Where(n => n.Role == seen.Role && SameName(n, seen)).ToList();
        if (seen.Key is not null && same.FirstOrDefault(n => n.Key == seen.Key) is { } itself) return itself;
        // One that was there beside it is another one: while a panel is drawn anew, the only "Close" is that of the window.
        var before = _seen.Nodes.Where(n => n.Role == seen.Role && SameName(n, seen)).ToList();
        var others = before.Where(b => b.Id != seen.Id && b.Key is not null && same.RemoveAll(n => n.Key == b.Key) > 0).ToList();
        // The signs in its name may have changed while it was drawn anew. What was there under that name before is another one.
        if (same.Count == 0) return _now.Nodes.Where(n => n.Role == seen.Role && NameMatching.DiffersOnlyInSigns(n.Title, seen.Title) && !WasSeen(n)).Take(2).ToList() is [var only] ? only : null;
        // As many of that name as before: the same one in order. Otherwise the nearest.
        before.RemoveAll(others.Contains);
        int at = before.FindIndex(n => n.Id == seen.Id);
        return at >= 0 && before.Count == same.Count ? same[at] : same.MinBy(n => Math.Abs(n.X - seen.X) + Math.Abs(n.Y - seen.Y));
    }

    /// <summary>
    /// What the app has put in a control's place and is still the same to a person: the photo that can be ticked now, or
    /// the message field of the next chat. A press on a field only brings the keyboard there.
    /// </summary>
    private AXNodeSnapshot? InItsPlace(AXNodeSnapshot seen) =>
        _now.Nodes.FirstOrDefault(n => SamePlace(n, seen) && (n.Role == seen.Role ? TargetResolver.IsTextField(n.Role) : ScreenChange.IsControl(n) && SameName(n, seen)));

    /// <summary>
    /// Where a point in the picture is now. It belongs to the control that was there; if that has moved the point goes with
    /// it. A point on no control stays as it is. So does one in a dialog that the steps before have closed: it is for what
    /// lay behind, unless the step names what was in the dialog. And one where they have opened a list, or a dialog that
    /// was asked for, is for that.
    /// </summary>
    public async Task<(PointD? At, AXNodeSnapshot? Control, string? Problem)> FollowPointAsync(PointD at, bool firstStep, CancellationToken ct, string words = "")
    {
        if (await IsForDialogAskedForAsync(at, ct).ConfigureAwait(false)) return (at, ControlAt(OnTop(_now), at), null);
        if (ControlAt(_seen, at) is not { } was || MovesByItself(was))
        {
            if (!firstStep) await RestAsync((int)SinceInput + 600, 0, ct).ConfigureAwait(false);
            return (at, null, null);
        }
        if (IsUnderNewList(was, at, words))
        {
            await RestAsync((int)SinceInput + 600, 0, ct).ConfigureAwait(false);
            if (IsUnderNewList(was, at, words)) return (at, ControlAt(OnTop(_now), at), null);
        }
        var found = await FollowAsync(was, ct).ConfigureAwait(false);
        if (found.Node is null && !ScreenChange.IsControl(was) && _now.Nodes.Any(n => n.Role == was.Role && Math.Abs(n.X - was.X) <= 2 && Math.Abs(n.Y - was.Y) <= 2))
            return (at, null, null);
        if (found.Node is null && _hasActed && IsOfClosedDialog(was) && (words.Length == 0 || !NameMatching.Mentions(words, ScreenReceipt.NameFor(was))))
            return (at, ControlAt(_now, at), null);
        if (found.Node is not { } now)
            return (null, null, found.Problem!.EndsWith("is gone", StringComparison.Ordinal) ? $"what was at that spot ('{Short(ScreenReceipt.NameFor(was))}') is no longer on screen" : found.Problem);
        var moved = new PointD(at.X + now.X - was.X, at.Y + now.Y - was.Y);
        return (now.Frame.Contains(moved) ? moved : now.Center, now, null);
    }

    /// <summary>
    /// The last step has opened a menu, a list or a palette, and it lies over this control, so the point is for what is in
    /// it. Nobody reckons with a dialog, so there the step has to name what is at that point.
    /// </summary>
    private bool IsUnderNewList(AXNodeSnapshot was, PointD at, string words)
    {
        if (!_mayHaveOpened || was.IsCovered || (words.Length > 0 && NameMatching.Mentions(words, ScreenReceipt.NameFor(was)))) return false;
        var top = OnTop(_now);
        var opened = top.Nodes.Where(n => n.InPopup && ScreenChange.IsControl(n) && IsNew(n)).ToList();
        if (opened.Count == 0 || !(opened.Exists(n => n.Frame.Contains(at)) || _now.Nodes.Any(n => n.IsCovered && SameControl(n, was)))) return false;
        bool isDialog = NewDialogs.Any(d => d.Frame.Contains(at));
        return !isDialog || (words.Length > 0 && ControlAt(top, at) is { } there && NameMatching.Mentions(words, ScreenReceipt.NameFor(there)));
    }

    private static AccessibilitySnapshot OnTop(AccessibilitySnapshot list) => list with { Nodes = [.. list.Nodes.Where(n => !n.IsCovered)] };

    private bool IsOfClosedDialog(AXNodeSnapshot was) =>
        _seen.Dialogs.LastOrDefault(d => !d.Frame.IsEmpty && d.Frame.Contains(was.Center)) is { } dialog && !_now.Dialogs.Any(d => d.Name == dialog.Name || (!d.Frame.IsEmpty && d.Frame.Contains(was.Center)));

    /// <summary>
    /// The control that the model's own words name, when it is another one of the same kind than the one at the point it
    /// gave: the place of one product and the name of the next. Null when the words fit the point, or fit nothing or several.
    /// What lies around the point is no other one: "the title on slide 2".
    /// </summary>
    public AXNodeSnapshot? NamedInsteadOf(AXNodeSnapshot atPoint, string words)
    {
        if (words.Length == 0 || atPoint.Title.Trim().Length == 0 || NameMatching.Mentions(words, atPoint.Title)) return null;
        string role = TargetResolver.NormalizedRole(atPoint.Role);
        var named = _now.Nodes.Where(n => TargetResolver.NormalizedRole(n.Role) == role && n.Title.Trim().Length > 0 && !n.Frame.Contains(atPoint.Center) && NameMatching.Mentions(words, n.Title)).Take(2).ToList();
        return named is [var only] ? only : null;
    }

    /// <summary>
    /// What a screen that the model has not seen asks for besides this button: fields and choices that no step went to, or
    /// more buttons than the one that leads out. How many and which size have to be set before "Add".
    /// </summary>
    public IReadOnlyList<string> AsksForMore(AXNodeSnapshot? button)
    {
        var rest = Untouched(button);
        var choices = rest.Where(TargetResolver.HoldsAChoice).ToList();
        if (choices.Count == 0) choices = rest.Where(n => TargetResolver.NormalizedRole(n.Role) == "button").ToList();
        if (choices is [var only] && !TargetResolver.HoldsAChoice(only)) return [];
        return [.. choices.Select(ScreenReceipt.NameFor).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The fields and choices that have come since the model looked and that no step went to.</summary>
    public IReadOnlyList<string> NewChoices(AXNodeSnapshot? besides, Func<AXNodeSnapshot, bool>? which = null) =>
        [.. Untouched(besides).Where(n => TargetResolver.HoldsAChoice(n) && TargetResolver.NormalizedRole(n.Role) != "button" && which?.Invoke(n) != false).Select(ScreenReceipt.NameFor).Distinct(StringComparer.Ordinal)];

    /// <summary>The choices that were there when a step of this reply was done, so the model has reckoned with them.</summary>
    private readonly HashSet<(string Role, string Title)> _met = [];

    /// <summary>
    /// The new choices of a page that no step of this reply was done on. The window that comes back when the one over it
    /// closes is no such page.
    /// </summary>
    public IReadOnlyList<string> ChoicesNobodyMet(AXNodeSnapshot? besides) => NewChoices(besides, n => !_met.Contains(ScreenChange.NameOf(n)));

    private List<AXNodeSnapshot> Untouched(AXNodeSnapshot? button) =>
        [.. _now.Nodes.Where(n => ScreenChange.IsControl(n) && n.CanBeUsed && (button?.InPopup != true || n.InPopup) && !WasSeen(n) && !SameControl(n, button) && !_used.Exists(u => SameControl(u, n)))];

    /// <summary>The window in front has a button that Enter stands for, so Enter is to finish it.</summary>
    public bool EnterFinishes => EnterPresses is not null;

    /// <summary>The dialog that the model saw and that is still open. It got the keys, and not the window behind it.</summary>
    public string? DialogInTheWay =>
        _now.Dialogs.LastOrDefault() is { } open && _seen.Dialogs.Any(s => s.Name == open.Name) && !IsKeyboardOutside([open]) ? WhatLiesOver(open.Frame.Center) ?? "a dialog" : null;

    /// <summary>
    /// One of these drop-downs still has the keyboard although a document is open beside it. Programs give it back when the
    /// choice changed something, and some keep it when it did not.
    /// </summary>
    public bool KeepsTheKeyboard(IEnumerable<AXNodeSnapshot> lists) =>
        _now is { PageFrame: null, IsIncomplete: false, Dialogs.Count: 0 } && Focused(_now) is { InPopup: false } focus && lists.Any(l => SameControl(l, focus)) &&
        _now.Nodes.Any(n => TargetResolver.NormalizedRole(n.Role) == "document");

    /// <summary>
    /// The keyboard is in none of these dialogs for certain. A notice in the corner of a window is listed as a dialog too,
    /// and never takes the keyboard.
    /// </summary>
    private bool IsKeyboardOutside(IReadOnlyList<OpenDialog> dialogs) =>
        ax.GetFocusedElementBounds(excludedApps()) is { IsEmpty: false } keyboard && dialogs.All(d => !d.Frame.IsEmpty && !d.Frame.Intersects(keyboard));

    /// <summary>The name of the open menu or dialog that lies over a point, or the first words in it. Null when nothing does that has either.</summary>
    public string? WhatLiesOver(PointD at)
    {
        if (_now.Dialogs.LastOrDefault(d => !d.Frame.IsEmpty && d.Frame.Contains(at)) is not { } dialog) return null;
        if (dialog.Name.Trim().Length > 0) return dialog.Name.Trim();
        return _now.Nodes.Where(n => n.InPopup && dialog.Frame.Contains(n.Center) && n.Title.Trim().Length > 0).OrderBy(n => ScreenChange.IsControl(n)).ThenBy(n => n.Y).FirstOrDefault()?.Title.Trim();
    }

    /// <summary>
    /// The smallest thing in the list that covers a point, those on top first. Whole pages and canvases do not count as one.
    /// </summary>
    public static AXNodeSnapshot? ControlAt(AccessibilitySnapshot list, PointD at)
    {
        double window = list.WindowFrame is { IsEmpty: false } f ? f.Area : double.MaxValue;
        return list.Nodes.Where(n => n is { W: > 0, H: > 0 } && n.Frame.Contains(at) && n.Frame.Area < window * 0.4 && ScreenReceipt.NameFor(n).Length > 0).MinBy(n => (n.IsCovered, n.Frame.Area));
    }

    /// <summary>The model has seen a control of this very name, in the picture or in the list of what is further down.</summary>
    public bool WasShown(string name) =>
        _seen.Nodes.Concat(_furtherDown).Any(n => NameMatching.Fit(name, n.Title) == NameFit.Same || NameMatching.Fit(name, n.Value) == NameFit.Same);

    /// <summary>
    /// A button of a dialog that has come since the model looked, in which there is something to write or to choose and
    /// no step has done so. That the window behind it has a button of the same name says nothing about this one.
    /// </summary>
    public bool IsOfUntouchedForm(AXNodeSnapshot button) =>
        button.InPopup && !_wroteInNew && !_seen.Nodes.Any(s => SameControl(s, button)) && NewChoices(button).Count > 0 &&
        !_used.Exists(u => u.InPopup && _now.Nodes.Any(n => SameControl(n, u)));

    /// <summary>
    /// What there is to set in a dialog that has come since the model looked, when no step has touched any of it. Empty for
    /// a dialog that only asks a question: its buttons are the answers, and a box to tick there says "do not ask again".
    /// </summary>
    public IReadOnlyList<string> LeftUnset(AXNodeSnapshot button)
    {
        if (!IsOfUntouchedForm(button)) return [];
        // A drop-down always says something, and one without a name is nothing that could be asked for: the list of colour sets
        // over the colours that opened with it.
        var open = Untouched(button).Where(n => TargetResolver.HoldsAChoice(n) && TargetResolver.NormalizedRole(n.Role) != "button" &&
            !(TargetResolver.NormalizedRole(n.Role) == "combobox" && ScreenReceipt.NameFor(n).Length == 0)).ToList();
        return open is [var only] && TargetResolver.IsSwitch(only) ? [] : [.. open.Select(ScreenReceipt.NameFor).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>False when this switch was already pressed in this reply; a second press would only take the first one back.</summary>
    public bool MayPressSwitch(AXNodeSnapshot node) =>
        !TargetResolver.IsSwitch(node) || _pressedSwitches.Add(node.Key ?? node.Role + "|" + node.Title);

    /// <summary>
    /// The option of a list that was opened just now: the one with exactly these words, wherever it is in the list, else the
    /// only one that is called something longer, once it stands still. Without one, the options there are.
    /// </summary>
    /// <param name="openFrom">The control whose list was open before this step.</param>
    /// <param name="wheel">Turns the wheel over a point by so many clicks, up when there are less than none.</param>
    public async Task<FoundOption> FindOptionAsync(string words, int limit, CancellationToken ct, AXNodeSnapshot? openFrom = null, Action<PointD, int>? wheel = null)
    {
        long start = _clock.NowMs;
        AXNodeSnapshot? last = null;
        IReadOnlyList<AXNodeSnapshot> further = [];
        int were = 0, askedWith = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Glance(listEveryMs: 0, listWhenMovingMs: 0);
            var before = _before.Nodes.SelectMany(PlacesOf).ToHashSet(StringComparer.Ordinal);
            var controls = _now.Nodes.Where(n => ScreenChange.IsControl(n) && n.CanBeUsed && n.Title.Length > 0 && !SameControl(n, _pressed)).ToList();
            var offered = openFrom is not null ? OpenEntries(openFrom) : controls.Where(n => !PlacesOf(n).Any(before.Contains)).ToList();
            // What lies over the window is the list. The page behind it may have moved as well.
            if (offered.Exists(n => n.InPopup)) offered.RemoveAll(n => !n.InPopup);
            // When nothing comes, it may have been there before.
            var known = offered.Count == 0 && IsQuiet ? controls.Where(n => n.InPopup).ToList() : offered;
            var match = TargetResolver.OptionCalled(words, known, anywhere: true) is { Ties: 0 } only ? only : null;
            var option = match?.Node;
            if (option is not null && last is not null && SameName(option, last) && SamePlace(option, last))
                return match!.Fit != NameFit.Same && await BetterOptionAsync(words, match.Fit, offered, wheel, ct).ConfigureAwait(false) is { } better ? better : wheel is null || SideCutOff(option, offered) == 0 ? new(option, NamesOf(offered)) : await ScrollToOptionAsync(option.Title, offered, wheel, ct).ConfigureAwait(false);
            last = option;
            bool wasAsked = offered.Count == askedWith;
            bool isOver = _clock.NowMs - start >= limit || interrupted() || (option is null && IsQuiet);
            // The list is there and does not grow any more, or the time is up.
            if (option is null && (isOver || (offered.Count > 0 && offered.Count == were && offered.Count != askedWith)))
            {
                askedWith = offered.Count;
                further = [.. ax.FurtherDown(MostEntries).Where(n => n is { IsOutOfView: true, CanBeUsed: true })];
                if (TargetResolver.OptionCalled(words, further, anywhere: true) is { Ties: 0 } hidden) return new(hidden.Node, NamesOf(offered.Concat(further)));
            }
            if (option is null && wheel is not null && offered.Count > 0 && further.Count == 0 && (wasAsked || isOver) && !interrupted())
                return await ScrollToOptionAsync(words, offered, wheel, ct).ConfigureAwait(false);
            if (isOver) return new(null, NamesOf(offered.Concat(further)));
            were = offered.Count;
            await _clock.SleepAsync(SamePlaceMs, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What the rest of the list has instead of the only option in view that is called something longer: "Zell" may be further
    /// down than "Upper Zell". Null when that one is what is meant.
    /// </summary>
    private async Task<FoundOption?> BetterOptionAsync(string words, NameFit inView, List<AXNodeSnapshot> offered, Action<PointD, int>? wheel, CancellationToken ct)
    {
        List<AXNodeSnapshot> all = [.. offered, .. ax.FurtherDown(MostEntries).Where(n => n is { IsOutOfView: true, CanBeUsed: true })];
        // One that begins with the words is most likely it. To have them somewhere in its name does for no more than a guess.
        bool isGuess = inView == NameFit.Inside;
        if (all.Count == offered.Count) return isGuess && wheel is not null ? await ScrollToOptionAsync(words, offered, wheel, ct).ConfigureAwait(false) : null;
        // Of two that are the same time, one in the morning and one in the evening, neither is meant.
        if (TargetResolver.OptionCalled(words, all, anywhere: true) is not { } best) return new(null, NamesOf(all));
        return best.Fit > inView || (isGuess && best.Ties > 0) ? new(best.Ties == 0 ? best.Node : null, NamesOf(all)) : null;
    }

    /// <summary>
    /// Where the edge of a list hides much of this entry: 1 when that is below, -1 above, 0 when enough of it shows. What the
    /// app tells of the place of such a bit can be a few points off, and a click on it then goes to the entry next to it.
    /// </summary>
    private static int SideCutOff(AXNodeSnapshot entry, List<AXNodeSnapshot> list)
    {
        var alike = list.Where(n => n.Role == entry.Role).ToList();
        if (alike.Count < 3 || entry.H > alike.Max(n => n.H) * 0.75) return 0;
        return entry.Frame.Bottom >= alike.Max(n => n.Frame.Bottom) ? 1 : entry.Y <= alike.Min(n => n.Y) ? -1 : 0;
    }

    private static List<string> NamesOf(IEnumerable<AXNodeSnapshot> entries) => ControlList.ToChoose(entries.Select(n => n.Title));

    /// <summary>
    /// Goes through an open list with the wheel, the way a person does, until the option shows: down to its end, and then up
    /// from where it began. Many apps only tell of the entries that are in view, so one they do not tell of may still be
    /// there. An option that only holds the words is taken when the whole list has no other that does.
    /// </summary>
    private async Task<FoundOption> ScrollToOptionAsync(string words, List<AXNodeSnapshot> offered, Action<PointD, int> wheel, CancellationToken ct)
    {
        long start = _clock.NowMs;
        // There can be a field to search in over the list, or a button below it.
        List<AXNodeSnapshot> shown = [.. offered.GroupBy(n => n.Role).MaxBy(g => g.Count())!], met = [.. offered];
        var (role, inPopup, area) = (shown[0].Role, shown[0].InPopup, shown.Select(n => n.Frame).Aggregate((a, b) => a.Union(b)));
        double row = area.Height / shown.Count, step = Math.Max(WheelStep, 3 * row), down = 0;
        int atEdge = 0;
        bool wasSeen = false;
        var around = _now.Nodes.Where(n => n.Key is not null && !IsEntry(n)).ToLookup(n => n.Key!, n => n.Y);
        for (int way = 1; ; way = -way)
        {
            // From the end of the list the way leads straight back to where it began, and on from there.
            bool isBack = way < 0 && down > 0;
            while (true)
            {
                if (TargetResolver.OptionCalled(words, shown, anywhere: true) is { Ties: 0, Fit: NameFit.Same, Node: var option })
                {
                    int side = SideCutOff(option, shown);
                    var whole = side == 0 || atEdge++ > 1 ? shown : await TurnAsync(side).ConfigureAwait(false);
                    if (whole.Count == 0) return new(null, NamesOf(met), HasClosed: true);
                    if (AreSame(whole, shown)) return new(option, NamesOf(met));
                    shown = whole;
                    met.AddRange(shown.Where(n => !IsMet(n)));
                    continue;
                }
                if (_clock.NowMs - start >= ScrollMs || interrupted()) return new(null, NamesOf(met), GoesOn: true);
                int clicks = Math.Max(1, (int)((area.Height - row) / step)) + (isBack ? (int)Math.Round(down / step) : 0);
                var now = await TurnAsync(way * clicks).ConfigureAwait(false);
                if (_now.Nodes.Any(n => n.Key is not null && around[n.Key].Any(y => Math.Abs(y - n.Y) > 2)))
                {
                    // The page has moved, and the list with it: this is all there is of the list.
                    var back = await TurnAsync(-way * clicks).ConfigureAwait(false);
                    return new(TargetResolver.OptionCalled(words, back, anywhere: true) is { Ties: 0 } there ? there.Node : null, NamesOf(met), HasClosed: back.Count == 0);
                }
                if (now.Count == 0) return new(null, NamesOf(met), HasClosed: true);
                if (AreSame(now, shown)) break;
                if (clicks > 1 && !now.Exists(IsMet))
                {
                    // Something may have been passed over.
                    shown = await TurnAsync(-way * clicks).ConfigureAwait(false);
                    step *= 2;
                    continue;
                }
                var moved = now.Select(n => shown.Find(s => s.Title == n.Title) is { } s ? Math.Abs(s.Y - n.Y) : 0).Where(d => d > 0).ToList();
                if (way > 0) down += moved.Count > 0 ? moved[moved.Count / 2] : clicks * step;
                if (moved.Count > 0 && !isBack) (step, wasSeen) = (Math.Max((double)moved[moved.Count / 2] / clicks, wasSeen ? step : row), true);
                isBack = false;
                shown = now;
                var fresh = now.Where(n => !IsMet(n)).ToList();
                if (way > 0) met.AddRange(fresh);
                else met.InsertRange(0, fresh);
            }
            if (way > 0) continue;
            // The whole list is known now. The only one that holds the words is gone to by its own name.
            if (TargetResolver.OptionCalled(words, met, anywhere: true) is not { Ties: 0, Node.Title: var only } || only == words) return new(null, NamesOf(met));
            words = only;
        }

        bool IsMet(AXNodeSnapshot n) => met.Exists(m => m.Title == n.Title);
        bool IsEntry(AXNodeSnapshot n) => n.Role == role && n.InPopup == inPopup && area.InsetBy(0, -row / 2).Contains(n.Center);
        List<AXNodeSnapshot> Shown() => [.. _now.Nodes.Where(n => IsEntry(n) && n.CanBeUsed && n.Title.Length > 0)];
        static bool AreSame(List<AXNodeSnapshot> a, List<AXNodeSnapshot> b) => a.Count == b.Count && a.Zip(b).All(p => p.First.Title == p.Second.Title && SamePlace(p.First, p.Second));

        async Task<List<AXNodeSnapshot>> TurnAsync(int clicks)
        {
            var mark = shown[shown.Count / 2];
            wheel(area.Center, clicks);
            long turnedAt = _clock.NowMs;
            while (true)
            {
                await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
                bool isLate = _clock.NowMs - turnedAt >= WheelMs || interrupted();
                // One entry is asked quickly. When it has said nothing new for a while, all are read once more.
                if (!isLate && ax.Refresh(mark) is { Known: true, Node: { } still } && SameName(still, mark) && SamePlace(still, mark)) continue;
                Read();
                var now = Shown();
                // It is the same list still, though none of what it showed at first may be left.
                if (now.Count > 0 && _opened is { } o) _opened = (o.By, now);
                if (!isLate && (now.Count == 0 || AreSame(now, shown))) continue;
                if (now.Count == 0 || interrupted() || _clock.NowMs - turnedAt >= SettleMs) return now;
                if (Age < SamePlaceMs) await _clock.SleepAsync(SamePlaceMs - (int)Age, ct).ConfigureAwait(false);
                var last = ax.Refresh(now[^1]);
                if (!last.Known) Read();
                if (last.Known ? last.Node is { } node && SamePlace(node, now[^1]) : AreSame(Shown(), now)) return now;
            }
        }
    }

    /// <summary>More than any list has that a person chooses from.</summary>
    private const int MostEntries = 1000;

    /// <summary>What a control holds after it was changed.</summary>
    public string? ReadValue(AXNodeSnapshot node)
    {
        if (Locate(node) is not { } now) return null;
        Learn(now);
        return Reads(now);
    }

    private static string Reads(AXNodeSnapshot node) => node.Value is { Length: > 0 } value ? value : node.Title;

    /// <summary>What a field says once the app has taken what was entered. Many write it their own way then: "28" becomes "28 pt".</summary>
    public async Task<string?> ReadEnteredAsync(AXNodeSnapshot field, string written, CancellationToken ct)
    {
        long start = _clock.NowMs;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            string? now = ReadValue(field);
            if (now == field.Title) now = string.Empty; // that is its name, not what it says
            if ((now is { Length: > 0 } && now != written) || _clock.NowMs - start >= EnteredMs || interrupted()) return now;
            await _clock.SleepAsync(PollMs * 2, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What a list says once it has closed over the option that was pressed in it. Read sooner it still says the old one,
    /// and the next press would only close it. Null when the app does not tell. <c>HasMoved</c> when the press did not count
    /// because the list went away under the pointer: it is open still, says what it said before, and the option is elsewhere.
    /// </summary>
    public async Task<(string? Says, bool HasMoved)> ReadChosenAsync(AXNodeSnapshot list, AXNodeSnapshot option, CancellationToken ct)
    {
        long start = _clock.NowMs;
        AXNodeSnapshot? last = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Read();
            bool isOpen = _now.Nodes.Any(n => n.InPopup && SameControl(n, option));
            // Some lists are named by what they say, so it is known by its key first.
            var now = _now.Nodes.FirstOrDefault(n => SameControl(n, list)) ?? Locate(list);
            string? reads = string.IsNullOrEmpty(now?.Value) && list.Value == list.Title ? now?.Title : now?.Value;
            if (!isOpen && (string.IsNullOrEmpty(list.Value) || reads != list.Value)) return (reads, false);
            var there = option.IsOutOfView ? null : _now.Nodes.FirstOrDefault(n => n.InPopup && SameName(n, option));
            if (there is not null && last is not null && SamePlace(there, last) && !SamePlace(there, option) && !string.IsNullOrEmpty(reads) && reads == list.Value) return (reads, true);
            if (_clock.NowMs - start >= ChosenMs || interrupted()) return (reads, false);
            last = there;
            await _clock.SleepAsync(PollMs * 2, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// What a switch says after it was pressed, as soon as that is something else than before. Null when the app does not
    /// tell, or has moved it away with the row it belongs to. <c>Opened</c> when it brought new controls instead: it wants
    /// something first, such as a phone number, and that is where the task goes on.
    /// </summary>
    public async Task<(bool? State, bool Opened)> ReadSwitchAsync(AXNodeSnapshot pressed, CancellationToken ct)
    {
        if (TargetResolver.OnOrOff(pressed.Value) is not { } before) return (null, false);
        long start = _clock.NowMs, openedAt = long.MaxValue;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var state = Locate(pressed) is { } now ? TargetResolver.OnOrOff(now.Value) : null;
            if (state != before) return (state, false);
            if (Glance(listEveryMs: 100, listWhenMovingMs: 60) && openedAt == long.MaxValue && ScreenChange.Between(_before, _now, MovesByItself).Appeared.Count > 0) openedAt = _clock.NowMs;
            // Some do both: they go on and show what can be set.
            bool opened = openedAt < long.MaxValue && _clock.NowMs - openedAt >= StillMs * 2;
            if (opened || _clock.NowMs - start >= EffectMs || interrupted()) return (state, opened);
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
        }
    }

    // ---------------- boxes on a slide ----------------

    /// <summary>
    /// The click into a box on a slide has made a new, empty one there, and that has the keyboard now. Impress keeps its
    /// tool for new text after writing in a box, and then does this where the box that is clicked is still empty.
    /// </summary>
    public async Task<bool> MadeNewBoxAsync(AXNodeSnapshot box, CancellationToken ct)
    {
        var before = _now;
        long start = _clock.NowMs;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (Read().Nodes.LastOrDefault(n => n.IsFocused && TargetResolver.IsTextField(n.Role)) is { } writing)
            {
                if (SameControl(writing, box)) return false;
                if (writing.IsOnSlide && !before.Nodes.Any(n => SameControl(n, writing))) return string.IsNullOrWhiteSpace(writing.Value) && box.Frame.Contains(writing.Center);
            }
            if (_clock.NowMs - start >= NewBoxMs || interrupted()) return false;
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The box on a slide itself has the keyboard, and not the text in it. The first letter opens it for writing, and
    /// those that follow too fast land before it or get lost.
    /// </summary>
    public bool IsChosenAsAWhole(AXNodeSnapshot box) => box.IsOnSlide && _now.Nodes.Any(n => n.IsFocused && SameControl(n, box));

    /// <summary>
    /// The first letter opens what the others go into, and those that follow too fast get lost on the way: a box that is
    /// chosen as a whole, or a dialog where no field has the keyboard, since one for files opens a field for the path.
    /// </summary>
    public bool OpensByTyping(AXNodeSnapshot? box) => box is null ? _now.Dialogs.Any(d => d.Blocks) && ax.KeyboardTakesText() is null : IsChosenAsAWhole(box);

    public async Task OpensForWritingAsync(AXNodeSnapshot? box, CancellationToken ct)
    {
        long start = _clock.NowMs;
        while ((box is null ? ax.KeyboardTakesText() != true : Read() is not null && IsChosenAsAWhole(box)) && _clock.NowMs - start < (box is null ? KeyboardMs : OpenBoxMs) && !interrupted())
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
    }

    // ---------------- typed text ----------------

    /// <summary>A step went into this field, so what is typed next goes there. Null when one went elsewhere.</summary>
    public void KeyboardWentTo(AXNodeSnapshot? field)
    {
        _field = field;
        if (field is not null) WasUsed(field);
    }

    /// <summary>Enter or a Tab took the keyboard out of the field that was used last, to where the app wants it.</summary>
    public void KeyboardLeft()
    {
        _field = _pressed = _filled = null;
        _filledBox = null;
    }

    /// <summary>
    /// This control was read by itself, because a step has just filled it. The list is as new as that now, or the text
    /// would be taken for something that the next step brought.
    /// </summary>
    private void Learn(AXNodeSnapshot control)
    {
        if (_now.Nodes.Any(n => SameControl(n, control))) _now = _now with { Nodes = [.. _now.Nodes.Select(n => SameControl(n, control) ? control with { Id = n.Id, InPopup = n.InPopup, IsCovered = n.IsCovered, IsValueLeftOut = n.IsValueLeftOut } : n)] };
    }

    /// <summary>A field with what it holds. The list of a long form leaves that out for its last fields, so those are asked themselves.</summary>
    public AXNodeSnapshot WithValue(AXNodeSnapshot field)
    {
        if (!field.IsValueLeftOut || ax.Refresh(field).Node is not { IsValueLeftOut: false } asked) return field;
        Learn(asked);
        return field with { Value = asked.Value, Hint = asked.Hint, IsValueLeftOut = false };
    }

    /// <summary>What the steps of this reply have pressed or written into.</summary>
    public IReadOnlyList<AXNodeSnapshot> Used => _used;

    /// <summary>A step gave this control what it needs, so nothing is left to choose there.</summary>
    public void WasUsed(AXNodeSnapshot control) => _used.Add(control);

    /// <summary>The text that a one-line field came with, when the model has not seen that field and no step has been in it.</summary>
    public string? CameWith(AXNodeSnapshot? field) =>
        field is { H: > 0 and <= TargetResolver.OneLineHeight } && !_used.Exists(u => SameControl(u, field)) && !_seen.Nodes.Any(s => SameControl(s, field)) &&
        Locate(field)?.Value is { } old && !string.IsNullOrWhiteSpace(old) ? old : null;

    /// <summary>What was typed stands right before or behind that text now, without even a space.</summary>
    public bool IsMixedWith(string old, string typed, AXNodeSnapshot field) =>
        !char.IsWhiteSpace(typed[0]) && !char.IsWhiteSpace(typed[^1]) && Locate(field)?.Value is { } all && (all == typed + old || all == old + typed);

    /// <summary>The steps brought the keyboard to this field: it did not have it when the model looked.</summary>
    public bool WasBroughtTo(AXNodeSnapshot field) => _field is not null || !_seen.Nodes.Any(n => n.IsFocused && SameControl(n, field));

    /// <summary>The field that has the keyboard: the one a step went into last, else the one that the app marks. Null when it marks none.</summary>
    public AXNodeSnapshot? KeyboardField()
    {
        if (_field is not null) return _field;
        if (_nowAt < _inputAt) Read();
        return _now.Nodes.Where(n => n.IsFocused && TargetResolver.TakesTyping(n.Role)).Take(2).ToList() is [var one] ? one : null;
    }

    /// <summary>The one text field that has come since the model looked. A step that opens something to write in is followed by the writing.</summary>
    public AXNodeSnapshot? OnlyNewField()
    {
        if (_nowAt < _inputAt) Read();
        return _now.Nodes.Where(n => TargetResolver.IsTextField(n.Role) && n.CanBeUsed && !WasSeen(n)).Take(2).ToList() is [var one] ? one : null;
    }

    /// <summary>The last press went into a text field, so nothing has to open or load before typing.</summary>
    public bool IsInField => _field is not null;

    /// <summary>The last click only put the cursor somewhere.</summary>
    public bool IsAtCursor { get; private set; }

    /// <summary>
    /// Waits until a field shows what was typed into it. Keys and presses reach an app by different ways, so a press right
    /// after the last key can overtake it. False when the app does not tell what the field holds.
    /// </summary>
    /// <param name="without">A text that was in the field and has to be gone as well.</param>
    public async Task<bool> ShowsTypedAsync(AXNodeSnapshot field, string text, CancellationToken ct, string? without = null)
    {
        long start = _clock.NowMs;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var now = ax.Refresh(field).Node;
            if (HoldsText(now, text) && (without is null || !IsMixedWith(without, text, field)))
            {
                Learn(now!);
                return true;
            }
            // A field that stays silent this long does not tell what it holds.
            if (_clock.NowMs - start >= (string.IsNullOrEmpty(now?.Value) ? TypedMs / 3 : TypedMs) || interrupted()) return false;
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether a field holds something else than before, since the app was asked to put this into it, and a number field
    /// this very number. Some apps say yes and leave everything as it was. Where the field does not tell what it holds, the
    /// yes has to do.
    /// </summary>
    public async Task<bool> TookValueAsync(AXNodeSnapshot field, string value, CancellationToken ct)
    {
        string old = field.Value ?? string.Empty;
        // What is secret is never read.
        if (value == old || field.Title == SensitiveFields.Title) return true;
        bool isNumber = TargetResolver.IsNumberField(field.Role) && value.Length > 0;
        long start = _clock.NowMs;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (Locate(field) is not { IsValueLeftOut: false } now) return true;
            if (isNumber ? MadeOf(value, field, now).Took == true : (now.Value ?? string.Empty) != old || (old.Length == 0 && string.IsNullOrWhiteSpace(value)))
            {
                Learn(now);
                return true;
            }
            if (_clock.NowMs - start >= SetMs || interrupted()) return false;
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether this field has the keyboard for certain. For keys that delete: anywhere else they would delete all files of a
    /// folder or all mails of a list, so it is not enough that nothing speaks against it.
    /// </summary>
    public async Task<bool> HasKeyboardAsync(AXNodeSnapshot field, CancellationToken ct)
    {
        long start = _clock.NowMs;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (ax.KeyboardTakesText() == true && Locate(field) is { } now && (now.IsFocused || IsFocusIn(now.Frame.InsetBy(-4, -4))) &&
                _now.Nodes.Any(n => SameControl(n, now)) && ax.GetFrontmostApp().Pid == _now.Pid) return true;
            if (_clock.NowMs - start >= KeyboardMs || interrupted()) return false;
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
        }

        // Some fields are made of several parts, and one of those has it.
        bool IsFocusIn(RectD frame) => ax.GetFocusedElementBounds(excludedApps()) is { IsEmpty: false } focus && frame.Contains(focus.Left, focus.Top) && frame.Contains(focus.Right, focus.Bottom);
    }

    /// <summary>What a field says once the old text is out of it, or its time is up. Null when it does not tell.</summary>
    public async Task<string?> LeftInAsync(AXNodeSnapshot field, CancellationToken ct)
    {
        // What is secret is never read.
        if (field.Title == SensitiveFields.Title) return null;
        long start = _clock.NowMs;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (Locate(field) is not { IsValueLeftOut: false } now) return null;
            string left = now.Value ?? string.Empty;
            bool isOld = EmptiedField.IsOld(left, field.Value, TargetResolver.IsNumberField(field.Role));
            if (!isOld) Learn(now);
            if (!isOld || _clock.NowMs - start >= MadeMs || interrupted()) return left;
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
        }
    }

    /// <summary>To be called before text is typed, for <see cref="TookTextAsync"/>.</summary>
    public void BeforeTyping()
    {
        NoteKeys();
        _filledBox = null;
        (_printBeforeTyping, _listBeforeTyping) = (takePrint(), _now);
    }

    /// <summary>Nothing was in this field before the typing, as far as the app told.</summary>
    public bool WasEmpty(AXNodeSnapshot field) => !_listBeforeTyping.Nodes.Any(n => SameControl(n, field) && (n.IsValueLeftOut || !string.IsNullOrEmpty(n.Value)));

    /// <summary>Text or keys went to a dialog that the model has not seen. Which field of it took them is not always told.</summary>
    private bool _wroteInNew;

    private void NoteKeys() => _wroteInNew |= _now.Nodes.Any(n => n.InPopup && ScreenChange.IsControl(n) && !WasSeen(n));

    /// <summary>
    /// Whether anything on screen has changed since the typing began. When nothing has, no field took the text. What only
    /// went away meanwhile, such as a bubble that closed, and what is around the page say nothing about it. Also true when
    /// it cannot be seen.
    /// </summary>
    public async Task<bool> TookTextAsync(CancellationToken ct)
    {
        if (_printBeforeTyping is not { } before) return true;
        long start = _clock.NowMs;
        bool hasMoved = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (takePrint() is not { } print) return true;
            var change = ScreenChange.Between(_listBeforeTyping, Read(), n => MovesByItself(n) || IsAroundPage(n));
            if (change.Appeared.Count + change.NewText.Count + change.Updated.Count > 0) return true;
            var closed = PlacesThatClosed(change);
            bool moves = print.MovedSince(before).Any(t => !IsOwnMovement(t) && !closed.Exists(c => c.Intersects(t)) && ownDrawing?.Invoke().Any(o => o.Intersects(t)) != true);
            // The picture shows that something closed a moment before the list does.
            if (moves && hasMoved) return true;
            hasMoved = moves;
            if (_clock.NowMs - start >= NoChangeMs || interrupted()) return false;
            await _clock.SleepAsync(PollMs * 2, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Where dialogs, lists and bubbles have closed since the typing began.</summary>
    private List<RectD> PlacesThatClosed(ScreenChange change) =>
        [.. _listBeforeTyping.Dialogs.Where(d => !_now.Dialogs.Any(n => n.Frame.Contains(d.Frame.Center))).Select(d => d.Frame), .. change.Gone.Where(n => n.InPopup).Select(n => n.Frame)];

    /// <summary>
    /// The field had this text a moment ago, and now it is empty and the text is nowhere in the window: the page drew itself
    /// anew over it. The field as it is now, or null when nothing was lost.
    /// </summary>
    public AXNodeSnapshot? LostText(AXNodeSnapshot field, string text)
    {
        if (HoldsText(ax.Refresh(field).Node, text) || Locate(field) is not { } now || now.Value?.Trim().Length > 0) return null;
        return Read().Nodes.Any(n => HoldsText(n, text) || NameMatching.Fit(text, n.Title) != NameFit.None) ? null : now;
    }

    /// <summary>
    /// Waits until a field has given away what was typed into it before the last press, as after "Add" or "Send". False
    /// when it still holds it, so the press has not done its work.
    /// </summary>
    public async Task<bool> GaveAwayAsync(AXNodeSnapshot field, string text, CancellationToken ct)
    {
        long start = _clock.NowMs;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var now = ax.Refresh(field) is { Known: true, Node: { } itself } ? itself : Locate(field);
            if (!HoldsText(now, text) || BeganNewLine()) return true;
            if (_clock.NowMs - start >= EffectMs || interrupted()) return false;
            await _clock.SleepAsync(PollMs * 2, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Compared by letters and digits only: a field may write "5551234" as "(555) 123-4". Readings hide secrets and cut
    /// long texts, so the same is done to the text.
    /// </summary>
    private static bool HoldsText(AXNodeSnapshot? node, string text)
    {
        if (node?.Value is not { Length: > 0 } value) return false;
        string held = Letters(value), told = PrivacyRedactor.RedactText(text);
        // There is a 3 in "23", and that is another number.
        if (TargetResolver.IsNumberField(node.Role)) return NumberText.Holds(value, text) || (told != text && IsIn(Letters(told)));
        return IsIn(Letters(text)) || IsIn(Letters(told));

        bool IsIn(string letters) => letters.Length > 0 && held.Contains(letters.Length <= 40 ? letters : letters[..40], StringComparison.Ordinal);
    }

    private static string Letters(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>
    /// Waits for a text field to have the keyboard. False when something else has it for certain, so typing would go
    /// nowhere or press things.
    /// </summary>
    /// <param name="orElsewhere">Also true when the field that was pressed does not seem to have it, but another one that takes text.</param>
    public async Task<bool> KeyboardReadyAsync(CancellationToken ct, int limit = SpotMs, bool orElsewhere = true)
    {
        long start = _clock.NowMs;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            bool? takes = ax.KeyboardTakesText();
            // The page may have pushed the field to another place since it was listed. A box that is full passes the keyboard on.
            // Not every system says where the keyboard is. For a number field of a page the list does then.
            bool onItsWay = (_field ?? _pressed) is { } field && !(_filled is { } filled && SameControl(field, filled)) &&
                            (TargetResolver.TakesTyping(field.Role) || TargetResolver.NormalizedRole(field.Role) == "combobox") &&
                            (ax.GetFocusedElementBounds(excludedApps()) is { Width: >= 2, Height: >= 2 } focus
                                ? !field.Frame.Intersects(focus) && !(ax.Refresh(field).Node is { } now && SameName(now, field) && now.Frame.Intersects(focus))
                                : _now.PageFrame is not null && TargetResolver.IsNumberField(field.Role) && IsMarkedElsewhere(field));
            if (takes != false && !onItsWay) return true;
            if (_clock.NowMs - start >= limit || interrupted()) return takes != false && (orElsewhere || !onItsWay);
            await _clock.SleepAsync(PollMs, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The control, or what lies under the point, holds text to write in. A click there only moves the cursor, which
    /// shows nothing to wait for.
    /// </summary>
    public bool IsInText(AXNodeSnapshot? control, PointD? at)
    {
        // In a browser "document" is the page itself. Anywhere else it is a letter that is being written.
        bool Takes(AXNodeSnapshot n) => TargetResolver.IsTextField(n.Role) || (_now.PageFrame is null && TargetResolver.NormalizedRole(n.Role) == "document");
        return control is not null ? Takes(control) : at is { } point && _now.Nodes.Any(n => n.Frame.Contains(point) && Takes(n));
    }

    /// <summary>Waits for words to show up in the window: names, what fields hold, a sheet's cells, the title.</summary>
    public async Task<bool> SeesAsync(IReadOnlyList<string> words, int limit, Func<CancellationToken, Task<bool>>? inPicture, CancellationToken ct)
    {
        long start = _clock.NowMs, pictureAgainAt = start + PictureAfterMs;
        Task<bool>? picture = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Read();
            if (!_now.IsPrivacyBlocked && words.Any(w => Holds(_now, w))) return true;
            if (picture is { IsCompleted: true })
            {
                if (picture.Result) return true;
                (picture, pictureAgainAt) = (null, _clock.NowMs + PictureAgainMs);
            }
            if (picture is null && inPicture is not null && _clock.NowMs >= pictureAgainAt) picture = inPicture(ct);
            if (_clock.NowMs - start >= limit || interrupted()) return picture is not null && !interrupted() && await picture.ConfigureAwait(false);
            await _clock.SleepAsync(SamePlaceMs, ct).ConfigureAwait(false);
        }
    }

    private static bool Holds(AccessibilitySnapshot s, string words) =>
        s.WindowTitle.Contains(words, StringComparison.OrdinalIgnoreCase) || s.Grid?.Contains(words, StringComparison.OrdinalIgnoreCase) == true ||
        s.Nodes.Any(n => n.Title.Contains(words, StringComparison.OrdinalIgnoreCase) || n.Value?.Contains(words, StringComparison.OrdinalIgnoreCase) == true);

    // ---------------- while the model thinks ----------------

    /// <summary>
    /// Whether the screen has changed so much since the list was shown that an answer to it is of no use: controls came or
    /// went, a dialog opened, another window is in front. A clock that ticks or a message that goes away is not that.
    /// </summary>
    public bool IsOutdated() => Read() is { IsIncomplete: false, IsPrivacyBlocked: false } now && Matters(ScreenChange.Between(_seen, now, MovesByItself));

    /// <summary>Returns true as soon as <see cref="IsOutdated"/> would.</summary>
    public async Task<bool> OutdatedAsync(CancellationToken ct)
    {
        try
        {
            var last = _now;
            _listAt = _clock.NowMs;
            _quietAreas = [];
            while (!ct.IsCancellationRequested)
            {
                await _clock.SleepAsync(90, ct).ConfigureAwait(false);
                bool hasRead = Glance(listEveryMs: 600, listWhenMovingMs: 250);
                NoteOwnTiles();
                if (!hasRead || _now.IsIncomplete || _now.IsPrivacyBlocked) continue;
                NoteOwnMovement(last, _now);
                last = _now;
                if (Matters(ScreenChange.Between(_seen, _now, MovesByItself)) || (HasCome(_now) && !HasCome(_seen))) return true;
            }
        }
        catch (OperationCanceledException) { }
        return false;
    }

    private bool Matters(ScreenChange change)
    {
        if (_now.Pid != _seen.Pid || _now.Dialogs.Count > _seen.Dialogs.Count) return true;
        change = change.WithoutOtherSigns();
        if (change.Appeared.Count + change.Gone.Count > 0 && !IsOnlyRenamed(change, byItself: SinceInput > LateMs) && !IsOnlyInTheTabBar(change)) return true;
        // Text that is new where there was none: a page that fills up. Text that changes in its place is not.
        return _now.Nodes.Count(n => change.NewText.Contains(n.Title.Trim()) && !_seen.Nodes.Any(s => SameSpot(s, n))) >= 2;
    }

    /// <summary>
    /// One button came or went beside the tabs of the window, such as the one for a new tab, which some apps show only while
    /// the pointer is there. The tabs and what is under them are as they were.
    /// </summary>
    private bool IsOnlyInTheTabBar(ScreenChange change)
    {
        if (change.Appeared.Concat(change.Gone).ToList() is not [{ Role: "Button", InPopup: false } button]) return false;
        return new[] { _seen, _now }.All(screen => screen.Nodes.Any(n => n.Role == "TabItem" && Math.Abs(n.Center.Y - button.Center.Y) <= 6));
    }

    /// <summary>
    /// One or two controls got another name where they stand, and no words came or went: a tab that adds how much memory
    /// it takes is still that tab, and no new screen. When nothing was done lately, words may change as well: an advert
    /// does that all the time.
    /// </summary>
    private static bool IsOnlyRenamed(ScreenChange change, bool byItself)
    {
        if (change.Appeared.Count != change.Gone.Count || change.Appeared.Count > 2) return false;
        if (byItself) return change.Appeared.All(now => change.Gone.Any(was => was.Role == now.Role && was.Frame.Contains(now.Center) && now.Frame.Contains(was.Center)));
        return change.NewText.Count + change.GoneText.Count == 0 &&
               change.Appeared.All(now => change.Gone.Any(was => was.Role == now.Role && (was.Key is not null && was.Key == now.Key || SamePlace(was, now))));
    }

    // ---------------- small things ----------------

    /// <summary>What keeps the screen from being quiet, for the log.</summary>
    public string Unrest
    {
        get
        {
            var why = new List<string>();
            void Recent(string what, long at)
            {
                if (at > long.MinValue / 2 && _clock.NowMs - at < QuietMs) why.Add($"{what} {_clock.NowMs - at} ms ago");
            }
            Recent("list changed", _changedAt);
            Recent("picture moved", _movedAt);
            if (IsAtWork) why.Add("something turns");
            if (_now.IsIncomplete) why.Add("reading incomplete");
            if (ScreenChange.IsStillLoading(_before, _now, MovesByItself)) why.Add("loading");
            return why.Count == 0 ? "quiet" : string.Join(", ", why);
        }
    }

    /// <summary>What the last step brought, for the log.</summary>
    public string Brought
    {
        get
        {
            var change = ScreenChange.Between(_before, _now, MovesByItself);
            string Names(string what, IEnumerable<string> names) => names.Take(4).ToList() is { Count: > 0 } some ? $"{what} {string.Join(", ", some.Select(n => $"'{Short(n)}'"))}; " : string.Empty;
            return Names("new", change.Appeared.Select(ScreenReceipt.NameFor)) + Names("new text", change.NewText) + Names("other", change.Updated.Select(n => $"{ScreenReceipt.NameFor(n)}={n.Value} {(n.IsEnabled == false ? "greyed" : "")}")) +
                   Names("gone", change.Gone.Select(ScreenReceipt.NameFor)) + (_movedSinceInput ? "picture moved" : string.Empty);
        }
    }

    /// <summary>The app lists so little about its window that the model has to go by the picture.</summary>
    public static bool IsThin(AccessibilitySnapshot s) => s.Nodes.Count < ThinList;

    /// <summary>Whether anything at all in the list is different from what the model was last shown.</summary>
    public bool Differs(AccessibilitySnapshot fresh) => HashOf(fresh) != HashOf(_seen);

    private static bool SameName(AXNodeSnapshot a, AXNodeSnapshot b) =>
        a.Title == b.Title || NameMatching.Fit(a.Title, b.Title) == NameFit.Same;

    private static bool SamePlace(AXNodeSnapshot a, AXNodeSnapshot b) =>
        Math.Abs(a.X - b.X) <= 1 && Math.Abs(a.Y - b.Y) <= 1 && Math.Abs(a.W - b.W) <= 2 && Math.Abs(a.H - b.H) <= 2;

    internal static bool SameControl(AXNodeSnapshot? a, AXNodeSnapshot? b)
    {
        if (a is null || b is null) return a is null && b is null;
        return a.Key is not null && b.Key is not null ? a.Key == b.Key : a.Role == b.Role && a.Title == b.Title && SamePlace(a, b);
    }

    private static string TooMany(string name, TargetMatch match)
    {
        var names = ControlList.ToChoose(match.Rivals.Select(r => r.Title.Trim()));
        return names.Count <= 1
            ? $"{match.Rivals.Count} controls are called '{Short(name)}'. Nothing was pressed: use the id, or add `near` with text next to the right one"
            : $"{match.Rivals.Count} controls match '{Short(name)}': {string.Join(", ", names.Take(6).Select(n => $"'{n}'"))}. Nothing was pressed: use the full name or the id, or add `near`";
    }

    private string Missing(string name)
    {
        var similar = TargetResolver.SimilarNames(name, _now.Nodes);
        return $"no control named '{Short(name)}' appeared" + (similar.Count > 0 ? "; there is: " + string.Join(", ", similar.Select(s => $"'{Short(s)}'")) : string.Empty) +
               (_now.Grid is not null ? ". A cell is pressed by its address, such as B8" : string.Empty) +
               (WaitedForNothing ? ". Nothing opened after the step before it. If this was for a question, the app did not ask it, so it is not needed" : string.Empty);
    }

    private static string Short(string s) => ControlList.Short(s);

    /// <summary>One number for everything in a reading, whatever the order. What moves by itself is left out.</summary>
    private ulong HashOf(AccessibilitySnapshot s)
    {
        ulong sum = Mix(14695981039346656037UL, ScreenChange.WordsOf(s.WindowTitle)) + Mix(1469598103934665603UL, s.Grid) + (ulong)s.Pid * 1099511628211UL + (ulong)s.Dialogs.Count;
        foreach (var n in s.Nodes)
        {
            if (MovesByItself(n)) continue;
            ulong h = Mix(Mix(Mix(14695981039346656037UL, n.Role), n.Title), n.IsValueLeftOut ? null : n.Value);
            foreach (int v in (ReadOnlySpan<int>)[n.X / 2, n.Y / 2, n.W / 2, n.H / 2, Flag(n.IsEnabled) + 3 * Flag(n.IsSelected) + 9 * Flag(n.IsExpanded)])
                h = (h ^ (uint)v) * 1099511628211UL;
            sum += h;
        }
        return sum;

        static int Flag(bool? b) => b is null ? 0 : b.Value ? 2 : 1;
        static ulong Mix(ulong h, string? text)
        {
            if (text is not null) foreach (char c in text) h = (h ^ c) * 1099511628211UL;
            return (h ^ 0xFFFF) * 1099511628211UL;
        }
    }

    private sealed class RealClock : IWaitClock
    {
        public long NowMs => Environment.TickCount64;
        public Task SleepAsync(int ms, CancellationToken ct) => Task.Delay(ms, ct);
    }
}
