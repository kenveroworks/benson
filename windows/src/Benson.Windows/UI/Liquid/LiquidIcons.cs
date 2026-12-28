using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace Benson.Windows.UI.Liquid;

/// <summary>
/// Vector icons of the OG Liquid Glass UI (exact SVG path data from reference index.html) plus drawing helpers.
/// All geometries are frozen and expressed in their SVG viewBox coordinates.
/// </summary>
public static class LiquidIcons
{
    // ── ViewBoxes & stroke widths (index.html) ──────────────────────────────
    public const double PointerViewBox = 100;
    public const double PointerStrokeWidth = 11;

    public const double ViewBox20 = 20;
    public const double ViewBox16 = 16;

    public const double MicStrokeWidth = 1.95;
    public const double PlusStrokeWidth = 2.1;
    public const double ChevronStrokeWidth = 2.1;
    public const double SendStrokeWidth = 2.1;
    public const double CloseStrokeWidth = 1.5;
    public const double DismissStrokeWidth = 1.7;
    public const double SettingsStrokeWidth = 1.95;
    public const double CompactSettingsStrokeWidth = 1.5;
    public const double UndoStrokeWidth = 1.7;
    public const double CheckStrokeWidth = 1.7;

    // ── Pointer mark (100×100 viewBox) ──────────────────────────────────────
    /// <summary>Official Benson rounded pointer path: <c>M 28.0,27.0 L 73.8,43.5 L 53.4,52.4 L 44.5,72.8 Z</c>.</summary>
    public static Geometry Pointer { get; } = Freeze(Geometry.Parse("M 28.0,27.0 L 73.8,43.5 L 53.4,52.4 L 44.5,72.8 Z"));

    // ── 20×20 icons ─────────────────────────────────────────────────────────
    /// <summary>Microphone: rounded capsule rect (7, 2.6, 6×9.4, r3) + cradle arc and stem.</summary>
    public static Geometry Mic { get; } = Freeze(Group(
        new RectangleGeometry(new Rect(7, 2.6, 6, 9.4), 3, 3),
        Geometry.Parse("M4.5 9.3a5.5 5.5 0 0 0 11 0M10 14.9v2.5")));

    /// <summary>Plus / new session: <c>M10 4.5v11M4.5 10h11</c>.</summary>
    public static Geometry Plus { get; } = Freeze(Geometry.Parse("M10 4.5v11M4.5 10h11"));

    /// <summary>Chevron up (rotate 180° when expanded): polyline 5.5 12.2, 10 7.7, 14.5 12.2.</summary>
    public static Geometry Chevron { get; } = Freeze(Geometry.Parse("M5.5 12.2L10 7.7L14.5 12.2"));

    /// <summary>Settings sliders (20×20): two horizontal lines + two knobs.</summary>
    public static Geometry SettingsSlidersLines { get; } = Freeze(Geometry.Parse("M3.2 6.2H16.8M3.2 13.8H16.8"));

    /// <summary>Settings sliders knobs (20×20): circles at (7, 6.2) and (13, 13.8), r 2.1.</summary>
    public static Geometry SettingsSlidersKnobs { get; } = Freeze(Group(
        new EllipseGeometry(new Point(7, 6.2), 2.1, 2.1),
        new EllipseGeometry(new Point(13, 13.8), 2.1, 2.1)));

    /// <summary>Settings sliders (20×20) as one geometry (lines + knobs).</summary>
    public static Geometry SettingsSliders { get; } = Freeze(Group(SettingsSlidersLines, SettingsSlidersKnobs));

    // ── 16×16 icons ─────────────────────────────────────────────────────────
    /// <summary>Send arrow: <c>M8 12.5V3.5M4 7.5l4-4 4 4</c> (drawn dark inside the white 26 px circle).</summary>
    public static Geometry Send { get; } = Freeze(Geometry.Parse("M8 12.5V3.5M4 7.5l4-4 4 4"));

    /// <summary>Close (settings / onboarding): <c>M4 4l8 8M12 4l-8 8</c>.</summary>
    public static Geometry Close { get; } = Freeze(Geometry.Parse("M4 4l8 8M12 4l-8 8"));

    /// <summary>Dismiss (compact pill): <c>M4.5 4.5l7 7M11.5 4.5l-7 7</c>.</summary>
    public static Geometry Dismiss { get; } = Freeze(Geometry.Parse("M4.5 4.5l7 7M11.5 4.5l-7 7"));

    /// <summary>Stop square: filled rounded rect (4.5, 4.5, 7×7, r1.4).</summary>
    public static Geometry StopSquare { get; } = Freeze(new RectangleGeometry(new Rect(4.5, 4.5, 7, 7), 1.4, 1.4));

    /// <summary>Compact settings sliders (16×16): two lines + two knobs.</summary>
    public static Geometry SettingsSlidersCompactLines { get; } = Freeze(Geometry.Parse("M2.5 4.5H13.5M2.5 11.5H13.5"));

    /// <summary>Compact settings sliders knobs (16×16): circles at (5.5, 4.5) and (10.5, 11.5), r 1.5.</summary>
    public static Geometry SettingsSlidersCompactKnobs { get; } = Freeze(Group(
        new EllipseGeometry(new Point(5.5, 4.5), 1.5, 1.5),
        new EllipseGeometry(new Point(10.5, 11.5), 1.5, 1.5)));

    /// <summary>Compact settings sliders (16×16) as one geometry (lines + knobs).</summary>
    public static Geometry SettingsSlidersCompact { get; } = Freeze(Group(SettingsSlidersCompactLines, SettingsSlidersCompactKnobs));

    /// <summary>Optional undo arrow (16×16).</summary>
    public static Geometry Undo { get; } = Freeze(Geometry.Parse("M6 5.5H11.5A3.5 3.5 0 0 1 11.5 12.5H7M8.5 3L6 5.5L8.5 8"));

    /// <summary>Optional check mark (16×16).</summary>
    public static Geometry Check { get; } = Freeze(Geometry.Parse("M3.5 8.5L6.5 11.5L12.5 5"));

    /// <summary>
    /// Draws a stroke (and optionally filled) icon scaled from its SVG viewBox into <paramref name="box"/>.
    /// Pen thickness is scaled with the icon so the visual weight matches the SVG at any size.
    /// </summary>
    public static void DrawIcon(
        DrawingContext dc,
        Geometry geometry,
        Rect box,
        double viewBox,
        double strokeWidth,
        Brush brush,
        bool filled = false,
        double rotationDegrees = 0)
    {
        if (viewBox <= 0 || box.Width <= 0 || box.Height <= 0) return;
        double scale = Math.Min(box.Width, box.Height) / viewBox;
        if (scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale)) return;

        double offsetX = box.X + (box.Width - viewBox * scale) / 2;
        double offsetY = box.Y + (box.Height - viewBox * scale) / 2;

        var transform = new TransformGroup();
        transform.Children.Add(new ScaleTransform(scale, scale));
        if (rotationDegrees != 0)
            transform.Children.Add(new RotateTransform(rotationDegrees, viewBox / 2, viewBox / 2));
        transform.Children.Add(new TranslateTransform(offsetX, offsetY));

        dc.PushTransform(transform);
        Pen? pen = null;
        if (strokeWidth > 0)
        {
            pen = new Pen(brush, strokeWidth)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            if (brush.IsFrozen) pen.Freeze();
        }
        dc.DrawGeometry(filled ? brush : null, pen, geometry);
        dc.Pop();
    }

    /// <summary>
    /// Draws the 20×20 settings sliders icon: lines stroked with <paramref name="strokeBrush"/>, knobs filled with
    /// <paramref name="fillBrush"/> (the pill background) and outlined with <paramref name="strokeBrush"/>.
    /// </summary>
    public static void DrawSettingsIcon(
        DrawingContext dc,
        Rect box,
        Brush strokeBrush,
        Brush fillBrush,
        double strokeWidth = SettingsStrokeWidth) =>
        DrawSliders(dc, box, ViewBox20, SettingsSlidersLines, SettingsSlidersKnobs, strokeWidth, strokeBrush, fillBrush);

    /// <summary>Draws the 16×16 compact settings sliders icon (ready pill).</summary>
    public static void DrawCompactSettingsIcon(
        DrawingContext dc,
        Rect box,
        Brush strokeBrush,
        Brush fillBrush,
        double strokeWidth = CompactSettingsStrokeWidth) =>
        DrawSliders(dc, box, ViewBox16, SettingsSlidersCompactLines, SettingsSlidersCompactKnobs, strokeWidth, strokeBrush, fillBrush);

    /// <summary>
    /// Draws the complete Benson pointer mark (rings, ripple, orbit dot and pointer body) in a 100×100 viewBox
    /// scaled into <paramref name="box"/>, driven by <paramref name="animator"/>. Overflow is not clipped, matching
    /// the SVG's <c>overflow: visible</c>.
    /// </summary>
    public static void DrawPointerMark(DrawingContext dc, Rect box, BensonPointerAnimator animator, Brush brush)
    {
        if (box.Width <= 0 || box.Height <= 0) return;
        double scale = Math.Min(box.Width, box.Height) / PointerViewBox;
        if (scale <= 0) return;
        double offsetX = box.X + (box.Width - PointerViewBox * scale) / 2;
        double offsetY = box.Y + (box.Height - PointerViewBox * scale) / 2;

        var root = new TransformGroup();
        root.Children.Add(new ScaleTransform(scale, scale));
        root.Children.Add(new TranslateTransform(offsetX, offsetY));
        dc.PushTransform(root);

        DrawRing(dc, animator.R3, animator.O3, 2.2, brush);
        DrawRing(dc, animator.R2, animator.O2, 2.6, brush);
        DrawRing(dc, animator.R1, animator.O1, 3.0, brush);
        DrawRing(dc, animator.RippleR, animator.RippleO, 2.8, brush);

        double orbitOpacity = Clamp01(animator.OrbitOpacity);
        if (orbitOpacity > 0.001)
        {
            dc.PushOpacity(orbitOpacity);
            dc.DrawEllipse(brush, null, new Point(animator.OrbitDotX, animator.OrbitDotY), 4.2, 4.2);
            dc.Pop();
        }

        double bodyOpacity = Clamp01(animator.Opacity);
        if (bodyOpacity > 0.001)
        {
            dc.PushOpacity(bodyOpacity);
            var body = new TransformGroup();
            body.Children.Add(new TranslateTransform(-50, -50));
            body.Children.Add(new ScaleTransform(animator.Scale, animator.Scale));
            body.Children.Add(new RotateTransform(animator.Rot));
            body.Children.Add(new TranslateTransform(50, 50));
            body.Children.Add(new TranslateTransform(animator.Px, animator.Py));
            dc.PushTransform(body);
            var pen = new Pen(brush, PointerStrokeWidth)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            if (brush.IsFrozen) pen.Freeze();
            dc.DrawGeometry(brush, pen, Pointer);
            dc.Pop();
            dc.Pop();
        }

        dc.Pop();
    }

    private static void DrawRing(DrawingContext dc, double radius, double opacity, double strokeWidth, Brush brush)
    {
        double r = Math.Max(0, radius);
        double o = Clamp01(opacity);
        if (r <= 0.01 || o <= 0.001) return;
        var pen = new Pen(brush, strokeWidth);
        if (brush.IsFrozen) pen.Freeze();
        dc.PushOpacity(o);
        dc.DrawEllipse(null, pen, new Point(BensonPointerAnimator.TipX, BensonPointerAnimator.TipY), r, r);
        dc.Pop();
    }

    private static void DrawSliders(
        DrawingContext dc,
        Rect box,
        double viewBox,
        Geometry lines,
        Geometry knobs,
        double strokeWidth,
        Brush strokeBrush,
        Brush fillBrush)
    {
        if (box.Width <= 0 || box.Height <= 0) return;
        double scale = Math.Min(box.Width, box.Height) / viewBox;
        if (scale <= 0) return;
        double offsetX = box.X + (box.Width - viewBox * scale) / 2;
        double offsetY = box.Y + (box.Height - viewBox * scale) / 2;

        var transform = new TransformGroup();
        transform.Children.Add(new ScaleTransform(scale, scale));
        transform.Children.Add(new TranslateTransform(offsetX, offsetY));
        dc.PushTransform(transform);

        var pen = new Pen(strokeBrush, strokeWidth)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        if (strokeBrush.IsFrozen) pen.Freeze();
        dc.DrawGeometry(null, pen, lines);
        dc.DrawGeometry(fillBrush, pen, knobs);
        dc.Pop();
    }

    private static double Clamp01(double v) => Math.Max(0, Math.Min(1, v));

    private static GeometryGroup Group(params Geometry[] children)
    {
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var child in children) group.Children.Add(child);
        return group;
    }

    private static Geometry Freeze(Geometry geometry)
    {
        geometry.Freeze();
        return geometry;
    }
}
