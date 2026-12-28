using System.Windows;
using System.Windows.Media;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using WpfColor = System.Windows.Media.Color;

namespace Benson.Windows.UI.Liquid;

/// <summary>
/// Native WPF drawing of the OG Liquid Glass material: vertical obsidian → dark-silver glass gradient,
/// 1 px specular inner rim, subtle semantic tint and the top-center droplet meniscus. No top glare bar.
/// </summary>
public static class LiquidGlassPainter
{
    /// <summary>Number of gradient stops sampled from the glass curve.</summary>
    public const int GlassGradientStops = 12;

    /// <summary>Rounded rectangle geometry with the radius clamped to the box.</summary>
    public static RectangleGeometry RoundedRect(Rect bounds, double radius)
    {
        double r = LiquidSpec.ClampRadius(radius, bounds.Width, bounds.Height);
        var geometry = new RectangleGeometry(bounds, r, r);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>
    /// Vertical glass gradient (top → bottom) sampled from color lerp(#030304 → #32323A, pow(t, 1.45)) and
    /// alpha lerp(0.988 → 0.788, pow(t, 1.45)). Absolute mapping over <paramref name="bounds"/>.
    /// </summary>
    public static LinearGradientBrush CreateGlassBrush(Rect bounds)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(bounds.Left, bounds.Top),
            EndPoint = new Point(bounds.Left, bounds.Top + Math.Max(bounds.Height, 1)),
            SpreadMethod = GradientSpreadMethod.Pad
        };
        for (int i = 0; i < GlassGradientStops; i++)
        {
            double t = i / (double)(GlassGradientStops - 1);
            double g = Math.Pow(t, LiquidSpec.GlassGradientExponent);
            var color = LiquidSpec.LerpColor(LiquidSpec.GlassTop, LiquidSpec.GlassBottom, g);
            brush.GradientStops.Add(new GradientStop(color, t));
        }
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Specular rim gradient: alpha #1AFFFFFF (top) → #84FFFFFF (bottom). When <paramref name="tint"/> is given it is
    /// used as the rim color (the caller mixes white toward the semantic tint like the shader's rim_color).
    /// </summary>
    public static LinearGradientBrush CreateRimBrush(Rect bounds, WpfColor? tint = null)
    {
        var color = tint ?? LiquidSpec.White;
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(bounds.Left, bounds.Top),
            EndPoint = new Point(bounds.Left, bounds.Top + Math.Max(bounds.Height, 1)),
            SpreadMethod = GradientSpreadMethod.Pad
        };
        brush.GradientStops.Add(new GradientStop(LiquidSpec.ColorWithAlpha(color, LiquidSpec.RimTop.A / 255.0), 0));
        brush.GradientStops.Add(new GradientStop(LiquidSpec.ColorWithAlpha(color, LiquidSpec.RimBottom.A / 255.0), 1));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Subtle bottom tint overlay: <paramref name="tint"/> at alpha ≈ 0.11 × <paramref name="strength"/> × pow(t, 1.45).
    /// </summary>
    public static LinearGradientBrush CreateTintBrush(Rect bounds, WpfColor tint, double strength)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(bounds.Left, bounds.Top),
            EndPoint = new Point(bounds.Left, bounds.Top + Math.Max(bounds.Height, 1)),
            SpreadMethod = GradientSpreadMethod.Pad
        };
        double baseAlpha = Math.Clamp(strength, 0, 1) * LiquidSpec.TintOverlayFactor * (tint.A / 255.0);
        for (int i = 0; i < GlassGradientStops; i++)
        {
            double t = i / (double)(GlassGradientStops - 1);
            double g = Math.Pow(t, LiquidSpec.GlassGradientExponent);
            brush.GradientStops.Add(new GradientStop(LiquidSpec.ColorWithAlpha(tint, baseAlpha * g), t));
        }
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Top-center droplet neck: a filled bezier shape from y = 0 (top edge of the window) down to the pill's top edge,
    /// <paramref name="width"/> wide at the bezel, with concave sides that pinch and flare into the pill's top edge.
    /// <paramref name="radius"/> is the pill's corner radius (keeps the flare on the flat part of the top edge);
    /// <paramref name="overlap"/> extends the neck slightly into the pill so a union fill has no seam.
    /// </summary>
    public static Geometry MeniscusGeometry(Rect pill, double width = LiquidSpec.MeniscusWidth, double radius = 0, double overlap = 2)
    {
        // Narrow pills (the 54 px orb) get a proportionally narrower neck so it never swallows the surface.
        double half = Math.Min(Math.Max(0, width), Math.Max(0, pill.Width) * 0.6) / 2;
        double cx = pill.Left + pill.Width / 2;
        double top = 0;
        double bottom = pill.Top + Math.Max(0, overlap);
        var geometry = new StreamGeometry();
        if (half <= 0.5 || bottom - top <= 0.5)
        {
            geometry.Freeze();
            return geometry;
        }

        double h = bottom - top;
        double flatHalf = Math.Max(0, pill.Width / 2 - Math.Max(0, radius));
        double bottomHalf = Math.Min(half * 0.9, Math.Max(flatHalf, half * 0.35));
        double waistInset = half * 0.32;
        double flare = half * 0.32;

        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(cx - half, top), isFilled: true, isClosed: true);
            ctx.BezierTo(
                new Point(cx - half + waistInset, top + h * 0.30),
                new Point(cx - bottomHalf + flare, bottom),
                new Point(cx - bottomHalf, bottom),
                isStroked: true, isSmoothJoin: true);
            ctx.LineTo(new Point(cx + bottomHalf, bottom), isStroked: true, isSmoothJoin: true);
            ctx.BezierTo(
                new Point(cx + bottomHalf - flare, bottom),
                new Point(cx + half - waistInset, top + h * 0.30),
                new Point(cx + half, top),
                isStroked: true, isSmoothJoin: true);
        }
        geometry.Freeze();
        return geometry;
    }

    /// <summary>
    /// Draws the top-center meniscus alone, filled with the same glass gradient as the pill (the gradient clamps to
    /// the top obsidian color above the pill's top edge).
    /// </summary>
    public static void DrawTopCenterMeniscus(DrawingContext dc, Rect pill, double radius, double width = LiquidSpec.MeniscusWidth)
    {
        if (pill.Width <= 0 || pill.Top <= 0.5 || width <= 1) return;
        var geometry = MeniscusGeometry(pill, width, radius, overlap: 1);
        if (geometry.Bounds.IsEmpty) return;
        dc.DrawGeometry(CreateGlassBrush(pill), null, geometry);
    }

    /// <summary>
    /// Draws one liquid-glass pill: glass gradient fill (plus optional top-center meniscus), optional bottom tint
    /// overlay, and the 1 px inner specular rim. <paramref name="opacity"/> fades the whole surface.
    /// </summary>
    public static void DrawGlass(
        DrawingContext dc,
        Rect bounds,
        double radius,
        double opacity,
        WpfColor? tint = null,
        double tintStrength = 0,
        bool topCenterMeniscus = false,
        double meniscusWidth = LiquidSpec.MeniscusWidth)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        double o = Math.Clamp(opacity, 0, 1);
        if (o <= 0.001) return;
        double r = LiquidSpec.ClampRadius(radius, bounds.Width, bounds.Height);
        bool drawMeniscus = topCenterMeniscus && bounds.Top > 0.5 && meniscusWidth > 1;
        var glassBrush = CreateGlassBrush(bounds);

        dc.PushOpacity(o);
        dc.DrawGeometry(glassBrush, null, RoundedRect(bounds, r));
        if (tint is { } tintColor && tintStrength > 0.0001)
            dc.DrawGeometry(CreateTintBrush(bounds, tintColor, tintStrength), null, RoundedRect(bounds, r));

        // 1 px inner specular rim (inset 0.5, pen 1.0), snapped with a guideline set for crisp edges
        double inset = LiquidSpec.RimInset;
        double rimRadius = Math.Max(0, r - inset);
        var rimRect = new Rect(
            bounds.X + inset,
            bounds.Y + inset,
            Math.Max(0, bounds.Width - inset * 2),
            Math.Max(0, bounds.Height - inset * 2));
        WpfColor? rimTint = null;
        if (tint is { } tc)
            rimTint = LiquidSpec.LerpColor(LiquidSpec.White, tc, Math.Clamp(tintStrength * 0.6, 0, 0.6));
        var rimPen = new Pen(CreateRimBrush(bounds, rimTint), LiquidSpec.RimThickness) { LineJoin = PenLineJoin.Round };
        rimPen.Freeze();

        var guidelines = new GuidelineSet();
        guidelines.GuidelinesX.Add(rimRect.Left);
        guidelines.GuidelinesX.Add(rimRect.Right);
        guidelines.GuidelinesY.Add(rimRect.Top);
        guidelines.GuidelinesY.Add(rimRect.Bottom);
        guidelines.Freeze();

        dc.PushGuidelineSet(guidelines);
        dc.DrawRoundedRectangle(null, rimPen, rimRect, rimRadius, rimRadius);
        dc.Pop();

        // Droplet neck drawn last so it merges seamlessly into the pill's top edge (covers the rim segment there)
        if (drawMeniscus)
        {
            var neck = MeniscusGeometry(bounds, meniscusWidth, r, overlap: 2);
            if (!neck.Bounds.IsEmpty) dc.DrawGeometry(glassBrush, null, neck);
        }
        dc.Pop();
    }
}
