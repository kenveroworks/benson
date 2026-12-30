using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>
/// Draws <see cref="BensonMark"/>. Its timer runs only while the mark moves and is on screen, so a still mark
/// costs nothing.
/// </summary>
internal sealed class BensonMarkView : Control
{
    private static readonly Geometry Pointer = UiKit.Geo(BensonMark.PointerPath);
    private static readonly Pen PointerPen = new(Brushes.White, BensonMark.PointerOutline, lineJoin: PenLineJoin.Round);
    private static readonly Geometry Disc = new EllipseGeometry(new Rect(0, 0, BensonMark.Side, BensonMark.Side));
    private static readonly Geometry Head = UiKit.Geo(BensonFace.HeadPath), SmilingEye = UiKit.Geo(BensonFace.SmilingEye), ClosedEye = UiKit.Geo(BensonFace.ClosedEye);

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private IBrush[] _brushes = PaletteBrushes(BensonMark.Palette.Blue);
    private BensonMark.Palette _palette = BensonMark.Palette.Blue;
    private BensonMark.Motion _motion = BensonMark.Motion.Still;
    private double _level;
    private double _targetLevel;
    private double _strength = 1;
    private BensonMark.Figure _figure = BensonMark.Figure.Mascot;
    /// <summary>Where the face was when its mood changed: it goes on from there.</summary>
    private BensonFace.Pose _before = BensonFace.At(BensonFace.Mood.Ready, 0);

    /// <summary>What lies on the rings, as the user likes it.</summary>
    public BensonMark.Figure Figure
    {
        get => _figure;
        set
        {
            if (value == _figure) return;
            _figure = value;
            InvalidateVisual();
        }
    }

    /// <summary>
    /// Below 1 the mark fades as one picture. <see cref="Visual.Opacity"/> would fade each ring by itself, so the
    /// rings would show through the pointer.
    /// </summary>
    public double Strength
    {
        get => _strength;
        set
        {
            if (value == _strength) return;
            _strength = value;
            InvalidateVisual();
        }
    }

    /// <summary>False when the desktop asks for less movement. Read once at startup.</summary>
    public static bool AnimationsAllowed { get; set; } = true;

    public BensonMarkView(double size)
    {
        Width = size;
        Height = size;
        IsHitTestVisible = false;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) =>
        {
            _level += (_targetLevel - _level) * 0.4;
            InvalidateVisual();
            UpdateTimer();
        };
    }

    /// <summary>Call this once the mark is on screen: a hidden mark does not start moving.</summary>
    public void Show(BensonMark.Palette palette, BensonMark.Motion motion)
    {
        if (palette != _palette || motion != _motion)
        {
            _before = FaceNow();
            if (palette != _palette) _brushes = PaletteBrushes(palette);
            _palette = palette;
            _motion = motion;
            _clock.Restart();
            InvalidateVisual();
        }
        UpdateTimer();
    }

    /// <summary>The voice level from 0 to 1, about 20 times a second. Only a listening mark follows it.</summary>
    public void SetLevel(double level)
    {
        _targetLevel = double.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        UpdateTimer();
    }

    private void UpdateTimer() =>
        _timer.IsEnabled = AnimationsAllowed && IsEffectivelyVisible && _motion switch
        {
            BensonMark.Motion.Still => _figure == BensonMark.Figure.Mascot && _clock.Elapsed.TotalSeconds < BensonFace.ChangeSeconds,
            BensonMark.Motion.Voice => Math.Abs(_targetLevel - _level) > 0.005 || _clock.Elapsed.TotalSeconds < BensonFace.ChangeSeconds,
            _ => true
        };

    private BensonFace.Pose FaceNow()
    {
        var mood = BensonFace.MoodOf(_palette, _motion);
        double seconds = _clock.Elapsed.TotalSeconds;
        return AnimationsAllowed ? _before.Toward(BensonFace.At(mood, seconds, _level), seconds / BensonFace.ChangeSeconds) : BensonFace.At(mood, 0);
    }

    public override void Render(DrawingContext context)
    {
        var frame = BensonMark.At(AnimationsAllowed ? _motion : BensonMark.Motion.Still, _clock.Elapsed.TotalSeconds, _level);
        var tip = new Point(BensonMark.Tip, BensonMark.Tip);

        using var scaled = context.PushTransform(Matrix.CreateScale(Bounds.Width / BensonMark.Side, Bounds.Height / BensonMark.Side));
        using var faded = _strength < 1
            ? context.PushOpacityMask(new SolidColorBrush(Colors.White, _strength), new Rect(0, 0, BensonMark.Side, BensonMark.Side))
            : default;
        using var clipped = context.PushGeometryClip(Disc);
        context.DrawGeometry(_brushes[0], null, Disc);
        DrawRing(_brushes[1], frame.Outer);
        DrawRing(_brushes[2], frame.Middle);
        DrawRing(_brushes[3], frame.Inner);
        if (_figure == BensonMark.Figure.Mascot) DrawFace(context, FaceNow());
        if (_figure != BensonMark.Figure.Pointer) return;
        var aroundTip = Matrix.CreateTranslation(-tip.X, -tip.Y)
            * Matrix.CreateScale(frame.PointerScale, frame.PointerScale)
            * Matrix.CreateTranslation(tip.X + frame.PointerShift, tip.Y + frame.PointerShift);
        using var moved = context.PushTransform(aroundTip);
        context.DrawGeometry(Brushes.White, PointerPen, Pointer);

        void DrawRing(IBrush brush, BensonMark.Ring ring)
        {
            using var fadedRing = context.PushOpacity(ring.Opacity);
            context.DrawEllipse(brush, null, tip, ring.Radius, ring.Radius);
        }
    }

    private void DrawFace(DrawingContext context, BensonFace.Pose pose)
    {
        using (context.PushTransform(Matrix.CreateTranslation(0, pose.Lift))) context.DrawGeometry(Brushes.White, null, Head);
        var ink = UiKit.Hex(BensonFace.Ink(_palette));
        foreach (double x in (double[])[BensonFace.LeftEye, BensonFace.RightEye])
        {
            using var there = context.PushTransform(Matrix.CreateTranslation(x + pose.LookX, BensonFace.EyeLine + pose.Lift + pose.LookY));
            if (pose.Eyes == BensonFace.Eyes.Open)
            {
                var (width, height) = BensonFace.EyeSize(pose.Open);
                context.DrawRectangle(ink, null, new Rect(-width / 2, -height / 2, width, height), Math.Min(width, height) / 2, Math.Min(width, height) / 2);
            }
            else if (pose.Eyes == BensonFace.Eyes.Smiling) context.DrawGeometry(null, new Pen(ink, BensonFace.SmilingLine, lineCap: PenLineCap.Round), SmilingEye);
            else context.DrawGeometry(null, new Pen(ink, BensonFace.ClosedLine, lineCap: PenLineCap.Round), ClosedEye);
        }
    }

    private static IBrush[] PaletteBrushes(BensonMark.Palette palette) => BensonMark.Colors(palette).Select(UiKit.Hex).ToArray();
}
