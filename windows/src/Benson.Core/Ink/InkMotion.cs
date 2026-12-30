using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Models;

namespace Benson.Core.Ink;

/// <summary>
/// A small moving picture: shapes whose places are formulas of the time. It starts again when it is through.
/// The Mac draws the same way (InkMotion.swift).
/// </summary>
public sealed class InkMotion : IEquatable<InkMotion>
{
    private enum Kind { Circle, Box, Line, Arrow, Curve, Label }

    private sealed record Part(Kind Kind, Func<double[], double> X, Func<double[], double> Y)
    {
        public Func<double[], double>? EndX { get; init; }
        public Func<double[], double>? EndY { get; init; }
        public Func<double[], double>? Width { get; init; }
        public Func<double[], double>? Height { get; init; }
        public Func<double[], double>? Show { get; init; }
        /// <summary>The words of a label, in between the numbers that it shows.</summary>
        public IReadOnlyList<(string Text, Func<double[], double>? Number)> Words { get; init; } = [];
        public string? Color { get; init; }
        public bool IsFilled { get; init; }
        public int Times { get; init; } = 1;
    }

    public abstract record Shape;
    public sealed record Stroke(InkLine Line) : Shape;
    public sealed record Area(IReadOnlyList<PointD> Points) : Shape;
    /// <summary>In one line.</summary>
    public sealed record Words(string Text, PointD Center, double Size) : Shape;

    /// <summary>One thing on it at some moment, in its own coordinates.</summary>
    /// <param name="OnDark">What lies under it is dark.</param>
    public readonly record struct Mark(Shape Shape, InkColor Color, bool OnDark);

    internal const int MostTimes = 40;
    private const int MostParts = 60, MostMarks = 240, MostValues = 60;
    /// <summary>Nothing further out than this is drawn. A pen would walk along such a line for long.</summary>
    private const double Furthest = 5000;
    private const double WordSize = 20, TitleSize = 25, Margin = 16, TitleRoom = 44;

    public string? Title { get; }
    public SizeD Size { get; }
    /// <summary>How long it takes until it starts again.</summary>
    public double Seconds { get; }

    /// <summary>Where the picture begins on the paper.</summary>
    public PointD Origin => new(Margin, Margin + (Title is null ? 0 : TitleRoom));

    /// <summary>The sheet it is drawn on, with its title and some room around it.</summary>
    public SizeD Paper => new(Size.Width + 2 * Margin, Origin.Y + Size.Height + Margin);

    private readonly string _answer;
    private readonly List<Func<double[], double>> _values = [];
    private readonly IReadOnlyList<Part> _parts;

    public bool Equals(InkMotion? other) => other is not null && other._answer == _answer;
    public override bool Equals(object? obj) => Equals(obj as InkMotion);
    public override int GetHashCode() => _answer.GetHashCode(StringComparison.Ordinal);

    // ---------------- reading it ----------------

    /// <summary>From what the AI wrote. Null when nothing in it can be drawn.</summary>
    public static InkMotion? Read(string answer)
    {
        int from = answer.IndexOf('{'), to = answer.LastIndexOf('}');
        if (from < 0 || to <= from) return null;
        string json = answer[from..(to + 1)];
        try
        {
            return JsonNode.Parse(json) is JsonObject root && new InkMotion(json, root) is { _parts.Count: > 0 } motion ? motion : null;
        }
        // Two of one name in an object are only found when it is looked into.
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private InkMotion(string answer, JsonObject root)
    {
        _answer = answer;
        string name = (StringOf(root["title"]) ?? string.Empty).Trim();
        Title = name.Length == 0 ? null : name;
        double Side(string key, double usual) => Math.Clamp(NumberOf(root[key]) ?? usual, 120, 1000);
        Size = new SizeD(Side("width", 420), Side("height", 320));
        Seconds = Math.Clamp(NumberOf(root["seconds"]) ?? 6, 1, 60);

        // A value can use the others in any order, as long as they don't go round in a circle.
        var left = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in root["values"] as JsonObject ?? [])
            if (FormulaOf(value) is { } text) left[key] = text;
        var known = new Dictionary<string, int>(StringComparer.Ordinal);
        for (bool isNew = true; isNew;)
        {
            isNew = false;
            foreach (string key in left.Keys.ToList())
            {
                if (_values.Count >= MostValues || InkFormula.Read(left[key], known, left.Keys.ToHashSet(StringComparer.Ordinal)) is not { } value) continue;
                known[key] = InkFormula.Values + _values.Count;
                _values.Add(value);
                left.Remove(key);
                isNew = true;
            }
        }
        var missing = left.Keys.ToHashSet(StringComparer.Ordinal);
        _parts = [.. (root["parts"] as JsonArray ?? []).OfType<JsonObject>().Take(MostParts).Select(part => PartOf(part, known, missing)).OfType<Part>()];
    }

    private static string? StringOf(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static double? NumberOf(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        double? number = value.TryGetValue(out double given) ? given
            : double.TryParse(StringOf(node), NumberStyles.Float, CultureInfo.InvariantCulture, out double read) ? read : null;
        return number is { } n && double.IsFinite(n) ? n : null;
    }

    /// <summary>A formula, which may be written as a plain number.</summary>
    private static string? FormulaOf(JsonNode? node) => StringOf(node) ?? NumberOf(node)?.ToString("R", CultureInfo.InvariantCulture);

    private static Part? PartOf(JsonObject json, Dictionary<string, int> known, HashSet<string> missing)
    {
        Kind? kind = (StringOf(json["kind"]) ?? string.Empty).ToLowerInvariant() switch
        {
            "circle" or "oval" or "ellipse" or "dot" => Kind.Circle,
            "box" or "rect" or "rectangle" or "square" => Kind.Box,
            "line" => Kind.Line,
            "arrow" => Kind.Arrow,
            "curve" => Kind.Curve,
            "label" or "text" => Kind.Label,
            _ => null
        };
        if (kind is not { } what) return null;
        bool isReadable = true;
        Func<double[], double>? Formula(string key)
        {
            if (FormulaOf(json[key]) is not { } text || string.IsNullOrWhiteSpace(text)) return null;
            var number = InkFormula.Read(text, known, missing);
            if (number is null) isReadable = false;
            return number;
        }
        if (Formula("x") is not { } x || Formula("y") is not { } y) return null;
        var words = new List<(string, Func<double[], double>?)>();
        if (what == Kind.Label)
        {
            string rest = (StringOf(json["label"]) ?? StringOf(json["text"]) ?? string.Empty).Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal);
            while (rest.IndexOf('{') is >= 0 and var open && rest.IndexOf('}', open) is >= 0 and var close)
            {
                if (InkFormula.Read(rest[(open + 1)..close], known, missing) is not { } number) return null;
                words.Add((rest[..open], number));
                rest = rest[(close + 1)..];
            }
            words.Add((rest, null));
        }
        var part = new Part(what, x, y)
        {
            EndX = Formula("end_x"), EndY = Formula("end_y"), Width = Formula("width"), Height = Formula("height"), Show = Formula("show"),
            Words = words, Color = StringOf(json["color"]),
            IsFilled = json["fill"] is JsonValue fill && (fill.TryGetValue(out bool isFilled) ? isFilled : StringOf(fill)?.ToLowerInvariant() == "true"),
            Times = (int)Math.Clamp(NumberOf(json["times"]) ?? 1, 1, MostTimes)
        };
        return isReadable ? part : null;
    }

    // ---------------- one moment of it ----------------

    private double[] Numbers(double t, double along = 0, int index = 0)
    {
        var given = new double[InkFormula.Values + _values.Count];
        Array.Fill(given, double.NaN);
        (given[InkFormula.Time], given[InkFormula.Along], given[InkFormula.Index]) = (t, along, index);
        for (int k = 0; k < _values.Count; k++) given[InkFormula.Values + k] = _values[k](given);
        return given;
    }

    /// <summary>The title with a line under it, on the paper.</summary>
    public IReadOnlyList<Mark> Heading(Guid id, bool onDark, Func<string, double, SizeD> lineSize)
    {
        if (Title is null) return [];
        double letters = TitleSize;
        var z = lineSize(Title, letters);
        if (z.Width > Size.Width)
        {
            letters *= Size.Width / z.Width;
            z = lineSize(Title, letters);
        }
        var middle = new PointD(Paper.Width / 2, Margin + 14);
        double y = middle.Y + z.Height / 2 + 1;
        var ink = InkColor.Main(onDark);
        return [new Mark(new Words(Title, middle, letters), ink, onDark),
                new Mark(new Stroke(new InkPen(id, 5).Underline(new PointD(middle.X - z.Width * 0.43, y), new PointD(middle.X + z.Width * 0.45, y))), ink, onDark)];
    }

    /// <summary>What is there after so many seconds, what was drawn last on top.</summary>
    /// <param name="id">Gives it its hand: the lines keep their look while they move.</param>
    /// <param name="lineSize">The room that words in one line take.</param>
    public IReadOnlyList<Mark> Marks(double seconds, Guid id, bool onDark, Func<string, double, SizeD> lineSize)
    {
        double t = seconds % Seconds;
        var marks = new List<Mark>();
        var areas = new List<(IReadOnlyList<PointD> Points, RectD Box, double Luminance)>();

        double LuminanceAt(PointD p)
        {
            for (int k = areas.Count - 1; k >= 0; k--)
                if (areas[k].Box.Contains(p) && Contains(areas[k].Points, p)) return areas[k].Luminance;
            return onDark ? 0.08 : 0.96;
        }

        // Ink that would not show up there is white or black instead.
        void Add(Shape shape, PointD over, InkColor? asked)
        {
            double under = LuminanceAt(over);
            bool isDark = under < 0.55;
            marks.Add(new Mark(shape, asked is { } color && Math.Abs(color.Luminance - under) >= 0.22 ? color : InkColor.Main(isDark), isDark));
        }

        for (int k = 0; k < _parts.Count; k++)
        {
            var part = _parts[k];
            for (int i = 0; i < part.Times && marks.Count < MostMarks; i++)
            {
                var given = Numbers(t, index: i);
                double? At(Func<double[], double>? number, double[]? with = null, double most = Furthest) => number?.Invoke(with ?? given) is { } n && double.IsFinite(n) && Math.Abs(n) < most ? n : null;
                if (part.Show is { } show && !(At(show, most: double.PositiveInfinity) > 0)) continue;
                var color = ColorOf(part.Color, onDark);
                var pen = new InkPen(id, (ulong)(100 + k * MostTimes + i));

                void Fill(IReadOnlyList<PointD> points)
                {
                    double left = points.Min(p => p.X), top = points.Min(p => p.Y);
                    var box = new RectD(left, top, points.Max(p => p.X) - left, points.Max(p => p.Y) - top);
                    double under = LuminanceAt(box.Center);
                    var ink = color ?? InkColor.Main(onDark);
                    marks.Add(new Mark(new Area(points), ink, under < 0.55));
                    // Of nearly the color of what it lies on, it needs a line around it to be seen.
                    if (Math.Abs(ink.Luminance - under) < 0.12) marks.Add(new Mark(new Stroke(pen.Stroke([.. points, points[0]], drift: 0)), InkColor.Main(under < 0.55), under < 0.55));
                    areas.Add((points, box, ink.Luminance));
                }

                if (part.Kind == Kind.Curve)
                {
                    var points = new List<PointD>();
                    for (int step = 0; step <= 80; step++)
                    {
                        var there = Numbers(t, step / 80.0, i);
                        if (At(part.X, there) is { } px && At(part.Y, there) is { } py) points.Add(new PointD(px, py));
                    }
                    if (points.Count <= 2) continue;
                    if (part.IsFilled) Fill(points);
                    else Add(new Stroke(pen.Stroke(points, drift: 0.4)), points[points.Count / 2], color);
                    continue;
                }
                if (At(part.X) is not { } x || At(part.Y) is not { } y) continue;
                var p = new PointD(x, y);
                switch (part.Kind)
                {
                    case Kind.Circle:
                    {
                        double w = Math.Abs(At(part.Width) ?? 24), h = part.Height is null ? w : Math.Abs(At(part.Height) ?? w);
                        if (w < 1 || h < 1) continue;
                        var r = new RectD(x - w / 2, y - h / 2, w, h);
                        if (part.IsFilled || Math.Min(w, h) < 14) Fill(Oval(r));
                        else Add(new Stroke(pen.Circle(r)), new PointD(x, r.Bottom + 3), color);
                        break;
                    }
                    case Kind.Box:
                    {
                        double w = At(part.Width) ?? At(part.EndX) - x ?? 60, h = At(part.Height) ?? At(part.EndY) - y ?? 40;
                        if (Math.Abs(w) < 1 || Math.Abs(h) < 1) continue;
                        var r = new RectD(Math.Min(x, x + w), Math.Min(y, y + h), Math.Abs(w), Math.Abs(h));
                        if (part.IsFilled) Fill(RoundedBox(r));
                        else Add(new Stroke(pen.Box(r)), new PointD(r.MidX, r.Bottom + 3), color);
                        break;
                    }
                    case Kind.Line or Kind.Arrow:
                    {
                        PointD end = new(At(part.EndX) ?? x, At(part.EndY) ?? y), middle = InkPen.Between(p, end, 0.5);
                        if (p.DistanceTo(end) < 2) continue;
                        foreach (var line in part.Kind == Kind.Line ? [pen.Stroke([p, end], drift: 0.5)] : pen.Arrow([p, end])) Add(new Stroke(line), middle, color);
                        break;
                    }
                    case Kind.Label:
                    {
                        string words = string.Empty;
                        foreach (var (text, number) in part.Words)
                        {
                            words += text;
                            if (number is null) continue;
                            if (At(number, most: 1e15) is not { } shown)
                            {
                                words = string.Empty;
                                break;
                            }
                            words += Shown(shown);
                        }
                        words = words.Trim();
                        if (words.Length == 0) continue;
                        double letters = WordSize;
                        var z = lineSize(words, letters);
                        if (z.Width > Size.Width - 8)
                        {
                            letters = Math.Max(12, letters * (Size.Width - 8) / z.Width);
                            z = lineSize(words, letters);
                        }
                        // Nobody can read what hangs over the edge.
                        var center = new PointD(Math.Min(Math.Max(x, z.Width / 2 + 4), Math.Max(Size.Width / 2, Size.Width - z.Width / 2 - 4)),
                                                Math.Min(Math.Max(y, z.Height / 2), Math.Max(Size.Height / 2, Size.Height - z.Height / 2)));
                        Add(new Words(words, center, letters), center, color);
                        break;
                    }
                }
            }
        }
        return marks;
    }

    /// <summary>
    /// Whether it can be drawn many times a second: formulas can take so long that Benson could do nothing else. It tries a few
    /// moments, so not on the thread of the windows.
    /// </summary>
    public bool IsQuick(double mostMs = 10)
    {
        var id = Guid.NewGuid();
        return new[] { 0, 0.23, 0.52, 0.81 }.All(part =>
            // Once more when it was slow, because the computer can have been busy.
            Enumerable.Range(0, 2).Any(_ =>
            {
                long began = Stopwatch.GetTimestamp();
                Marks(Seconds * part, id, onDark: true, static (text, size) => new SizeD(text.Length * size * 0.5, size * 1.3));
                return Stopwatch.GetElapsedTime(began).TotalMilliseconds < mostMs;
            }));
    }

    /// <summary>At most two digits after the point, and none that say nothing.</summary>
    internal static string Shown(double number)
    {
        double rounded = Math.Round(number, 2, MidpointRounding.AwayFromZero);
        return (rounded == 0 ? 0 : rounded).ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>The color as it was asked for. A name that is not one of Benson's own counts for the color in it: "steelblue" is a blue.</summary>
    internal static InkColor? ColorOf(string? asked, bool onDark)
    {
        string name = (asked ?? string.Empty).Trim().ToLowerInvariant();
        if (name.Length == 0) return null;
        if (name == "white") return new InkColor(0xFFFFFFu);
        if (name == "black") return new InkColor(0x111111u);
        if (name[0] == '#')
        {
            string digits = string.Concat(name.Where(char.IsAsciiHexDigit));
            if (digits.Length is 3 or 4) digits = string.Concat(digits.Take(3).Select(static c => $"{c}{c}"));
            return digits.Length >= 6 ? new InkColor(uint.Parse(digits.AsSpan(0, 6), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)) : null;
        }
        if (InkColor.Named(name, onDark) is { } own) return own;
        (string Name, uint Hex)[] others = [("gray", 0x8E8E93), ("grey", 0x8E8E93), ("silver", 0xC4C4C8), ("brown", 0x8B5E3C), ("teal", 0x2A9D8F), ("turquoise", 0x2A9D8F), ("navy", 0x274690)];
        string[] mine = ["blue", "green", "orange", "yellow", "gold", "red", "purple", "violet", "pink"];
        InkColor? found = others.FirstOrDefault(other => name.Contains(other.Name, StringComparison.Ordinal)) is { Name: not null } match ? new InkColor(match.Hex)
            : mine.FirstOrDefault(color => name.Contains(color, StringComparison.Ordinal)) is { } known ? InkColor.Named(known, onDark) : null;
        if (found is not { } basis) return null;
        return name.Contains("light", StringComparison.Ordinal) || name.Contains("pale", StringComparison.Ordinal) ? basis.MixedWith(new InkColor(0xFFFFFFu), 0.5)
            : name.Contains("dark", StringComparison.Ordinal) ? basis.MixedWith(new InkColor(0x000000u), 0.4) : basis;
    }

    private static List<PointD> Oval(RectD r)
    {
        int n = Math.Clamp((int)((r.Width + r.Height) / 5), 16, 72);
        var points = new List<PointD>(n);
        for (int k = 0; k < n; k++)
        {
            double u = k / (double)n * 2 * Math.PI;
            points.Add(new PointD(r.MidX + Math.Cos(u) * r.Width / 2, r.MidY + Math.Sin(u) * r.Height / 2));
        }
        return points;
    }

    private static List<PointD> RoundedBox(RectD r)
    {
        double c = Math.Min(5, Math.Min(r.Width, r.Height) * 0.2);
        var points = new List<PointD>(20);
        foreach (var (x, y, from) in new[] { (r.Right - c, r.Top + c, -0.5), (r.Right - c, r.Bottom - c, 0), (r.Left + c, r.Bottom - c, 0.5), (r.Left + c, r.Top + c, 1.0) })
            for (int k = 0; k <= 4; k++)
            {
                double u = (from + k / 8.0) * Math.PI;
                points.Add(new PointD(x + Math.Cos(u) * c, y + Math.Sin(u) * c));
            }
        return points;
    }

    private static bool Contains(IReadOnlyList<PointD> shape, PointD p)
    {
        bool isInside = false;
        for (int i = 0, j = shape.Count - 1; i < shape.Count; j = i++)
        {
            PointD a = shape[i], b = shape[j];
            if (a.Y > p.Y != b.Y > p.Y && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) isInside = !isInside;
        }
        return isInside;
    }
}
