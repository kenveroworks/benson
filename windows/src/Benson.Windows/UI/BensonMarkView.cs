using System.Diagnostics;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfMedia = System.Windows.Media;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>
/// Draws <see cref="BensonMark"/>. Its timer runs only while the mark moves and is on screen, so a still mark
/// costs nothing. It keeps still when "Animation effects" is off in Windows.
/// </summary>
internal sealed class BensonMarkView : Wpf.FrameworkElement
{
    private static readonly WpfMedia.Geometry Pointer = WpfHelpers.Freeze(WpfMedia.Geometry.Parse(BensonMark.PointerPath));
    private static readonly WpfMedia.Pen PointerPen = WpfHelpers.Freeze(new WpfMedia.Pen(WpfHelpers.WhiteBrush, BensonMark.PointerOutline)
    {
        LineJoin = WpfMedia.PenLineJoin.Round
    });
    private static readonly WpfMedia.Geometry Disc = WpfHelpers.Freeze(
        new WpfMedia.EllipseGeometry(new Wpf.Point(BensonMark.Side / 2, BensonMark.Side / 2), BensonMark.Side / 2, BensonMark.Side / 2));
    private static readonly WpfMedia.Geometry Head = WpfHelpers.Freeze(WpfMedia.Geometry.Parse(BensonFace.HeadPath)),
        SmilingEye = WpfHelpers.Freeze(WpfMedia.Geometry.Parse(BensonFace.SmilingEye)), ClosedEye = WpfHelpers.Freeze(WpfMedia.Geometry.Parse(BensonFace.ClosedEye));

    private readonly WpfThreading.DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private WpfMedia.Brush[] _brushes = Brushes(BensonMark.Palette.Blue);
    private BensonMark.Palette _palette = BensonMark.Palette.Blue;
    private BensonMark.Motion _motion = BensonMark.Motion.Still;
    private double _level;
    private double _targetLevel;
    private BensonMark.Figure _figure;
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

    public BensonMarkView(double size, BensonMark.Figure figure = BensonMark.Figure.Mascot)
    {
        Width = size;
        Height = size;
        IsHitTestVisible = false;
        _figure = figure;
        _timer = new WpfThreading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) =>
        {
            _level += (_targetLevel - _level) * 0.4;
            InvalidateVisual();
            UpdateTimer();
        };
        IsVisibleChanged += (_, _) => UpdateTimer();
    }

    public void Show(BensonMark.Palette palette, BensonMark.Motion motion)
    {
        if (palette == _palette && motion == _motion) return;
        _before = FaceNow();
        if (palette != _palette) _brushes = Brushes(palette);
        _palette = palette;
        _motion = motion;
        _clock.Restart();
        InvalidateVisual();
        UpdateTimer();
    }

    /// <summary>The voice level from 0 to 1, about 20 times a second. Only a listening mark follows it.</summary>
    public void SetLevel(float level)
    {
        _targetLevel = float.IsFinite(level) ? Math.Clamp(level, 0f, 1f) : 0;
        UpdateTimer();
    }

    private void UpdateTimer() =>
        _timer.IsEnabled = IsVisible && Wpf.SystemParameters.ClientAreaAnimation && _motion switch
        {
            BensonMark.Motion.Still => _figure == BensonMark.Figure.Mascot && _clock.Elapsed.TotalSeconds < BensonFace.ChangeSeconds,
            BensonMark.Motion.Voice => Math.Abs(_targetLevel - _level) > 0.005 || _clock.Elapsed.TotalSeconds < BensonFace.ChangeSeconds,
            _ => true
        };

    private BensonFace.Pose FaceNow()
    {
        var mood = BensonFace.MoodOf(_palette, _motion);
        double seconds = _clock.Elapsed.TotalSeconds;
        return Wpf.SystemParameters.ClientAreaAnimation ? _before.Toward(BensonFace.At(mood, seconds, _level), seconds / BensonFace.ChangeSeconds) : BensonFace.At(mood, 0);
    }

    protected override void OnRender(WpfMedia.DrawingContext dc)
    {
        var motion = Wpf.SystemParameters.ClientAreaAnimation ? _motion : BensonMark.Motion.Still;
        var frame = BensonMark.At(motion, _clock.Elapsed.TotalSeconds, _level);
        var tip = new Wpf.Point(BensonMark.Tip, BensonMark.Tip);

        dc.PushTransform(new WpfMedia.ScaleTransform(ActualWidth / BensonMark.Side, ActualHeight / BensonMark.Side));
        dc.PushClip(Disc);
        dc.DrawGeometry(_brushes[0], null, Disc);
        DrawRing(_brushes[1], frame.Outer);
        DrawRing(_brushes[2], frame.Middle);
        DrawRing(_brushes[3], frame.Inner);
        if (_figure == BensonMark.Figure.Mascot) DrawFace(dc, FaceNow());
        else if (_figure == BensonMark.Figure.Pointer)
        {
            dc.PushTransform(new WpfMedia.TranslateTransform(frame.PointerShift, frame.PointerShift));
            dc.PushTransform(new WpfMedia.ScaleTransform(frame.PointerScale, frame.PointerScale, tip.X, tip.Y));
            dc.DrawGeometry(WpfHelpers.WhiteBrush, PointerPen, Pointer);
            dc.Pop();
            dc.Pop();
        }
        dc.Pop();
        dc.Pop();

        void DrawRing(WpfMedia.Brush brush, BensonMark.Ring ring)
        {
            dc.PushOpacity(ring.Opacity);
            dc.DrawEllipse(brush, null, tip, ring.Radius, ring.Radius);
            dc.Pop();
        }
    }

    private void DrawFace(WpfMedia.DrawingContext dc, BensonFace.Pose pose)
    {
        dc.PushTransform(new WpfMedia.TranslateTransform(0, pose.Lift));
        dc.DrawGeometry(WpfHelpers.WhiteBrush, null, Head);
        dc.Pop();
        var ink = WpfHelpers.HexBrush(BensonFace.Ink(_palette));
        foreach (double x in (double[])[BensonFace.LeftEye, BensonFace.RightEye])
        {
            dc.PushTransform(new WpfMedia.TranslateTransform(x + pose.LookX, BensonFace.EyeLine + pose.Lift + pose.LookY));
            if (pose.Eyes == BensonFace.Eyes.Open)
            {
                var (width, height) = BensonFace.EyeSize(pose.Open);
                dc.DrawRoundedRectangle(ink, null, new Wpf.Rect(-width / 2, -height / 2, width, height), Math.Min(width, height) / 2, Math.Min(width, height) / 2);
            }
            else dc.DrawGeometry(null, Line(ink, pose.Eyes == BensonFace.Eyes.Smiling ? BensonFace.SmilingLine : BensonFace.ClosedLine), pose.Eyes == BensonFace.Eyes.Smiling ? SmilingEye : ClosedEye);
            dc.Pop();
        }
    }

    private static WpfMedia.Pen Line(WpfMedia.Brush ink, double width) => new(ink, width) { StartLineCap = WpfMedia.PenLineCap.Round, EndLineCap = WpfMedia.PenLineCap.Round };

    private static WpfMedia.Brush[] Brushes(BensonMark.Palette palette) =>
        BensonMark.Colors(palette).Select(hex => (WpfMedia.Brush)WpfHelpers.HexBrush(hex)).ToArray();
}
