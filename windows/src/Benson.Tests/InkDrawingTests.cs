using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Benson.Core.Brain;
using Benson.Core.Ink;
using Benson.Core.Models;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>How a drawing is laid out and drawn. The Mac has the same tests (InkDrawingTests).</summary>
[TestFixture]
public sealed class InkDrawingTests
{
    private static readonly SizeD Screen = new(1512, 982);

    private static SizeD Size(string text, double size)
    {
        var lines = text.Split('\n');
        return new SizeD(lines.Max(line => line.Length) * size * 0.5, lines.Length * size * 1.3);
    }

    private static InkPage Page(IReadOnlyList<HUDDrawing> items, double luminance = 0.1, IReadOnlySet<Guid>? drawn = null) =>
        InkPage.Compose(items, Screen, drawn, Size, _ => luminance);

    private static HUDDrawing Make(
        HUDDrawingKind kind, double x, double y, double? endX = null, double? endY = null, double width = 48, double height = 48,
        string? label = null, string? color = null) =>
        new(Id($"{kind} {x} {y} {endX} {endY} {width} {height} {label} {color}"), kind, x, y, endX, endY, width, height, label, color);

    /// <summary>How a line wobbles comes from the id of its drawing: the same one in every run, so that no run is unlucky.</summary>
    private static Guid Id(FormattableString drawing) => new(MD5.HashData(Encoding.UTF8.GetBytes(drawing.ToString(CultureInfo.InvariantCulture))));

    private static HUDDrawing Label(string text, double x, double y, string? color = null) => Make(HUDDrawingKind.Label, x, y, label: text, color: color);

    private static HUDDrawing Box(double x, double y, double w, double h, string? color = null, string? label = null) =>
        Make(HUDDrawingKind.Box, x, y, width: w, height: h, label: label, color: color);

    private static HUDDrawing Arrow(double x, double y, double endX, double endY, string? label = null) =>
        Make(HUDDrawingKind.Arrow, x, y, endX, endY, label: label);

    private static RectD Bounds(InkPart part) => part.Shape switch
    {
        InkStroke stroke => stroke.Line.Area(),
        InkWords words => Around(words),
        InkWash wash => wash.Area,
        _ => RectD.Empty
    };

    private static RectD Around(InkWords words)
    {
        var z = Size(words.Text, words.Size);
        return new RectD(words.Center.X - z.Width / 2, words.Center.Y - z.Height / 2, z.Width, z.Height);
    }

    private static InkPart Part(InkPage page, HUDDrawing item, string name) => page.Parts.First(part => part.Id == $"{item.Id}-{name}");

    private static IReadOnlyList<PointD> Shaft(InkPage page, HUDDrawing item) => ((InkStroke)Part(page, item, "arrow0").Shape).Line.Points;

    private static bool Holds(RectD outer, RectD inner) => outer.Contains(inner.X, inner.Y) && outer.Contains(inner.Right, inner.Bottom);

    // ---------------- what the model asks for ----------------

    /// <summary>A flow in a row, as a model lays it out: boxes of one size, words of different lengths, an arrow back to the start.</summary>
    private static List<HUDDrawing> Flow()
    {
        string[] words = ["Read widely", "Notice good\nphrases", "Practice\nspeaking out loud", "Record &\nreview", "Speak"];
        string[] colors = ["blue", "green", "orange", "purple", "blue"];
        List<HUDDrawing> items = [Label("How to become articulate", 756, 250)];
        for (int i = 0; i < words.Length; i++)
        {
            double x = 140 + i * 250;
            items.Add(Box(x, 400, 180, 90, colors[i]));
            items.Add(Label(words[i], x + 90, 445));
            if (i > 0) items.Add(Arrow(x - 65, 445, x - 5, 445));
        }
        items.Add(Arrow(1230, 500, 230, 500));
        items.Add(Label("repeat every day", 756, 560));
        return items;
    }

    private static List<HUDDrawing> Marks() =>
    [
        Make(HUDDrawingKind.Circle, 300, 300, width: 60, height: 60, label: "Start here", color: "red"),
        Box(600, 260, 220, 80, "blue", label: "Your price"),
        Arrow(980, 420, 1180, 300, label: "Then this"),
        Make(HUDDrawingKind.Underline, 300, 600, width: 260, height: 20, color: "green"),
        Make(HUDDrawingKind.Highlight, 640, 600, width: 300, height: 26, color: "yellow"),
        Make(HUDDrawingKind.Line, 1000, 600, 1300, 640)
    ];

    /// <summary>
    /// A diagram with every step as the name of its box, as a model also asks for it: wide boxes close together, and
    /// arrows that start inside a box.
    /// </summary>
    private static List<HUDDrawing> NamedColumn()
    {
        string[] steps = ["Read widely and aloud", "Practice speaking daily", "Get feedback and record yourself", "Refine vocabulary and clarity"];
        string[] colors = ["blue", "green", "orange", "purple"];
        List<HUDDrawing> items = [Label("How to become articulate", 756, 353, "blue")];
        for (int i = 0; i < steps.Length; i++)
        {
            double y = 386 + i * 107;
            items.Add(Box(496, y, 520, 86, colors[i], label: steps[i]));
            if (i > 0) items.Add(Arrow(756, y - 92, 756, y + 2));
        }
        return items;
    }

    private static List<HUDDrawing> Branches() =>
    [
        Box(660, 220, 190, 80, "blue"), Label("Is it urgent?", 755, 260),
        Box(420, 480, 160, 80, "green"), Label("Do it now", 500, 520),
        Box(930, 480, 160, 80, "orange"), Label("Plan it", 1010, 520),
        Arrow(720, 300, 520, 475), Arrow(800, 300, 1000, 475), Label("yes", 580, 380), Label("no", 940, 380)
    ];

    /// <summary>A cycle as a model lays it out: two arrows between the same two boxes, and words that stand by themselves.</summary>
    private static List<HUDDrawing> Cycle() =>
    [
        Label("The water cycle", 1100, 70), Box(900, 160, 400, 90), Label("Clouds", 1100, 205), Box(900, 700, 400, 90), Label("Sea", 1100, 745),
        Arrow(930, 695, 930, 255), Arrow(1270, 255, 1270, 695), Label("Evaporation", 780, 470), Label("Rain", 1390, 470),
        Label("Warm air rises", 300, 400), Label("It cools high up", 300, 412), Label("Drops grow heavy", 300, 424)
    ];

    // ---------------- layout ----------------

    /// <summary>When the boxes alone came closer together, the words and the arrows beside them were left behind.</summary>
    [Test]
    public void ADiagramWithLooseWordsStandsAsItWasAskedFor()
    {
        var items = Cycle();
        var page = Page(items);
        foreach (int i in new[] { 1, 3 })
        {
            var r = Bounds(Part(page, items[i], "box"));
            Assert.That(r.Center.DistanceTo(new PointD(1100, items[i].Y + 45)), Is.LessThan(8));
            Assert.That(r.Width, Is.EqualTo(400).Within(14));
        }
        PointD up = Shaft(page, items[5])[0], down = Shaft(page, items[6])[0];
        Assert.That(new[] { up.X, down.X }, Is.EqualTo(new[] { 930.0, 1270 }).Within(4), "each arrow keeps its own side");
        foreach (int i in new[] { 7, 8, 9 }) Assert.That(Bounds(Part(page, items[i], "words")).Center.DistanceTo(new PointD(items[i].X, items[i].Y)), Is.LessThan(2));
        var words = page.Parts.Select(part => part.Shape).OfType<InkWords>().Select(Around).ToList();
        for (int i = 0; i < words.Count; i++)
            for (int k = i + 1; k < words.Count; k++) Assert.That(words[i].Intersects(words[k]), Is.False, $"{words[i]} {words[k]}");
    }

    [Test]
    public void TakingAWordAwayLeavesTheRestOfADiagramWhereItIs()
    {
        var items = Flow();
        items.Add(Label("a note", 300, 800));
        var store = new InkPageStore();
        store.Update(items, Screen, Size, _ => 0.1);
        var before = Bounds(Part(store.Page, items[1], "box"));
        store.Update(items[..^1], Screen, Size, _ => 0.1);
        Assert.That(Bounds(Part(store.Page, items[1], "box")), Is.EqualTo(before));
        Assert.That(Bounds(Part(Page(items[..^1]), items[1], "box")), Is.Not.EqualTo(before), "alone it is put in line");
    }

    [Test]
    public void TheNameOfADiagramsBoxStandsInTheBox()
    {
        var items = NamedColumn();
        var page = Page(items);
        var frames = new List<RectD>();
        foreach (var item in items.Where(item => item.Kind == HUDDrawingKind.Box))
        {
            RectD frame = Bounds(Part(page, item, "box")), words = Bounds(Part(page, item, "words"));
            Assert.That(Holds(frame.InsetBy(6, 4), words), Is.True, $"{item.Label}: {words} in {frame}");
            Assert.That(page.Parts.Count(part => part.Id == $"{item.Id}-words"), Is.EqualTo(1), "written once");
            Assert.That(frame.Width, Is.LessThan(460), "the box fits its words");
            frames.Add(frame);
        }
        foreach (var (a, b) in frames.Zip(frames.Skip(1))) Assert.That(b.Top - a.Bottom, Is.GreaterThan(14), "room for an arrow");
        // The title is a title: above everything, with its line.
        Assert.That(Bounds(Part(page, items[0], "words")).Bottom, Is.LessThan(frames[0].Top));
        Assert.That(Part(page, items[0], "title line"), Is.Not.Null);
    }

    [Test]
    public void MarksOnTheScreenStayWhereTheyAre()
    {
        // "Drag this here": an arrow between two things that were found on the screen is no diagram.
        HUDDrawing file = Box(200, 300, 260, 44, "blue", label: "This file"), place = Box(900, 500, 300, 160, "green", label: "Drop it here");
        var drag = Arrow(462, 322, 898, 560);
        Assert.That(InkPage.IsDiagram([file, place, drag]), Is.True);
        file = file with { IsOnTarget = true };
        place = place with { IsOnTarget = true };
        Assert.That(InkPage.IsDiagram([file, place, drag]), Is.False);
        var page = Page([file, place, drag]);
        foreach (var item in new[] { file, place })
        {
            RectD r = Bounds(Part(page, item, "box")), words = Bounds(Part(page, item, "words"));
            Assert.That(r.MidX, Is.EqualTo(item.X + item.Width / 2).Within(8));
            Assert.That(r.Width, Is.EqualTo(item.Width).Within(16));
            Assert.That(words.MidY, Is.LessThan(item.Y), "the name stands above what is marked");
        }
        Assert.That(InkPage.IsDiagram(Marks()), Is.False);
        Assert.That(file.MovedBy(5, 5).IsOnTarget, Is.True);
    }

    [Test]
    public void BoxesFitTheirWordsAndStandInLine()
    {
        var items = Flow();
        var page = Page(items);
        var rects = new List<RectD>();
        foreach (var item in items.Where(item => item.Kind == HUDDrawingKind.Box))
        {
            RectD r = Bounds(Part(page, item, "box")), words = Bounds(Part(page, item, "words"));
            Assert.That(Holds(r.InsetBy(6, 6), words), Is.True, $"{words} in {r}");
            Assert.That(Holds(new RectD(0, 0, Screen.Width, Screen.Height), r), Is.True);
            rects.Add(r);
        }
        var gaps = new List<double>();
        foreach (var (a, b) in rects.Zip(rects.Skip(1)))
        {
            Assert.That(a.MidY, Is.EqualTo(b.MidY).Within(6));
            Assert.That(a.Height, Is.EqualTo(b.Height).Within(9));
            gaps.Add(b.Left - a.Right);
        }
        Assert.That(gaps.Min(), Is.GreaterThan(24));
        Assert.That(gaps.Max() - gaps.Min(), Is.LessThan(9));
    }

    [Test]
    public void WordsInABoxAreNotWrittenTwice()
    {
        var words = Page(Flow()).Parts.Select(part => part.Shape).OfType<InkWords>().Select(shape => shape.Text).ToList();
        Assert.That(words, Is.Unique);
        Assert.That(words, Has.Count.EqualTo(7));
    }

    [Test]
    public void TheWordsOfAFrameAroundBoxesAreWritten()
    {
        List<HUDDrawing> items = [Box(300, 200, 700, 400), .. Branches().Take(4), Label("All of it", 380, 215)];
        items[1] = items[1] with { X = 500, Y = 300 };
        items[2] = items[2] with { X = 595, Y = 340 };
        var words = Page(items).Parts.Select(part => part.Shape).OfType<InkWords>().Select(shape => shape.Text);
        Assert.That(words, Is.EquivalentTo(new[] { "Is it urgent?", "Do it now", "All of it" }));
    }

    [Test]
    public void ArrowsRunFromEdgeToEdgeAndAroundWhatIsBetween()
    {
        var items = Flow();
        var page = Page(items);
        var boxes = items.Where(item => item.Kind == HUDDrawingKind.Box).Select(item => Bounds(Part(page, item, "box")).InsetBy(5, 5)).ToList();
        foreach (var item in items.Where(item => item.Kind == HUDDrawingKind.Arrow))
            Assert.That(Shaft(page, item).Any(p => boxes.Any(b => b.Contains(p))), Is.False, "an arrow goes through a box");
        var back = Bounds(Part(page, items.Last(item => item.Kind == HUDDrawingKind.Arrow), "arrow0"));
        Assert.That(back.Bottom, Is.GreaterThan(boxes.Max(b => b.Bottom) + 30));
        Assert.That(Bounds(Part(page, items[^1], "words")).Top, Is.GreaterThan(back.Bottom), "the words stay clear of the arrow");
    }

    [Test]
    public void WordsBesideArrowsStayApart()
    {
        var items = Branches();
        var page = Page(items);
        var words = page.Parts.Select(part => part.Shape).OfType<InkWords>().Select(Around).ToList();
        Assert.That(words, Has.Count.EqualTo(5));
        for (int i = 0; i < words.Count; i++)
            for (int k = i + 1; k < words.Count; k++) Assert.That(words[i].Intersects(words[k]), Is.False, $"{words[i]} {words[k]}");
        RectD yes = Bounds(Part(page, items[8], "words")), no = Bounds(Part(page, items[9], "words"));
        Assert.That(yes.Right, Is.LessThan(no.Left));
        foreach (var item in items.Where(item => item.Kind == HUDDrawingKind.Arrow))
            Assert.That(Shaft(page, item).Any(p => yes.InsetBy(2, 4).Contains(p) || no.InsetBy(2, 4).Contains(p)), Is.False, "words on an arrow");
    }

    [TestCase(1180, 300)]
    [TestCase(700, 300)]
    [TestCase(980, 700)]
    [TestCase(985, 120)]
    [TestCase(1300, 425)]
    public void AnArrowStartsAtItsWords(double x, double y)
    {
        var item = Arrow(980, 420, x, y, label: "Then this");
        var page = Page([item]);
        var words = Bounds(Part(page, item, "words"));
        Assert.That(Shaft(page, item).Any(p => words.InsetBy(2, 4).Contains(p)), Is.False);
        Assert.That(words.Center.DistanceTo(new PointD(980, 420)), Is.LessThan(80));
    }

    [Test]
    public void MarksStayWhereTheyWereAskedFor()
    {
        var items = Marks();
        var page = Page(items);
        var box = Bounds(Part(page, items[1], "box"));
        Assert.That(box.MidX, Is.EqualTo(710).Within(5));
        Assert.That(box.MidY, Is.EqualTo(300).Within(5));
        Assert.That(box.Width, Is.EqualTo(220).Within(12));
        Assert.That(box.Height, Is.EqualTo(80).Within(12));
        var circle = Bounds(Part(page, items[0], "circle"));
        Assert.That(Holds(circle, new RectD(275, 275, 50, 50)), Is.True);
        Assert.That(circle.MidX, Is.EqualTo(300).Within(8));
        Assert.That(Shaft(page, items[2])[^1].DistanceTo(new PointD(1180, 300)), Is.LessThan(5));
        Assert.That(page.Parts.Count(part => part.Shape is InkWords), Is.EqualTo(3));
    }

    [Test]
    public void WordsFillTheSpaceTheyWereGiven()
    {
        var small = Label("Hello", 700, 500);
        var big = small with { Width = 600, Height = 300, FillsItsSize = true };
        Assert.That(((InkWords)Part(Page([small]), small, "words").Shape).Size, Is.EqualTo(InkPage.WordSize - 2));
        var words = Bounds(Part(Page([big]), big, "words"));
        Assert.That(words.Width, Is.EqualTo(576.9).Within(1), "as high as it may be");
        Assert.That(words.Height, Is.EqualTo(300).Within(1));
        Assert.That(words.MidX, Is.EqualTo(700).Within(1));
    }

    // ---------------- drawing ----------------

    // ---------------- what lies over the ink ----------------

    private static bool Overlap(IEnumerable<RectD> ink, RectD other) => ink.Any(r => r.Intersects(other));

    [Test]
    public void APictureStandsClearOfTheBar()
    {
        var bar = new RectD(606, 34, 300, 40);
        InkPage Under(IReadOnlyList<HUDDrawing> items) => InkPage.Compose(items, Screen, null, Size, _ => 0.1, bar);
        List<HUDDrawing> steps = [.. new[] { "Read", "Listen", "Write" }.Select((text, i) => Box(660, 130 + i * 120, 190, 80, label: text))];
        List<HUDDrawing> high = [Label("How to speak well", 756, 60), .. steps];
        Assert.That(Overlap(Page(high).Areas, bar), Is.True, "the title would be under it");
        Assert.That(Overlap(Under(high).Areas, bar), Is.False);
        // All of it moves, so it is still one drawing.
        double down = Under(high).Areas[0].Y - Page(high).Areas[0].Y;
        Assert.That(down, Is.GreaterThan(0));
        foreach (var (a, b) in Page(high).Areas.Zip(Under(high).Areas))
        {
            Assert.That(b.Y - a.Y, Is.EqualTo(down).Within(0.01));
            Assert.That(b.X, Is.EqualTo(a.X).Within(0.01));
        }
        // What is clear of it stays, and so does a mark on something.
        Assert.That(Under(steps).Areas, Is.EqualTo(Page(steps).Areas));
        List<HUDDrawing> marks = [.. high.Select(item => item with { IsOnTarget = true })];
        Assert.That(Under(marks).Areas, Is.EqualTo(Page(marks).Areas));
    }

    [Test]
    public void AReplyKeepsOffTheInk()
    {
        var area = new RectD(8, 40, 1496, 934);
        var card = new RectD(566, 100, 380, 120);
        RectD Place(IReadOnlyList<RectD> ink, RectD wanted, RectD? last = null) => wanted with { X = InkRoom.Near(wanted, ink, area, last).X, Y = InkRoom.Near(wanted, ink, area, last).Y };
        Assert.That(Place([], card), Is.EqualTo(card));
        Assert.That(Place([new RectD(100, 500, 900, 300)], card), Is.EqualTo(card), "nothing in the way");
        foreach (var items in new[] { Flow(), NamedColumn() })
        {
            var ink = Page([.. items.Select(item => item.MovedBy(0, -150))]).Areas;
            Assert.That(Overlap(ink, card), Is.True, "it would lie on the ink");
            var at = Place(ink, card);
            Assert.That(Overlap(ink, at), Is.False);
            Assert.That(Holds(area, at), Is.True);
            // It grows while it comes in, and stays where it is as long as there is room.
            var taller = at with { Height = 150 };
            if (!Overlap(ink, taller) && Holds(area, taller)) Assert.That(Place(ink, card with { Height = 150 }, at), Is.EqualTo(taller));
        }
        // No room anywhere: it covers as little as it can, and stays on the screen.
        var full = Place([new RectD(0, 0, 1512, 700), new RectD(0, 700, 700, 282)], new RectD(306, 60, 900, 200));
        Assert.That(Holds(area, full), Is.True);
        Assert.That(full.MidY, Is.GreaterThan(700));
    }

    [Test]
    public void ANameKeepsOffOtherMarks()
    {
        HUDDrawing upper = Box(400, 300, 300, 100), lower = Box(400, 420, 300, 100, label: "Your price");
        var words = Bounds(Part(Page([upper, lower]), lower, "words"));
        Assert.That(words.Top, Is.GreaterThan(515), "under its own box");
        // A frame around it is no obstacle: the name stands above its own mark, as always.
        HUDDrawing frame = Box(200, 150, 800, 500), inside = Box(400, 420, 300, 100, label: "Your price");
        Assert.That(Bounds(Part(Page([frame, inside]), inside, "words")).Bottom, Is.LessThan(420));
    }

    [Test]
    public void DrawnInWhiteOrBlackUnlessAColorWasAskedFor()
    {
        foreach (bool dark in new[] { true, false })
        {
            List<HUDDrawing> items =
            [
                Box(300, 300, 200, 80), Make(HUDDrawingKind.Circle, 700, 300), Arrow(800, 300, 900, 380), Make(HUDDrawingKind.Underline, 300, 600, width: 260, height: 20),
                Label("A title", 640, 120)
            ];
            Assert.That(Page(items, dark ? 0.1 : 0.9).Parts.Select(part => part.Color), Is.All.EqualTo(InkColor.Main(dark)));
            // Black when nobody knows what is behind it.
            Assert.That(InkPage.Compose(items, Screen, null, Size, _ => null).Parts.Select(part => (part.OnDark, part.Color)), Is.All.EqualTo((false, InkColor.Main(false))));
        }
        Assert.That(InkColor.Main(true).Luminance, Is.GreaterThan(0.95));
        Assert.That(InkColor.Main(false).Luminance, Is.LessThan(0.1));
        Assert.That(Page([Box(300, 300, 200, 80, "red")]).Parts[0].Color, Is.Not.EqualTo(InkColor.Main(true)));
    }

    [Test]
    public void OneThingAfterTheOther()
    {
        var page = Page(Flow());
        Assert.That(page.Parts[0].Id, Does.EndWith("words"), "the title comes first");
        foreach (var (a, b) in page.Parts.Zip(page.Parts.Skip(1))) Assert.That(b.Start, Is.EqualTo(a.Start + a.Duration).Within(0.001));
        Assert.That(page.Seconds, Is.LessThanOrEqualTo(DrawingsOnScreen.LongestDrawing + 0.001));
        Assert.That(Page([.. Marks().Take(1)]).Seconds, Is.LessThan(1));
        var last = page.Parts[^1];
        Assert.That(last.Progress(last.Start), Is.Zero);
        Assert.That(last.Progress(page.Seconds), Is.EqualTo(1).Within(0.001));
    }

    [Test]
    public void WhatIsAlreadyDrawnIsNotDrawnAgain()
    {
        var items = Marks();
        var page = Page(items, drawn: items.Take(5).Select(item => item.Id).ToHashSet());
        Assert.That(page.Parts.Where(part => !part.Id.StartsWith(items[5].Id.ToString(), StringComparison.Ordinal)).All(part => part.Progress(0) == 1), Is.True);
        Assert.That(page.Parts[^1].Start, Is.Zero);
    }

    [Test]
    public void AMovedDrawingSlidesAndIsNotDrawnAgain()
    {
        var items = Marks();
        var store = new InkPageStore();
        bool Update(IReadOnlyList<HUDDrawing> now) => store.Update(now, Screen, Size, _ => 0.1);
        Assert.That(Update(items), Is.True);
        Assert.That(store.Page.Seconds, Is.GreaterThan(0));
        Assert.That(Update([.. items]), Is.False, "nothing new");
        Assert.That(Update([.. items.Select(item => item.MovedBy(40, -20))]), Is.True);
        Assert.That(store.Page.Seconds, Is.Zero);
        Assert.That(store.CameFrom, Is.EqualTo(new PointD(-40, 20)));
        Assert.That(Update([]), Is.True);
        Assert.That(store.Page.Parts, Is.Empty);
    }

    [Test]
    public void TheSameDrawingAlwaysLooksTheSame()
    {
        var items = Flow();
        Assert.That(Page(items).Parts.Select(Bounds), Is.EqualTo(Page(items).Parts.Select(Bounds)));
    }

    [Test]
    public void AStrokeGrowsFromItsStart()
    {
        var line = new InkPen(Guid.NewGuid()).Line(new PointD(0, 0), new PointD(300, 0));
        Assert.That(line.Outline(0), Is.Empty);
        double Reach(double progress) => line.Outline(progress).SelectMany(shape => shape).Max(p => p.X);
        Assert.That(Reach(0.5), Is.EqualTo(150).Within(12));
        Assert.That(Reach(1), Is.EqualTo(300).Within(6));
        Assert.That(line.Outline(1, grow: 3).SelectMany(shape => shape).Max(p => p.Y), Is.GreaterThan(line.Area().Bottom + 2));
    }

    [Test]
    public void InkShowsUpOnDarkAndLight()
    {
        foreach (string? name in new[] { null, "blue", "green", "yellow", "red", "purple", "pink", "orange", "white", "black", "#222222", "#F4F4F4", "#3366FF" })
        {
            Assert.That((InkColor.Named(name, onDark: true) ?? InkColor.Main(onDark: true)).Luminance, Is.GreaterThan(0.42), name);
            Assert.That((InkColor.Named(name, onDark: false) ?? InkColor.Main(onDark: false)).Luminance, Is.LessThan(0.56), name);
        }
        Assert.That(InkColor.Named("a nice one", onDark: true), Is.Null);
    }

    [TestCase(0, 0)]
    [TestCase(1, 900)]
    [TestCase(4000, 2)]
    [TestCase(28, 22)]
    public void StrokesSurviveOddShapes(double w, double h)
    {
        var page = Page(
        [
            Box(-50, -50, w, h), Make(HUDDrawingKind.Circle, 5, 5, width: w, height: h), Arrow(10, 10, 10, 10, label: "Here"),
            Make(HUDDrawingKind.Underline, 3, 970, width: w, height: h)
        ]);
        foreach (var part in page.Parts)
        {
            var r = Bounds(part);
            Assert.That(double.IsFinite(r.X) && double.IsFinite(r.Y) && double.IsFinite(r.Width), Is.True, part.Id);
            Assert.That(r.IsEmpty && part.Id.EndsWith("box", StringComparison.Ordinal), Is.False, $"{w} x {h}");
        }
        Assert.That(Page([]).Parts, Is.Empty);
    }
}
