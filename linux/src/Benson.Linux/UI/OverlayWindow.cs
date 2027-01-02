using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Benson.Core.Brain;
using Benson.Core.Ink;
using Benson.Core.Models;
using Benson.Core.State;
using Path = Avalonia.Controls.Shapes.Path;

namespace Benson.Linux.UI;

/// <summary>
/// A click-through, transparent layer over one monitor for Benson's on-screen drawings (circles, boxes,
/// arrows, highlights, labels), the agent cursor, guide steps and the amber spotlight on a step that
/// needs confirmation. Needs a compositor; without one Benson keeps the overlay hidden.
/// </summary>
internal sealed class OverlayWindow : Window
{
    private readonly Screen _screen;
    private readonly AppState _state;
    private readonly InkView _ink = new();
    private readonly InkPageStore _pages = new();
    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly Path _cursor;
    private readonly Ellipse _ring = new() { Stroke = UiKit.Hex("#FF2A8CFA"), StrokeThickness = 2 };

    public OverlayWindow(Screen screen, AppState state)
    {
        _screen = screen;
        _state = state;
        Title = "Benson Overlay";
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Focusable = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = screen.Bounds.Position;
        Width = screen.Bounds.Width / screen.Scaling;
        Height = screen.Bounds.Height / screen.Scaling;

        _cursor = new Path
        {
            Data = UiKit.Geo("M 0,0 L 0,17 L 4.5,13 L 7.5,20 L 10.5,18.8 L 7.6,12 L 13.5,12 Z"),
            Fill = UiKit.Hex("#FF2A8CFA"),
            Stroke = Brushes.White,
            StrokeThickness = 1.4,
            IsVisible = false
        };
        // Painted with nothing, or no press would be told of.
        var all = new Panel { Children = { _ink, _canvas }, Background = Brushes.Transparent };
        Content = all;
        PositionChanged += (_, _) => all.Margin = new Thickness(Shift.X / screen.Scaling, Shift.Y / screen.Scaling, -Shift.X / screen.Scaling, -Shift.Y / screen.Scaling);
        IsOnCross = false;
        WindowHints.SetWindowType(this, "NOTIFICATION");
        WindowHints.TakeKeyboard(this, false);
        WindowHints.KeepOnEveryDesktop(this);
        Opened += (_, _) =>
        {
            _taking = null;
            WindowHints.SetClickThrough(this, true);
        };
    }

    private static readonly Cursor Move = new(StandardCursorType.SizeAll), Hand = new(StandardCursorType.Hand);

    /// <summary>The pointer says what a press would do.</summary>
    public bool IsOnCross { set => Cursor = value ? Hand : Move; }

    /// <summary>
    /// From where the window is to where it should be, in pixels. GNOME puts it below its top panel and leaves it there, so
    /// what is on it goes as far the other way: a mark belongs on the thing that it is about.
    /// </summary>
    private PixelPoint Shift => _screen.Bounds.Position - Position;

    private InkPage? _taking;
    private PixelPoint _takingAt;
    private InkChoice? _choice;

    /// <summary>
    /// The user can take hold of the ink, and of the X of the drawing that they have clicked on. Every other click goes through
    /// to the app below.
    /// </summary>
    public void LetInkBeTaken(bool isOn, IReadOnlySet<Guid> chosen)
    {
        var page = isOn && IsVisible ? _pages.Page : InkPage.Empty;
        var choice = InkGrab.Choice(chosen, _pages.Page, InkSheet.Size, InkView.TextSize);
        _ink.Choose(chosen, choice);
        var shift = Shift;
        if (ReferenceEquals(page, _taking) && choice == _choice && shift == _takingAt) return;
        (_taking, _choice, _takingAt) = (page, choice, shift);
        double scale = _screen.Scaling;
        var areas = InkGrab.Areas(page, InkView.TextSize);
        if (isOn && choice is not null) areas = [.. areas, new RectD(choice.Cross.X, choice.Cross.Y, 0, 0).InsetBy(-InkGrab.CrossRadius, -InkGrab.CrossRadius)];
        WindowHints.TakeClicks(this, [.. areas.Select(r => new RectD(r.X * scale + shift.X, r.Y * scale + shift.Y, r.Width * scale, r.Height * scale))]);
    }

    public InkSheet InkSheet => new(_pages.Page, Bounds_, _screen.Scaling, _ink.Drag);

    public RectD Bounds_ => new(_screen.Bounds.X, _screen.Bounds.Y, _screen.Bounds.Width, _screen.Bounds.Height);

    private Point Local(double gx, double gy) =>
        new((gx - _screen.Bounds.X) / _screen.Scaling, (gy - _screen.Bounds.Y) / _screen.Scaling);

    /// <summary>The ink of the drawings on this monitor. It goes on by itself, whatever else is on the layer.</summary>
    private bool RenderInk(IReadOnlyList<HUDDrawing> drawings)
    {
        double scale = _screen.Scaling;
        var bounds = Bounds_;
        var area = bounds.InsetBy(-80, -80);
        var here = drawings.Where(d => area.Contains(d.X, d.Y) || area.Contains(d.Placed.X, d.Placed.Y)).Select(d => d with
        {
            X = (d.X - bounds.X) / scale,
            Y = (d.Y - bounds.Y) / scale,
            EndX = (d.EndX - bounds.X) / scale,
            EndY = (d.EndY - bounds.Y) / scale,
            Width = d.Width / scale,
            Height = d.Height / scale,
            Dragged = new PointD(d.Dragged.X / scale, d.Dragged.Y / scale)
        }).ToList();
        double? Luminance(RectD r) =>
            _state.RegionLuminanceSampler?.Invoke(new RectD(bounds.X + r.X * scale, bounds.Y + r.Y * scale, r.Width * scale, r.Height * scale));
        RectD? bar = _state.TopBarPlace is { } place && bounds.Contains(place.Bar.Center)
            ? new RectD((place.WithList.X - bounds.X) / scale, (place.WithList.Y - bounds.Y) / scale, place.WithList.Width / scale, place.WithList.Height / scale) : null;
        if (_pages.Update(here, new SizeD(bounds.Width / scale, bounds.Height / scale), InkView.TextSize, Luminance, bar))
        {
            InkAreas = [.. _pages.Page.Areas.Select(r => new RectD(bounds.X + r.X * scale, bounds.Y + r.Y * scale, r.Width * scale, r.Height * scale))];
            _ink.Show(_pages.Page, _pages.CameFrom, _state.KeepsStill);
        }
        return here.Count > 0;
    }

    /// <summary>The room that the ink takes, in the pixels of the whole desktop.</summary>
    public IReadOnlyList<RectD> InkAreas { get; private set; } = [];

    public bool Render(IReadOnlyList<HUDDrawing> drawings, PointD? cursor, GuideStepItem? guideStep, string guideLabel, PendingConfirmation? pending, double? pressed = null)
    {
        _canvas.Children.Clear();
        var area = Bounds_.InsetBy(-80, -80);
        bool any = RenderInk(drawings);

        if (guideStep is { } step && area.Contains(step.Rect.Center))
        {
            any = true;
            var p = Local(step.Rect.X, step.Rect.Y);
            var r = new Rectangle
            {
                Width = Math.Max(24, step.Rect.Width / _screen.Scaling),
                Height = Math.Max(24, step.Rect.Height / _screen.Scaling),
                RadiusX = 10,
                RadiusY = 10,
                Stroke = UiKit.Accent,
                StrokeThickness = 2.6,
                Fill = new SolidColorBrush(Color.Parse("#FF5BC7FF"), 0.10)
            };
            Canvas.SetLeft(r, p.X);
            Canvas.SetTop(r, p.Y);
            _canvas.Children.Add(r);
            AddChip($"{guideLabel}  {step.Label}", Color.Parse("#FF5BC7FF"), p.X + r.Width / 2, Math.Max(20, p.Y - 26));
        }

        if (pending?.TargetRect is { } target && area.Contains(target.Center))
        {
            any = true;
            var p = Local(target.X, target.Y);
            var r = new Rectangle
            {
                Width = Math.Max(24, target.Width / _screen.Scaling) + 12,
                Height = Math.Max(24, target.Height / _screen.Scaling) + 12,
                RadiusX = 10,
                RadiusY = 10,
                Stroke = UiKit.Amber,
                StrokeThickness = 3,
                Fill = new SolidColorBrush(Color.Parse("#FFFFB340"), 0.12)
            };
            Canvas.SetLeft(r, p.X - 6);
            Canvas.SetTop(r, p.Y - 6);
            _canvas.Children.Add(r);
        }

        if (cursor is { } c && Bounds_.Contains(c))
        {
            any = true;
            var p = Local(c.X, c.Y);
            _cursor.IsVisible = true;
            Canvas.SetLeft(_cursor, p.X);
            Canvas.SetTop(_cursor, p.Y);
            _canvas.Children.Add(_cursor);
            if (pressed is { } part)
            {
                double size = 14 + 26 * part;
                _ring.Width = _ring.Height = size;
                _ring.Opacity = 1 - part;
                Canvas.SetLeft(_ring, p.X - size / 2);
                Canvas.SetTop(_ring, p.Y - size / 2);
                _canvas.Children.Add(_ring);
            }
        }
        return any;
    }

    private void AddChip(string text, Color color, double centerX, double top)
    {
        var chip = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#F0101114")),
            BorderBrush = new SolidColorBrush(color),
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 3),
            Child = new TextBlock { Text = text.Length > 80 ? text[..80] : text, Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeight.SemiBold }
        };
        chip.Measure(Size.Infinity);
        Canvas.SetLeft(chip, Math.Max(4, centerX - chip.DesiredSize.Width / 2));
        Canvas.SetTop(chip, Math.Max(4, top));
        _canvas.Children.Add(chip);
    }
}

/// <summary>Keeps one overlay per monitor in step with the drawings, agent cursor and guide state.</summary>
internal sealed class OverlayManager : IDisposable
{
    private readonly AppState _state;
    private readonly GuideModeController _guide;
    private readonly Func<Window> _anyWindow;
    private readonly List<OverlayWindow> _overlays = [];
    private readonly bool _enabled;
    private bool _disposed;

    public OverlayManager(AppState state, GuideModeController guide, Func<Window> anyWindow)
    {
        _state = state;
        _guide = guide;
        _anyWindow = anyWindow;
        _enabled = WindowHints.HasCompositor();
        _state.DrawingsChanged += Refresh;
        _state.PropertyChanged += OnState;
        _state.CursorOverlay.PropertyChanged += OnCursor;
        _guide.StateChanged += Refresh;
        _hand = new InkHand(state, SheetAt, InkView.TextSize, () => IsActing());
        _hand.ChosenChanged += () =>
        {
            LetInkBeTaken();
            _elsewhere.IsEnabled = _hand.HasChosen;
        };
        _elsewhere.Tick += (_, _) => { if (WindowHints.PressedAt() is { } p && !_hand.IsHolding && !_hand.IsOver(p)) _hand.ChooseNone(); };
    }

    // ---- the user's hand on the drawings ----

    private readonly InkHand _hand;
    /// <summary>Looks for a press beside the ink, which this layer never gets. Only while a drawing is chosen.</summary>
    private readonly DispatcherTimer _elsewhere = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(33) };
    /// <summary>A click that was meant for the app below is on its way there.</summary>
    private int _passing;

    /// <summary>Benson uses the mouse itself.</summary>
    public Func<bool> IsActing { get; set; } = () => false;
    /// <summary>Something of Benson's own lies over the ink at a point.</summary>
    public Func<PointD, bool> IsCovered { get; set; } = _ => false;
    /// <summary>Clicks where the pointer is: 1 = left, 2 = middle, 3 = right.</summary>
    public Action<int> Click { get; set; } = _ => { };
    /// <summary>Turns the wheel there: up and left are positive.</summary>
    public Action<int, int> Scroll { get; set; } = (_, _) => { };

    private InkSheet? SheetAt(PointD p) => IsCovered(p) ? null : _overlays.FirstOrDefault(o => o.IsVisible && o.Bounds_.Contains(p))?.InkSheet;

    private void Follow(OverlayWindow overlay)
    {
        PointD At(PointerEventArgs e)
        {
            var p = overlay.PointToScreen(e.GetPosition(overlay));
            return new PointD(p.X, p.Y);
        }
        overlay.PositionChanged += (_, _) => LetInkBeTaken();
        overlay.PointerPressed += (_, e) =>
        {
            e.Pointer.Capture(overlay);
            if (e.GetCurrentPoint(overlay).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed) _hand.Press(At(e));
        };
        overlay.PointerMoved += (_, e) =>
        {
            if (_hand.IsHolding) _hand.Drag(At(e));
            else overlay.IsOnCross = _hand.IsOnCross(At(e));
        };
        overlay.PointerReleased += (_, e) =>
        {
            e.Pointer.Capture(null);
            if (e.InitialPressMouseButton == MouseButton.Left && _hand.Release(At(e))) return;
            int button = e.InitialPressMouseButton switch { MouseButton.Left => 1, MouseButton.Middle => 2, MouseButton.Right => 3, _ => 0 };
            if (button > 0) PassOn(() => Click(button));
        };
        overlay.PointerWheelChanged += (_, e) => PassOn(() => Scroll(Math.Sign(e.Delta.Y), Math.Sign(e.Delta.X)));
    }

    /// <summary>What is no drag was meant for the app below. The next click goes there directly.</summary>
    private async void PassOn(Action again)
    {
        _passing++;
        LetInkBeTaken();
        // The layer has to let go before the click comes.
        await Task.Delay(30);
        _ = Task.Run(again);
        await Task.Delay(470);
        _passing--;
        LetInkBeTaken();
    }

    private void LetInkBeTaken()
    {
        foreach (var o in _overlays) o.LetInkBeTaken(_passing == 0 && _hand.IsFree, _hand.ChosenOn(o.Bounds_));
    }

    /// <summary>False when no compositor runs: transparent windows would then paint the screen black.</summary>
    public bool IsEnabled => _enabled;

    public IEnumerable<Window> Windows => _overlays;

    /// <summary>The room that the ink on screen takes, in the pixels of the whole desktop.</summary>
    public IReadOnlyList<RectD> InkAreas => _state.Drawings.Count == 0 ? [] : [.. _overlays.SelectMany(o => o.InkAreas)];

    /// <summary>The ink was drawn, moved or taken away.</summary>
    public event Action? InkChanged;
    private object? _drawn;

    private void OnState(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.PendingConfirmation)) Refresh();
        if (e.PropertyName is not nameof(AppState.Phase) || _disposed || !_enabled || _state.Drawings.Count == 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            // Benson starts to work: they stay where they are by now.
            if (!_hand.IsFree)
            {
                _hand.Drop();
                _hand.ChooseNone();
            }
            LetInkBeTaken();
        });
    }

    private const int RingMs = 260;
    private long _pressedAt = -RingMs;

    private void OnCursor(object? sender, PropertyChangedEventArgs e)
    {
        Refresh();
        if (e.PropertyName != nameof(CursorOverlayState.AgentCursorClickTick) || _state.KeepsStill) return;
        Interlocked.Exchange(ref _pressedAt, Environment.TickCount64);
        _ = Task.Run(async () =>
        {
            for (int at = 0; at < RingMs + 30 && !_disposed; at += 30)
            {
                Refresh();
                await Task.Delay(30).ConfigureAwait(false);
            }
        });
    }

    public void Rebuild()
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var o in _overlays) { try { o.Close(); } catch { } }
            _overlays.Clear();
            Refresh();
        });
    }

    public void Refresh()
    {
        if (_disposed || !_enabled) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            var drawings = _state.Drawings;
            bool isOther = !ReferenceEquals(drawings, _drawn);
            _drawn = drawings;
            if (drawings.Any(item => item.IsAway)) drawings = [.. drawings.Where(item => !item.IsAway)];
            var cursor = _state.CursorOverlay.AgentCursorPoint;
            var step = _guide.IsActive ? _guide.CurrentStep : null;
            var pending = _state.PendingConfirmation;
            bool anything = drawings.Count > 0 || cursor is not null || step is not null || pending?.TargetRect is not null;
            if (!anything)
            {
                _hand.LetGo();
                foreach (var o in _overlays) if (o.IsVisible) o.Hide();
                if (isOther) InkChanged?.Invoke();
                return;
            }
            if (_overlays.Count == 0)
            {
                foreach (var s in _anyWindow().Screens.All)
                {
                    var overlay = new OverlayWindow(s, _state);
                    Follow(overlay);
                    _overlays.Add(overlay);
                }
            }
            foreach (var o in _overlays)
            {
                double part = (Environment.TickCount64 - Interlocked.Read(ref _pressedAt)) / (double)RingMs;
                bool show = o.Render(drawings, cursor, step, _guide.StepProgressLabel, pending, part < 1 ? part : null);
                if (show && !o.IsVisible) o.Show();
                else if (!show && o.IsVisible) o.Hide();
            }
            LetInkBeTaken();
            if (isOther) InkChanged?.Invoke();
        });
    }

    public void Dispose()
    {
        _disposed = true;
        _elsewhere.Stop();
        _state.DrawingsChanged -= Refresh;
        _state.PropertyChanged -= OnState;
        _state.CursorOverlay.PropertyChanged -= OnCursor;
        _guide.StateChanged -= Refresh;
        foreach (var o in _overlays) { try { o.Close(); } catch { } }
        _overlays.Clear();
    }
}
