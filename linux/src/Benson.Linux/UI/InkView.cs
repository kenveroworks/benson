using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Benson.Core.Ink;
using Benson.Core.Models;

namespace Benson.Linux.UI;

/// <summary>Shows a page of ink on one monitor. What is new on it is drawn stroke by stroke, and a drawing that was moved slides there.</summary>
internal sealed class InkView : Control
{
    private const double SlideSeconds = 0.35;
    /// <summary>What makes ink readable on any background: soft edges of the opposite brightness, so much wider and so strong.</summary>
    private static readonly (double Grow, double Strength)[] Edges = [(3.4, 0.07), (2.2, 0.11), (1.1, 0.18)];

    private sealed class Piece(InkPart part)
    {
        public InkPart Part { get; } = part;
        /// <summary>The shapes to fill: three soft edges and the ink. For words only the ink.</summary>
        public Geometry?[] Shapes { get; set; } = [];
        public double Shown { get; set; } = -1;
        /// <summary>Of words, without the turn.</summary>
        public Rect Area { get; set; }
    }

    private readonly List<Piece> _pieces = [];
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private InkPage _page = InkPage.Empty;
    private PointD _cameFrom;
    private bool _keepsStill;
    private IReadOnlySet<Guid> _dragged = new HashSet<Guid>();
    private PointD _dragOffset;
    private IReadOnlySet<Guid> _chosen = new HashSet<Guid>();
    private InkChoice? _choice;
    /// <summary>When each animation on the page began: it goes on when something else is drawn.</summary>
    private readonly Dictionary<string, long> _began = [];

    public InkView()
    {
        IsHitTestVisible = false;
        _timer.Tick += (_, _) =>
        {
            if (Seconds >= Math.Max(_page.Seconds, _cameFrom == PointD.Zero ? 0 : SlideSeconds))
            {
                if (HasMoving) _timer.Interval = TimeSpan.FromMilliseconds(33);
                else _timer.Stop();
            }
            InvalidateVisual();
        };
    }

    private bool HasMoving => _pieces.Any(piece => piece.Part.Shape is InkMoving);

    private double Seconds => _keepsStill ? double.MaxValue : _clock.Elapsed.TotalSeconds;

    /// <param name="cameFrom">Where a drawing that was moved was before, seen from where it is now.</param>
    /// <param name="keepsStill">The user asked the system for less movement.</param>
    public void Show(InkPage page, PointD cameFrom, bool keepsStill)
    {
        (_page, _cameFrom, _keepsStill) = (page, cameFrom, keepsStill);
        _dragOffset = PointD.Zero;
        _pieces.Clear();
        foreach (var part in page.Parts) _pieces.Add(new Piece(part));
        foreach (string gone in _began.Keys.Except(page.Parts.Select(part => part.Id)).ToList()) _began.Remove(gone);
        _clock.Restart();
        _timer.Interval = TimeSpan.FromMilliseconds(16);
        if ((keepsStill && !HasMoving) || page.Parts.Count == 0) _timer.Stop();
        else _timer.Start();
        InvalidateVisual();
    }

    /// <summary>These drawings are being dragged, and are so far from their place by now.</summary>
    public void Drag(IReadOnlySet<Guid> items, PointD offset)
    {
        (_dragged, _dragOffset) = (items, offset);
        InvalidateVisual();
    }

    /// <summary>The drawing that the user has clicked on gets an outline, and an X that takes it away.</summary>
    public void Choose(IReadOnlySet<Guid> items, InkChoice? choice)
    {
        _chosen = items;
        if (choice == _choice) return;
        _choice = choice;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_pieces.Count == 0) return;
        double seconds = Seconds, slid = Math.Clamp(seconds / SlideSeconds, 0, 1), left = 1 - slid * slid * (3 - 2 * slid);
        using var place = context.PushTransform(Matrix.CreateTranslation(_cameFrom.X * left, _cameFrom.Y * left));
        foreach (var piece in _pieces)
        {
            double progress = piece.Part.Progress(seconds);
            if (progress == piece.Shown) continue;
            piece.Shown = progress;
            Prepare(piece, progress);
        }
        // Every soft edge lies under all of the ink, so that no line fades where it meets another.
        foreach (var piece in _pieces) Draw(context, piece, isEdge: true);
        foreach (var piece in _pieces) Draw(context, piece, isEdge: false);
        if (_choice is not { } choice) return;
        using var held = _dragOffset != PointD.Zero && _chosen.Overlaps(_dragged) ? context.PushTransform(Matrix.CreateTranslation(_dragOffset.X, _dragOffset.Y)) : default;
        var (line, at) = (choice.Outline, new Point(choice.Cross.X, choice.Cross.Y));
        context.DrawRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(140, 140, 140), 0.8), 1.2, new DashStyle([3.3, 3.3], 0)), new Rect(line.X, line.Y, line.Width, line.Height), 10, 10);
        context.DrawEllipse(new SolidColorBrush(Color.FromRgb(28, 28, 28)), new Pen(new SolidColorBrush(Colors.White, 0.35), 1), at, InkGrab.CrossRadius, InkGrab.CrossRadius);
        var stroke = new Pen(Brushes.White, 1.8, lineCap: PenLineCap.Round);
        const double arm = 3.6;
        context.DrawLine(stroke, new Point(at.X - arm, at.Y - arm), new Point(at.X + arm, at.Y + arm));
        context.DrawLine(stroke, new Point(at.X - arm, at.Y + arm), new Point(at.X + arm, at.Y - arm));
    }

    private static void Prepare(Piece piece, double progress)
    {
        switch (piece.Part.Shape)
        {
            case InkStroke stroke:
                piece.Shapes = [.. Edges.Select(edge => GeometryOf(stroke.Line, progress, edge.Grow)), GeometryOf(stroke.Line, progress, 0)];
                break;
            case InkWords words when piece.Shapes.Length == 0:
            {
                var text = TextOf(words.Text, words.Size);
                double top = words.Center.Y - text.Height / 2, wide = text.Width + 24;
                piece.Shapes = [text.BuildGeometry(new Point(words.Center.X - text.MaxTextWidth / 2, top))];
                piece.Area = new Rect(words.Center.X - wide / 2, top - 12, wide, text.Height + 24);
                break;
            }
        }
    }

    private void Draw(DrawingContext context, Piece piece, bool isEdge)
    {
        var part = piece.Part;
        if (piece.Shown <= 0) return;
        using var place = _dragOffset != PointD.Zero && _dragged.Contains(part.Item) ? context.PushTransform(Matrix.CreateTranslation(_dragOffset.X, _dragOffset.Y)) : default;
        var other = part.OnDark ? Colors.Black : Colors.White;
        double strength = part.OnDark ? 1 : 2.2;
        var color = Color.FromRgb((byte)Math.Round(part.Color.Red * 255), (byte)Math.Round(part.Color.Green * 255), (byte)Math.Round(part.Color.Blue * 255));
        switch (part.Shape)
        {
            case InkMoving moving when isEdge:
            {
                var r = new Rect(moving.Area.X, moving.Area.Y, moving.Area.Width, moving.Area.Height);
                var rim = new Pen(new SolidColorBrush(part.OnDark ? Colors.White : Colors.Black, 0.16 * piece.Shown));
                context.DrawRectangle(new SolidColorBrush(color, InkColor.PaperStrength * piece.Shown), rim, r, 16, 16);
                break;
            }
            case InkMoving moving:
                DrawMoving(context, moving, part, piece.Shown);
                break;
            case InkStroke when isEdge:
                for (int i = 0; i < Edges.Length; i++)
                    if (piece.Shapes[i] is { } edge) context.DrawGeometry(new SolidColorBrush(other, Edges[i].Strength * strength), null, edge);
                break;
            case InkStroke:
                if (piece.Shapes[^1] is { } line) context.DrawGeometry(new SolidColorBrush(color), null, line);
                break;
            case InkWords words when piece.Shapes[0] is { } letters:
            {
                using var turn = context.PushTransform(TurnAround(words.Center.X, words.Center.Y, words.Tilt));
                using var soFar = context.PushClip(piece.Area.WithWidth(piece.Area.Width * piece.Shown));
                if (!isEdge)
                {
                    context.DrawGeometry(new SolidColorBrush(color), null, letters);
                    break;
                }
                foreach (var (grow, share) in Edges)
                    context.DrawGeometry(null, new Pen(new SolidColorBrush(other, Math.Min(1, share * strength * 1.4)), grow * 2, lineJoin: PenLineJoin.Round), letters);
                break;
            }
            case InkWash wash when !isEdge:
            {
                var r = new Rect(wash.Area.X, wash.Area.Y, wash.Area.Width, wash.Area.Height);
                double round = Math.Min(7, r.Height * 0.3);
                using var turn = context.PushTransform(TurnAround(wash.Area.MidX, wash.Area.MidY, -0.004));
                using var soFar = context.PushClip(r.WithWidth(r.Width * piece.Shown));
                context.DrawRectangle(new SolidColorBrush(color, part.OnDark ? 0.34 : 0.45), null, r, round, round);
                break;
            }
        }
    }

    /// <summary>One moment of an animation, on its paper.</summary>
    private void DrawMoving(DrawingContext context, InkMoving moving, InkPart part, double shown)
    {
        var motion = moving.Motion;
        if (!_began.TryGetValue(part.Id, out long began)) _began[part.Id] = began = Stopwatch.GetTimestamp();
        double k = moving.Area.Width / motion.Paper.Width;
        using var appears = context.PushOpacity(shown);
        using var cut = context.PushClip(new RoundedRect(new Rect(moving.Area.X, moving.Area.Y, moving.Area.Width, moving.Area.Height), 16));
        using var onPaper = context.PushTransform(Matrix.CreateScale(k, k) * Matrix.CreateTranslation(moving.Area.X, moving.Area.Y));
        foreach (var mark in motion.Heading(part.Item, part.OnDark, LineSize)) DrawMark(context, mark);
        using var inPicture = context.PushTransform(Matrix.CreateTranslation(motion.Origin.X, motion.Origin.Y));
        foreach (var mark in motion.Marks(Stopwatch.GetElapsedTime(began).TotalSeconds, part.Item, part.OnDark, LineSize)) DrawMark(context, mark);
    }

    private static void DrawMark(DrawingContext context, InkMotion.Mark mark)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)Math.Round(mark.Color.Red * 255), (byte)Math.Round(mark.Color.Green * 255), (byte)Math.Round(mark.Color.Blue * 255)));
        switch (mark.Shape)
        {
            case InkMotion.Stroke stroke:
                context.DrawGeometry(brush, null, GeometryOf(stroke.Line, 1, 0));
                break;
            case InkMotion.Area area:
            {
                var geometry = new StreamGeometry();
                using (var shape = geometry.Open())
                {
                    shape.SetFillRule(FillRule.NonZero);
                    shape.BeginFigure(new Point(area.Points[0].X, area.Points[0].Y), isFilled: true);
                    foreach (var p in area.Points.Skip(1)) shape.LineTo(new Point(p.X, p.Y));
                    shape.EndFigure(isClosed: true);
                }
                context.DrawGeometry(brush, null, geometry);
                break;
            }
            case InkMotion.Words words:
            {
                var text = LineOf(words.Text, words.Size, brush);
                context.DrawText(text, new Point(words.Center.X - text.Width / 2, words.Center.Y - text.Height / 2));
                break;
            }
        }
    }

    private static Matrix TurnAround(double x, double y, double radians) =>
        Matrix.CreateTranslation(-x, -y) * Matrix.CreateRotation(radians) * Matrix.CreateTranslation(x, y);

    private static StreamGeometry GeometryOf(InkLine line, double progress, double grow)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.SetFillRule(FillRule.NonZero);
        foreach (var shape in line.Outline(progress, grow))
        {
            context.BeginFigure(new Point(shape[0].X, shape[0].Y), isFilled: true);
            for (int i = 1; i < shape.Count; i++) context.LineTo(new Point(shape[i].X, shape[i].Y));
            context.EndFigure(isClosed: true);
        }
        return geometry;
    }

    // ---------------- handwriting ----------------

    /// <summary>No Linux has a handwriting font for certain. Without one of these the words are in its usual font.</summary>
    private static readonly string[] HandwritingFonts =
        ["Patrick Hand", "Caveat Brush", "Comic Neue", "Comic Relief", "Humor Sans", "Purisa", "Segoe Print", "Comic Sans MS"];

    private static readonly Lazy<Typeface> Handwriting = new(() =>
    {
        try
        {
            var installed = FontManager.Current.SystemFonts.Select(font => font.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (HandwritingFonts.FirstOrDefault(installed.Contains) is { } name) return new Typeface(new FontFamily(name));
        }
        catch { }
        return new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.Medium);
    });

    /// <summary>The room that handwritten words take.</summary>
    public static SizeD TextSize(string text, double size)
    {
        var written = TextOf(text, size);
        return new SizeD(Math.Ceiling(written.Width), Math.Ceiling(written.Height));
    }

    /// <summary>The room that they take in one line.</summary>
    private static SizeD LineSize(string text, double size)
    {
        var written = LineOf(text, size, Brushes.White);
        return new SizeD(Math.Ceiling(written.Width), Math.Ceiling(written.Height));
    }

    private static FormattedText LineOf(string text, double size, IBrush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Handwriting.Value, size, brush);

    /// <summary>Its lines are centered in <see cref="FormattedText.MaxTextWidth"/>.</summary>
    private static FormattedText TextOf(string text, double size) => new(
        text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Handwriting.Value, size, Brushes.White)
    {
        MaxTextWidth = size * InkPage.WidestWords,
        TextAlignment = TextAlignment.Center
    };
}
