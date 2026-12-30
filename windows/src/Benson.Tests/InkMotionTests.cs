using Benson.Core.Brain;
using Benson.Core.Ink;
using Benson.Core.Models;
using Benson.Core.Networking;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Little animations: what their formulas come to, and what is drawn at a moment. The same as on the Mac (InkMotionTests.swift).</summary>
[TestFixture]
public sealed class InkMotionTests
{
    private const string Pendulum = """
        {"title": "Pendulum", "width": 420, "height": "340", "seconds": 6, "values": {"by": "30+220*cos(a)", "a": "0.6*cos(2*pi*t/3)", "bx": "210+220*sin(a)"}, "parts": [
        {"kind": "box", "x": "100", "y": "200", "width": "200", "height": "60", "fill": true, "color": "orange"},
        {"kind": "line", "x": "210", "y": 30, "end_x": "bx", "end_y": "by"},
        {"kind": "oval", "x": "bx", "y": "by", "width": "44", "color": "steelblue", "fill": true, "show": "t < 5"},
        {"kind": "circle", "x": "60+40*i", "y": "300", "width": "30", "times": 3},
        {"kind": "curve", "x": "400*u", "y": "150+20*sin(2*pi*u+t)"},
        {"kind": "label", "x": "200", "y": "230", "label": "at {t} s of {{2*3}}"},
        {"kind": "label", "x": "2", "y": "2", "label": "in the corner", "color": "white"},
        {"kind": "star", "x": "1", "y": "1"},
        {"kind": "line", "x": "system(1)", "y": "1"}]}
        """;

    private static SizeD Size(string text, double size) => new(text.Length * size * 0.5, size * 1.3);

    private static IReadOnlyList<InkMotion.Mark> Marks(string parts, string values = "{}", double at = 0, bool onDark = false) =>
        InkMotion.Read($"{{\"width\": 400, \"height\": 300, \"values\": {values}, \"parts\": [{parts}]}}")!.Marks(at, Guid.NewGuid(), onDark, Size);

    [Test]
    public void WhatWouldTakeTooLongIsNotDrawn()
    {
        Assert.That(Marks("""{"kind": "circle", "x": "10*i", "y": "10", "width": "30", "times": 1e30}"""), Has.Count.EqualTo(InkMotion.MostTimes));
        // Numbers in words may be large, places may not.
        Assert.That(Marks("""{"kind": "label", "x": "200", "y": "20", "label": "{300000} km/s"}, {"kind": "line", "x": "0", "y": "0", "end_x": "90000", "end_y": "9e4"}"""), Has.Count.EqualTo(1));
        Assert.That(InkMotion.Read(Pendulum)!.IsQuick(200));
        string lengthy = "sin(u)" + string.Concat(Enumerable.Repeat("+sin(u*t)", 40)), one = $$"""{"kind": "curve", "x": "{{lengthy}}", "y": "{{lengthy}}", "times": 40}""";
        Assert.That(InkMotion.Read($$"""{"parts": [{{string.Join(", ", Enumerable.Repeat(one, 6))}}]}""")!.IsQuick(), Is.False);
    }

    [Test]
    public void Formulas()
    {
        (string Formula, double Number)[] right =
        [
        ("2+3*4", 14.0),
        ("-2^2", -4.0),
        ("2^-1", 0.5),
        ("2^3^2", 512.0),
        ("(1+2)(3+4)", 21.0),
        ("2pi", 6.283185307179586),
        ("3(t+1)", 9.0),
        ("7 % 3", 1.0),
        ("mod(-1, 4)", 3.0),
        ("t<3 and t>1", 1.0),
        ("t<3 or u>9", 1.0),
        ("!0 + !5", 1.0),
        ("t > 1 ? 10 : 20", 10.0),
        ("if(t>=2, 5, 6)", 5.0),
        ("ease(0, 4)", 0.5),
        ("ease(3, 5)", 0.0),
        ("ease(0, 1)", 1.0),
        ("ease(2, 2)", 1.0),
        ("ease(0, 10, 5)", 0.5),
        ("pick(1, 7, 8, 9)", 8.0),
        ("pick(9, 7, 8, 9)", 9.0),
        ("pick(-3, 7, 8, 9)", 7.0),
        ("clamp(12, 0, 10)", 10.0),
        ("min(4, 2, 3)", 2.0),
        ("max(4, 2, 30)", 30.0),
        ("atan2(1, 1)", 0.7853981633974483),
        ("pow(2, 10)", 1024.0),
        ("2**5", 32.0),
        ("Math.sin(pi/2)", 1.0),
        ("floor(2.7) + ceil(2.1) + round(2.5)", 8.0),
        ("sqrt(16) - abs(-3)", 1.0),
        ("210+220*sin(0.6*cos(2*pi*t/3))", 144.98555453450524),
        ("1.5e2", 150.0),
        ("6×7", 42.0),
        ("8 − 3", 5.0),
        (".5+.25", 0.75),
        ("u*100", 25.0),
        ("i+1", 4.0),
        ("sign(-4)", -1.0),
        ("exp(0)+log(e)", 2.0),
        ("1 - t/4 >= 0.5", 1.0),
        ("if(t<1, 1, if(t<3, 2, 3))", 2.0),
        ("0.1^2", 0.010000000000000002),
        ("5 % -3", -1.0),
        ("- -3", 3.0),
        ("2*-3", -6.0)
        ];
        foreach (var (formula, number) in right)
        {
            Assert.That(InkFormula.Read(formula), Is.Not.Null, formula);
            // The time, the way along a curve, and which one of several.
            Assert.That(InkFormula.Read(formula)!([2, 0.25, 3]), Is.EqualTo(number).Within(1e-9), formula);
        }
        foreach (string formula in new[] { "", "2+", "(1", "foo(2)", "sin()", "1 2 +", "x y", "a b", "pick(1)", "\"a\"", "t;u", "system", "min()", "if(1,2)", "ease(1)" }) Assert.That(InkFormula.Read(formula), Is.Null, formula);
        // Deep or endless ones are not read at all.
        Assert.That(InkFormula.Read(new string('(', 200) + "1" + new string(')', 200)), Is.Null);
        Assert.That(InkFormula.Read(string.Concat(Enumerable.Repeat("1+", 400)) + "1"), Is.Null);
        Assert.That(InkFormula.Read("max(1, sqrt(-1))")!([0, 0, 0]), Is.NaN);
    }

    [Test]
    public void AnAnswerIsRead()
    {
        var motion = InkMotion.Read($"Here it is:\n```json\n{Pendulum}\n```")!;
        Assert.That(motion.Title, Is.EqualTo("Pendulum"));
        Assert.That(motion.Size, Is.EqualTo(new SizeD(420, 340)));
        Assert.That(motion.Seconds, Is.EqualTo(6));
        Assert.That(motion, Is.EqualTo(InkMotion.Read(Pendulum)));
        foreach (string nothing in new[] { "", "no", "{}", "{\"parts\": []}", "{\"parts\": [{\"kind\": \"box\"}]}", "{\"parts\": [{\"kind\": \"box\", \"x\": \"a\", \"y\": 1}], \"values\": {\"a\": \"a+1\"}}", "{\"parts\": 1, \"parts\": 2}" })
            Assert.That(InkMotion.Read(nothing), Is.Null, nothing);
    }

    [Test]
    public void OneMomentOfIt()
    {
        var motion = InkMotion.Read(Pendulum)!;
        var id = Guid.NewGuid();
        var start = motion.Marks(0, id, false, Size);
        // The box, the line, the bob, three circles, the wave and two labels. What it can't read is left out.
        Assert.That(start, Has.Count.EqualTo(9));
        Assert.That(motion.Marks(5.5, id, false, Size), Has.Count.EqualTo(8));
        var end = ((InkMotion.Stroke)start[1].Shape).Line.Points[^1];
        var bob = ((InkMotion.Area)start[2].Shape).Points;
        double x = 210 + 220 * Math.Sin(0.6), y = 30 + 220 * Math.Cos(0.6);
        Assert.That(end.X, Is.EqualTo(x).Within(2));
        Assert.That(end.Y, Is.EqualTo(y).Within(2));
        Assert.That(bob.Average(p => p.X), Is.EqualTo(x).Within(0.5));
        Assert.That(((InkMotion.Words)start[7].Shape).Text, Is.EqualTo("at 0 s of 6"));
        // It stays on the picture, and white words on a white page are black.
        Assert.That(((InkMotion.Words)start[8].Shape).Center.X, Is.GreaterThan(60));
        Assert.That(start[8].Color.Luminance, Is.LessThan(0.2));
        // It starts again when it is through.
        Assert.That(((InkMotion.Area)motion.Marks(6, id, false, Size)[2].Shape).Points[0].X, Is.EqualTo(bob[0].X).Within(0.001));
    }

    [Test]
    public void InkCanBeSeenOnWhatItLiesOn()
    {
        const string words = "{\"kind\": \"label\", \"x\": \"100\", \"y\": \"100\", \"label\": \"5\"}";
        static string Box(string color) => $"{{\"kind\": \"box\", \"x\": \"50\", \"y\": \"50\", \"width\": \"100\", \"height\": \"100\", \"fill\": true, \"color\": \"{color}\"}}";
        Assert.That(Marks(Box("#ffee88") + "," + words, onDark: true)[^1].Color.Luminance, Is.LessThan(0.2));
        Assert.That(Marks(Box("#102040") + "," + words)[^1].Color.Luminance, Is.GreaterThan(0.8));
        Assert.That(Marks(words)[^1].Color.Luminance, Is.LessThan(0.2));
        Assert.That(Marks(words, onDark: true)[^1].Color.Luminance, Is.GreaterThan(0.8));
        // White on white gets a line around it.
        Assert.That(Marks(Box("white")), Has.Count.EqualTo(2));
        Assert.That(Marks(Box("#2563eb")), Has.Count.EqualTo(1));
    }

    [Test]
    public void ItNeverGetsOutOfHand()
    {
        Assert.That(Marks("{\"kind\": \"circle\", \"x\": \"i\", \"y\": \"9\", \"times\": 100000}"), Has.Count.EqualTo(40));
        Assert.That(Marks(string.Join(",", Enumerable.Repeat("{\"kind\": \"circle\", \"x\": \"i\", \"y\": \"9\", \"times\": 40}", 60))), Has.Count.EqualTo(240));
        Assert.That(Marks("{\"kind\": \"circle\", \"x\": \"1/t\", \"y\": \"9\"}, {\"kind\": \"circle\", \"x\": \"10^9\", \"y\": \"9\"}"), Is.Empty);
        // A value that uses which one it is, or the way along a curve, is worked out for each.
        var two = Marks("{\"kind\": \"circle\", \"x\": \"a\", \"y\": \"9\", \"width\": \"20\", \"fill\": true, \"times\": 2}", "{\"a\": \"100*i\"}");
        Assert.That(((InkMotion.Area)two[1].Shape).Points[0].X - ((InkMotion.Area)two[0].Shape).Points[0].X, Is.EqualTo(100).Within(0.001));
    }

    [Test]
    public void NumbersAndColors()
    {
        foreach (var (number, text) in new[] { (0, "0"), (3, "3"), (2.5, "2.5"), (-0.004, "0"), (1.0 / 3, "0.33"), (-1.05, "-1.05"), (1234.999, "1235") })
            Assert.That(InkMotion.Shown(number), Is.EqualTo(text));
        Assert.That(InkMotion.ColorOf("#abc", false), Is.EqualTo(new InkColor(0xAABBCCu)));
        Assert.That(InkMotion.ColorOf("#A8C8E8", false), Is.EqualTo(new InkColor(0xA8C8E8u)));
        Assert.That(InkMotion.ColorOf("steelblue", false), Is.EqualTo(InkColor.Named("blue", false)));
        Assert.That(InkMotion.ColorOf("lightgray", true), Is.Not.Null);
        Assert.That(InkMotion.ColorOf("mystery", true), Is.Null);
        Assert.That(InkMotion.ColorOf(null, true), Is.Null);
    }

    private static HUDDrawing Animation(InkMotion motion, double x = 640, double y = 400) =>
        new(Guid.NewGuid(), HUDDrawingKind.Animation, x, y, Width: motion.Paper.Width, Height: motion.Paper.Height, Label: motion.Title) { Motion = motion };

    [Test]
    public void ItLiesOnPaperOnTheScreen()
    {
        var motion = InkMotion.Read(Pendulum)!;
        Assert.That((motion.Paper, motion.Origin), Is.EqualTo((new SizeD(452, 416), new PointD(16, 60))));
        var item = Animation(motion);
        var page = InkPage.Compose([item], new SizeD(1280, 800), null, Size, _ => 0.1);
        var part = page.Parts.Single();
        Assert.That(((InkMoving)part.Shape).Area, Is.EqualTo(new RectD(414, 192, 452, 416)));
        Assert.That(part.OnDark, Is.True);
        // Taken anywhere, and all of it moves.
        Assert.That(InkGrab.ItemAt(new PointD(420, 200), page, Size), Is.EqualTo(item.Id));
        Assert.That(InkGrab.ItemAt(new PointD(400, 200), page, Size), Is.Null);
        Assert.That(((InkMoving)part.MovedBy(10, -5).Shape).Area, Is.EqualTo(new RectD(424, 187, 452, 416)));
        // On a small screen it is smaller, in the same shape, and it never hangs over the edge.
        var small = ((InkMoving)InkPage.Compose([Animation(motion, 0, 0)], new SizeD(400, 300), null, Size, _ => 0.1).Parts.Single().Shape).Area;
        Assert.That(small.Width / small.Height, Is.EqualTo(452.0 / 416).Within(0.001));
        Assert.That(small is { Left: >= 0, Top: >= 0, Right: <= 400, Bottom: <= 300 }, Is.True);
        // Only something else on the page is a reason to begin again.
        Assert.That(item with { X = 640 }, Is.EqualTo(item));
        Assert.That(item with { Motion = InkMotion.Read(Pendulum) }, Is.EqualTo(item));
    }

    [Test]
    public void ItCountsAsAPicture()
    {
        var item = Animation(InkMotion.Read(Pendulum)!);
        Assert.That(DrawingsOnScreen.IsPicture([item]), Is.True);
        Assert.That(DrawingsOnScreen.Passing([item]), Is.Empty);
        // Marks beside it leave it there, another picture over it takes its place.
        var mark = new HUDDrawing(Guid.NewGuid(), HUDDrawingKind.Circle, 100, 100) { IsOnTarget = true };
        Assert.That(DrawingsOnScreen.Kept([item], [mark], sameTask: false), Is.EqualTo(new[] { item }));
        Assert.That(DrawingsOnScreen.Kept([item], [Animation(InkMotion.Read(Pendulum.Replace("Pendulum", "Clock"))!, 660)], sameTask: true), Is.Empty);
        Assert.That(DrawingsOnScreen.Describe([item], null, ModelCoordinateSpace.Pixels)!.List, Does.Contain("animation").And.Contain("\"Pendulum\""));
    }

    // ---------------- the step in a task ----------------

    private static LoopTests.Desk DeskThatAnimates(string step) =>
        new(n => [new(0, n == 1 ? $$"""{"actions":[{{step}}],"more_steps":true}""" : """{"say":"Done.","actions":[],"more_steps":false}""")]);

    [Test]
    public void TheSheetThatShowsFirstCanBeDrawn() => Assert.That(AnimationWriter.BeingMade?.IsQuick(200), Is.True);

    [Test, CancelAfter(60_000)]
    public async Task TheUsersModelWritesItOnTheSide()
    {
        using var desk = DeskThatAnimates("""{"op":"animate","text":"a pendulum that swings","x":300,"y":200}""");
        SideRequest? asked = null;
        // The first answer can't be read: it is asked once more, with more room and without thinking first.
        int times = 0;
        var room = new List<(int, bool)>();
        var sheets = new List<HUDDrawing>();
        desk.Brain.AskAside = (request, _) =>
        {
            asked = request;
            room.Add((request.MaxTokens, request.Thinks));
            // The user drags its sheet away while the model writes.
            if (desk.State.Drawings.SingleOrDefault() is { Motion: not null } sheet)
            {
                sheets.Add(sheet);
                desk.State.DragDrawings(new HashSet<Guid> { sheet.Id }, 10, 0);
            }
            return Task.FromResult(new SideRequest.Reply(++times == 1 ? "Sorry, no." : Pendulum, new LLMTokenUsage(InputTokens: 1_000, OutputTokens: 900, EstimatedUsd: 0.01)));
        };
        double before = desk.State.UsageStats.TotalEstimatedUsd;
        await desk.Do("show me how a pendulum moves");
        var item = desk.State.Drawings.Single();
        Assert.That((item.Kind, item.Label, item.Width, item.Height), Is.EqualTo((HUDDrawingKind.Animation, "Pendulum", 452.0, 416.0)), desk.Told());
        Assert.That(times, Is.EqualTo(2));
        Assert.That(room, Is.EqualTo(new[] { (8_000, true), (16_000, false) }));
        Assert.That(sheets.Select(sheet => sheet.Motion), Is.EqualTo(new[] { AnimationWriter.BeingMade, AnimationWriter.BeingMade }), "its sheet is there from the start");
        Assert.That((item.X, item.Y), Is.EqualTo((sheets[0].X + 20, sheets[0].Y)), "it comes where that lies by then");
        Assert.That(asked!.Instructions, Is.EqualTo(AnimationWriter.Instructions));
        Assert.That(asked.Text, Does.Contain("a pendulum that swings").And.Contain("show me how a pendulum moves"), "what the model asked for and what the user said");
        Assert.That(desk.State.UsageStats.TotalEstimatedUsd - before, Is.GreaterThanOrEqualTo(0.02), "both answers count like any other");
        Assert.That(desk.Model.Asked(2), Does.Contain("the animation \\\"Pendulum\\\" runs on screen").Or.Contain("the animation \"Pendulum\" runs on screen"));
        Assert.That(desk.Questions, Is.Empty);
    }

    /// <summary>A model writes the two steps in either order. What it has just made is not what it clears away.</summary>
    [TestCase("""{"op":"animate","text":"a pendulum that swings"},{"op":"clear_drawings"}""", 1)]
    [TestCase("""{"op":"clear_drawings"},{"op":"animate","text":"a pendulum that swings"}""", 1)]
    [TestCase("""{"op":"animate","text":"a pendulum that swings"},{"op":"wait_ms","ms":50},{"op":"clear_drawings"}""", 0)]
    [CancelAfter(60_000)]
    public async Task ClearingBesideItMeansTheDrawingsFromBefore(string steps, int left)
    {
        using var desk = DeskThatAnimates(steps);
        desk.Brain.AskAside = (_, _) => Task.FromResult(new SideRequest.Reply(Pendulum));
        desk.State.Draw([.. Enumerable.Range(0, 3).Select(i => new HUDDrawing(Guid.NewGuid(), HUDDrawingKind.Box, 60 + i * 5, 60, Width: 40, Height: 20))], Guid.NewGuid());
        await desk.Do("show me how a pendulum moves");
        Assert.That(desk.State.Drawings.Select(item => item.Label), Is.EqualTo(Enumerable.Repeat("Pendulum", left)), desk.Told());
    }

    [Test, CancelAfter(60_000)]
    public async Task WhenItCannotBeMadeTheModelHearsIt()
    {
        using var desk = DeskThatAnimates("""{"op":"animate","text":"a pendulum that swings"}""");
        int times = 0;
        desk.Brain.AskAside = (_, _) => { times++; return Task.FromResult(new SideRequest.Reply("Sorry, no.")); };
        await desk.Do("show me how a pendulum moves");
        Assert.That(desk.State.Drawings, Is.Empty);
        Assert.That(times, Is.EqualTo(2));
        Assert.That(desk.Model.Asked(2), Does.Contain("the animation could not be made"), desk.Told());
    }
}
