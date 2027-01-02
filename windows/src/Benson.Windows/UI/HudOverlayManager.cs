using System.ComponentModel;
using System.Diagnostics;
using Benson.Core.Brain;
using Benson.Core.Ink;
using Benson.Core.Models;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfAnim = System.Windows.Media.Animation;
using WpfControls = System.Windows.Controls;
using WpfDocuments = System.Windows.Documents;
using WpfEffects = System.Windows.Media.Effects;
using WpfMedia = System.Windows.Media;
using WpfShapes = System.Windows.Shapes;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>
/// Per-monitor click-through transparent HUD overlay manager:
/// 1. Benson's drawings, as ink (<see cref="InkView"/>)
/// 2. Guide Mode pulsing sky-blue ring + directional arrow + pure-black "k/N · label" badge
/// 3. Pre-Flight amber spotlight rounded rectangle + warning badge over PendingConfirmation.TargetRect
/// 4. Lockstep custom cursor arrow + aura + click ripple (isolated to CursorOverlayState for 60 Hz glides)
/// 5. Adaptive TypewriterReplyCard (~200 chars/sec, suppressed while PendingConfirmation != null)
/// Automatically hides each monitor's window 360 ms after becoming empty.
/// </summary>
public sealed class HudOverlayManager : IDisposable
{
    private const double ReplyShadowPad = 18.0;
    /// <summary>
    /// The reply card is always the top bar's width: it no longer hugs short replies or widens as text
    /// streams in.
    /// </summary>
    private const double MaxReplyCardWidth = StatusPillWindow.ReadyBarWidth;
    /// <summary>A long text in its window, with a tip and a button under it.</summary>
    private const double MaxReplyCardHeight = 420.0;

    private readonly AppState _appState;
    private readonly GuideModeController _guide;
    private readonly WpfThreading.Dispatcher _dispatcher;
    private readonly List<MonitorOverlay> _overlays = [];
    private readonly OverlayWindow _replyWindow;
    private readonly TypewriterReplyCard _replyCard;
    private readonly InkHand _hand;
    private readonly InkHandle _inkHandle;

    private IReadOnlyList<HUDDrawing>? _lastDrawings;
    private string? _lastReplyText;
    private PointD? _lastReplyAnchor;
    private RectD? _lastReplyAvoidRect;
    private bool _lastReplyLight;
    private bool _lastReplyStreaming;
    private string? _lastReplyActionLabel;
    private string? _lastReplyTip;
    private bool _lastStatusWidgetActive;
    private TopBarPlace? _lastBarPlace;
    private bool _lastHasPip;
    private double _lastDropRoom;
    private PendingConfirmation? _lastPending;
    private Guid? _lastGuideStepId;
    private string _lastGuideProgress = string.Empty;
    /// <summary>Where the card was placed last, on its screen.</summary>
    private RectD? _lastReplyCard;
    private bool _hasLockedReplySurface;
    private string _lockedReplyBaseText = string.Empty;
    private bool _disposed;

    /// <param name="isActing">Benson uses the mouse itself.</param>
    public HudOverlayManager(AppState appState, GuideModeController guide, WpfThreading.Dispatcher? dispatcher = null, Func<bool>? isActing = null)
    {
        _appState = appState;
        _guide = guide;
        _dispatcher = dispatcher ?? Wpf.Application.Current?.Dispatcher ?? WpfThreading.Dispatcher.CurrentDispatcher;

        _replyCard = new TypewriterReplyCard(
            _dispatcher,
            paused => _appState.SetReplyHoverPaused(paused),
            () => _appState.DismissReply(),
            () => _appState.InvokeReplyAction());
        _replyCard.Root.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
        _replyCard.Root.VerticalAlignment = Wpf.VerticalAlignment.Top;

        _replyWindow = new OverlayWindow
        {
            Title = "Benson Reply",
            Width = 100,
            Height = 60,
            AllowsTransparency = true,
            WindowStyle = Wpf.WindowStyle.None,
            Background = WpfHelpers.TransparentBrush,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = Wpf.ResizeMode.NoResize,
            Focusable = false,
            Content = new WpfControls.Border
            {
                Padding = new Wpf.Thickness(ReplyShadowPad),
                Background = WpfHelpers.TransparentBrush,
                Child = _replyCard.Root
            }
        };
        _replyWindow.DpiChangedCallback = () =>
        {
            if (!_disposed)
                WpfHelpers.SetStealthExcludeFromCapture(_replyWindow, _appState.StealthOnScreenShare);
        };
        WpfHelpers.ApplyOverlayWindowStyles(_replyWindow, clickThrough: false, noActivate: true);
        WpfHelpers.SetStealthExcludeFromCapture(_replyWindow, _appState.StealthOnScreenShare);
        WpfHelpers.EnsureWindowHandle(_replyWindow);
        _hand = new InkHand(appState, InkSheetAt, InkView.TextSize, isActing ?? (() => false));
        _hand.ChosenChanged += ShowChosen;
        _inkHandle = new InkHandle(_hand, _dispatcher);

        _appState.PropertyChanged += OnAppStatePropertyChanged;
        _appState.DrawingsChanged += OnDrawingsChanged;
        _appState.Drop.Changed += RefreshDrawingsAndReply;
        _appState.CursorOverlay.PropertyChanged += OnCursorPropertyChanged;
        _guide.StateChanged += OnGuideStateChanged;

        RebuildOverlays();
    }

    /// <summary>Where an image shows, in pixels, and where it does so right under the bar.</summary>
    public Func<RectD?> ImageRect { get; set; } = static () => null;
    public Func<RectD?> ImageUnderBar { get; set; } = static () => null;

    /// <summary>The image came, went or moved: a reply that shows is placed anew.</summary>
    public void KeepOffImage() => RunOnUi(() =>
    {
        _lastBarPlace = null;
        RefreshDrawingsAndReplyCore();
    });

    public void RebuildOverlays()
    {
        RunOnUi(RebuildOverlaysCore);
    }

    public void RefreshDrawingsAndReply()
    {
        RunOnUi(RefreshDrawingsAndReplyCore);
    }

    public void RefreshCursor()
    {
        RunOnUi(RefreshCursorCore);
    }

    private void RunOnUi(Action action)
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action);
    }

    private void OnAppStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppState.StealthOnScreenShare):
                RunOnUi(() =>
                {
                    bool stealth = _appState.StealthOnScreenShare;
                    foreach (var ov in _overlays)
                        WpfHelpers.SetStealthExcludeFromCapture(ov.Window, stealth);
                    WpfHelpers.SetStealthExcludeFromCapture(_replyWindow, stealth);
                });
                break;

            case nameof(AppState.Drawings):
            case nameof(AppState.ReplyText):
            case nameof(AppState.IsReplyOnlySpoken):
            case nameof(AppState.ReplyAnchorPoint):
            case nameof(AppState.TopBarPlace):
            case nameof(AppState.ReplyAvoidRect):
            case nameof(AppState.ReplyUseLightSurface):
            case nameof(AppState.IsReplyStreaming):
            case nameof(AppState.ReplyActionLabel):
            case nameof(AppState.ReplyTip):
            case nameof(AppState.PendingConfirmation):
            case nameof(AppState.AnsweredQuestion):
            case nameof(AppState.Phase):
            case nameof(AppState.IsScreenRecording):
            case nameof(AppState.ScreenRecordingCountdown):
            case nameof(AppState.CanUndoLastTask):
            case nameof(AppState.BackgroundPipThumbnail):
                RefreshDrawingsAndReply();
                break;
        }
    }

    private void OnDrawingsChanged() => RefreshDrawingsAndReply();
    private void OnGuideStateChanged() => RefreshDrawingsAndReply();

    private void OnCursorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CursorOverlayState.AgentCursorPoint) or nameof(CursorOverlayState.AgentCursorClickTick))
            RefreshCursor();
    }

    private void RebuildOverlaysCore()
    {
        if (_disposed) return;

        foreach (var ov in _overlays) ov.Dispose();
        _overlays.Clear();

        var screens = WpfHelpers.GetAllScreensInfo();
        foreach (var screen in screens)
        {
            _overlays.Add(new MonitorOverlay(screen, _appState, _dispatcher));
        }

        // Force full layer sync on new windows
        _lastDrawings = null;
        _lastReplyText = null;
        _lastPending = null;
        _lastGuideStepId = null;

        RefreshDrawingsAndReplyCore();
        RefreshCursorCore();
    }

    private void RefreshDrawingsAndReplyCore()
    {
        if (_disposed || _overlays.Count == 0) return;

        var drawings = _appState.Drawings is var all && all.Any(item => item.IsAway) ? [.. all.Where(item => !item.IsAway)] : all;
        var pending = _appState.PendingConfirmation;
        var replyText = _appState.QuestionOnScreen is null ? _appState.ReplyCardText : null;
        var replyAnchor = _appState.ReplyAnchorPoint;
        var replyAvoidRect = _appState.ReplyAvoidRect;
        var replyLight = _appState.ReplyUseLightSurface;
        var replyStreaming = _appState.IsReplyStreaming;
        var replyActionLabel = _appState.ReplyActionLabel;
        var replyTip = _appState.ReplyTip;
        var guideStep = _guide.CurrentStep;
        var guideProgress = _guide.StepProgressLabel;
        var statusActive = IsStatusWidgetActive();
        var hasPip = _appState.BackgroundPipThumbnail is { Length: > 0 };
        var dropRoom = BarDrop.Rows(_appState.Drop.Shown.Items).Count * (BarDrop.Tile + BarDrop.Gap);
        // Room between the card and the top bar, and for the preview of the background tab and what was dropped on the bar, which are there too.
        var barGap = (hasPip ? 190.0 : 10.0) + dropRoom;

        bool drawingsDirty = !ReferenceEquals(drawings, _lastDrawings);
        bool guideDirty = guideStep?.Id != _lastGuideStepId || !string.Equals(guideProgress, _lastGuideProgress, StringComparison.Ordinal);
        bool pendingDirty = !Equals(pending, _lastPending);
        bool replyDirty = drawingsDirty
                          || !string.Equals(replyText, _lastReplyText, StringComparison.Ordinal)
                          || replyAnchor != _lastReplyAnchor
                          || replyAvoidRect != _lastReplyAvoidRect
                          || replyLight != _lastReplyLight
                          || replyStreaming != _lastReplyStreaming
                          || !string.Equals(replyActionLabel, _lastReplyActionLabel, StringComparison.Ordinal)
                          || !string.Equals(replyTip, _lastReplyTip, StringComparison.Ordinal)
                          || statusActive != _lastStatusWidgetActive
                          || _appState.TopBarPlace != _lastBarPlace
                          || hasPip != _lastHasPip
                          || dropRoom != _lastDropRoom;

        _lastDrawings = drawings;
        _lastGuideStepId = guideStep?.Id;
        _lastGuideProgress = guideProgress;
        _lastPending = pending;
        _lastReplyText = replyText;
        _lastReplyAnchor = replyAnchor;
        _lastReplyAvoidRect = replyAvoidRect;
        _lastReplyLight = replyLight;
        _lastReplyStreaming = replyStreaming;
        _lastReplyActionLabel = replyActionLabel;
        _lastReplyTip = replyTip;
        _lastStatusWidgetActive = statusActive;
        _lastBarPlace = _appState.TopBarPlace;
        _lastHasPip = hasPip;
        _lastDropRoom = dropRoom;

        foreach (var ov in _overlays)
        {
            if (drawingsDirty) ov.UpdateDrawings(drawings);
            if (guideDirty) ov.UpdateGuideStep(guideStep, guideProgress);
            if (pendingDirty) ov.UpdateSpotlight(pending);
            ov.UpdateVisibility();
        }

        _inkHandle.Follow(drawings.Count > 0);
        if (drawingsDirty) ShowChosen();

        if (replyDirty)
            UpdateReplyWindow(replyText, replyAnchor, replyAvoidRect, replyLight, replyStreaming, replyActionLabel, [.. drawings.Select(item => item.Placed)], statusActive, barGap);
    }

    /// <summary>The outline and the X of the drawing that the user has clicked on.</summary>
    private void ShowChosen()
    {
        foreach (var overlay in _overlays) overlay.Choose(_hand.ChosenOn(overlay.Screen.PhysicalBounds));
    }

    /// <summary>The ink on the display at a point, unless the bar or a reply is there.</summary>
    private InkSheet? InkSheetAt(PointD p)
    {
        if (_appState.TopBarPlace is { } place && place.WithList.Contains(p) || ImageRect()?.Contains(p) == true) return null;
        if (_overlays.FirstOrDefault(overlay => overlay.Screen.PhysicalBounds.Contains(p)) is not { } here) return null;
        double pad = ReplyShadowPad * here.Screen.DpiScale;
        if (_replyWindow.IsVisible && WpfHelpers.GetWindowPhysicalBounds(_replyWindow).InsetBy(pad, pad).Contains(p)) return null;
        return here.InkSheet;
    }

    private void UpdateReplyWindow(
        string? replyText,
        PointD? anchor,
        RectD? avoidRect,
        bool useLightSurface,
        bool isStreaming,
        string? actionLabel,
        IReadOnlyList<HUDDrawing> drawings,
        bool statusActive,
        double barGap)
    {
        if (string.IsNullOrWhiteSpace(replyText) || _overlays.Count == 0)
        {
            _replyCard.Reset();
            _hasLockedReplySurface = false;
            _lockedReplyBaseText = string.Empty;
            _appState.SetReplyHoverPaused(false);
            if (_replyWindow.IsVisible) _replyWindow.Hide();
            return;
        }

        ScreenDipInfo? target = null;
        if (anchor is { } a)
        {
            foreach (var ov in _overlays)
            {
                if (ov.Screen.PhysicalBounds.Contains(a))
                {
                    target = ov.Screen;
                    break;
                }
            }
        }
        if (target is null && drawings.Count > 0)
        {
            var first = drawings[0];
            foreach (var ov in _overlays)
            {
                if (ov.Screen.PhysicalBounds.InsetBy(-80 * ov.Screen.DpiScale, -80 * ov.Screen.DpiScale).Contains(first.X, first.Y))
                {
                    target = ov.Screen;
                    break;
                }
            }
        }
        if (target is null && anchor is null && avoidRect is { } av && !av.IsEmpty)
        {
            foreach (var ov in _overlays)
            {
                if (!ov.Screen.PhysicalBounds.Intersect(av).IsEmpty)
                {
                    target = ov.Screen;
                    break;
                }
            }
        }
        var barPlace = _appState.TopBarPlace;
        var screen = target ?? _overlays.FirstOrDefault(o => o.Screen.Key == barPlace?.Screen.Key)?.Screen
            ?? _overlays.FirstOrDefault(o => o.Screen.IsPrimary)?.Screen ?? _overlays[0].Screen;

        var currentReply = replyText!;
        bool isContinuation = !string.IsNullOrEmpty(_lockedReplyBaseText)
                              && (currentReply.StartsWith(_lockedReplyBaseText, StringComparison.Ordinal)
                                  || _lockedReplyBaseText.StartsWith(currentReply, StringComparison.Ordinal));
        if (!isContinuation)
            _hasLockedReplySurface = false;
        _lockedReplyBaseText = currentReply;

        _replyCard.SetText(currentReply, useLightSurface, _appState.KeepsStill, actionLabel, _appState.ReplyTip);
        _replyCard.Root.Measure(new Wpf.Size(MaxReplyCardWidth, MaxReplyCardHeight));
        double cardW = MaxReplyCardWidth;
        double cardH = Math.Clamp(_replyCard.Root.DesiredSize.Height, 36.0, MaxReplyCardHeight);

        RectD? bar = statusActive && barPlace is { } place && place.Screen.Key == screen.Key ? screen.ToLocalDipRect(place.WithList) : null;
        var (localLeft, localTop) = ClampedReplyTopLeft(screen, drawings, anchor, avoidRect, cardW, cardH, bar, barPlace?.OpensAbove == true, barGap);
        // It is where people look for it, unless there is ink or an image.
        var ink = _overlays.FirstOrDefault(o => o.Screen.Key == screen.Key)?.InkAreas ?? [];
        if (ImageUnderBar() is { } image && screen.PhysicalBounds.Contains(image.Center)) ink = [.. ink, screen.ToLocalDipRect(image)];
        var card = new RectD(localLeft, localTop, cardW, cardH);
        if (ink.Count > 0)
        {
            double workLeft = screen.DipWorkArea.X - screen.DipBounds.X, workTop = screen.DipWorkArea.Y - screen.DipBounds.Y;
            var area = new RectD(workLeft + 16, workTop + 16, screen.DipWorkArea.Width - 32, screen.DipWorkArea.Height - 32);
            (localLeft, localTop) = InkRoom.Near(card, bar is { } over ? [.. ink, over] : ink, area, isContinuation ? _lastReplyCard : null);
            card = card with { X = localLeft, Y = localTop };
        }
        _lastReplyCard = card;
        double scale = screen.DpiScale;
        var cardPhys = new RectD(
            screen.PhysicalBounds.X + localLeft * scale,
            screen.PhysicalBounds.Y + localTop * scale,
            cardW * scale,
            cardH * scale);

        // Lock dark/light surface polarity ONCE before showing the reply so a visible card never flips mid-display.
        if (!_hasLockedReplySurface)
        {
            _hasLockedReplySurface = true;
            _appState.RefreshReplySurfaceLuminance(cardPhys);
            bool lockedLight = _appState.ReplyUseLightSurface;
            if (lockedLight != useLightSurface)
            {
                useLightSurface = lockedLight;
                _lastReplyLight = lockedLight;
                _replyCard.SetText(currentReply, useLightSurface, _appState.KeepsStill, actionLabel, _appState.ReplyTip);
            }
        }

        var winPhys = new RectD(
            screen.PhysicalBounds.X + (localLeft - ReplyShadowPad) * scale,
            screen.PhysicalBounds.Y + (localTop - ReplyShadowPad) * scale,
            (cardW + ReplyShadowPad * 2.0) * scale,
            (cardH + ReplyShadowPad * 2.0) * scale);

        _replyWindow.Width = cardW + ReplyShadowPad * 2.0;
        _replyWindow.Height = cardH + ReplyShadowPad * 2.0;
        if (!_replyWindow.IsVisible)
        {
            WpfHelpers.SetWindowPhysicalBounds(_replyWindow, winPhys);
            _replyWindow.Show();
            WpfHelpers.SetWindowPhysicalBounds(_replyWindow, winPhys);
            WpfHelpers.SetStealthExcludeFromCapture(_replyWindow, _appState.StealthOnScreenShare);
            _replyWindow.Topmost = true;
        }
        else
        {
            WpfHelpers.SetWindowPhysicalBounds(_replyWindow, winPhys);
        }
    }

    private static HUDDrawing OnScreen(HUDDrawing item, ScreenDipInfo screen)
    {
        var bounds = screen.PhysicalBounds;
        double scale = screen.DpiScale;
        return item with
        {
            X = (item.X - bounds.X) / scale,
            Y = (item.Y - bounds.Y) / scale,
            EndX = (item.EndX - bounds.X) / scale,
            EndY = (item.EndY - bounds.Y) / scale,
            Width = item.Width / scale,
            Height = item.Height / scale,
            Dragged = new PointD(item.Dragged.X / scale, item.Dragged.Y / scale)
        };
    }

    private static SizeD SizeOf(ScreenDipInfo screen) =>
        new(screen.PhysicalBounds.Width / screen.DpiScale, screen.PhysicalBounds.Height / screen.DpiScale);

    private static RectD DrawingRectLocal(HUDDrawing item, ScreenDipInfo screen)
    {
        var rect = InkPage.AreaOf(OnScreen(item, screen), SizeOf(screen));
        if (string.IsNullOrWhiteSpace(item.Label) || item.Kind is not (HUDDrawingKind.Circle or HUDDrawingKind.Ripple or HUDDrawingKind.Box or HUDDrawingKind.Arrow))
            return rect;
        // Room for the name above it.
        double top = Math.Max(0, rect.Top - 28);
        return new RectD(rect.X, top, rect.Width, rect.Bottom - top);
    }

    private static (double Left, double Top) ClampedReplyTopLeft(
        ScreenDipInfo screen,
        IReadOnlyList<HUDDrawing> drawings,
        PointD? anchor,
        RectD? avoidRect,
        double cardW,
        double cardH,
        RectD? bar,
        bool opensAbove,
        double barGap)
    {
        double waLeft = screen.DipWorkArea.X - screen.DipBounds.X;
        double waTop = screen.DipWorkArea.Y - screen.DipBounds.Y;
        double waRight = waLeft + screen.DipWorkArea.Width;
        double waBottom = waTop + screen.DipWorkArea.Height;

        const double sidePad = 16.0;
        double minX = waLeft + sidePad;
        double maxX = Math.Max(minX, waRight - sidePad - cardW);
        double maxY = Math.Max(waTop + 16.0, waBottom - 16.0 - cardH);
        double pillSafeTop = Math.Min(maxY, bar is { } under && !opensAbove ? under.Bottom + barGap : waTop + 16.0);

        double uMinX = double.MaxValue, uMinY = double.MaxValue, uMaxX = double.MinValue, uMaxY = double.MinValue;
        bool hasUnion = false;
        double pad = 80.0 * screen.DpiScale;
        var expanded = screen.PhysicalBounds.InsetBy(-pad, -pad);
        foreach (var d in drawings)
        {
            if (!expanded.Contains(d.X, d.Y)) continue;
            if (anchor is null) break; // under the bar, clear of the ink
            var r = DrawingRectLocal(d, screen);
            uMinX = Math.Min(uMinX, r.Left);
            uMinY = Math.Min(uMinY, r.Top);
            uMaxX = Math.Max(uMaxX, r.Right);
            uMaxY = Math.Max(uMaxY, r.Bottom);
            hasUnion = true;
        }

        double chosenLeft;
        double chosenTop;
        if (hasUnion)
        {
            double rightSpace = (waRight - sidePad) - uMaxX;
            double leftSpace = uMinX - minX;
            double topGap = uMinY - pillSafeTop;
            double bottomGap = (waBottom - 16.0) - uMaxY;
            double unionMidY = (uMinY + uMaxY) * 0.5;
            double centerLeft = waLeft + (screen.DipWorkArea.Width - cardW) * 0.5;

            if (rightSpace >= cardW + 24.0)
            {
                chosenLeft = uMaxX + 24.0;
                chosenTop = unionMidY - cardH * 0.5;
            }
            else if (leftSpace >= cardW + 24.0)
            {
                chosenLeft = uMinX - 24.0 - cardW;
                chosenTop = unionMidY - cardH * 0.5;
            }
            else if (topGap >= cardH + 16.0)
            {
                chosenLeft = centerLeft;
                chosenTop = uMinY - 16.0 - cardH;
            }
            else if (bottomGap >= cardH + 16.0)
            {
                chosenLeft = centerLeft;
                chosenTop = uMaxY + 16.0;
            }
            else if (topGap >= bottomGap)
            {
                chosenLeft = centerLeft;
                chosenTop = pillSafeTop;
            }
            else
            {
                chosenLeft = centerLeft;
                chosenTop = maxY;
            }
        }
        else if (anchor is { } a && screen.PhysicalBounds.Contains(a))
        {
            var la = screen.ToLocalDip(a.X, a.Y);
            chosenLeft = la.X < screen.DipBounds.Width * 0.5 ? la.X + 20.0 : la.X - cardW - 20.0;
            chosenTop = la.Y - cardH * 0.5;
        }
        else
        {
            RectD? avoidLocal = null;
            if (avoidRect is { } av && !av.IsEmpty && !screen.PhysicalBounds.Intersect(av).IsEmpty)
            {
                var pt = screen.ToLocalDip(av.X, av.Y);
                avoidLocal = new RectD(pt.X, pt.Y, av.Width / screen.DpiScale, av.Height / screen.DpiScale);
            }
            (chosenLeft, chosenTop) = OrchestratorHelpers.UnanchoredReplyTopLeft(
                avoidLocal, cardW, cardH, waLeft, waTop, screen.DipWorkArea.Width, screen.DipWorkArea.Height, pillSafeTop);
        }

        double topMost = Math.Min(waTop + 16.0, maxY);
        if (bar is { } top)
        {
            // Nothing else decides where the card is, so it hangs on the bar.
            bool isOnBar = !hasUnion && anchor is null && Math.Abs(chosenTop - pillSafeTop) < 0.5
                && Math.Abs(chosenLeft - (waLeft + (screen.DipWorkArea.Width - cardW) * 0.5)) < 0.5;
            if (isOnBar) (chosenLeft, chosenTop) = (top.MidX - cardW * 0.5, opensAbove ? top.Top - barGap - cardH : pillSafeTop);
            chosenLeft = Math.Clamp(chosenLeft, minX, maxX);
            bool overlapsBar = chosenLeft < top.MidX + 200.0 && chosenLeft + cardW > top.MidX - 200.0;
            if (overlapsBar && opensAbove) maxY = Math.Max(topMost, Math.Min(maxY, top.Top - barGap - cardH));
            else if (overlapsBar) topMost = pillSafeTop;
        }
        return (Math.Clamp(chosenLeft, minX, maxX), Math.Clamp(chosenTop, topMost, maxY));
    }

    private void RefreshCursorCore()
    {
        if (_disposed || _overlays.Count == 0) return;
        var pt = _appState.CursorOverlay.AgentCursorPoint;
        var clickTick = _appState.CursorOverlay.AgentCursorClickTick;
        foreach (var ov in _overlays)
        {
            ov.UpdateCursor(pt, clickTick);
            ov.UpdateVisibility();
        }
    }

    /// <summary>True while the top bar is on screen, so the reply card sits below it instead of over it.</summary>
    private bool IsStatusWidgetActive()
    {
        return (_appState.AlwaysShowCommandBar && _appState.IsWakeListeningEnabled)
               || _appState.IsMuted
               || _appState.BarLine is not null
               || (_appState.IsSessionAwake && _appState.IsWakeListeningEnabled && !_appState.IsListeningPausedForLock)
               || _appState.Phase is JarvisPhase.Listening or JarvisPhase.Thinking or JarvisPhase.Acting or JarvisPhase.Confirming
               || _appState.IsScreenRecording
               || (_appState.ScreenRecordingCountdown ?? 0) > 0
               || _appState.CanUndoLastTask
               || _guide.IsActive;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _appState.PropertyChanged -= OnAppStatePropertyChanged;
        _appState.DrawingsChanged -= OnDrawingsChanged;
        _appState.Drop.Changed -= RefreshDrawingsAndReply;
        _appState.CursorOverlay.PropertyChanged -= OnCursorPropertyChanged;
        _guide.StateChanged -= OnGuideStateChanged;

        if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
        {
            void Cleanup()
            {
                _inkHandle.Dispose();
                _replyCard.Stop();
                _replyWindow.DpiChangedCallback = null;
                try { _replyWindow.Close(); } catch { }
                foreach (var ov in _overlays) ov.Dispose();
                _overlays.Clear();
            }
            if (_dispatcher.CheckAccess()) Cleanup();
            else _dispatcher.BeginInvoke(Cleanup);
        }
    }

    // MARK: - Per-Monitor Overlay Window

    private sealed class OverlayWindow : Wpf.Window
    {
        public Action? DpiChangedCallback { get; set; }

        protected override void OnDpiChanged(Wpf.DpiScale oldDpi, Wpf.DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            DpiChangedCallback?.Invoke();
        }
    }

    private sealed class MonitorOverlay : IDisposable
    {
        public Wpf.Window Window => _window;
        public ScreenDipInfo Screen { get; }

        private readonly OverlayWindow _window;
        private readonly AppState _appState;

        private readonly InkView _ink = new();
        private readonly InkPageStore _pages = new();
        private readonly WpfControls.Canvas _guideCanvas;
        private readonly WpfControls.Canvas _spotlightCanvas;
        private readonly WpfControls.Canvas _cursorCanvas;

        private readonly WpfControls.Grid _cursorRoot;
        private readonly WpfShapes.Ellipse _cursorRipple;
        private readonly WpfMedia.ScaleTransform _cursorRippleScale;
        private int _lastClickTick;

        private readonly WpfThreading.DispatcherTimer _hideTimer;

        private bool _hasDrawings;
        private bool _hasGuide;
        private bool _hasSpotlight;
        private bool _hasCursor;
        private bool _disposed;

        public MonitorOverlay(ScreenDipInfo screen, AppState appState, WpfThreading.Dispatcher dispatcher)
        {
            Screen = screen;
            _appState = appState;
            _window = new OverlayWindow
            {
                Title = "Benson HUD",
                Left = screen.DipBounds.X,
                Top = screen.DipBounds.Y,
                Width = Math.Max(1, screen.DipBounds.Width),
                Height = Math.Max(1, screen.DipBounds.Height),
                AllowsTransparency = true,
                WindowStyle = Wpf.WindowStyle.None,
                Background = WpfHelpers.TransparentBrush,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                ResizeMode = Wpf.ResizeMode.NoResize,
                Focusable = false,
                IsHitTestVisible = false
            };
            _window.DpiChangedCallback = () =>
            {
                if (!_disposed)
                    WpfHelpers.SetStealthExcludeFromCapture(_window, _appState.StealthOnScreenShare);
            };

            WpfHelpers.ApplyOverlayWindowStyles(Window, clickThrough: true, noActivate: true);
            WpfHelpers.SetStealthExcludeFromCapture(Window, _appState.StealthOnScreenShare);

            var root = new WpfControls.Grid
            {
                IsHitTestVisible = false,
                ClipToBounds = true
            };

            _guideCanvas = new WpfControls.Canvas { IsHitTestVisible = false };
            _spotlightCanvas = new WpfControls.Canvas { IsHitTestVisible = false };
            _cursorCanvas = new WpfControls.Canvas { IsHitTestVisible = false };

            (_cursorRoot, _cursorRipple, _cursorRippleScale) = BuildCursorVisual();
            _cursorRoot.Visibility = Wpf.Visibility.Collapsed;
            _cursorCanvas.Children.Add(_cursorRoot);

            root.Children.Add(_ink);
            root.Children.Add(_guideCanvas);
            root.Children.Add(_spotlightCanvas);
            root.Children.Add(_cursorCanvas);
            Window.Content = root;

            _hideTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Normal, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(360)
            };
            _hideTimer.Tick += (_, _) =>
            {
                _hideTimer.Stop();
                if (_disposed || NeedsVisibility) return;
                if (Window.IsVisible) Window.Hide();
            };

            WpfHelpers.EnsureWindowHandle(Window);
            WpfHelpers.SetWindowPhysicalBounds(Window, screen.PhysicalBounds);
        }

        private bool NeedsVisibility => _hasDrawings || _hasGuide || _hasSpotlight || _hasCursor;

        public void UpdateVisibility()
        {
            if (_disposed) return;
            if (NeedsVisibility)
            {
                _hideTimer.Stop();
                if (!Window.IsVisible)
                {
                    WpfHelpers.SetWindowPhysicalBounds(Window, Screen.PhysicalBounds);
                    Window.Show();
                    WpfHelpers.SetStealthExcludeFromCapture(Window, _appState.StealthOnScreenShare);
                    Window.Topmost = true;
                }
            }
            else if (Window.IsVisible && !_hideTimer.IsEnabled)
            {
                _hideTimer.Start();
            }
        }

        public void UpdateDrawings(IReadOnlyList<HUDDrawing> drawings)
        {
            var bounds = Screen.PhysicalBounds;
            double scale = Screen.DpiScale;
            var around = bounds.InsetBy(-80 * scale, -80 * scale);
            var here = drawings.Where(item => around.Contains(item.X, item.Y) || around.Contains(item.Placed.X, item.Placed.Y)).Select(item => OnScreen(item, Screen)).ToList();
            double? Luminance(RectD r) => _appState.RegionLuminanceSampler?.Invoke(
                new RectD(bounds.X + r.X * scale, bounds.Y + r.Y * scale, r.Width * scale, r.Height * scale));

            _hasDrawings = here.Count > 0;
            RectD? bar = _appState.TopBarPlace is { } place && place.Screen.Key == Screen.Key ? Screen.ToLocalDipRect(place.WithList) : null;
            if (_pages.Update(here, SizeOf(Screen), InkView.TextSize, Luminance, bar))
                _ink.Show(_pages.Page, _pages.CameFrom, _appState.KeepsStill);
        }

        public void Choose(IReadOnlySet<Guid> items) => _ink.Choose(items, SizeOf(Screen));

        /// <summary>The room that the ink takes on this screen.</summary>
        public IReadOnlyList<RectD> InkAreas => _pages.Page.Areas;

        public InkSheet InkSheet => new(_pages.Page, Screen.PhysicalBounds, Screen.DpiScale, _ink.Drag);

        public void UpdateGuideStep(GuideStepItem? step, string progressLabel)
        {
            _guideCanvas.Children.Clear();
            double scale = Screen.DpiScale;
            if (step is null || !Screen.PhysicalBounds.InsetBy(-80 * scale, -80 * scale).Contains(step.Center))
            {
                _hasGuide = false;
                return;
            }
            _hasGuide = true;

            var localRect = Screen.ToLocalDipRect(step.Rect);
            double lw = Math.Max(44, localRect.Width);
            double lh = Math.Max(36, localRect.Height);
            double lx = localRect.X;
            double ly = localRect.Y;
            double midX = lx + lw * 0.5;
            double midY = ly + lh * 0.5;
            double ringW = lw + 18;
            double ringH = lh + 16;

            var skyBlue = WpfMedia.Color.FromRgb(99, 179, 255);
            var skyBrush = WpfHelpers.BrushOf(skyBlue);

            var ringScale = new WpfMedia.ScaleTransform(1.0, 1.0, ringW * 0.5, ringH * 0.5);
            var ring = new WpfShapes.Path
            {
                Data = InkView.GeometryOf([new InkPen(step.Id).Circle(new RectD(0, 0, ringW, ringH))]),
                Fill = skyBrush,
                RenderTransform = ringScale
            };
            WpfControls.Canvas.SetLeft(ring, midX - ringW * 0.5);
            WpfControls.Canvas.SetTop(ring, midY - ringH * 0.5);

            var ease = new WpfAnim.SineEase { EasingMode = WpfAnim.EasingMode.EaseInOut };
            var dur = new Wpf.Duration(TimeSpan.FromSeconds(1.05));
            ring.BeginAnimation(Wpf.UIElement.OpacityProperty, new WpfAnim.DoubleAnimation(0.95, 0.55, dur) { AutoReverse = true, RepeatBehavior = WpfAnim.RepeatBehavior.Forever, EasingFunction = ease });
            ringScale.BeginAnimation(WpfMedia.ScaleTransform.ScaleXProperty, new WpfAnim.DoubleAnimation(0.99, 1.08, dur) { AutoReverse = true, RepeatBehavior = WpfAnim.RepeatBehavior.Forever, EasingFunction = ease });
            ringScale.BeginAnimation(WpfMedia.ScaleTransform.ScaleYProperty, new WpfAnim.DoubleAnimation(0.99, 1.08, dur) { AutoReverse = true, RepeatBehavior = WpfAnim.RepeatBehavior.Forever, EasingFunction = ease });
            _guideCanvas.Children.Add(ring);

            bool badgeAbove = ly > 96;
            double badgeY = badgeAbove ? Math.Max(38, ly - 46) : Math.Min(Screen.DipBounds.Height - 46, ly + lh + 46);
            double arrowStartY = badgeAbove ? badgeY + 18 : badgeY - 18;
            double arrowEndY = badgeAbove ? ly - 8 : ly + lh + 8;

            var arrow = new WpfShapes.Path
            {
                Data = InkView.GeometryOf(new InkPen(step.Id, 7).Arrow(new PointD(midX, arrowStartY), new PointD(midX, arrowEndY))),
                Fill = skyBrush
            };
            _guideCanvas.Children.Add(arrow);

            var row = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal };
            row.Children.Add(new WpfControls.TextBlock
            {
                Text = progressLabel,
                FontFamily = WpfHelpers.DisplayFont,
                FontSize = 12,
                FontWeight = Wpf.FontWeights.Bold,
                Foreground = skyBrush,
                VerticalAlignment = Wpf.VerticalAlignment.Center
            });
            row.Children.Add(new WpfControls.TextBlock
            {
                Text = "\u00B7",
                FontFamily = WpfHelpers.UiFont,
                FontSize = 12,
                FontWeight = Wpf.FontWeights.Bold,
                Foreground = WpfHelpers.HexBrush("#73FFFFFF"),
                Margin = new Wpf.Thickness(6, 0, 6, 0),
                VerticalAlignment = Wpf.VerticalAlignment.Center
            });
            row.Children.Add(new WpfControls.TextBlock
            {
                Text = step.Label,
                FontFamily = WpfHelpers.UiFont,
                FontSize = 13,
                FontWeight = Wpf.FontWeights.Medium,
                Foreground = WpfHelpers.WhiteBrush,
                TextWrapping = Wpf.TextWrapping.Wrap,
                MaxWidth = 260,
                MaxHeight = 40,
                TextTrimming = Wpf.TextTrimming.CharacterEllipsis
            });

            var badge = WpfHelpers.MakeRoundedBorder(
                child: row,
                cornerRadius: 14,
                background: WpfHelpers.BlackBrush,
                padding: new Wpf.Thickness(13, 7, 13, 7),
                effect: WpfHelpers.MakeShadow(blurRadius: 12, shadowDepth: 4, opacity: 0.32));
            badge.Measure(new Wpf.Size(340, 80));
            double bx = Math.Clamp(midX, 130, Math.Max(130, Screen.DipBounds.Width - 130));
            WpfControls.Canvas.SetLeft(badge, bx - badge.DesiredSize.Width * 0.5);
            WpfControls.Canvas.SetTop(badge, badgeY - badge.DesiredSize.Height * 0.5);
            _guideCanvas.Children.Add(badge);
        }

        public void UpdateSpotlight(PendingConfirmation? pending)
        {
            _spotlightCanvas.Children.Clear();
            double scale = Screen.DpiScale;
            if (pending?.TargetRect is not { } tr || !Screen.PhysicalBounds.InsetBy(-40 * scale, -40 * scale).Intersects(tr))
            {
                _hasSpotlight = false;
                return;
            }
            _hasSpotlight = true;

            var amber = WpfMedia.Color.FromRgb(255, 179, 64);
            var local = Screen.ToLocalDipRect(tr);
            double bx = local.X - 6;
            double by = local.Y - 6;
            double bw = Math.Max(36, local.Width + 12);
            double bh = Math.Max(28, local.Height + 12);

            var fillRect = WpfHelpers.MakeRoundedBorder(
                cornerRadius: 10,
                background: WpfHelpers.BrushOf(amber, 0.10));
            fillRect.Width = bw;
            fillRect.Height = bh;
            WpfControls.Canvas.SetLeft(fillRect, bx);
            WpfControls.Canvas.SetTop(fillRect, by);

            var boxScale = new WpfMedia.ScaleTransform(1.0, 1.0);
            var strokeRect = WpfHelpers.MakeRoundedBorder(
                cornerRadius: 10,
                borderBrush: WpfHelpers.BrushOf(amber, 0.92),
                borderThickness: 2.4,
                effect: WpfHelpers.MakeShadow(blurRadius: 10, shadowDepth: 0, opacity: 0.45, color: amber));
            strokeRect.Width = bw;
            strokeRect.Height = bh;
            strokeRect.RenderTransformOrigin = new Wpf.Point(0.5, 0.5);
            strokeRect.RenderTransform = boxScale;
            WpfControls.Canvas.SetLeft(strokeRect, bx);
            WpfControls.Canvas.SetTop(strokeRect, by);

            var ease = new WpfAnim.SineEase { EasingMode = WpfAnim.EasingMode.EaseInOut };
            var dur = new Wpf.Duration(TimeSpan.FromSeconds(0.85));
            strokeRect.BeginAnimation(Wpf.UIElement.OpacityProperty, new WpfAnim.DoubleAnimation(0.62, 0.98, dur) { AutoReverse = true, RepeatBehavior = WpfAnim.RepeatBehavior.Forever, EasingFunction = ease });
            boxScale.BeginAnimation(WpfMedia.ScaleTransform.ScaleXProperty, new WpfAnim.DoubleAnimation(0.995, 1.02, dur) { AutoReverse = true, RepeatBehavior = WpfAnim.RepeatBehavior.Forever, EasingFunction = ease });
            boxScale.BeginAnimation(WpfMedia.ScaleTransform.ScaleYProperty, new WpfAnim.DoubleAnimation(0.995, 1.02, dur) { AutoReverse = true, RepeatBehavior = WpfAnim.RepeatBehavior.Forever, EasingFunction = ease });

            _spotlightCanvas.Children.Add(fillRect);
            _spotlightCanvas.Children.Add(strokeRect);

            var badgeRow = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal };
            badgeRow.Children.Add(new WpfControls.TextBlock
            {
                Text = "\u26A0",
                FontFamily = WpfHelpers.UiFont,
                FontSize = 11,
                FontWeight = Wpf.FontWeights.Bold,
                Foreground = WpfHelpers.BrushOf(amber),
                Margin = new Wpf.Thickness(0, 0, 6, 0),
                VerticalAlignment = Wpf.VerticalAlignment.Center
            });
            badgeRow.Children.Add(new WpfControls.TextBlock
            {
                Text = pending.Summary,
                FontFamily = WpfHelpers.UiFont,
                FontSize = 12,
                FontWeight = Wpf.FontWeights.SemiBold,
                Foreground = WpfHelpers.BrushOf(amber),
                MaxWidth = 280,
                TextTrimming = Wpf.TextTrimming.CharacterEllipsis
            });
            var badge = WpfHelpers.MakeRoundedBorder(
                child: badgeRow,
                cornerRadius: 12,
                background: WpfHelpers.BlackBrush,
                padding: new Wpf.Thickness(11, 5.5, 11, 5.5),
                effect: WpfHelpers.MakeShadow(blurRadius: 10, shadowDepth: 4, opacity: 0.32));
            badge.Measure(new Wpf.Size(340, 50));
            double midX = Math.Clamp(bx + bw * 0.5, badge.DesiredSize.Width * 0.5 + 8, Math.Max(badge.DesiredSize.Width * 0.5 + 8, Screen.DipBounds.Width - badge.DesiredSize.Width * 0.5 - 8));
            double badgeY = Math.Max(26, by - 20);
            WpfControls.Canvas.SetLeft(badge, midX - badge.DesiredSize.Width * 0.5);
            WpfControls.Canvas.SetTop(badge, badgeY - badge.DesiredSize.Height * 0.5);
            _spotlightCanvas.Children.Add(badge);
        }

        public void UpdateCursor(PointD? globalCursor, int clickTick)
        {
            if (globalCursor is not { } pt || !Screen.PhysicalBounds.Contains(pt))
            {
                _hasCursor = false;
                if (_cursorRoot.Visibility != Wpf.Visibility.Collapsed)
                    _cursorRoot.Visibility = Wpf.Visibility.Collapsed;
                _lastClickTick = clickTick;
                return;
            }

            _hasCursor = true;
            if (_cursorRoot.Visibility != Wpf.Visibility.Visible)
                _cursorRoot.Visibility = Wpf.Visibility.Visible;

            var local = Screen.ToLocalDip(pt.X, pt.Y);
            WpfControls.Canvas.SetLeft(_cursorRoot, local.X);
            WpfControls.Canvas.SetTop(_cursorRoot, local.Y);

            if (clickTick != _lastClickTick && clickTick > 0)
            {
                _lastClickTick = clickTick;
                FireClickRipple();
            }
        }

        private void FireClickRipple()
        {
            var dur = new Wpf.Duration(TimeSpan.FromSeconds(0.34));
            var ease = new WpfAnim.CubicEase { EasingMode = WpfAnim.EasingMode.EaseOut };
            _cursorRippleScale.BeginAnimation(WpfMedia.ScaleTransform.ScaleXProperty, new WpfAnim.DoubleAnimation(0.20, 1.40, dur) { EasingFunction = ease });
            _cursorRippleScale.BeginAnimation(WpfMedia.ScaleTransform.ScaleYProperty, new WpfAnim.DoubleAnimation(0.20, 1.40, dur) { EasingFunction = ease });
            _cursorRipple.BeginAnimation(Wpf.UIElement.OpacityProperty, new WpfAnim.DoubleAnimation(0.90, 0.0, dur) { EasingFunction = ease });
        }

        private static (WpfControls.Grid, WpfShapes.Ellipse, WpfMedia.ScaleTransform) BuildCursorVisual()
        {
            var root = new WpfControls.Grid
            {
                // The cursor visuals are larger than a single DIP; allow WPF
                // to arrange them without clipping the arrow at its origin.
                Width = 40,
                Height = 40,
                ClipToBounds = false,
                IsHitTestVisible = false
            };

            var aura = new WpfShapes.Ellipse
            {
                Width = 30,
                Height = 30,
                Fill = WpfHelpers.RgbF(0.28, 0.78, 1.0, 0.32) is var ac ? WpfHelpers.BrushOf(ac) : WpfHelpers.AccentBlueTintBrush,
                Margin = new Wpf.Thickness(-6, -4, 0, 0),
                HorizontalAlignment = Wpf.HorizontalAlignment.Left,
                VerticalAlignment = Wpf.VerticalAlignment.Top,
                Effect = WpfHelpers.Freeze(new WpfEffects.BlurEffect { Radius = 10, RenderingBias = WpfEffects.RenderingBias.Performance })
            };

            var rippleScale = new WpfMedia.ScaleTransform(0.25, 0.25);
            var ripple = new WpfShapes.Ellipse
            {
                Width = 30,
                Height = 30,
                Stroke = WpfHelpers.RgbF(0.36, 0.82, 1.0) is var rc ? WpfHelpers.BrushOf(rc) : WpfHelpers.AccentBlueBrush,
                StrokeThickness = 2.2,
                Opacity = 0,
                Margin = new Wpf.Thickness(-15, -15, 0, 0),
                HorizontalAlignment = Wpf.HorizontalAlignment.Left,
                VerticalAlignment = Wpf.VerticalAlignment.Top,
                RenderTransformOrigin = new Wpf.Point(0.5, 0.5),
                RenderTransform = rippleScale
            };

            // Skydive cursor arrow (scaled 20×25 -> 21×26)
            const double sx = 21.0 / 20.0;
            const double sy = 26.0 / 25.0;
            var fig = new WpfMedia.PathFigure { StartPoint = new Wpf.Point(0.5 * sx, 0.5 * sy), IsClosed = true };
            fig.Segments.Add(new WpfMedia.LineSegment(new Wpf.Point(0.5 * sx, 20.0 * sy), true));
            fig.Segments.Add(new WpfMedia.LineSegment(new Wpf.Point(5.6 * sx, 15.2 * sy), true));
            fig.Segments.Add(new WpfMedia.LineSegment(new Wpf.Point(9.2 * sx, 23.2 * sy), true));
            fig.Segments.Add(new WpfMedia.LineSegment(new Wpf.Point(12.2 * sx, 21.8 * sy), true));
            fig.Segments.Add(new WpfMedia.LineSegment(new Wpf.Point(8.6 * sx, 14.0 * sy), true));
            fig.Segments.Add(new WpfMedia.LineSegment(new Wpf.Point(15.4 * sx, 14.0 * sy), true));
            var geom = WpfHelpers.Freeze(new WpfMedia.PathGeometry([fig]));

            var arrowGrad = new WpfMedia.LinearGradientBrush(
                WpfHelpers.RgbF(0.34, 0.80, 1.0),
                WpfHelpers.RgbF(0.14, 0.52, 0.98),
                new Wpf.Point(0, 0),
                new Wpf.Point(1, 1));
            WpfHelpers.Freeze(arrowGrad);

            var arrow = new WpfShapes.Path
            {
                Data = geom,
                Fill = arrowGrad,
                Stroke = WpfHelpers.WhiteBrush,
                StrokeThickness = 1.8,
                StrokeLineJoin = WpfMedia.PenLineJoin.Round,
                HorizontalAlignment = Wpf.HorizontalAlignment.Left,
                VerticalAlignment = Wpf.VerticalAlignment.Top,
                Effect = WpfHelpers.MakeShadow(blurRadius: 6, shadowDepth: 2, opacity: 0.42)
            };

            root.Children.Add(aura);
            root.Children.Add(ripple);
            root.Children.Add(arrow);
            return (root, ripple, rippleScale);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _hideTimer.Stop();
            _window.DpiChangedCallback = null;
            try { Window.Close(); } catch { }
        }
    }

    // MARK: - Adaptive Typewriter Reply Card (~200 chars/sec)

    private sealed class TypewriterReplyCard
    {
        public WpfControls.Border Root { get; }

        private readonly WpfControls.TextBlock _hiddenText;
        private readonly WpfControls.TextBlock _visibleText;
        private readonly WpfControls.ScrollViewer _scrollViewer;
        private readonly WpfControls.Button _actionBtn;
        private readonly WpfControls.Border _tipLine;
        private readonly WpfControls.TextBlock _tipText;
        private readonly WpfControls.Border _actionsPill;
        private readonly WpfControls.Button _copyBtn;
        private readonly WpfControls.Button _dismissBtn;
        private readonly WpfThreading.DispatcherTimer _timer;
        private readonly WpfThreading.DispatcherTimer _copyFeedbackTimer;
        private readonly WpfThreading.DispatcherTimer _scrollTimer;
        private readonly ReadingScroll _reading = new();
        private long _lastScrollStep;

        private string _fullText = string.Empty;
        private IReadOnlyList<ReplyRun> _runs = [];
        private int _letters;
        private bool _useLight;
        private string? _actionLabel;
        private string? _tip;
        private int _revealed;
        private bool _isHovered;
        private readonly ReplyHold _hold = new();

        public TypewriterReplyCard(WpfThreading.Dispatcher dispatcher, Action<bool> onHoverChanged, Action onDismiss, Action onAction)
        {
            _hiddenText = BuildTextBlock(hidden: true);
            _visibleText = BuildTextBlock(hidden: false);

            var hiddenWrap = new WpfControls.Grid { Visibility = Wpf.Visibility.Hidden };
            hiddenWrap.Children.Add(_hiddenText);

            var visibleWrap = new WpfControls.Grid();
            visibleWrap.Children.Add(_visibleText);

            var overlay = new WpfControls.Grid();
            overlay.Children.Add(hiddenWrap);
            overlay.Children.Add(visibleWrap);

            _scrollViewer = new WpfControls.ScrollViewer
            {
                Content = overlay,
                MaxHeight = 280,
                VerticalScrollBarVisibility = WpfControls.ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = WpfControls.ScrollBarVisibility.Disabled,
                PanningMode = WpfControls.PanningMode.VerticalOnly,
                CanContentScroll = false,
                Focusable = false
            };

            _copyFeedbackTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Normal, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(1200)
            };
            _copyFeedbackTimer.Tick += (_, _) =>
            {
                _copyFeedbackTimer.Stop();
                if (_copyBtn is not null) _copyBtn.Content = "Copy";
            };

            _copyBtn = WpfHelpers.MakeModernButton(
                content: "Copy",
                onClick: () =>
                {
                    if (string.IsNullOrEmpty(_fullText)) return;
                    try
                    {
                        Wpf.Clipboard.SetText(_fullText);
                        _copyBtn.Content = "\u2713";
                        _copyFeedbackTimer.Stop();
                        _copyFeedbackTimer.Start();
                    }
                    catch { }
                },
                cornerRadius: 8,
                padding: new Wpf.Thickness(6, 2, 6, 2),
                background: WpfHelpers.TransparentBrush,
                hoverBackground: WpfHelpers.HexBrush("#26FFFFFF"),
                foreground: WpfHelpers.HexBrush("#E6FFFFFF"),
                borderBrush: WpfHelpers.TransparentBrush,
                borderThickness: 0,
                fontSize: 10.5,
                toolTip: "Copy reply",
                focusable: false);

            _dismissBtn = WpfHelpers.MakeModernButton(
                content: "\u00D7",
                onClick: onDismiss,
                cornerRadius: 8,
                padding: new Wpf.Thickness(5.5, 1, 5.5, 1),
                background: WpfHelpers.TransparentBrush,
                hoverBackground: WpfHelpers.HexBrush("#26FFFFFF"),
                foreground: WpfHelpers.HexBrush("#E6FFFFFF"),
                borderBrush: WpfHelpers.TransparentBrush,
                borderThickness: 0,
                fontSize: 12.5,
                toolTip: "Dismiss",
                focusable: false);
            _dismissBtn.Margin = new Wpf.Thickness(2, 0, 0, 0);

            var actionsRow = new WpfControls.StackPanel
            {
                Orientation = WpfControls.Orientation.Horizontal,
                VerticalAlignment = Wpf.VerticalAlignment.Center
            };
            actionsRow.Children.Add(_copyBtn);
            actionsRow.Children.Add(_dismissBtn);

            _actionsPill = new WpfControls.Border
            {
                CornerRadius = new Wpf.CornerRadius(10),
                Background = WpfHelpers.HexBrush("#E01A1D24"),
                BorderBrush = WpfHelpers.HexBrush("#24FFFFFF"),
                BorderThickness = new Wpf.Thickness(0.75),
                Padding = new Wpf.Thickness(3, 1.5, 3, 1.5),
                HorizontalAlignment = Wpf.HorizontalAlignment.Right,
                VerticalAlignment = Wpf.VerticalAlignment.Top,
                Margin = new Wpf.Thickness(0, -4, -4, 0),
                Visibility = Wpf.Visibility.Collapsed,
                Child = actionsRow
            };

            // The reply's one next step: "Continue", "Add Key", "Retry".
            _actionBtn = WpfHelpers.MakeModernButton(
                content: string.Empty,
                onClick: onAction,
                cornerRadius: 11,
                padding: new Wpf.Thickness(10, 3.5, 10, 3.5),
                hoverBackground: WpfHelpers.HexBrush("#FF3A8FEE"),
                pressedBackground: WpfHelpers.HexBrush("#FF247CE0"),
                borderBrush: WpfHelpers.TransparentBrush,
                fontSize: 11.5,
                focusable: false);
            _actionBtn.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
            _actionBtn.Margin = new Wpf.Thickness(0, 8, 0, 0);
            _actionBtn.Visibility = Wpf.Visibility.Collapsed;

            // A hint stands small under the text, once that is there (AppState.ReplyTip).
            _tipText = new WpfControls.TextBlock
            {
                FontSize = 12,
                LineHeight = 17,
                TextWrapping = Wpf.TextWrapping.Wrap,
                Opacity = 0.62,
                Margin = new Wpf.Thickness(0, 8, 0, 0)
            };
            _tipLine = new WpfControls.Border
            {
                BorderThickness = new Wpf.Thickness(0, 0.8, 0, 0),
                Margin = new Wpf.Thickness(0, 10, 0, 0),
                Visibility = Wpf.Visibility.Collapsed,
                Child = _tipText
            };

            var body = new WpfControls.StackPanel();
            body.Children.Add(_scrollViewer);
            body.Children.Add(_tipLine);
            body.Children.Add(_actionBtn);

            var hostGrid = new WpfControls.Grid();
            hostGrid.Children.Add(body);
            hostGrid.Children.Add(_actionsPill);

            Root = WpfHelpers.MakeRoundedBorder(
                child: hostGrid,
                cornerRadius: 18,
                background: WpfHelpers.HexBrush("#F20A0A0D"),
                borderBrush: WpfHelpers.HexBrush("#16FFFFFF"),
                borderThickness: 0.85,
                padding: new Wpf.Thickness(16, 12, 16, 12),
                effect: WpfHelpers.MakeShadow(blurRadius: 16, shadowDepth: 6, opacity: 0.34));
            Root.Width = MaxReplyCardWidth;
            Root.MaxHeight = MaxReplyCardHeight;
            Root.MouseEnter += (_, e) =>
            {
                _isHovered = true;
                _actionsPill.Visibility = Wpf.Visibility.Visible;
                var at = Root.PointToScreen(e.GetPosition(Root));
                _hold.Entered(at.X, at.Y);
            };
            Root.MouseMove += (_, e) =>
            {
                var at = Root.PointToScreen(e.GetPosition(Root));
                if (_hold.Moved(at.X, at.Y)) onHoverChanged(true);
            };
            Root.MouseLeave += (_, _) =>
            {
                _isHovered = false;
                _hold.Left();
                _actionsPill.Visibility = Wpf.Visibility.Collapsed;
                onHoverChanged(false);
            };

            _timer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Render, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(10)
            };
            _timer.Tick += (_, _) =>
            {
                if (_revealed >= _letters)
                {
                    _timer.Stop();
                    return;
                }
                _revealed = Math.Min(_letters, _revealed + 2);
                ApplyVisibleSlice();
                if (_revealed >= _letters)
                    _timer.Stop();
            };

            _scrollTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Render, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            _scrollTimer.Tick += (_, _) =>
            {
                double passed = Stopwatch.GetElapsedTime(_lastScrollStep).TotalSeconds;
                _lastScrollStep = Stopwatch.GetTimestamp();
                // The hidden text has its full height from the start, so the end is known before its words are there.
                if (_reading.Step(passed, _scrollViewer.VerticalOffset, _scrollViewer.ExtentHeight, _scrollViewer.ViewportHeight, _isHovered) is { } down)
                    _scrollViewer.ScrollToVerticalOffset(down);
            };
        }

        public void SetText(string fullText, bool useLightSurface, bool keepsStill, string? actionLabel, string? tip)
        {
            string prevText = _fullText;
            bool textChanged = !string.Equals(fullText, prevText, StringComparison.Ordinal);
            bool surfaceChanged = useLightSurface != _useLight;
            bool actionChanged = !string.Equals(actionLabel, _actionLabel, StringComparison.Ordinal);
            bool tipChanged = !string.Equals(tip, _tip, StringComparison.Ordinal);
            if (!textChanged && !surfaceChanged && !actionChanged && !tipChanged)
                return;

            _fullText = fullText;
            _runs = ReplyMarkup.Parse(fullText);
            _letters = _runs.Sum(run => run.Text.Length);
            _useLight = useLightSurface;
            _actionLabel = actionLabel;
            _tip = tip;

            var bodyBrush = useLightSurface ? WpfHelpers.HexBrush("#FF0F1217") : WpfHelpers.WhiteBrush;
            Root.Background = useLightSurface ? WpfHelpers.HexBrush("#FFFAFAFC") : WpfHelpers.HexBrush("#F20A0A0D");
            Root.BorderBrush = useLightSurface ? WpfHelpers.HexBrush("#1F000000") : WpfHelpers.HexBrush("#16FFFFFF");
            Root.Effect = WpfHelpers.MakeShadow(blurRadius: 16, shadowDepth: 6, opacity: useLightSurface ? 0.42 : 0.34);

            _actionsPill.Background = useLightSurface ? WpfHelpers.HexBrush("#EBFFFFFF") : WpfHelpers.HexBrush("#E01A1D24");
            _actionsPill.BorderBrush = useLightSurface ? WpfHelpers.HexBrush("#24000000") : WpfHelpers.HexBrush("#24FFFFFF");
            var actionFg = useLightSurface ? WpfHelpers.HexBrush("#FF1F2329") : WpfHelpers.HexBrush("#E6FFFFFF");
            _copyBtn.Foreground = actionFg;
            _dismissBtn.Foreground = actionFg;

            _visibleText.Foreground = bodyBrush;
            _tipText.Text = tip ?? string.Empty;
            _tipText.Foreground = bodyBrush;
            _tipLine.BorderBrush = WpfHelpers.HexBrush(useLightSurface ? "#24000000" : "#24FFFFFF");
            _tipLine.Visibility = tip is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;

            _actionBtn.Content = actionLabel ?? string.Empty;
            _actionBtn.Visibility = actionLabel is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
            _actionBtn.Background = WpfHelpers.HexBrush(useLightSurface ? "#FF006BD9" : "#FF63B3FF");
            _actionBtn.Foreground = useLightSurface ? WpfHelpers.WhiteBrush : WpfHelpers.HexBrush("#FF0F1217");

            bool compact = actionLabel is null && tip is null && _letters <= 44 && !fullText.Contains('\n');
            Root.CornerRadius = new Wpf.CornerRadius(compact ? 20 : 18);
            Root.Padding = compact ? new Wpf.Thickness(14, 8.5, 14, 8.5) : new Wpf.Thickness(16, 12, 16, 12);

            Write(_hiddenText, _runs);

            if (textChanged)
            {
                _reading.SecondsToRead = ReadingTime.Seconds(fullText);
                // With less movement the words are all there at once.
                int first = keepsStill ? _letters : Math.Min(_letters, 2);
                bool isContinuation = !string.IsNullOrEmpty(prevText) &&
                    (fullText.StartsWith(prevText, StringComparison.Ordinal) ||
                     prevText.StartsWith(fullText, StringComparison.Ordinal));

                if (isContinuation)
                {
                    _revealed = Math.Min(Math.Max(_revealed, first), _letters);
                    ApplyVisibleSlice();
                    if (_revealed < _letters)
                    {
                        if (!_timer.IsEnabled) _timer.Start();
                    }
                    else
                    {
                        _timer.Stop();
                    }
                }
                else
                {
                    _scrollViewer.ScrollToTop();
                    _reading.Restart();
                    _lastScrollStep = Stopwatch.GetTimestamp();
                    _scrollTimer.Start();
                    _revealed = first;
                    ApplyVisibleSlice();
                    Root.Opacity = 0;
                    Root.BeginAnimation(Wpf.UIElement.OpacityProperty,
                        new WpfAnim.DoubleAnimation(0, 1, new Wpf.Duration(TimeSpan.FromMilliseconds(180)))
                        {
                            EasingFunction = new WpfAnim.CubicEase { EasingMode = WpfAnim.EasingMode.EaseOut }
                        });
                    if (_revealed < _letters) _timer.Start();
                    else _timer.Stop();
                }
            }
        }

        public void Stop()
        {
            _timer.Stop();
            _scrollTimer.Stop();
            _copyFeedbackTimer.Stop();
        }

        public void Reset()
        {
            Stop();
            _fullText = string.Empty;
            _runs = [];
            _letters = 0;
            _actionLabel = null;
            _tip = null;
            _tipLine.Visibility = Wpf.Visibility.Collapsed;
            _actionBtn.Visibility = Wpf.Visibility.Collapsed;
            _revealed = 0;
            _actionsPill.Visibility = Wpf.Visibility.Collapsed;
            _copyBtn.Content = "Copy";
            _scrollViewer.ScrollToTop();
        }

        private void ApplyVisibleSlice()
        {
            Write(_visibleText, _revealed >= _letters ? _runs : ReplyMarkup.Take(_runs, Math.Max(1, _revealed)));
            _tipLine.Opacity = _revealed >= _letters ? 1 : 0;
        }

        private static void Write(WpfControls.TextBlock block, IReadOnlyList<ReplyRun> runs)
        {
            block.Inlines.Clear();
            foreach (var run in runs)
            {
                var words = new WpfDocuments.Run(run.Text);
                if (run.Look.HasFlag(ReplyLook.Bold)) words.FontWeight = Wpf.FontWeights.Bold;
                if (run.Look.HasFlag(ReplyLook.Italic)) words.FontStyle = Wpf.FontStyles.Italic;
                if (run.Look.HasFlag(ReplyLook.Code)) words.FontFamily = WpfHelpers.MonoFont;
                if (run.Look.HasFlag(ReplyLook.Struck)) words.TextDecorations = Wpf.TextDecorations.Strikethrough;
                block.Inlines.Add(words);
            }
        }

        private static WpfControls.TextBlock BuildTextBlock(bool hidden)
        {
            var block = new WpfControls.TextBlock
            {
                FontFamily = WpfHelpers.UiFont,
                FontSize = 13.8,
                FontWeight = Wpf.FontWeights.Medium,
                LineHeight = 20.0,
                TextWrapping = Wpf.TextWrapping.Wrap
            };

            if (hidden)
            {
                block.Foreground = WpfHelpers.TransparentBrush;
            }

            return block;
        }
    }
}
