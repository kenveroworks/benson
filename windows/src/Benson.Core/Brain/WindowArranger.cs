using Benson.Core.Abstractions;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Core.Brain;

internal enum ArrangeResult
{
    Arranged,
    /// <summary>On its side, with a size of its own: wider than the half it was given, or a window that cannot grow.</summary>
    OwnSize,
    NoWindow,
    StillFullScreen,
    DidNotMove,
    /// <summary>It has no full screen, so it was made to fill the screen.</summary>
    OnlyFills
}

/// <param name="Frame">Where the window is, when that is not where it was sent.</param>
internal readonly record struct ArrangeOutcome(ArrangeResult Result, RectD Frame = default, bool LeftFullScreen = false)
{
    public bool Worked => Result is ArrangeResult.Arranged or ArrangeResult.OwnSize or ArrangeResult.OnlyFills;

    /// <summary>Said when a spoken "snap left" did not work; nothing is said when it did.</summary>
    public string Reply(string app) => Result switch
    {
        ArrangeResult.NoWindow => $"{app} has no window to move.",
        ArrangeResult.StillFullScreen => $"I couldn't get {app} out of full screen.",
        ArrangeResult.DidNotMove => $"{app} didn't let me move its window.",
        ArrangeResult.OnlyFills => $"{app} can't go full screen, so its window fills the screen.",
        _ => string.Empty
    };

    /// <summary>The result line a model reads.</summary>
    public string Detail(WindowTileLayout layout, string app) => Result switch
    {
        ArrangeResult.Arranged => $"{app} is {WindowArranger.Place(layout)} now (checked){(LeftFullScreen ? ", out of full screen" : "")}",
        ArrangeResult.OwnSize => $"{app} is {WindowArranger.Place(layout)} now (checked), but keeps its own size: {(int)Frame.Width}x{(int)Frame.Height}",
        ArrangeResult.StillFullScreen => $"{app} did not leave full screen, so its window can't be moved",
        ArrangeResult.DidNotMove => $"{app}'s window did not move: it is still at {(int)Frame.X},{(int)Frame.Y}, {(int)Frame.Width}x{(int)Frame.Height}",
        ArrangeResult.OnlyFills => $"{app} did not go full screen, so its window is across the screen instead",
        _ => $"{app} has no window to arrange"
    };
}

/// <summary>
/// Puts one window on a half, in a corner, across the screen or in full screen, and reports what the window did. An app may
/// refuse a size or put its window back, and one in full screen does not move at all. So that leaves full screen first,
/// and the window's own frame decides whether it worked.
/// </summary>
internal static class WindowArranger
{
    /// <summary>How far an edge may be off: terminals round to whole characters, and tiled windows may keep a margin.</summary>
    private const double Tolerance = 24;
    private const int FullScreenMs = 4_000, AskAgainMs = 1_500;
    private const int Tries = 3;

    private static string[] Words(string? raw) =>
        string.Concat((raw ?? string.Empty).ToLowerInvariant().Select(static c => char.IsLetter(c) ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// "left", "right half", "tile left", "top-left corner", "full": what a model may write. Half without a side is the left
    /// half. Null for anything else.
    /// </summary>
    public static WindowTileLayout? LayoutOf(string? raw)
    {
        var words = Words(raw);
        bool isLeft = words.Contains("left"), isRight = !isLeft && words.Contains("right");
        if (words.Any(static w => w is "top" or "upper")) return isLeft ? WindowTileLayout.TopLeft : isRight ? WindowTileLayout.TopRight : WindowTileLayout.TopHalf;
        if (words.Any(static w => w is "bottom" or "lower")) return isLeft ? WindowTileLayout.BottomLeft : isRight ? WindowTileLayout.BottomRight : WindowTileLayout.BottomHalf;
        return isLeft ? WindowTileLayout.LeftHalf
            : isRight ? WindowTileLayout.RightHalf
            : words.Contains("half") ? WindowTileLayout.LeftHalf
            : IsFullScreen(raw) ? WindowTileLayout.FullScreen
            : words.Any(static w => w is "max" or "maximize" or "maximise" or "full" or "fill" or "zoom") ? WindowTileLayout.Maximize
            : null;
    }

    private static readonly HashSet<string> PlaceWords =
    [
        "left", "right", "top", "upper", "bottom", "lower", "half", "side", "corner", "quarter", "tile", "snap", "move", "the", "of", "on", "in", "to", "screen",
        "window", "max", "maximize", "maximise", "full", "fill", "zoom", "fullscreen"
    ];

    /// <summary>Nothing but a place, so it names no app or window: "right half" does, "Top stories" doesn't.</summary>
    public static bool IsOnlyAPlace(string? raw) => LayoutOf(raw) is not null && Words(raw).All(PlaceWords.Contains);

    /// <summary>What a model writes for it: "left", "top_right".</summary>
    public static string Key(WindowTileLayout layout) => layout switch
    {
        WindowTileLayout.LeftHalf => "left",
        WindowTileLayout.RightHalf => "right",
        WindowTileLayout.TopHalf => "top",
        WindowTileLayout.BottomHalf => "bottom",
        WindowTileLayout.TopLeft => "top_left",
        WindowTileLayout.TopRight => "top_right",
        WindowTileLayout.BottomLeft => "bottom_left",
        WindowTileLayout.BottomRight => "bottom_right",
        WindowTileLayout.FullScreen => "full_screen",
        _ => "maximize"
    };

    /// <summary>The words that name this place. A model may well write a place that nobody has said yet.</summary>
    public static string[] OwnWords(WindowTileLayout layout) => IsWholeScreen(layout) ? [] : Key(layout).Split('_');

    public static bool IsWholeScreen(WindowTileLayout layout) => layout is WindowTileLayout.Maximize or WindowTileLayout.FullScreen;

    /// <summary>Whether the words say "full screen" and not only that something should fill it.</summary>
    public static bool IsFullScreen(string? said)
    {
        string[] words = Words(said);
        return (words.Contains("fullscreen") || words.Zip(words.Skip(1)).Any(static w => w is ("full", "screen")))
            && !words.Any(static w => w is "max" or "maximize" or "maximise" or "fill" or "zoom");
    }

    /// <summary>How often each word was said.</summary>
    public static Dictionary<string, int> WordCounts(string said) => Words(said).GroupBy(static w => w).ToDictionary(static g => g.Key, static g => g.Count());

    public static bool IsFull(string word) => word is "max" or "maximize" or "maximise" or "full" or "fill" or "zoom" or "fullscreen";

    private static bool IsRight(WindowTileLayout layout) => layout is WindowTileLayout.RightHalf or WindowTileLayout.TopRight or WindowTileLayout.BottomRight;
    private static bool IsBottom(WindowTileLayout layout) => layout is WindowTileLayout.BottomHalf or WindowTileLayout.BottomLeft or WindowTileLayout.BottomRight;
    private static bool IsCorner(WindowTileLayout layout) => layout is WindowTileLayout.TopLeft or WindowTileLayout.TopRight or WindowTileLayout.BottomLeft or WindowTileLayout.BottomRight;

    /// <summary>Where the window belongs in <paramref name="area"/>, the screen without the taskbar and panels.</summary>
    public static RectD FrameIn(WindowTileLayout layout, RectD area)
    {
        double halfWidth = Math.Floor(area.Width / 2), halfHeight = Math.Floor(area.Height / 2);
        var frame = area;
        if (layout is WindowTileLayout.LeftHalf or WindowTileLayout.RightHalf || IsCorner(layout))
            frame = IsRight(layout) ? frame with { X = area.X + halfWidth, Width = area.Width - halfWidth } : frame with { Width = halfWidth };
        if (layout is WindowTileLayout.TopHalf or WindowTileLayout.BottomHalf || IsCorner(layout))
            frame = IsBottom(layout) ? frame with { Y = area.Y + halfHeight, Height = area.Height - halfHeight } : frame with { Height = halfHeight };
        return frame;
    }

    public static string Place(WindowTileLayout layout) => layout switch
    {
        WindowTileLayout.Maximize => "across the screen",
        WindowTileLayout.FullScreen => "in full screen",
        _ when IsCorner(layout) => $"in the {Key(layout).Replace('_', ' ')} corner",
        _ => $"on the {Key(layout)} half"
    };

    /// <summary>Benson is only the bar at the top of the screen, so there is nothing of its own to put on a side.</summary>
    public static bool IsBenson(string? target) => target?.Trim().ToLowerInvariant() is "benson" or "benson.exe" or "jarvis";

    private static bool Fits(RectD frame, RectD wanted) =>
        Math.Abs(frame.Left - wanted.Left) <= Tolerance && Math.Abs(frame.Right - wanted.Right) <= Tolerance &&
        Math.Abs(frame.Top - wanted.Top) <= Tolerance && Math.Abs(frame.Bottom - wanted.Bottom) <= Tolerance;

    /// <summary>On the side it was asked to be on, whatever its size.</summary>
    private static bool IsInPlace(RectD frame, WindowTileLayout layout, RectD area)
    {
        var wanted = FrameIn(layout, area);
        bool isAcross = IsRight(layout)
            ? Math.Abs(frame.Right - area.Right) <= Tolerance || Math.Abs(frame.Left - wanted.Left) <= Tolerance && frame.Right <= area.Right + Tolerance
            : Math.Abs(frame.Left - area.Left) <= Tolerance;
        bool isDown = IsBottom(layout)
            ? Math.Abs(frame.Bottom - area.Bottom) <= Tolerance || Math.Abs(frame.Top - wanted.Top) <= Tolerance && frame.Bottom <= area.Bottom + Tolerance
            : Math.Abs(frame.Top - area.Top) <= Tolerance;
        return isAcross && isDown;
    }

    public static async Task<ArrangeOutcome> RunAsync(WindowTileLayout layout, IArrangedWindow window)
    {
        if (window.State() is not { } now) return new(ArrangeResult.NoWindow);
        if (now.IsMinimized)
        {
            // Minimized it takes a new frame without showing it, so it comes back first.
            window.BringBack();
            for (int i = 0; i < 20 && now.IsMinimized; i++)
            {
                await window.PauseAsync(100).ConfigureAwait(false);
                now = window.State() ?? now;
            }
        }
        if (layout == WindowTileLayout.FullScreen) return now.IsFullScreen ? new(ArrangeResult.Arranged) : await GoFullScreenAsync(window).ConfigureAwait(false);
        bool wasFullScreen = now.IsFullScreen;
        if (wasFullScreen)
        {
            if (!await LeaveFullScreenAsync(window).ConfigureAwait(false)) return new(ArrangeResult.StillFullScreen);
            now = window.State() ?? now;
        }

        var area = now.Area;
        var wanted = FrameIn(layout, area);
        for (int attempt = 1; attempt <= Tries; attempt++)
        {
            // The system has keys for the left, the right and the whole screen only.
            if (attempt == Tries && layout is (WindowTileLayout.LeftHalf or WindowTileLayout.RightHalf or WindowTileLayout.Maximize)) window.TileWithSystem(layout);
            else window.Place(wanted);
            if (await SettleAsync(layout, area, window).ConfigureAwait(false) is not { } settled) return new(ArrangeResult.NoWindow);
            now = settled;
            if (Fits(now.Frame, wanted)) return new(ArrangeResult.Arranged, LeftFullScreen: wasFullScreen);
            // One that went to the edge for its size was asked for the right size there as well.
            bool isAtTheEdge = CornerOf(now.Frame, layout, area) != (wanted.X, wanted.Y);
            if ((attempt > 1 || isAtTheEdge) && IsInPlace(now.Frame, layout, area)) return new(ArrangeResult.OwnSize, now.Frame);
        }
        return new(ArrangeResult.DidNotMove, now.Frame);
    }

    /// <summary>Takes the window out of full screen. False when it stays in it.</summary>
    public static Task<bool> LeaveFullScreenAsync(IArrangedWindow window) =>
        ChangesAsync(window, static w => { w.LeaveFullScreen(); return true; }, isFullScreen: false);

    /// <summary>A window that has no full screen fills the screen.</summary>
    private static async Task<ArrangeOutcome> GoFullScreenAsync(IArrangedWindow window)
    {
        if (await ChangesAsync(window, static w => w.EnterFullScreen(), isFullScreen: true).ConfigureAwait(false)) return new(ArrangeResult.Arranged);
        var filled = await RunAsync(WindowTileLayout.Maximize, window).ConfigureAwait(false);
        return filled.Worked ? new(ArrangeResult.OnlyFills) : filled;
    }

    /// <param name="ask">False when the window cannot do it.</param>
    private static async Task<bool> ChangesAsync(IArrangedWindow window, Func<IArrangedWindow, bool> ask, bool isFullScreen)
    {
        if (!ask(window)) return false;
        bool isThere = false;
        for (int waited = 0; !isThere;)
        {
            if (waited >= FullScreenMs) return false;
            await window.PauseAsync(100).ConfigureAwait(false);
            waited += 100;
            isThere = window.State() is { } now && now.IsFullScreen == isFullScreen;
            // Asked while the window was still coming forward, it is ignored: ask again.
            if (!isThere && waited % AskAgainMs == 0) ask(window);
        }
        return true;
    }

    /// <summary>Where a window of this size begins. One that does not get smaller ends at the edge of its side, not beyond the screen.</summary>
    private static (double X, double Y) CornerOf(RectD frame, WindowTileLayout layout, RectD area)
    {
        var wanted = FrameIn(layout, area);
        return (IsRight(layout) && frame.Width > wanted.Width + 1 ? Math.Max(area.X, area.Right - frame.Width) : wanted.X,
            IsBottom(layout) && frame.Height > wanted.Height + 1 ? Math.Max(area.Y, area.Bottom - frame.Height) : wanted.Y);
    }

    /// <summary>
    /// Reads the frame until it fits, and once more a moment later: some apps put their window back. Meanwhile the place follows
    /// the size that the window takes.
    /// </summary>
    private static async Task<WindowPlacement?> SettleAsync(WindowTileLayout layout, RectD area, IArrangedWindow window)
    {
        var wanted = FrameIn(layout, area);
        var asked = (wanted.X, wanted.Y);
        var last = window.State();
        for (int i = 0; i < 6; i++)
        {
            if (last is { } state)
            {
                var corner = CornerOf(state.Frame, layout, area);
                if (Math.Abs(corner.X - asked.X) > 1 || Math.Abs(corner.Y - asked.Y) > 1)
                {
                    window.Place(wanted with { X = corner.X, Y = corner.Y });
                    asked = corner;
                }
                else if (Fits(state.Frame, wanted))
                {
                    await window.PauseAsync(120).ConfigureAwait(false);
                    if (window.State() is not { } again) return state;
                    if (Fits(again.Frame, wanted)) return again;
                    last = again;
                }
            }
            await window.PauseAsync(50).ConfigureAwait(false);
            last = window.State() ?? last;
        }
        return last;
    }
}

/// <summary>The window being arranged, and what can be done to it.</summary>
internal interface IArrangedWindow
{
    /// <summary>Null when it is gone.</summary>
    WindowPlacement? State();
    void BringBack();
    void LeaveFullScreen();
    /// <summary>False when the window has no full screen.</summary>
    bool EnterFullScreen();
    void Place(RectD frame);
    /// <summary>The system's own tiling, for a window that ignores a direct move.</summary>
    void TileWithSystem(WindowTileLayout layout);
    Task PauseAsync(int ms);
}

/// <summary>A real window.</summary>
internal sealed class LiveWindow(IAccessibilityEngine ax, IInputInjector input, RunningAppInfo app, CancellationToken ct) : IArrangedWindow
{
    /// <summary>
    /// Programs besides the browsers that go into full screen with F11. Elsewhere that key does other things: Excel makes a chart
    /// of it.
    /// </summary>
    private static readonly HashSet<string> GoFullScreenWithF11 = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "windowsterminal", "code", "photos", "microsoft.photos", "mspaint", "notepad++"
    };

    private readonly IntPtr window = app.MainWindowHandle;
    private int _keysPressed;

    private bool IsInFront => ax.GetFrontmostApp().MainWindowHandle == window;

    public WindowPlacement? State() => ax.PlacementOf(window);

    public void BringBack() => ax.ActivateWindow(window);

    public void LeaveFullScreen()
    {
        if (ax.LeaveFullScreen(window)) return;
        // Windows has no way to ask for this. The key goes to the app in front, so it is pressed only there.
        if (!IsInFront) ax.ActivateWindow(window);
        // F11 is for a browser or an editor in full screen, Escape for a video or a presentation.
        else input.PressKey(_keysPressed++ % 2 == 0 ? "f11" : "escape");
    }

    public bool EnterFullScreen()
    {
        if (ax.EnterFullScreen(window)) return true;
        if (!JarvisOrchestrator.IsBrowser(app) && !GoFullScreenWithF11.Contains(PrivacyAppPolicy.NormalizeProcessName(app.ProcessName))) return false;
        if (!IsInFront) ax.ActivateWindow(window);
        else input.PressKey("f11");
        return true;
    }

    public void Place(RectD frame) => ax.PlaceWindow(window, frame);

    public void TileWithSystem(WindowTileLayout layout)
    {
        // The shortcut goes to the app in front.
        if (IsInFront) input.PressHotkey(["win", layout switch { WindowTileLayout.LeftHalf => "left", WindowTileLayout.RightHalf => "right", _ => "up" }]);
    }

    public Task PauseAsync(int ms) => Task.Delay(ms, ct);
}
