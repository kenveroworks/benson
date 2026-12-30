using Benson.Core.Models;

namespace Benson.Core.Ink;

/// <summary>One stroke of a pen: where it goes, and how thick it is at each point.</summary>
public sealed class InkLine
{
    /// <param name="points">Where it goes, a point every 2 or so.</param>
    /// <param name="halfWidths">Half the thickness at each point.</param>
    /// <param name="length">The way that the pen went.</param>
    public InkLine(IReadOnlyList<PointD> points, IReadOnlyList<double> halfWidths, double length)
    {
        Points = points;
        HalfWidths = halfWidths;
        Length = length;
    }

    public IReadOnlyList<PointD> Points { get; }
    public IReadOnlyList<double> HalfWidths { get; }
    public double Length { get; }

    public InkLine MovedBy(double dx, double dy) => new([.. Points.Select(p => new PointD(p.X + dx, p.Y + dy))], HalfWidths, Length);

    /// <summary>
    /// The first part of the stroke as closed shapes to fill, <paramref name="grow"/> thicker on each side: its outline
    /// and two round ends. All of them turn the same way, so that they never cut a hole in each other.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<PointD>> Outline(double progress = 1, double grow = 0)
    {
        int count = Math.Min(Points.Count, (int)Math.Ceiling(Points.Count * Math.Clamp(progress, 0, 1)));
        if (count < 2) return [];
        var left = new List<PointD>(count);
        var right = new List<PointD>(count);
        for (int i = 0; i < count; i++)
        {
            PointD a = Points[Math.Max(0, i - 1)], b = Points[Math.Min(Points.Count - 1, i + 1)], at = Points[i];
            double d = Math.Max(0.001, a.DistanceTo(b)), w = HalfWidths[i] + grow;
            double nx = -(b.Y - a.Y) / d, ny = (b.X - a.X) / d;
            left.Add(new PointD(at.X + nx * w, at.Y + ny * w));
            right.Add(new PointD(at.X - nx * w, at.Y - ny * w));
        }
        right.Reverse();
        left.AddRange(right);
        return [left, End(0), End(count - 1)];

        IReadOnlyList<PointD> End(int i)
        {
            double w = HalfWidths[i] + grow;
            var round = new List<PointD>(14);
            for (int k = 0; k < 14; k++)
            {
                double u = -k / 14.0 * 2 * Math.PI;
                round.Add(new PointD(Points[i].X + Math.Cos(u) * w, Points[i].Y + Math.Sin(u) * w));
            }
            return round;
        }
    }

    /// <summary>The area that the ink takes.</summary>
    public RectD Area()
    {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        foreach (var p in Outline().SelectMany(shape => shape))
        {
            left = Math.Min(left, p.X);
            top = Math.Min(top, p.Y);
            right = Math.Max(right, p.X);
            bottom = Math.Max(bottom, p.Y);
        }
        return right < left ? RectD.Empty : new RectD(left, top, right - left, bottom - top);
    }
}

/// <summary>Draws lines as a hand with a pen would: they swell and thin out, drift a little, and no corner is quite exact.</summary>
public sealed class InkPen
{
    public const double Width = 3;

    private ulong _state;

    /// <summary>The same drawing always looks the same.</summary>
    public InkPen(Guid id, ulong salt = 0) =>
        _state = unchecked(BitConverter.ToUInt64(id.ToByteArray(), 0) + salt * 0x9E37_79B9_7F4A_7C15UL) | 1;

    /// <summary>From -1 to 1.</summary>
    public double Random()
    {
        _state = unchecked(_state * 6_364_136_223_846_793_005UL + 1_442_695_040_888_963_407UL);
        return ((_state >> 33) & 0xFF_FFFF) / (double)0xFF_FFFF * 2 - 1;
    }

    public static PointD Between(PointD a, PointD b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    // ---------------- the hand ----------------

    /// <summary>A smooth curve through the points, sampled every 2 points or so.</summary>
    public static IReadOnlyList<PointD> Smooth(IReadOnlyList<PointD> p)
    {
        if (p.Count < 2) return p;
        var curve = new List<PointD>();
        for (int i = 0; i < p.Count - 1; i++)
        {
            PointD a = p[Math.Max(0, i - 1)], b = p[i], c = p[i + 1], d = p[Math.Min(p.Count - 1, i + 2)];
            int n = Math.Max(1, (int)(b.DistanceTo(c) / 2));
            for (int k = 0; k < n; k++)
            {
                double t = k / (double)n;
                curve.Add(new PointD(On(a.X, b.X, c.X, d.X, t), On(a.Y, b.Y, c.Y, d.Y, t)));
            }
        }
        curve.Add(p[^1]);
        return curve;

        static double On(double a, double b, double c, double d, double t) =>
            0.5 * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (3 * b - a - 3 * c + d) * t * t * t);
    }

    /// <summary>The stroke along a curve. It drifts in a few long waves, starts and ends thin, and is a little heavier going down.</summary>
    public InkLine Stroke(IReadOnlyList<PointD> through, double drift = 1)
    {
        var curve = Smooth(through);
        if (curve.Count < 2) return new InkLine([], [], 0);
        var along = new double[curve.Count];
        for (int i = 1; i < curve.Count; i++) along[i] = along[i - 1] + curve[i].DistanceTo(curve[i - 1]);
        double total = Math.Max(1, along[^1]), amount = drift * Math.Min(1, total / 60);
        var ph = new double[6];
        for (int i = 0; i < ph.Length; i++) ph[i] = Random() * Math.PI;

        var points = new PointD[curve.Count];
        for (int i = 0; i < points.Length; i++)
        {
            double s = along[i];
            points[i] = new PointD(
                curve[i].X + amount * (Math.Sin(s / 61 + ph[0]) * 0.65 + Math.Sin(s / 27 + ph[1]) * 0.3),
                curve[i].Y + amount * (Math.Sin(s / 53 + ph[2]) * 0.65 + Math.Sin(s / 31 + ph[3]) * 0.3));
        }

        double ends = Math.Min(26, total * 0.35);
        var halfWidths = new double[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            PointD a = points[Math.Max(0, i - 1)], b = points[Math.Min(points.Length - 1, i + 1)];
            double s = along[i], fromEnd = Math.Clamp(Math.Min(s / ends, (total - s) / (ends * 1.4)), 0, 1);
            double ease = 0.24 + 0.76 * Math.Sin(fromEnd * Math.PI / 2);
            double down = 1 + 0.12 * Math.Abs(b.Y - a.Y) / Math.Max(0.001, a.DistanceTo(b));
            halfWidths[i] = Math.Max(0.35, Width * 0.5 * ease * down * (1 + 0.2 * Math.Sin(s / 47 + ph[4]) + 0.13 * Math.Sin(s / 19 + ph[5])));
        }
        return new InkLine(points, halfWidths, total);
    }

    // ---------------- shapes ----------------

    /// <summary>One go around a box: round corners, sides that bow, and an end that runs a little past the start.</summary>
    public InkLine Box(RectD r)
    {
        double c = Math.Min(18, Math.Min(r.Width, r.Height) * 0.3), slip = Math.Min(2.2, r.Height * 0.04), runsOver = Math.Min(34, r.Width * 0.3);
        PointD Corner(double x, double y)
        {
            double dx = Random() * slip, dy = Random() * slip;
            return new PointD(x + dx, y + dy);
        }
        PointD tl = Corner(r.Left + c, r.Top + c), tr = Corner(r.Right - c, r.Top + c);
        PointD br = Corner(r.Right - c, r.Bottom - c), bl = Corner(r.Left + c, r.Bottom - c);
        var path = new List<PointD>();
        void Side(PointD a, PointD b, double nx, double ny)
        {
            // A short side hardly bows: it would look like a bump.
            double length = a.DistanceTo(b), bow = Math.Min(2.6, length * 0.018);
            int k = Math.Max(2, (int)(length / 9));
            for (int i = 0; i < k; i++)
            {
                double t = i / (double)k, e = Math.Sin(t * Math.PI) * bow;
                var q = Between(a, b, t);
                path.Add(new PointD(q.X + nx * e, q.Y + ny * e));
            }
        }
        void Turn(PointD m, double from)
        {
            for (int i = 0; i < 4; i++)
            {
                double u = from + i / 4.0 * Math.PI / 2;
                path.Add(new PointD(m.X + Math.Cos(u) * c, m.Y + Math.Sin(u) * c));
            }
        }
        Side(new PointD(tl.X, tl.Y - c), new PointD(tr.X, tr.Y - c), 0, -1);
        Turn(tr, -Math.PI / 2);
        Side(new PointD(tr.X + c, tr.Y), new PointD(br.X + c, br.Y), 1, 0);
        Turn(br, 0);
        Side(new PointD(br.X, br.Y + c), new PointD(bl.X, bl.Y + c), 0, 1);
        Turn(bl, Math.PI / 2);
        Side(new PointD(bl.X - c, bl.Y), new PointD(tl.X - c, tl.Y), -1, 0);
        Turn(tl, Math.PI);
        path.Add(new PointD(tl.X, tl.Y - c - 0.5));
        for (double t = 9; t < runsOver; t += 9) path.Add(new PointD(tl.X + t, tl.Y - c - 0.5 - t * 0.115));
        return Stroke(path);
    }

    /// <summary>Once around, starting at the upper left, with an end that passes the start on the outside.</summary>
    public InkLine Circle(RectD r)
    {
        double rx = Math.Max(6, r.Width / 2), ry = Math.Max(6, r.Height / 2);
        double start = -Math.PI * 0.62 + Random() * 0.25, turn = 2 * Math.PI + 0.42, lean = Random() * 0.02;
        int n = Math.Max(16, (int)((rx + ry) / 7));
        var path = new List<PointD>(n + 1);
        for (int i = 0; i <= n; i++)
        {
            double t = i / (double)n, u = start + turn * t, k = 0.985 + 0.02 * Math.Sin(t * Math.PI * 2 + lean * 40) + 0.05 * t * t;
            path.Add(new PointD(r.MidX + Math.Cos(u) * rx * k + Math.Sin(u) * ry * lean, r.MidY + Math.Sin(u) * ry * k));
        }
        return Stroke(path);
    }

    public InkLine Line(PointD a, PointD b) => Stroke(Arched(a, b, Math.Min(7, a.DistanceTo(b) * 0.03) * Random()));

    /// <summary>Under words: quick, and rising a little at the end.</summary>
    public InkLine Underline(PointD a, PointD b) => Stroke(
        [new PointD(a.X, a.Y + 2), new PointD(Between(a, b, 0.36).X, a.Y - 1.5), new PointD(Between(a, b, 0.72).X, b.Y - 1), new PointD(b.X, b.Y - 3)], drift: 0.6);

    /// <summary>The shaft and the two strokes of the head. It always goes over the top, as a right hand draws it.</summary>
    public IReadOnlyList<InkLine> Arrow(PointD a, PointD b) => Arrow(Arched(a, b, Math.Min(16, a.DistanceTo(b) * 0.13) * (b.X >= a.X ? -1 : 1)));

    public IReadOnlyList<InkLine> Arrow(IReadOnlyList<PointD> path)
    {
        var curve = Smooth(path);
        if (curve.Count < 2) return [];
        double length = 0;
        for (int i = 1; i < curve.Count; i++) length += curve[i].DistanceTo(curve[i - 1]);
        PointD tip = curve[^1], back = curve[Math.Max(0, curve.Count - 7)];
        double angle = Math.Atan2(tip.Y - back.Y, tip.X - back.X), head = Math.Min(16, Math.Max(9, length * 0.24));
        IReadOnlyList<PointD> Barb(double spread, double size)
        {
            var end = new PointD(tip.X - size * Math.Cos(angle + spread), tip.Y - size * Math.Sin(angle + spread));
            var mid = Between(tip, end, 0.5);
            return [new PointD(tip.X + Math.Cos(angle), tip.Y + Math.Sin(angle)), new PointD(mid.X + Math.Cos(angle) * 1.4, mid.Y + Math.Sin(angle) * 1.4), end];
        }
        return [Stroke(path), Stroke(Barb(0.56, head), drift: 0.2), Stroke(Barb(-0.5, head * 0.88), drift: 0.2)];
    }

    /// <summary>Points from one end to the other on a bow. A negative height bows upward on the way to the right.</summary>
    private static IReadOnlyList<PointD> Arched(PointD a, PointD b, double height)
    {
        double d = Math.Max(1, a.DistanceTo(b)), nx = -(b.Y - a.Y) / d, ny = (b.X - a.X) / d;
        PointD At(double t, double k)
        {
            var q = Between(a, b, t);
            return new PointD(q.X + nx * height * k, q.Y + ny * height * k);
        }
        return [At(0, 0), At(0.25, 0.72), At(0.52, 1), At(0.8, 0.6), At(1, 0)];
    }
}
