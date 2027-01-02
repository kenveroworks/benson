using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;

namespace Benson.Core.MiniApps;

/// <summary>What the app of the system gives the mini apps: windows, and the web view in them.</summary>
public interface IMiniAppScreens
{
    /// <summary>
    /// A window for a mini app. It opens as a small note, floats above the other windows and leaves the keyboard where it is
    /// until the user clicks in it. May be called on any thread.
    /// </summary>
    /// <param name="others">How many are open already, so that no two lie on each other.</param>
    IMiniAppScreen Make(MiniAppWindow window, int others);

    /// <summary>
    /// A web view with the whole seal and no window, to try something out of sight. What its page saves is not kept. Null when
    /// a part of the seal can't be set up.
    /// </summary>
    /// <param name="saved">What the page finds that it saved before.</param>
    Task<ISealedPage?> MakeSealedPageAsync(string? saved = null);

    /// <summary>The web view and its version. With another one the seal is tried again.</summary>
    string Engine { get; }
}

/// <summary>One mini app's window on the screen. It draws what its <see cref="MiniAppWindow"/> says. Any thread may call it.</summary>
public interface IMiniAppScreen
{
    /// <summary>The name, the note, the line over the app or the Keep button are different now.</summary>
    void Update();

    /// <summary>
    /// Puts the page of an app in the window, in a new web view with the whole seal and with what the app saved, once
    /// <paramref name="isStillWanted"/> says so when it is ready. False when a part of the seal can't be set up: then nothing
    /// is shown.
    /// </summary>
    Task<bool> ShowAsync(MiniApp app, Func<bool> isStillWanted);

    void BringForward();
    void Close();
}

/// <summary>A page in a web view that is sealed off (<see cref="MiniAppSeal"/>).</summary>
public interface ISealedPage : IDisposable
{
    /// <summary>Done when the page is there, or after a few seconds if it never gets done.</summary>
    /// <param name="runsText">See <see cref="MiniAppSeal.Sealed"/>.</param>
    Task LoadAsync(string html, bool runsText = false);
    /// <summary>The text that an expression gives in the page. Null when there is none.</summary>
    Task<string?> AskAsync(string expression);
    int Refused { get; }
}

/// <summary>The windows of the mini apps. One opens as a small note while its app is written, and turns into the app.</summary>
/// <param name="screens">Null where the system has no web view that can be sealed off. Then there are no mini apps.</param>
/// <param name="trial">Says whether the seal of this web view holds, see <see cref="MiniAppSealTrial"/>. Asked before any app is shown.</param>
public sealed class MiniAppWindows(MiniAppStore store, IMiniAppScreens? screens, Func<Task<bool>>? trial = null)
{
    internal const int MaxOpen = 6;
    private readonly object _lock = new();
    private readonly List<MiniAppWindow> _open = [];
    private Task<bool>? _isTight;
    private bool _isLeaky;

    public MiniAppStore Store => store;
    /// <summary>False also when the seal did not hold on this system.</summary>
    public bool IsAvailable => screens is not null && !Volatile.Read(ref _isLeaky);
    internal IReadOnlyList<MiniAppWindow> Open { get { lock (_lock) return [.. _open]; } }

    /// <summary>The seal is tried once, at the first app. Until that is over no app is shown, and none when it does not hold.</summary>
    internal async Task<bool> IsTightAsync()
    {
        Task<bool> verdict;
        lock (_lock) verdict = _isTight ??= Task.Run(() => trial?.Invoke() ?? Task.FromResult(true));
        bool isTight;
        try { isTight = await verdict.ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { isTight = false; }
        if (!isTight) Volatile.Write(ref _isLeaky, true);
        return isTight;
    }

    /// <summary>What stops the code of an app, tried out of sight, or null when it runs or can't be tried.</summary>
    /// <param name="saved">What the app before the change had saved.</param>
    internal async Task<string?> SlipsAsync(MiniApp app, string? saved, CancellationToken ct)
    {
        if (screens is null || !await IsTightAsync().ConfigureAwait(false)) return null;
        if (await Try(MiniAppSeal.Listening + app.Html, MiniAppSeal.Slips).ConfigureAwait(false) is not (true, var told)) return null;
        if (told is null) return Endless;
        if (!told.StartsWith("Script error", StringComparison.Ordinal)) return told.Length == 0 ? null : told;
        return (await Try(MiniAppSeal.Aloud(app.Html), MiniAppSeal.Words, runsText: true).ConfigureAwait(false)).Told ?? told;

        async Task<(bool IsTried, string? Told)> Try(string html, string question, bool runsText = false)
        {
            if (await screens.MakeSealedPageAsync(saved).ConfigureAwait(false) is not { } page) return default;
            using (page)
            {
                await page.LoadAsync(html, runsText).ConfigureAwait(false);
                await Task.Delay(300, ct).ConfigureAwait(false);
                return (true, await page.AskAsync(question).ConfigureAwait(false));
            }
        }
    }

    internal const string Endless = "The page does not answer: something in its code never ends.";

    // ---------------- finding one ----------------

    /// <summary>The open or kept app that the user means by this name.</summary>
    internal MiniApp? Find(string? name)
    {
        var wanted = Words(name);
        return wanted.Count == 0 ? null : EveryOne.FirstOrDefault(a => Words(a.Name).SequenceEqual(wanted));
    }

    /// <summary>Those on the screen first, then the rest of the kept ones.</summary>
    private IEnumerable<MiniApp> EveryOne => screens is null ? [] : Open.Select(static w => w.App).OfType<MiniApp>().Concat(store.All).DistinctBy(static a => a.Id);

    /// <summary>What <paramref name="kind"/> of a step would delete: the app of that name, or all there are.</summary>
    internal IReadOnlyList<MiniApp> ToDelete(string? kind, string? name) => kind switch
    {
        "delete" => Find(name) is { } app ? [app] : [],
        "delete_all" => [.. EveryOne],
        _ => []
    };

    /// <summary>Closed first: a window that closes may still write what its app saved.</summary>
    internal void Delete(IReadOnlyList<MiniApp> apps)
    {
        foreach (var app in apps)
        {
            WindowOf(app)?.Close();
            store.Delete(app.Id);
        }
    }

    /// <summary>For Settings: it is no longer kept. A window of it that is open stays until the user closes it.</summary>
    public void Forget(MiniApp app) => store.Delete(app.Id);

    /// <summary>Without what people say around a name: "my tip calculator app" is "Tip Calculator".</summary>
    private static List<string> Words(string? name)
    {
        var all = SpokenWords.Of(name);
        var kept = all.FindAll(static w => w is not ("my" or "the" or "a" or "an" or "app" or "mini"));
        return kept.Count == 0 ? all : kept;
    }

    /// <summary>The words without the names of the mini apps there are: "open my tip calculator" is not about the system's own calculator.</summary>
    internal string LeavingOutNames(string said)
    {
        if (screens is null) return said;
        var names = Open.Select(static w => w.Name).Concat(store.All.Select(static a => a.Name)).Select(Words).Where(static n => n.Count > 0).OrderByDescending(static n => n.Count).ToList();
        if (names.Count == 0) return said;
        var left = said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var name in names)
        {
            // Every part is one word here: a name with a hyphen was cut in two above.
            var plain = left.ConvertAll(static word => string.Concat(SpokenWords.Of(word)));
            int at = Enumerable.Range(0, Math.Max(0, left.Count - name.Count + 1)).FirstOrDefault(i => plain.GetRange(i, name.Count).SequenceEqual(name), -1);
            if (at >= 0) left.RemoveRange(at, name.Count);
        }
        return string.Join(' ', left);
    }

    internal bool Names(string said) => LeavingOutNames(said) != said;

    internal MiniAppWindow? WindowOf(MiniApp app) => Open.FirstOrDefault(w => w.App?.Id == app.Id);

    /// <summary>For a name that was not heard quite right. The user's own app comes before one of the system's with a name like it.</summary>
    internal IReadOnlyList<NamedThing> Named => [.. EveryOne.Select(static a => new NamedThing(a.Name, NamePlace.Tab, new(NamedTargetKind.MiniApp, a.Name), Habit: 1))];

    /// <summary>For the model, or null when there are none.</summary>
    internal string? Note()
    {
        if (screens is null) return null;
        var open = Open;
        var all = open.Select(static w => $"{w.Name} ({(w.IsBuilding ? "being made" : "open")})")
            .Concat(store.All.Where(a => !open.Any(w => w.App?.Id == a.Id)).Select(static a => a.Name)).Take(20).ToList();
        return all.Count == 0 ? null : "MINI APPS THERE ARE: " + string.Join(", ", all);
    }

    // ---------------- opening and making ----------------

    public void Show(MiniApp app)
    {
        if (screens is null) return;
        if (WindowOf(app) is { } there)
        {
            there.Screen.BringForward();
            return;
        }
        Add(new MiniAppWindow(app.Name, this, screens, app)).ShowKept();
    }

    /// <summary>Does nothing for a name without a letter or digit in it.</summary>
    public void Rename(Guid id, string to)
    {
        if (MiniApp.NameFrom(to) is not { } name) return;
        var window = Open.FirstOrDefault(w => w.App?.Id == id);
        if ((window?.App ?? store.All.FirstOrDefault(a => a.Id == id)) is not { } app) return;
        window?.Rename(name);
        if (store.IsKept(id)) store.Keep(app with { Name = name });
    }

    internal enum Outcome
    {
        New,
        Change,
        TooMany,
        StillBuilding
    }

    /// <summary>Returns at once. The app comes when it is written.</summary>
    /// <param name="write">Has the app written: a new one, or the given one with a change.</param>
    internal Outcome Make(string? name, Func<MiniApp?, CancellationToken, Task<MiniApp>> write)
    {
        ArgumentNullException.ThrowIfNull(screens);
        if (name is not null && Open.Any(w => w.IsBuilding && Words(w.Name).SequenceEqual(Words(name)))) return Outcome.StillBuilding;
        if (Find(name) is { } app)
        {
            Show(app);
            WindowOf(app)?.Build(write);
            return Outcome.Change;
        }
        if (Open.Count >= MaxOpen) return Outcome.TooMany;
        Add(new MiniAppWindow(MiniApp.NameFrom(name) ?? "your app", this, screens, null)).Build(write);
        return Outcome.New;
    }

    private MiniAppWindow Add(MiniAppWindow window)
    {
        int others;
        lock (_lock)
        {
            others = _open.Count;
            _open.Add(window);
        }
        window.Begin(others);
        return window;
    }

    internal void Closed(MiniAppWindow window) { lock (_lock) _open.Remove(window); }

    /// <summary>Benson quits.</summary>
    public void CloseAll()
    {
        foreach (var window in Open) window.Close();
    }
}

/// <summary>One mini app in its window: what it holds and what it says. <see cref="IMiniAppScreen"/> draws it.</summary>
public sealed class MiniAppWindow
{
    /// <summary>The size of the note, in points.</summary>
    public static readonly SizeD NoteSize = new(300, 92);
    private static readonly TimeSpan BeforeWriting = TimeSpan.FromMilliseconds(500);

    private readonly object _lock = new();
    private readonly MiniAppWindows _windows;
    private readonly IMiniAppScreens _screens;
    private Func<MiniApp?, CancellationToken, Task<MiniApp>>? _write;
    private CancellationTokenSource? _work;
    private MiniApp? _app;
    private string _name;
    private string? _problem;
    private bool _isBuilding, _isKept, _hasPage, _isClosed, _isSavePending;

    internal MiniAppWindow(string name, MiniAppWindows windows, IMiniAppScreens screens, MiniApp? app)
    {
        (_name, _windows, _screens, _app) = (name, windows, screens, app);
        _isKept = app is not null && windows.Store.IsKept(app.Id);
    }

    internal IMiniAppScreen Screen { get; private set; } = null!;

    public MiniApp? App { get { lock (_lock) return _app; } }
    public string Name { get { lock (_lock) return _name; } }
    public string? Problem { get { lock (_lock) return _problem; } }
    public bool IsBuilding { get { lock (_lock) return _isBuilding; } }
    public bool IsKept { get { lock (_lock) return _isKept; } }
    /// <summary>Its page is in the window, so Benson's own words go over it and not in its place.</summary>
    public bool HasPage { get { lock (_lock) return _hasPage; } }

    // ---------------- what the window says ----------------

    public string NoteTitle => $"Building {Name}\u2026";
    public const string NoteText = "Carry on, it opens here.";
    public const string TryAgainButton = "Try Again";
    /// <summary>The line over the app while it is being changed, or when that did not work. Null: there is none.</summary>
    public string? StatusLine { get { lock (_lock) return _isBuilding ? "Changing it\u2026" : _problem; } }
    public string KeepButton => IsKept ? "Kept" : "Keep";
    public string KeepHelp => IsKept ? $"Kept. Say \u201Copen {Name}\u201D to bring it back. Click to forget it." : "Keep it for next time. Otherwise it is gone when you close it.";

    // ---------------- writing it ----------------

    internal void Begin(int others) => Screen = _screens.Make(this, others);

    internal void ShowKept() => _ = ShowAppAsync();

    internal void Build(Func<MiniApp?, CancellationToken, Task<MiniApp>> write)
    {
        CancellationTokenSource? old;
        var work = new CancellationTokenSource();
        MiniApp? before;
        lock (_lock)
        {
            if (_isClosed) return;
            (old, _work, _write, _problem, _isBuilding, before) = (_work, work, write, null, true, _app);
        }
        old?.Cancel();
        Screen.Update();
        // While it is written there is time to try the seal.
        _ = _windows.IsTightAsync();
        _ = Task.Run(() => WriteAsync(write, before, work.Token));
    }

    private async Task WriteAsync(Func<MiniApp?, CancellationToken, Task<MiniApp>> write, MiniApp? before, CancellationToken ct)
    {
        try
        {
            var made = await write(before, ct).ConfigureAwait(false);
            bool isKept;
            lock (_lock)
            {
                if (ct.IsCancellationRequested || _isClosed) return;
                // The same app with a change: it keeps its place, its name and what it saved, also while it was rewritten.
                if (_app is { } now) made = made with { Id = now.Id, Name = now.Name, Saved = now.Saved };
                (_app, _isBuilding, isKept) = (made, false, _isKept);
            }
            if (isKept) _windows.Store.Keep(made);
            await ShowAppAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (_lock)
            {
                if (ct.IsCancellationRequested || _isClosed) return;
                (_isBuilding, _problem) = (false, MiniAppWriter.Explain(ex));
            }
            Screen.Update();
        }
    }

    public void TryAgain()
    {
        Func<MiniApp?, CancellationToken, Task<MiniApp>>? write;
        lock (_lock) write = _write;
        if (write is not null) Build(write);
        else ShowKept();
    }

    // ---------------- showing it ----------------

    private async Task ShowAppAsync()
    {
        if (App is not { } app) return;
        bool isShown;
        try
        {
            isShown = await _windows.IsTightAsync().ConfigureAwait(false) && await Screen.ShowAsync(app, () =>
            {
                lock (_lock)
                {
                    if (_isClosed || _app?.Html != app.Html) return false;
                    (_name, _hasPage) = (_app.Name, true);
                    return true;
                }
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { isShown = false; }
        lock (_lock)
        {
            if (_isClosed) return;
            if (!isShown) _problem = "This app can\u2019t be opened safely on this computer.";
        }
        Screen.Update();
    }

    internal void Rename(string name)
    {
        lock (_lock) (_app, _name) = (_app is null ? null : _app with { Name = name }, name);
        Screen.Update();
    }

    // ---------------- keeping it ----------------

    public void ToggleKept()
    {
        MiniApp app;
        bool isKept;
        lock (_lock)
        {
            if (_app is null) return;
            (app, isKept) = (_app, _isKept);
        }
        if (isKept) _windows.Store.Delete(app.Id);
        bool isNow = !isKept && _windows.Store.Keep(app);
        lock (_lock) _isKept = isNow;
        Screen.Update();
    }

    /// <summary>What the app asks to remember. Written a moment later, as it may ask at every key.</summary>
    public void Save(string text)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(text) > MiniApp.MaxSavedBytes) return;
        lock (_lock)
        {
            if (_isClosed || _app is null || _app.Saved == text) return;
            _app = _app with { Saved = text };
            if (!_isKept || _isSavePending) return;
            _isSavePending = true;
        }
        _ = Task.Delay(BeforeWriting).ContinueWith(_ => WriteSaved(), TaskScheduler.Default);
    }

    private void WriteSaved()
    {
        MiniApp? app;
        lock (_lock)
        {
            if (!_isSavePending) return;
            (_isSavePending, app) = (false, _app);
        }
        if (app is not null && _windows.Store.IsKept(app.Id))
        {
            _windows.Store.Keep(app);
            return;
        }
        // Deleted in Settings while it was open.
        lock (_lock) _isKept = false;
        Screen.Update();
    }

    // ---------------- closing it ----------------

    public void Close()
    {
        if (HasClosed()) Screen.Close();
    }

    /// <summary>The window tells that it was closed, by whomever. False when that is known already.</summary>
    public bool HasClosed()
    {
        lock (_lock)
        {
            if (_isClosed) return false;
            _isClosed = true;
        }
        _work?.Cancel();
        WriteSaved();
        _windows.Closed(this);
        return true;
    }
}

/// <summary>Where the windows of the mini apps go, in points with Y down. Not everywhere may an app place its windows.</summary>
public static class MiniAppPlaces
{
    private const double Margin = 28;

    /// <summary>At the top right, each a little further in than the one before.</summary>
    public static RectD First(SizeD size, RectD screen, int others)
    {
        double step = others % 6 * 30;
        return new RectD(screen.Right - size.Width - Margin - step, screen.Top + screen.Height * 0.18 + step, size.Width, size.Height);
    }

    /// <summary>In another size, with the top right corner where it is, and all of it on the screen.</summary>
    public static RectD Resized(RectD old, SizeD size, RectD screen) => new(
        Math.Min(Math.Max(old.Right - size.Width, screen.Left), screen.Right - size.Width),
        Math.Min(Math.Max(old.Top, screen.Top), screen.Bottom - size.Height), size.Width, size.Height);

    /// <summary>The size for the page of an app. <paramref name="height"/>: what <see cref="MiniAppSeal.PageHeight"/> gives. Null when it gave nothing.</summary>
    public static SizeD SizeOf(MiniApp app, double? height) => new(app.Width, height is { } high && double.IsFinite(high) ? Math.Clamp(high, 120, 800) : app.Height);
}
