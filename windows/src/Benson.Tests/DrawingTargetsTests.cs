using Benson.Core.Abstractions;
using Benson.Core.Brain;
using Benson.Core.Ink;
using Benson.Core.Models;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

/// <summary>A mark goes exactly onto what it marks, and a diagram stays where it was put.</summary>
[TestFixture]
public sealed class DrawingTargetsTests
{
    private static readonly CapturedFrame Frame = new([], new RectD(0, 0, 1000, 600), new SizeD(1000, 600), 7UL, 0, false, 0);

    /// <summary>At 400, 300 and 120 wide and 24 high.</summary>
    private static readonly OcrLine[] Lines = [new("Submit order", new RectD(0.4, 0.5, 0.12, 0.04), 1f)];

    private static readonly AXNodeSnapshot[] Controls =
        [new(5, "Button", "Save as…", null, 700, 100, 80, 30), new(7, "Button", "√", null, 100, 500, 40, 30), new(8, "Edit", "Notes", null, 20, 40, 960, 540)];

    private static List<HUDDrawing> Place(params PlanAnnotation[] asked) => DrawingTargets.PlaceAsync(
        asked, Frame, ModelCoordinateSpace.Pixels, Lines, Controls, privacyEnabled: true).GetAwaiter().GetResult().Drawings;

    /// <summary>With other words on the screen, each in its place.</summary>
    private static List<HUDDrawing> PlaceAmong((string Text, RectD At)[] words, params PlanAnnotation[] asked) => DrawingTargets.PlaceAsync(
        asked, Frame, ModelCoordinateSpace.Pixels,
        [.. words.Select(w => new OcrLine(w.Text, new RectD(w.At.X / 1000, w.At.Y / 600, w.At.Width / 1000, w.At.Height / 600), 1f))], [], privacyEnabled: true).GetAwaiter().GetResult().Drawings;

    private static void IsAt(HUDDrawing item, double x, double y, double width, double height) =>
        Assert.That(new[] { item.X, item.Y, item.Width, item.Height }, Is.EqualTo(new[] { x, y, width, height }).Within(0.01));

    private static void Goes(HUDDrawing item, double x, double y, double endX, double endY) =>
        Assert.That(new[] { item.X, item.Y, item.EndX ?? double.NaN, item.EndY ?? double.NaN }, Is.EqualTo(new[] { x, y, endX, endY }).Within(0.01));

    [Test]
    public void ABoxGoesAroundTheTextItNames()
    {
        var box = Place(new PlanAnnotation("box", 380, 280, Width: 200, Height: 60, TargetText: "submit order")).Single();
        Assert.That(box.IsOnTarget, Is.True);
        Assert.That(box.X, Is.EqualTo(392).Within(0.5));
        Assert.That(box.Y, Is.EqualTo(295).Within(0.5));
        Assert.That(box.Width, Is.EqualTo(136).Within(0.5));
        Assert.That(box.Height, Is.EqualTo(34).Within(0.5));
    }

    [Test]
    public void ACircleGoesAroundTheControlItNames()
    {
        var circle = Place(new PlanAnnotation("circle", 600, 200, Width: 50, Height: 50, AxId: 5)).Single();
        Assert.That(circle.IsOnTarget, Is.True);
        Assert.That((circle.X, circle.Y, circle.Width, circle.Height), Is.EqualTo((740.0, 115.0, 80.0, 30.0)));
        Assert.That(Place(new PlanAnnotation("circle", 600, 200, AxId: 6)).Single().IsOnTarget, Is.False, "nobody knows that control");
    }

    [Test]
    public void AnArrowPointsAtTheEdgeOfWhatItNames()
    {
        var arrow = Place(new PlanAnnotation("arrow", 100, 100, EndX: 430, EndY: 310, TargetText: "Submit order")).Single();
        Assert.That((arrow.X, arrow.Y), Is.EqualTo((100.0, 100.0)));
        Assert.That(arrow.EndX, Is.EqualTo(396).Within(0.5));
        Assert.That(arrow.EndY, Is.EqualTo(296).Within(0.5));
    }

    [Test]
    public void TheSameWordsFarAwayAreSomethingElse()
    {
        var box = Place(new PlanAnnotation("box", 50, 50, Width: 100, Height: 40, TargetText: "Submit order")).Single();
        Assert.That((box.X, box.Y, box.IsOnTarget), Is.EqualTo((50.0, 50.0, false)));
    }

    [Test]
    public void ADiagramStaysWhereItWasPut()
    {
        var drawn = Place(
            new PlanAnnotation("box", 380, 270, Width: 180, Height: 70, Label: "Submit order"),
            new PlanAnnotation("box", 380, 420, Width: 180, Height: 70, Label: "Wait"),
            new PlanAnnotation("arrow", 470, 342, EndX: 470, EndY: 418));
        Assert.That(drawn.Select(item => (Math.Round(item.X, 3), Math.Round(item.Y, 3))), Is.EqualTo(new[] { (380.0, 270.0), (380.0, 420.0), (470.0, 342.0) }));
        Assert.That(drawn.Any(item => item.IsOnTarget), Is.False);
    }

    [Test]
    public void BoxesGoAroundTheControlOrTheWords()
    {
        IsAt(Place(new PlanAnnotation("box", 300, 300, Width: 60, Height: 40, AxId: 5)).Single(), 692, 95, 96, 40);
        var marked = PlaceAmong([("Total", new(100, 200, 50, 16))], new PlanAnnotation("highlight", 95, 190, Width: 90, Height: 30, TargetText: "Total")).Single();
        IsAt(marked, 96, 198, 58, 20);
        Assert.That(marked.IsOnTarget, Is.True);
    }

    [Test]
    public void ACircleAndALabelStandInTheMiddleOfIt()
    {
        var drawn = PlaceAmong([("Save", new(100, 200, 40, 16))],
            new PlanAnnotation("circle", 90, 190, TargetText: "Save"), new PlanAnnotation("label", 90, 190, Label: "This one", TargetText: "Save"));
        IsAt(drawn[0], 120, 208, 40, 24);
        Assert.That(drawn[1].X, Is.EqualTo(120).Within(0.01));
        Assert.That(drawn[1].Y, Is.EqualTo(208).Within(0.01));
    }

    /// <summary>It has the place of the words. Its line runs along the lower edge of that, not from corner to corner.</summary>
    [Test]
    public void AnUnderlineRunsUnderTheWords()
    {
        var asked = new PlanAnnotation("underline", 90, 190, EndX: 160, EndY: 220, TargetText: "Total");
        var line = PlaceAmong([("Total", new(100, 200, 50, 16))], asked).Single();
        Assert.That(line.Kind, Is.EqualTo(HUDDrawingKind.Underline));
        Goes(line, 100, 200, 150, 216);
        Goes(PlaceAmong([], asked with { TargetText = null }).Single(), 90, 190, 160, 220);
    }

    [Test]
    public void ArrowsEndAtTheEdgeOfWhatTheyName()
    {
        (string, RectD)[] words = [("This file", new(100, 100, 60, 20)), ("Trash", new(500, 400, 40, 20))];
        Goes(PlaceAmong(words, new PlanAnnotation("arrow", 130, 130, EndX: 510, EndY: 380, TargetText: "This file", EndTargetText: "Trash")).Single(), 164, 124, 496, 396);
        // One name is where it points to.
        Goes(PlaceAmong(words, new PlanAnnotation("arrow", 300, 300, EndX: 510, EndY: 380, TargetText: "Trash")).Single(), 300, 300, 496, 396);
    }

    [Test]
    public void AShortNameOnAMarkIsLookedFor() =>
        IsAt(PlaceAmong([("Save", new(110, 110, 40, 16))], new PlanAnnotation("box", 100, 100, Width: 60, Height: 40, Label: "Save")).Single(), 102, 105, 56, 26);

    [Test]
    public void TheShapesOfADiagramStay()
    {
        (string, RectD)[] words = [("Save", new(110, 110, 40, 16)), ("Start", new(120, 110, 40, 16))];
        IsAt(PlaceAmong(words,
            new PlanAnnotation("box", 100, 100, Width: 120, Height: 60, Label: "Save"), new PlanAnnotation("box", 400, 100, Width: 120, Height: 60, Label: "Close"),
            new PlanAnnotation("arrow", 222, 130, EndX: 398, EndY: 130))[0], 100, 100, 120, 60);
        IsAt(PlaceAmong(words, new PlanAnnotation("box", 100, 100, Width: 120, Height: 60), new PlanAnnotation("label", 160, 130, Label: "Start"))[0], 100, 100, 120, 60);
    }

    /// <summary>"Drag this here": an arrow between two things that were found on the screen is no diagram.</summary>
    [Test]
    public void MarksOnTheScreenAreNoDiagram()
    {
        HUDDrawing file = new(Guid.NewGuid(), HUDDrawingKind.Box, 200, 300, Width: 260, Height: 44, Label: "This file"),
            place = new(Guid.NewGuid(), HUDDrawingKind.Box, 900, 500, Width: 300, Height: 160, Label: "Drop it here"),
            drag = new(Guid.NewGuid(), HUDDrawingKind.Arrow, 462, 322, 898, 560);
        Assert.That(InkPage.IsDiagram([file, place, drag]), Is.True);
        Assert.That(InkPage.IsDiagram([file with { IsOnTarget = true }, place with { IsOnTarget = true }, drag]), Is.False);
        Assert.That(InkPage.IsDiagram([file, place]), Is.False, "marks with a name each");
    }

    [Test]
    public void EveryKindTakesTwoCorners()
    {
        var mapped = OrchestratorHelpers.MapDrawings(
        [
            new PlanAnnotation("circle", 100, 100, EndX: 200, EndY: 140),
            new PlanAnnotation("underline", 300, 220, EndX: 100, EndY: 200),
            new PlanAnnotation("label", 100, 400, EndX: 500, EndY: 500, Label: "Hello")
        ], Frame);
        Assert.That((mapped[0].X, mapped[0].Y, mapped[0].Width, mapped[0].Height, mapped[0].EndX), Is.EqualTo((150.0, 120.0, 100.0, 40.0, (double?)null)));
        Assert.That(mapped[1].Kind, Is.EqualTo(HUDDrawingKind.Underline));
        Assert.That(new[] { mapped[1].X, mapped[1].Y, mapped[1].EndX, mapped[1].EndY }, Is.EqualTo(new double?[] { 100, 200, 300, 220 }).Within(0.001));
        Assert.That((mapped[2].X, mapped[2].Y, mapped[2].FillsItsSize), Is.EqualTo((300.0, 450.0, true)));
    }

    [Test]
    public void OneSizeIsEnoughForWords()
    {
        var mapped = OrchestratorHelpers.MapDrawings(
            [new PlanAnnotation("label", 500, 300, Height: 100, Label: "Hello"), new PlanAnnotation("label", 500, 300, Label: "Hello")], Frame);
        Assert.That((mapped[0].Width, mapped[0].Height, mapped[0].FillsItsSize), Is.EqualTo((1200.0, 100.0, true)));
        Assert.That(mapped[1].FillsItsSize, Is.False);
    }

    /// <summary>Nobody has read the picture yet: the screen is read for the words. A diagram names nothing, so nothing is read for it.</summary>
    [Test]
    public async Task WithoutAnyTextReadYetTheScreenIsSearched()
    {
        var asked = new List<string>();
        async Task<List<HUDDrawing>> Search(IReadOnlyList<OcrLine>? lines, params PlanAnnotation[] marks) => (await DrawingTargets.PlaceAsync(
            marks, Frame, ModelCoordinateSpace.Pixels, lines, [], privacyEnabled: true, (words, _) =>
            {
                asked.Add(words);
                return Task.FromResult<RectD?>(new RectD(100, 200, 50, 16));
            })).Drawings;

        var near = new PlanAnnotation("highlight", 95, 190, Width: 90, Height: 30, TargetText: "Total");
        IsAt((await Search(null, near)).Single(), 96, 198, 58, 20);
        Assert.That((await Search(null, near with { X = 600, Y = 400 })).Single().IsOnTarget, Is.False, "the same words far away are others");
        Assert.That(asked, Is.EqualTo(new[] { "Total", "Total" }));
        asked.Clear();
        await Search([], near);
        await Search(null, new PlanAnnotation("box", 100, 100, Width: 120, Height: 60), new PlanAnnotation("label", 160, 130, Label: "Start"));
        Assert.That(asked, Is.Empty);
    }

    // ---------------- by the name alone ----------------

    private static PlacedDrawings PlaceByName(params PlanAnnotation[] asked) => DrawingTargets.PlaceAsync(
        asked, Frame, ModelCoordinateSpace.Pixels, Lines, Controls, privacyEnabled: true).GetAwaiter().GetResult();

    [Test]
    public void ANumberOrANameIsPlaceEnough()
    {
        IsAt(PlaceByName(new PlanAnnotation("box", AxId: 5)).Drawings.Single(), 692, 95, 96, 40);
        IsAt(PlaceByName(new PlanAnnotation("box", TargetText: "Save as")).Drawings.Single(), 692, 95, 96, 40);
        IsAt(PlaceByName(new PlanAnnotation("circle", TargetText: "√")).Drawings.Single(), 120, 515, 40, 30);
        IsAt(PlaceByName(new PlanAnnotation("box", TargetText: "Submit order")).Drawings.Single(), 392, 295, 136, 34);
        IsAt(PlaceByName(new PlanAnnotation("box", AxId: 99, TargetText: "Submit order")).Drawings.Single(), 392, 295, 136, 34);
        Assert.That(PlaceByName(new PlanAnnotation("underline", TargetText: "Submit order")).Drawings.Single().IsOnTarget, Is.True);
    }

    /// <summary>In the corner of the screen it would mark something else.</summary>
    [Test]
    public void WhatIsNotOnTheScreenIsNotMarked()
    {
        var placed = PlaceByName(new PlanAnnotation("point", TargetText: "Print"), new PlanAnnotation("box", AxId: 99), new PlanAnnotation("box", AxId: 5));
        Assert.That(placed.Missing, Is.EqualTo(new[] { "Print", "control 99" }));
        Assert.That((placed.Shapes, placed.Drawings.Count), Is.EqualTo((1, 1)));
        Assert.That(PlaceByName(new PlanAnnotation("arrow", TargetText: "Submit order", EndTargetText: "Print")).Missing, Is.EqualTo(new[] { "Submit order" }));
    }

    /// <summary>A box, and an arrow that comes to it from the side of the middle, where there is room.</summary>
    [Test]
    public void APointIsABoxAndAnArrowToIt()
    {
        var drawn = PlaceByName(new PlanAnnotation("point", AxId: 5, Label: "Keeps a copy")).Drawings;
        Assert.That(drawn.Select(d => (d.Kind, d.Label)), Is.EqualTo(new[] { (HUDDrawingKind.Box, (string?)null), (HUDDrawingKind.Arrow, "Keeps a copy") }));
        Assert.That(drawn.Select(d => d.IsOnTarget), Is.All.True);
        IsAt(drawn[0], 692, 95, 96, 40);
        var (from, to) = (new PointD(drawn[1].X, drawn[1].Y), new PointD(drawn[1].EndX!.Value, drawn[1].EndY!.Value));
        Assert.That(from.DistanceTo(to), Is.EqualTo(90).Within(0.1));
        Assert.That(from.DistanceTo(Frame.LogicalBounds.Center), Is.LessThan(to.DistanceTo(Frame.LogicalBounds.Center)));
        Assert.That(new RectD(692, 95, 96, 40).Contains(to), Is.False);
        Assert.That(new RectD(692, 95, 96, 40).InsetBy(-12, -12).Contains(to), Is.True);
        Assert.That(InkPage.IsDiagram(drawn), Is.False);
    }

    [Test]
    public void APointAtAPlaceHasThatPlaceInTheMiddle()
    {
        var drawn = PlaceByName(new PlanAnnotation("point", 300, 200)).Drawings;
        IsAt(drawn[0], 276, 176, 48, 48);
        Assert.That(drawn[1].Kind, Is.EqualTo(HUDDrawingKind.Arrow));
        IsAt(PlaceByName(new PlanAnnotation("point", 300, 200, 400, 260)).Drawings[0], 300, 200, 100, 60);
    }

    /// <summary>The cells of a sheet have no number in the list. They go by their address, like for `press`.</summary>
    [Test]
    public async Task ACellGoesByItsAddress()
    {
        static RectD? CellAt(string name) => name switch { "C2" => new RectD(230, 60, 70, 20), "C2:C4" => new RectD(230, 60, 70, 60), _ => null };
        async Task<PlacedDrawings> Placed(PlanAnnotation asked) =>
            await DrawingTargets.PlaceAsync([asked], Frame, ModelCoordinateSpace.Pixels, Lines, Controls, privacyEnabled: true, cellAt: CellAt);
        IsAt((await Placed(new("point", TargetText: "C2"))).Drawings[0], 222, 55, 86, 30);
        IsAt((await Placed(new("box", TargetText: "C2:C4"))).Drawings[0], 222, 55, 86, 70);
        IsAt((await Placed(new("box", 400, 400, TargetText: " C2 "))).Drawings[0], 222, 55, 86, 30);
        Assert.That((await Placed(new("point", TargetText: "D9"))).Missing, Is.EqualTo(new[] { "D9" }));
    }

    /// <summary>The control or the words that are there, and not the page around them.</summary>
    [Test]
    public async Task APointAtAPlaceGoesAroundWhatIsThere()
    {
        IsAt(PlaceByName(new PlanAnnotation("point", 750, 112)).Drawings[0], 692, 95, 96, 40);
        IsAt(PlaceByName(new PlanAnnotation("point", 410, 316)).Drawings[0], 392, 295, 136, 34);
        IsAt(PlaceByName(new PlanAnnotation("point", 750, 112, Width: 20, Height: 20)).Drawings[0], 740, 102, 20, 20);
        OcrWord Word(string text, double x, double width) => new(text, new RectD(x, 0.1, width, 0.02));
        OcrLine[] menus = [new("File Page setup Help", new RectD(0.1, 0.1, 0.25, 0.02), 1f, [Word("File", 0.1, 0.03), Word("Page", 0.16, 0.04), Word("setup", 0.205, 0.04), Word("Help", 0.32, 0.03)])];
        var among = await DrawingTargets.PlaceAsync([new("point", 170, 65)], Frame, ModelCoordinateSpace.Pixels, menus, Controls, privacyEnabled: true);
        IsAt(among.Drawings[0], 152, 55, 101, 22);
        var asked = new List<PointD>();
        var read = await DrawingTargets.PlaceAsync([new("point", 300, 200)], Frame, ModelCoordinateSpace.Pixels, lines: null, Controls, privacyEnabled: true, lineAt: place =>
        {
            asked.Add(place);
            return Task.FromResult<RectD?>(new RectD(250, 190, 100, 20));
        });
        IsAt(read.Drawings[0], 242, 185, 116, 30);
        Assert.That(asked, Is.EqualTo(new[] { new PointD(300, 200) }));
    }

    [Test]
    public void WhatFillsTheScreenGetsNoArrow() =>
        Assert.That(PlaceByName(new PlanAnnotation("point", AxId: 8, Label: "Write here")).Drawings.Select(d => (d.Kind, d.Label)), Is.EqualTo(new[] { (HUDDrawingKind.Box, "Write here") }));

    /// <summary>The name stands there already.</summary>
    [Test]
    public void APointDoesNotRepeatTheNameOfWhatItMarks()
    {
        Assert.That(PlaceByName(new PlanAnnotation("point", AxId: 5, Label: "Save as")).Drawings.Select(d => d.Label), Is.All.Null);
        Assert.That(PlaceByName(new PlanAnnotation("point", TargetText: "Submit order", Label: "submit order")).Drawings.Select(d => d.Label), Is.All.Null);
        Assert.That(PlaceByName(new PlanAnnotation("box", AxId: 5, Label: "Save as")).Drawings.Single().Label, Is.EqualTo("Save as"), "asked for as it is");
    }

    [Test]
    public void WordsAboutSomethingStandBesideIt()
    {
        var alone = PlaceByName(new PlanAnnotation("label", AxId: 5, Label: "This one")).Drawings.Single();
        Assert.That((alone.Kind, alone.Label, alone.EndX is not null), Is.EqualTo((HUDDrawingKind.Arrow, "This one", true)));
        var both = PlaceByName(new PlanAnnotation("circle", AxId: 5), new PlanAnnotation("label", AxId: 5, Label: "This one"));
        var together = both.Drawings.Single();
        Assert.That(both.Shapes, Is.EqualTo(2), "the model hears that both are there");
        Assert.That((together.Kind, together.Label), Is.EqualTo((HUDDrawingKind.Circle, "This one")));
    }

    [Test]
    public void AnArrowNeedsNoMoreThanWhatItPointsAt()
    {
        var arrow = PlaceByName(new PlanAnnotation("arrow", AxId: 5)).Drawings.Single();
        Assert.That(new RectD(700, 100, 80, 30).InsetBy(-12, -12).Contains(new PointD(arrow.EndX!.Value, arrow.EndY!.Value)), Is.True);
        Goes(PlaceByName(new PlanAnnotation("arrow", 500, 400, AxId: 5)).Drawings.Single(), 500, 400, 696, 134);
        var between = PlaceByName(new PlanAnnotation("arrow", TargetText: "Submit order", EndTargetText: "Save as")).Drawings.Single();
        Goes(between, 524, 296, 696, 134);
    }

    // ---------------- in a task ----------------

    private static LoopTests.Desk Desk(string answer) => new(_ => [new(0, answer)]);

    private static RectD Around(HUDDrawing d) => new(d.X, d.Y, d.Width, d.Height);

    [Test, CancelAfter(30_000)]
    public async Task TheNumberOfAControlIsEnough()
    {
        using var desk = Desk("""{"say":"Here it is.","actions":[],"annotate":[{"kind":"box","x":500,"y":400,"width":50,"height":20,"ax_id":1}],"more_steps":false}""");
        desk.App.Set(Button("Save", 100, 100));
        await desk.Do("draw a box around the button that saves this");
        Assert.That(desk.State.Drawings.Select(Around), Is.EqualTo(new[] { new RectD(92, 95, 96, 34) }), desk.Told());
    }

    [Test, CancelAfter(30_000)]
    public async Task AMarkFindsItsWordsOnTheScreen()
    {
        using var desk = Desk("""{"say":"Here it is.","actions":[],"annotate":[{"kind":"box","x":90,"y":190,"width":100,"height":40,"target_text":"Total"}],"more_steps":false}""");
        desk.Vision.Words.Add(new OcrTextTarget("Total", new RectD(100, 200, 50, 16), new PointD(125, 208)));
        await desk.Do("draw a box around the sum of this bill");
        Assert.That(desk.State.Drawings.Select(Around), Is.EqualTo(new[] { new RectD(92, 195, 66, 26) }), desk.Told());
    }

    [Test, CancelAfter(30_000)]
    public async Task AskedWhereItPoints()
    {
        using var desk = Desk("""{"say":"Up here.","actions":[{"op":"draw","kind":"point","id":1}],"more_steps":false}""");
        desk.App.Set(Button("Save", 100, 100));
        await desk.Do("where do I save this?");
        Assert.That(desk.State.Drawings.Select(d => d.Kind), Is.EqualTo(new[] { HUDDrawingKind.Box, HUDDrawingKind.Arrow }), desk.Told());
        Assert.That(Around(desk.State.Drawings[0]), Is.EqualTo(new RectD(92, 95, 96, 34)));
        Assert.That(desk.App.Pressed, Is.Empty);
        Assert.That(desk.Model.Requests, Is.EqualTo(1));
    }

    /// <summary>"Here it is" and nothing to see: the model hears of it and marks it another way. Not for ever.</summary>
    [Test, CancelAfter(30_000)]
    public async Task AMarkForSomethingThatIsNotThereIsMadeAgain()
    {
        string[] answers = ["""{"say":"Up here.","actions":[{"op":"draw","kind":"point","target":"Print"}],"more_steps":false}""", """{"say":"Up here.","actions":[{"op":"draw","kind":"point","id":1}],"more_steps":false}"""];
        int turn = 0;
        using var desk = new LoopTests.Desk(_ => [new(0, answers[Math.Min(turn++, 1)])]);
        desk.App.Set(Button("Save", 100, 100));
        await desk.Do("where do I save this?");
        Assert.That(desk.Model.Asked(2), Does.Contain("ERR draw: 'Print' not found on the screen"));
        Assert.That(desk.State.Drawings, Has.Count.EqualTo(2), desk.Told());

        using var stubborn = Desk(answers[0]);
        stubborn.App.Set(Button("Save", 100, 100));
        await stubborn.Do("where do I save this?");
        Assert.That(stubborn.Model.Requests, Is.EqualTo(3), stubborn.Told());
        Assert.That(stubborn.State.Drawings, Is.Empty);
    }

    /// <summary>A mark gives way to the next one, but not to another one of the same reply.</summary>
    [Test, CancelAfter(30_000)]
    public async Task TheStepsOfOneReplyDrawTogether()
    {
        using var desk = Desk("""{"say":"These two.","actions":[{"op":"annotate","kind":"box","x":100,"y":100,"ax_id":1},{"op":"annotate","kind":"box","x":100,"y":200,"ax_id":2}],"more_steps":false}""");
        desk.App.Set(Button("Save", 100, 100), Button("Close", 100, 200));
        await desk.Do("draw boxes around the two buttons at the bottom");
        Assert.That(desk.State.Drawings.Select(Around), Is.EqualTo(new[] { new RectD(92, 95, 96, 34), new RectD(92, 195, 96, 34) }), desk.Told());
        Assert.That(desk.State.Drawings.Select(d => d.IsOnTarget), Is.All.True);
    }
}
