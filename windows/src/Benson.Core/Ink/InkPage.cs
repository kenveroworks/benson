using Benson.Core.Brain;
using Benson.Core.Models;

namespace Benson.Core.Ink;

/// <summary>What the pen leaves: a stroke, a few words, or a wash of highlighter.</summary>
public abstract record InkShape;

public sealed record InkStroke(InkLine Line) : InkShape;

/// <param name="Center">The middle of the words.</param>
/// <param name="Size">The size of the letters.</param>
/// <param name="Tilt">In radians.</param>
public sealed record InkWords(string Text, PointD Center, double Size, double Tilt) : InkShape;

public sealed record InkWash(RectD Area) : InkShape;

/// <summary>It moves, on paper of its own.</summary>
public sealed record InkMoving(InkMotion Motion, RectD Area) : InkShape;

/// <summary>One thing the pen does.</summary>
/// <param name="Id">The drawing it belongs to, and which part of it.</param>
/// <param name="Item">The drawing it belongs to.</param>
/// <param name="Start">Seconds after the drawing appears.</param>
public sealed record InkPart(string Id, Guid Item, InkShape Shape, InkColor Color, bool OnDark, double Start, double Duration)
{
    /// <summary>It is about something on the screen, not part of a picture of its own.</summary>
    public bool IsMark { get; init; }

    /// <summary>Where the ink is. What runs across the screen is taken in pieces, so that the empty corners beside it stay free.</summary>
    public IEnumerable<RectD> Areas(Func<string, double, SizeD> textSize)
    {
        switch (Shape)
        {
            case InkWash wash:
                return [wash.Area];
            case InkMoving moving:
                return [moving.Area];
            case InkWords words:
            {
                var z = textSize(words.Text, words.Size);
                return [new RectD(words.Center.X - z.Width / 2, words.Center.Y - z.Height / 2, z.Width, z.Height)];
            }
            case InkStroke { Line: var line } when line.Points.Count > 0:
            {
                // A shape that comes back to where it began takes all the room inside it.
                if (line.Points[0].DistanceTo(line.Points[^1]) <= 60) return [line.Area()];
                int step = Math.Max(1, (line.Points.Count + 3) / 4);
                return Enumerable.Range(0, (line.Points.Count + step - 1) / step).Select(i =>
                {
                    var piece = line.Points.Skip(i * step).Take(step + 1).ToList();
                    double left = piece.Min(p => p.X), top = piece.Min(p => p.Y);
                    return new RectD(left - 3, top - 3, piece.Max(p => p.X) - left + 6, piece.Max(p => p.Y) - top + 6);
                });
            }
            default:
                return [];
        }
    }

    public InkPart MovedBy(double dx, double dy) => this with
    {
        Shape = Shape switch
        {
            InkStroke stroke => new InkStroke(stroke.Line.MovedBy(dx, dy)),
            InkWords words => words with { Center = new PointD(words.Center.X + dx, words.Center.Y + dy) },
            InkWash wash => new InkWash(wash.Area with { X = wash.Area.X + dx, Y = wash.Area.Y + dy }),
            InkMoving moving => moving with { Area = moving.Area with { X = moving.Area.X + dx, Y = moving.Area.Y + dy } },
            _ => Shape
        }
    };

    /// <summary>How much of it is there after so many seconds, from 0 to 1. It starts and ends slowly.</summary>
    public double Progress(double seconds)
    {
        if (Duration <= 0) return 1;
        double t = Math.Clamp((seconds - Start) / Duration, 0, 1);
        return t * t * (3 - 2 * t);
    }
}

/// <summary>
/// Turns the shapes the model asked for into a drawing: boxes fit the words in them and stand in line, arrows go from
/// edge to edge, and one thing is drawn after the other. Shapes around things on the screen stay exactly there.
/// The Mac draws the same way (InkPage.swift).
/// </summary>
public sealed class InkPage
{
    public const double WordSize = 22;
    public const double TitleSize = 31;
    /// <summary>Words are never wider than this many times the size of their letters.</summary>
    public const double WidestWords = 13;
    /// <summary>Benson's bar stands here at the top of the screen.</summary>
    internal const double Top = 26;

    public static readonly InkPage Empty = new([], [], 0);

    public IReadOnlyList<InkPart> Parts { get; }

    /// <summary>The room that the ink takes.</summary>
    public IReadOnlyList<RectD> Areas { get; }

    /// <summary>How far down it went to be clear of the bar.</summary>
    public double Aside { get; }

    /// <summary>Whether a diagram stands as it was asked for (true) or was put in line (false). Null without a diagram.</summary>
    public bool? IsAsAsked { get; private init; }

    /// <summary>How long it takes to draw what is new.</summary>
    public double Seconds { get; }

    /// <summary>One thing after the other, and never longer than a person would wait.</summary>
    private InkPage(IReadOnlyList<InkPart> parts, IReadOnlyList<RectD> areas, double aside)
    {
        (Areas, Aside) = (areas, aside);
        double total = parts.Sum(part => part.Duration), faster = total > Brain.DrawingsOnScreen.LongestDrawing ? Brain.DrawingsOnScreen.LongestDrawing / total : 1;
        var timed = new List<InkPart>(parts.Count);
        double now = 0;
        foreach (var part in parts)
        {
            timed.Add(part with { Start = now, Duration = part.Duration * faster });
            now += part.Duration * faster;
        }
        Parts = timed;
        Seconds = now;
    }

    /// <summary>The size of the letters that makes these words fill the space that was asked for.</summary>
    public static double? LettersFilling(HUDDrawing item, Func<string, double, SizeD> textSize)
    {
        if (!item.FillsItsSize || string.IsNullOrEmpty(item.Label)) return null;
        var z = textSize(item.Label, 100);
        return z is { Width: > 0, Height: > 0 } ? Math.Clamp(100 * Math.Min(item.Width / z.Width, item.Height / z.Height), 12, 400) : null;
    }

    /// <summary>Where one lies on its screen, without its name.</summary>
    public static RectD AreaOf(HUDDrawing item, SizeD screen)
    {
        double Within(double value, double low, double high) => Math.Min(Math.Max(value, low), Math.Max(low, high));
        switch (item.Kind)
        {
            case HUDDrawingKind.Box:
            case HUDDrawingKind.Highlight:
            {
                bool isBox = item.Kind == HUDDrawingKind.Box;
                double w = Math.Min(Math.Max(isBox ? 28 : 36, item.Width), screen.Width - 24), h = Math.Min(Math.Max(isBox ? 22 : 20, item.Height), screen.Height - 48);
                return new RectD(Within(item.X, 12, screen.Width - w - 12), Within(item.Y, 28, screen.Height - h - 12), w, h);
            }
            case HUDDrawingKind.Circle:
            case HUDDrawingKind.Ripple:
            case HUDDrawingKind.Animation:
            {
                if (item.Motion is { } motion) item = item with { Width = motion.Paper.Width, Height = motion.Paper.Height };
                double w = Math.Min(Math.Max(32, item.Width), screen.Width - 24), h = Math.Min(Math.Max(32, item.Height), screen.Height - 48);
                return new RectD(Within(item.X, w / 2 + 12, screen.Width - w / 2 - 12) - w / 2, Within(item.Y, h / 2 + 28, screen.Height - h / 2 - 12) - h / 2, w, h);
            }
            case HUDDrawingKind.Arrow:
            case HUDDrawingKind.Line:
            {
                var (from, to) = (new PointD(item.X, item.Y), EndOf(item));
                return new RectD(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y), Math.Max(12, Math.Abs(to.X - from.X)), Math.Max(12, Math.Abs(to.Y - from.Y)));
            }
            case HUDDrawingKind.Underline:
            {
                double left = Math.Min(item.X, item.EndX ?? item.X), wide = item.EndX is { } end ? Math.Abs(end - item.X) : item.Width;
                double w = Math.Min(Math.Max(24, wide), Math.Max(24, screen.Width - 24)), h = Math.Min(Math.Max(8, item.Height), Math.Max(8, screen.Height - 48));
                return new RectD(Within(left, 12, screen.Width - w - 12), Within(item.Y, 28, screen.Height - h - 12), w, h);
            }
            default:
            {
                var (w, h) = item.FillsItsSize ? (Math.Min(item.Width, screen.Width), Math.Min(item.Height, screen.Height)) : (160, 36);
                return new RectD(item.X - w / 2, item.Y - h / 2, w, h);
            }
        }
    }

    private static PointD EndOf(HUDDrawing item) => item.Kind == HUDDrawingKind.Arrow
        ? new PointD(item.EndX ?? item.X + 70, item.EndY ?? item.Y + 45)
        : new PointD(item.EndX ?? item.X + 90, item.EndY ?? item.Y);

    // ---------------- a diagram ----------------

    private sealed class Box(int index, RectD asked)
    {
        public int Index { get; } = index;
        public RectD Asked { get; } = asked;
        public RectD Rect { get; set; } = asked;
        public string Words { get; set; } = string.Empty;
    }

    /// <summary>
    /// The boxes of a diagram with what is written in them: words placed inside a box, or the box's own name when an
    /// arrow leads from box to box. <paramref name="inside"/> are the words that were placed.
    /// </summary>
    private static List<Box> Diagram(IReadOnlyList<HUDDrawing> items, out HashSet<int> inside)
    {
        var all = new List<Box>();
        for (int i = 0; i < items.Count; i++)
            if (items[i] is { Kind: HUDDrawingKind.Box, IsOnTarget: false } item)
                all.Add(new Box(i, new RectD(item.X, item.Y, Math.Max(28, item.Width), Math.Max(22, item.Height))));
        // A box with other boxes in it is a frame around them, not a box around its words.
        var boxes = all.Where(outer => !all.Any(b => b != outer && b.Asked.Width < outer.Asked.Width && outer.Asked.Contains(b.Asked.Center))).ToList();
        inside = [];
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is not { Kind: HUDDrawingKind.Label, Label.Length: > 0 } item) continue;
            var around = boxes.Where(b => b.Asked.Contains(item.X, item.Y)).MinBy(b => b.Asked.Area);
            if (around is null) continue;
            around.Words += (around.Words.Length == 0 ? string.Empty : "\n") + item.Label;
            inside.Add(i);
        }
        bool isConnected = items.Any(arrow => arrow is { Kind: HUDDrawingKind.Arrow, EndX: { } x, EndY: { } y }
            && BoxNear(new PointD(arrow.X, arrow.Y), boxes) is { } from && BoxNear(new PointD(x, y), boxes) is { } to && from != to);
        if (isConnected || boxes.Any(b => b.Words.Length > 0))
            foreach (var box in boxes.Where(b => b.Words.Length == 0)) box.Words = items[box.Index].Label ?? string.Empty;
        return [.. boxes.Where(b => b.Words.Length > 0)];
    }

    /// <summary>Whether these are a diagram: boxes with words of their own, not marks on what is on the screen.</summary>
    public static bool IsDiagram(IReadOnlyList<HUDDrawing> items) => Diagram(items, out _).Count > 0;

    /// <param name="items">In the order they were asked for, in the coordinates of the screen they are on.</param>
    /// <param name="screen">How big that is.</param>
    /// <param name="drawn">These are already on the page.</param>
    /// <param name="textSize">The room that words take in letters of a size, in lines of at most <see cref="WidestWords"/> letters.</param>
    /// <param name="luminance">How bright the screen is in one place, from 0 to 1.</param>
    /// <param name="bar">Benson's bar lies over the ink, so a picture stands clear of it.</param>
    /// <param name="aside">How far it went for that before, to stay there.</param>
    /// <param name="asAsked">How the diagram stood before a part of it was added or taken away, so that the rest stays there.</param>
    public static InkPage Compose(
        IReadOnlyList<HUDDrawing> items, SizeD screen, IReadOnlySet<Guid>? drawn, Func<string, double, SizeD> textSize, Func<RectD, double?> luminance, RectD? bar = null, double? aside = null, bool? asAsked = null)
    {
        if (items.Count == 0) return Empty;
        var rects = items.Select(item => AreaOf(item, screen)).ToList();
        var diagram = Diagram(items, out var inBox);
        bool isAsAsked = asAsked ?? HasLooseEnds(items, diagram, inBox);
        if (isAsAsked) KeepPlaces(diagram, screen, textSize); else Arrange(diagram, screen, textSize);
        bool isDiagram = diagram.Count > 0;
        var placed = diagram.ToDictionary(b => b.Index);
        var all = isDiagram ? diagram.Select(b => b.Rect).Aggregate((sum, next) => sum.Union(next)) : RectD.Empty;

        // One ink for a diagram, so that it looks like one drawing; a mark on something takes the ink that shows up there. When
        // nobody knows what is there it is black: that still shows on a dark page by its bright edge, while white is easy to miss
        // on a light page full of words.
        RectD Now(RectD r, int i) => r with { X = r.X + items[i].Dragged.X, Y = r.Y + items[i].Dragged.Y };
        double? behind = isDiagram ? luminance(Now(all.InsetBy(-40, -40), diagram[0].Index)) : null;
        bool OnDark(int i) => (behind ?? luminance(Now(rects[i], i)) ?? 1) < 0.6;

        bool isPicture = DrawingsOnScreen.IsPicture(items);
        var parts = new List<InkPart>();
        double below = all.Bottom;
        void Add(int i, string name, InkShape shape, InkColor color, bool dark, double seconds) =>
            parts.Add(new InkPart($"{items[i].Id}-{name}", items[i].Id, shape, color, dark, 0, items[i].IsDrawn || drawn?.Contains(items[i].Id) == true ? 0 : seconds) { IsMark = items[i].IsOnTarget || !isPicture });
        void Write(int i, string text, PointD center, double size, InkColor color, bool dark) =>
            Add(i, "words", new InkWords(text, center, size, new InkPen(items[i].Id, 3).Random() * 0.012), color, dark, Math.Min(0.45, 0.14 + text.Length * 0.012));
        void Draw(int i, InkLine line, string name, InkColor color, bool dark) =>
            Add(i, name, new InkStroke(line), color, dark, Math.Min(0.5, Math.Max(0.07, line.Length / 950)));

        // Words that stand on their own in a diagram, and marks with a name next to them.
        var loose = new List<int>();
        for (int i = 0; isDiagram && i < items.Count; i++)
            if (items[i] is { Kind: HUDDrawingKind.Label, Label.Length: > 0 } && !inBox.Contains(i)) loose.Add(i);
        int title = loose.Where(i => items[i].Y < all.Top).OrderBy(i => items[i].Y).FirstOrDefault(-1);
        var withName = items.Where((item, i) => item is { FillsItsSize: false, Kind: not (HUDDrawingKind.Arrow or HUDDrawingKind.Animation) } && !inBox.Contains(i) && !loose.Contains(i)
            && !(placed.TryGetValue(i, out var box) && box.Words == item.Label)).ToList();
        var named = InkNames.Places(withName, screen, text => textSize(text, WordSize - 2),
            Enumerable.Range(0, items.Count).Where(i => items[i].Kind is not (HUDDrawingKind.Label or HUDDrawingKind.Arrow or HUDDrawingKind.Line))
                .ToDictionary(i => items[i].Id, i => placed.TryGetValue(i, out var box) ? box.Rect : rects[i]));

        // Arrows that stay where they were asked for need no words moved along with them.
        var namesArrow = isAsAsked ? [] : WordsOfArrows(items, loose.Where(i => i != title));
        IReadOnlyList<PointD> RouteOf(HUDDrawing item)
        {
            PointD from = new(item.X, item.Y), to = EndOf(item);
            return isAsAsked && Shortened(from, to, diagram) is var line && !diagram.Any(box => Crosses(box.Rect, line[0], line[1])) ? line : Route(from, to, diagram);
        }

        double Within(double value, double low, double high) => Math.Min(Math.Max(value, low), Math.Max(low, high));
        PointD OnScreen(PointD p, SizeD z) => new(
            Within(p.X, z.Width / 2 + 16, screen.Width - z.Width / 2 - 16),
            Math.Min(Math.Max(p.Y, Top + 20 + z.Height / 2), screen.Height - 20 - z.Height / 2));

        var looseWords = new List<int>();
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var r = rects[i];
            bool dark = OnDark(i);
            InkColor? ink = InkColor.Named(item.ColorHex, dark);
            InkColor main = InkColor.Main(dark), accent = ink ?? main;
            var pen = new InkPen(item.Id);
            switch (item.Kind)
            {
                case HUDDrawingKind.Box when placed.TryGetValue(i, out var box):
                    Draw(i, pen.Box(box.Rect), "box", accent, dark);
                    Write(i, box.Words, box.Rect.Center, WordSize, main, dark);
                    break;
                case HUDDrawingKind.Box:
                    Draw(i, pen.Box(r), "box", accent, dark);
                    break;
                case HUDDrawingKind.Circle:
                    Draw(i, pen.Circle(r.InsetBy(-r.Width * 0.125 - 5, -r.Height * 0.125 - 5)), "circle", accent, dark);
                    break;
                case HUDDrawingKind.Ripple:
                    Draw(i, pen.Circle(r), "circle", accent, dark);
                    break;
                case HUDDrawingKind.Animation when item.Motion is { } motion:
                {
                    var paper = motion.Paper;
                    double k = Math.Min(r.Width / paper.Width, r.Height / paper.Height);
                    Add(i, "motion", new InkMoving(motion, r.InsetBy((r.Width - paper.Width * k) / 2, (r.Height - paper.Height * k) / 2)), InkColor.Paper(dark), dark, 0.25);
                    break;
                }
                case HUDDrawingKind.Highlight:
                    Add(i, "wash", new InkWash(r), InkColor.Highlighter(item.ColorHex), dark, 0.3);
                    break;
                case HUDDrawingKind.Underline:
                {
                    double y = (item.EndY is { } low ? Math.Max(item.Y, low) : r.Bottom) + 3;
                    double from = Math.Min(item.X, item.EndX ?? item.X), to = item.EndX is { } end ? Math.Max(item.X, end) : item.X + item.Width;
                    Draw(i, pen.Underline(new PointD(from, y), new PointD(Math.Max(to, from + 24), y)), "underline", accent, dark);
                    break;
                }
                case HUDDrawingKind.Line:
                {
                    var route = RouteOf(item);
                    below = Math.Max(below, route.Max(p => p.Y));
                    Draw(i, pen.Line(route[0], route[^1]), "line", ink ?? main, dark);
                    break;
                }
                case HUDDrawingKind.Arrow:
                {
                    var start = new PointD(item.X, item.Y);
                    var route = RouteOf(item);
                    below = Math.Max(below, route.Max(p => p.Y));
                    var strokes = route.Count > 2 ? pen.Arrow(route) : pen.Arrow(route[0], route[1]);
                    for (int k = 0; k < strokes.Count; k++) Draw(i, strokes[k], $"arrow{k}", ink ?? main, dark);
                    bool hasNote = namesArrow.TryGetValue(i, out int note);
                    int words = hasNote ? note : i;
                    if (items[words].Label is not { Length: > 0 } text || strokes.Count == 0) break;
                    var z = textSize(text, WordSize - 2);
                    bool isBetween = isDiagram && (hasNote || route.Count > 2 || BoxNear(start, diagram) is not null);
                    var p = isBetween ? Beside(strokes[0], z) : Before(strokes[0], z);
                    p = new PointD(Within(p.X, z.Width / 2 + 14, screen.Width - z.Width / 2 - 14), Math.Min(Math.Max(p.Y, Top + 20), screen.Height - 20 - z.Height / 2));
                    if (isBetween) below = Math.Max(below, p.Y + z.Height / 2);
                    Write(words, text, p, WordSize - 2, InkColor.Named(items[words].ColorHex, dark) ?? main, dark);
                    break;
                }
                case HUDDrawingKind.Label when loose.Contains(i):
                    if (!namesArrow.ContainsValue(i)) looseWords.Add(i);
                    break;
                case HUDDrawingKind.Label when LettersFilling(item, textSize) is { } letters && !inBox.Contains(i):
                    Write(i, item.Label!, OnScreen(new PointD(item.X, item.Y), textSize(item.Label!, letters)), letters, ink ?? main, dark);
                    break;
            }
            if (item.Label is { Length: > 0 } name && named.TryGetValue(item.Id, out var center) && item.Kind != HUDDrawingKind.Line)
                Write(i, name, center, WordSize - 2, ink ?? main, dark);
        }

        // The title stands over the drawing with a line under it; other words keep their side of it, clear of every box.
        var stacked = isAsAsked ? Stacked([.. looseWords.Where(i => i != title)], items, diagram, screen, textSize) : [];
        foreach (int i in looseWords)
        {
            string text = items[i].Label!;
            bool dark = OnDark(i), isTitle = i == title;
            InkColor main = InkColor.Main(dark);
            InkColor? ink = InkColor.Named(items[i].ColorHex, dark);
            double size = LettersFilling(items[i], textSize) ?? (isTitle ? TitleSize : WordSize - 2);
            var z = textSize(text, size);
            double x = items[i].X, y = items[i].Y;
            if (Math.Abs(x - all.MidX) < screen.Width * (isTitle ? 0.16 : 0.05)) x = all.MidX;
            if (isTitle)
            {
                y = Math.Min(y, all.Top - 40 - z.Height / 2);
            }
            else if (stacked.TryGetValue(i, out double clear))
            {
                y = clear;
            }
            else if (y > all.MidY && x + z.Width / 2 > all.Left && x - z.Width / 2 < all.Right)
            {
                y = Math.Max(y, below + 16 + z.Height / 2);
                below = y + z.Height / 2;
            }
            var p = OnScreen(new PointD(x, y), z);
            Write(i, text, p, size, isTitle ? main : ink ?? main, dark);
            if (!isTitle) continue;
            double under = p.Y + z.Height * 0.5 + 1;
            Draw(i, new InkPen(items[i].Id, 5).Underline(new PointD(p.X - z.Width * 0.43, under), new PointD(p.X + z.Width * 0.45, under)),
                "title line", ink ?? main, dark);
        }
        InkPage Finished(IReadOnlyList<InkPart> done)
        {
            List<RectD> areas = [.. done.SelectMany(part => part.Areas(textSize))];
            double away = aside ?? (bar is { } over && Brain.DrawingsOnScreen.IsPicture(items) && !items.Any(item => item.IsOnTarget) ? StepAside(areas, over, screen) : 0);
            // The user's hand comes last: what was dragged keeps its look, and lies where it was put.
            var dragged = items.Where(item => item.Dragged != PointD.Zero).ToDictionary(item => item.Id, item => item.Dragged);
            if (away == 0 && dragged.Count == 0) return new InkPage(done, areas, 0) { IsAsAsked = isDiagram ? isAsAsked : null };
            done = [.. done.Select(part => dragged.TryGetValue(part.Item, out var by) ? part.MovedBy(by.X, by.Y + away) : part.MovedBy(0, away))];
            return new InkPage(done, [.. done.SelectMany(part => part.Areas(textSize))], away) { IsAsAsked = isDiagram ? isAsAsked : null };
        }
        if (title < 0) return Finished(parts);
        // A person writes the title first.
        string first = $"{items[title].Id}-";
        return Finished([.. parts.Where(part => part.Id.StartsWith(first, StringComparison.Ordinal)), .. parts.Where(part => !part.Id.StartsWith(first, StringComparison.Ordinal))]);
    }

    /// <returns>How far everything has to go up or down to have no ink under the bar. 0 when none is there, or when there is no room for that.</returns>
    private static double StepAside(List<RectD> areas, RectD bar, SizeD screen)
    {
        bar = bar.InsetBy(-10, -10);
        var under = areas.Where(r => r.Intersects(bar)).ToList();
        if (under.Count == 0) return 0;
        double top = areas.Min(r => r.Top), bottom = areas.Max(r => r.Bottom);
        // Once it has moved, other ink must not be there instead.
        return new[] { bar.Bottom - under.Min(r => r.Top) + 1, bar.Top - under.Max(r => r.Bottom) - 1 }
            .Where(d => top + d >= 30 && bottom + d <= screen.Height - 14 && !areas.Any(r => (r with { Y = r.Y + d }).Intersects(bar)))
            .OrderBy(Math.Abs).FirstOrDefault();
    }

    /// <summary>
    /// Boxes get the size of their words. In a row or a column they get the same height and equal gaps, around the
    /// place they were asked for.
    /// </summary>
    private static void Arrange(List<Box> boxes, SizeD screen, Func<string, double, SizeD> textSize)
    {
        foreach (var box in boxes)
        {
            var z = textSize(box.Words, WordSize);
            double w = z.Width + 42, h = Math.Max(58, z.Height + 32);
            box.Rect = new RectD(box.Asked.MidX - w / 2, box.Asked.MidY - h / 2, w, h);
        }
        bool InRow(Box a, Box b) => Math.Abs(a.Asked.MidY - b.Asked.MidY) < Math.Min(a.Asked.Height, b.Asked.Height) * 0.5;
        bool InColumn(Box a, Box b) => Math.Abs(a.Asked.MidX - b.Asked.MidX) < Math.Min(a.Asked.Width, b.Asked.Width) * 0.35;

        var done = new HashSet<Box>();
        foreach (var box in boxes)
        {
            if (done.Contains(box)) continue;
            var row = boxes.Where(b => InRow(box, b)).ToList();
            if (row.Count < 2) continue;
            row = [.. row.Where(b => !done.Contains(b)).OrderBy(b => b.Asked.MidX)];
            done.UnionWith(row);
            double y = row.Average(b => b.Asked.MidY), h = row.Max(b => b.Rect.Height);
            foreach (var b in row) b.Rect = b.Rect with { Y = y - h / 2, Height = h };
            // In a grid the columns decide where a box stands.
            if (row.Count < 2 || row.Any(b => boxes.Count(other => InColumn(b, other)) > 1)) continue;
            double widths = row.Sum(b => b.Rect.Width), first = row[0].Asked.MidX, last = row[^1].Asked.MidX;
            double gap = Gap(widths, row.Count, last - first, screen.Width - 48, 30, 56, 84);
            double total = widths + gap * (row.Count - 1);
            double x = Math.Min(Math.Max((first + last) / 2 - total / 2, 24), Math.Max(24, screen.Width - 24 - total));
            foreach (var b in row)
            {
                b.Rect = b.Rect with { X = x };
                x += b.Rect.Width + gap;
            }
        }
        done.Clear();
        foreach (var box in boxes)
        {
            if (done.Contains(box)) continue;
            var column = boxes.Where(b => InColumn(box, b)).ToList();
            if (column.Count < 2) continue;
            column = [.. column.Where(b => !done.Contains(b)).OrderBy(b => b.Asked.MidY)];
            done.UnionWith(column);
            double x = column.Average(b => b.Asked.MidX), w = column.Max(b => b.Rect.Width);
            foreach (var b in column) b.Rect = b.Rect with { X = x - w / 2, Width = w };
            if (column.Count < 2 || column.Any(b => boxes.Count(other => InRow(b, other)) > 1)) continue;
            double heights = column.Sum(b => b.Rect.Height), first = column[0].Asked.MidY, last = column[^1].Asked.MidY;
            const double Highest = Top + 24;
            double gap = Gap(heights, column.Count, last - first, screen.Height - Highest - 24, 24, 44, 64);
            double total = heights + gap * (column.Count - 1);
            double y = Math.Min(Math.Max((first + last) / 2 - total / 2, Highest), Math.Max(Highest, screen.Height - 24 - total));
            foreach (var b in column)
            {
                b.Rect = b.Rect with { Y = y };
                y += b.Rect.Height + gap;
            }
        }
        foreach (var box in boxes) box.Rect = Inside(box.Rect, screen);
    }

    /// <summary>Between boxes in a line: as asked for, but neither tight nor far apart, and never more than there is room for.</summary>
    /// <param name="taken">What the boxes take of the line.</param>
    /// <param name="span">From the middle of the first to the middle of the last, as asked for.</param>
    private static double Gap(double taken, int count, double span, double room, double least, double low, double high)
    {
        int gaps = count - 1;
        double asked = (span - taken * gaps / count) / gaps;
        return Math.Max(least, Math.Min((room - taken) / gaps, Math.Clamp(asked, low, high)));
    }

    /// <summary>Words next to an arrow of a diagram ("yes", "every day") belong to it and move along with it. By the arrow.</summary>
    private static Dictionary<int, int> WordsOfArrows(IReadOnlyList<HUDDrawing> items, IEnumerable<int> words)
    {
        var names = new Dictionary<int, int>();
        foreach (int i in words)
        {
            var p = new PointD(items[i].X, items[i].Y);
            int arrow = -1;
            double nearest = 72;
            for (int k = 0; k < items.Count; k++)
            {
                if (items[k].Kind != HUDDrawingKind.Arrow || names.ContainsKey(k) || !string.IsNullOrEmpty(items[k].Label)) continue;
                var (away, along) = AwayFromLine(p, new PointD(items[k].X, items[k].Y), EndOf(items[k]));
                // At an end stands what it leads to.
                if (away < nearest && along is > 0.1 and < 0.9) (arrow, nearest) = (k, away);
            }
            if (arrow >= 0) names[arrow] = i;
        }
        return names;
    }

    /// <summary>
    /// Whether something in a diagram stands by itself: words that are no title and belong to no box or arrow, or an arrow
    /// that begins or ends beside the boxes. When only the boxes moved it would be left behind, so then nothing moves.
    /// </summary>
    private static bool HasLooseEnds(IReadOnlyList<HUDDrawing> items, IReadOnlyList<Box> boxes, IReadOnlySet<int> inBox)
    {
        if (boxes.Count == 0) return false;
        double top = boxes.Min(b => b.Asked.Top);
        var words = Enumerable.Range(0, items.Count).Where(i => items[i] is { Kind: HUDDrawingKind.Label, Label.Length: > 0, IsOnTarget: false } && !inBox.Contains(i)).ToList();
        words.Remove(words.Where(i => items[i].Y < top).OrderBy(i => items[i].Y).FirstOrDefault(-1));
        return words.Count > WordsOfArrows(items, words).Count || items.Any(item => item is { Kind: HUDDrawingKind.Arrow, IsOnTarget: false } && IsOnItsOwnWay(item, items, boxes));
    }

    /// <summary>An arrow that does not lead from box to box, or is not the only one between the two.</summary>
    private static bool IsOnItsOwnWay(HUDDrawing arrow, IReadOnlyList<HUDDrawing> items, IReadOnlyList<Box> boxes)
    {
        (Box? From, Box? To) Ends(HUDDrawing item) => (BoxNear(new PointD(item.X, item.Y), boxes), BoxNear(EndOf(item), boxes));
        var (from, to) = Ends(arrow);
        if (from is null || to is null || from == to) return true;
        return items.Any(other => other.Kind == HUDDrawingKind.Arrow && other.Id != arrow.Id && Ends(other) is var ends && (ends == (from, to) || ends == (to, from)));
    }

    /// <summary>Boxes as big as they were asked for, or as big as their words need.</summary>
    private static void KeepPlaces(List<Box> boxes, SizeD screen, Func<string, double, SizeD> textSize)
    {
        foreach (var box in boxes)
        {
            var z = textSize(box.Words, WordSize);
            double w = Math.Max(box.Asked.Width, z.Width + 32), h = Math.Max(box.Asked.Height, z.Height + 22);
            box.Rect = Inside(new RectD(box.Asked.MidX - w / 2, box.Asked.MidY - h / 2, w, h), screen);
        }
    }

    private static RectD Inside(RectD r, SizeD screen) => r with
    {
        X = Math.Min(Math.Max(r.X, 14), Math.Max(14, screen.Width - 14 - r.Width)),
        Y = Math.Min(Math.Max(r.Y, 30), Math.Max(30, screen.Height - 14 - r.Height))
    };

    /// <summary>
    /// How high words stand that were put under each other: as asked for, and further apart where they would lie on each
    /// other. They grow downwards, or upwards when a box is in the way.
    /// </summary>
    private static Dictionary<int, double> Stacked(List<int> words, IReadOnlyList<HUDDrawing> items, IReadOnlyList<Box> boxes, SizeD screen, Func<string, double, SizeD> textSize)
    {
        var high = new Dictionary<int, double>();
        SizeD Size(int i) => textSize(items[i].Label!, LettersFilling(items[i], textSize) ?? WordSize - 2);
        words = [.. words.OrderBy(i => items[i].Y)];
        while (words.Count > 0)
        {
            List<int> stack = [words[0]];
            foreach (int i in words.Skip(1))
                if (Math.Abs(items[i].X - items[stack[0]].X) < 60 && items[i].Y - items[stack[^1]].Y < 110) stack.Add(i);
            words.RemoveAll(stack.Contains);
            var down = new double[stack.Count];
            var up = new double[stack.Count];
            for (int k = 0; k < stack.Count; k++)
                down[k] = k == 0 ? items[stack[k]].Y : Math.Max(items[stack[k]].Y, down[k - 1] + (Size(stack[k - 1]).Height + Size(stack[k]).Height) / 2 + 3);
            for (int k = stack.Count - 1; k >= 0; k--)
                up[k] = k == stack.Count - 1 ? items[stack[k]].Y : Math.Min(items[stack[k]].Y, up[k + 1] - (Size(stack[k + 1]).Height + Size(stack[k]).Height) / 2 - 3);
            int Hits(double[] at) => Enumerable.Range(0, stack.Count).Count(k =>
            {
                var z = Size(stack[k]);
                return boxes.Any(b => b.Rect.Intersects(new RectD(items[stack[k]].X - z.Width / 2, at[k] - z.Height / 2, z.Width, z.Height)));
            });
            var best = Hits(up) < Hits(down) ? up : down;
            double tooLow = Math.Max(0, best[^1] + Size(stack[^1]).Height / 2 - (screen.Height - 20));
            for (int k = 0; k < stack.Count; k++) high[stack[k]] = best[k] - tooLow;
        }
        return high;
    }

    /// <summary>An arrow as it was asked for, without what lies in the boxes at its ends.</summary>
    private static IReadOnlyList<PointD> Shortened(PointD a, PointD b, IReadOnlyList<Box> boxes)
    {
        PointD Out(PointD from, PointD to, double gap)
        {
            if (BoxNear(from, boxes) is not { } box) return from;
            var r = box.Rect.InsetBy(-gap, -gap);
            return Enumerable.Range(0, 40).Select(i => InkPen.Between(from, to, i / 40.0)).Where(p => !r.Contains(p)).FirstOrDefault(from);
        }
        return [Out(a, b, 9), Out(b, a, 11)];
    }

    private static Box? BoxNear(PointD p, IReadOnlyList<Box> boxes)
    {
        double Away(RectD r) => double.Hypot(Math.Max(Math.Max(r.Left - p.X, 0), p.X - r.Right), Math.Max(Math.Max(r.Top - p.Y, 0), p.Y - r.Bottom));
        return boxes.Where(b => Away(b.Asked) < 34).MinBy(b => Away(b.Asked));
    }

    /// <returns>How far it is, and where along the line that is, from 0 to 1.</returns>
    private static (double Away, double Along) AwayFromLine(PointD p, PointD a, PointD b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / Math.Max(0.001, dx * dx + dy * dy), 0, 1);
        return (p.DistanceTo(InkPen.Between(a, b, t)), t);
    }

    /// <summary>Where words stand beside the middle of an arrow, on the outside of its curve.</summary>
    private static PointD Beside(InkLine shaft, SizeD z)
    {
        PointD a = shaft.Points[0], b = shaft.Points[^1], mid = shaft.Points[shaft.Points.Count / 2];
        double d = Math.Max(1, a.DistanceTo(b)), nx = -(b.Y - a.Y) / d, ny = (b.X - a.X) / d;
        if ((mid.X - a.X) * nx + (mid.Y - a.Y) * ny < 0) (nx, ny) = (-nx, -ny);
        double room = Math.Abs(nx) * z.Width / 2 + Math.Abs(ny) * z.Height / 2 + 9;
        return new PointD(mid.X + nx * room, mid.Y + ny * room);
    }

    /// <summary>Where words stand at the start of an arrow, so that it runs from them to what it points at.</summary>
    private static PointD Before(InkLine shaft, SizeD z)
    {
        PointD a = shaft.Points[0], next = shaft.Points[Math.Min(shaft.Points.Count - 1, 14)];
        double d = Math.Max(1, a.DistanceTo(next)), ux = (next.X - a.X) / d, uy = (next.Y - a.Y) / d;
        double wide = Math.Abs(ux) > 0.01 ? (z.Width / 2 + 7) / Math.Abs(ux) : double.PositiveInfinity;
        double high = Math.Abs(uy) > 0.01 ? (z.Height / 2 + 5) / Math.Abs(uy) : double.PositiveInfinity;
        double room = Math.Min(wide, high);
        // An arrow without a length has no direction.
        return double.IsFinite(room) ? new PointD(a.X - ux * room, a.Y - uy * room) : a;
    }

    /// <summary>Where an arrow goes once the boxes have moved: from edge to edge, and around a box that stands between.</summary>
    private static IReadOnlyList<PointD> Route(PointD a, PointD b, IReadOnlyList<Box> boxes)
    {
        Box? start = BoxNear(a, boxes), end = BoxNear(b, boxes);
        if (start is null || end is null || start == end)
            return [start is null ? a : Edge(start.Rect, b, 9), end is null ? b : Edge(end.Rect, a, 11)];
        PointD s = start.Rect.Center, e = end.Rect.Center;
        var blocking = boxes.Where(box => box != start && box != end && Crosses(box.Rect, s, e)).ToList();
        if (blocking.Count == 0) return [Edge(start.Rect, e, 9), Edge(end.Rect, s, 11)];
        var around = blocking.Aggregate(start.Rect.Union(end.Rect), (sum, box) => sum.Union(box.Rect));
        if (Math.Abs(e.X - s.X) >= Math.Abs(e.Y - s.Y))
        {
            PointD from = new(s.X, start.Rect.Bottom + 11), to = new(e.X, end.Rect.Bottom + 13);
            double way = to.X - from.X, low = around.Bottom + Math.Min(96, 54 + Math.Abs(way) * 0.07);
            return
            [
                from, new PointD(from.X + way * 0.045, from.Y + (low - from.Y) * 0.5), new PointD(from.X + way * 0.22, from.Y + (low - from.Y) * 0.88),
                new PointD(from.X + way * 0.5, low), new PointD(to.X - way * 0.2, to.Y + (low - to.Y) * 0.84), new PointD(to.X - way * 0.045, to.Y + (low - to.Y) * 0.42), to
            ];
        }
        else
        {
            PointD from = new(start.Rect.Right + 11, s.Y), to = new(end.Rect.Right + 13, e.Y);
            double way = to.Y - from.Y, far = around.Right + Math.Min(96, 54 + Math.Abs(way) * 0.07);
            return
            [
                from, new PointD(from.X + (far - from.X) * 0.5, from.Y + way * 0.045), new PointD(from.X + (far - from.X) * 0.88, from.Y + way * 0.22),
                new PointD(far, from.Y + way * 0.5), new PointD(to.X + (far - to.X) * 0.84, to.Y - way * 0.2), new PointD(to.X + (far - to.X) * 0.42, to.Y - way * 0.045), to
            ];
        }
    }

    /// <summary>The point just outside a box on the way from its center to another point.</summary>
    private static PointD Edge(RectD r, PointD toward, double gap)
    {
        var o = r.InsetBy(-gap, -gap);
        double dx = Math.Abs(toward.X - o.MidX), dy = Math.Abs(toward.Y - o.MidY);
        if (dx <= 0.5 && dy <= 0.5) return new PointD(o.Right, o.MidY);
        double t = Math.Min(dx > 0.01 ? o.Width / 2 / dx : double.PositiveInfinity, dy > 0.01 ? o.Height / 2 / dy : double.PositiveInfinity);
        return new PointD(o.MidX + (toward.X - o.MidX) * t, o.MidY + (toward.Y - o.MidY) * t);
    }

    private static bool Crosses(RectD r, PointD a, PointD b) => Enumerable.Range(1, 39).Any(i => r.Contains(InkPen.Between(a, b, i / 40.0)));
}
