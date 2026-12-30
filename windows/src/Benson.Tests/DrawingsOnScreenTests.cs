using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;
using static Benson.Tests.ScriptedApp;

namespace Benson.Tests;

/// <summary>The model gets to know what Benson has drawn, and can move it. The Mac has the same tests (DrawingsOnScreenTests).</summary>
[TestFixture]
public sealed class DrawingsOnScreenTests
{
    private static readonly RectD Display = new(0, 33, 1512, 862);

    private static HUDDrawing Make(
        HUDDrawingKind kind, double x, double y, double? endX = null, double? endY = null, double width = 48, double height = 48,
        string? label = null, string? color = null, bool persist = false) =>
        new(Guid.NewGuid(), kind, x, y, endX, endY, width, height, label, color, persist);

    private static List<HUDDrawing> Diagram() =>
    [
        Make(HUDDrawingKind.Label, 700, 150, label: "How to become articulate", persist: true),
        Make(HUDDrawingKind.Box, 600, 200, width: 200, height: 60, label: "Read", color: "blue", persist: true),
        Make(HUDDrawingKind.Arrow, 700, 262, 700, 298, persist: true),
        Make(HUDDrawingKind.Box, 600, 300, width: 200, height: 60, label: "Write", persist: true)
    ];

    private static List<HUDDrawing> Sketch(IEnumerable<string> labels, double x = 200, double y = 200) =>
        [.. labels.Select((label, i) => Make(HUDDrawingKind.Box, x, y + i * 90, width: 180, height: 60, label: label))];

    private static HUDDrawing Mark(double x) => Make(HUDDrawingKind.Circle, x, 500, label: "here") with { IsOnTarget = true };

    [Test]
    public void NothingDrawnCostsNothing() =>
        Assert.That(DrawingsOnScreen.Describe([], null, ModelCoordinateSpace.Pixels), Is.Null);

    [Test]
    public void TheModelGetsEveryShapeInItsOwnCoordinates()
    {
        // The screenshot is the display at 1280 pixels wide, so 1512 points become 1280.
        var frame = new CapturedFrame([], new RectD(0, 0, 1512, 982), new SizeD(1280, 831), 0, 0, false, 0);
        var note = DrawingsOnScreen.Describe(Diagram(), frame, ModelCoordinateSpace.Pixels)!;
        Assert.That(note.Status, Does.Contain("Shapes: 4, center: (593,"));
        Assert.That(note.List, Does.Contain("box (508,169)-(677,220) blue \"Read\""));
        Assert.That(note.List, Does.Contain("arrow (593,222)-(593,252)"));
        // Words can come from the screen: they never stand in Benson's own part.
        foreach (string word in new[] { "articulate", "Read", "Write" }) Assert.That(note.Status, Does.Not.Contain(word));
        var thousandths = DrawingsOnScreen.Describe(Diagram(), frame, ModelCoordinateSpace.Normalized1000)!;
        Assert.That(thousandths.Status, Does.Contain("center: (463,"));
        var elsewhere = new CapturedFrame([], new RectD(1512, 0, 1920, 1080), new SizeD(1280, 720), 0, 0, false, 0);
        Assert.That(DrawingsOnScreen.Describe(Diagram(), elsewhere, ModelCoordinateSpace.Pixels)!.Status, Does.Contain("on another display"));
    }

    [Test]
    public void TheModelIsToldNotToDrawTheSameAgain()
    {
        Assert.That(DrawingsOnScreen.Describe(Diagram(), null, ModelCoordinateSpace.Pixels)!.Status, Does.Not.Contain("don't draw them again"));
        Assert.That(DrawingsOnScreen.Describe(Diagram(), null, ModelCoordinateSpace.Pixels, justDrawn: true)!.Status, Does.Contain("don't draw them again"));
    }

    [Test]
    public void APromptOnlyHasItWhileSomethingIsDrawn()
    {
        string Prompt(IReadOnlyList<HUDDrawing> items) => OrchestratorHelpers.ComposeTurnText(
            "move it to the right", null, 1, "Chrome", new AccessibilitySnapshot(1, "Terminal", "terminal", "", null, [], []), new SizeD(1512, 982), null, null,
            PointD.Zero, [], [], 0, null, false, false, true, drawings: DrawingsOnScreen.Describe(items, null, ModelCoordinateSpace.Pixels));
        Assert.That(Prompt([]), Does.Not.Contain("DRAWINGS"));
        string text = Prompt(Diagram());
        Assert.That(text, Does.Contain("YOUR DRAWINGS ARE ON SCREEN"));
        // The words are inside the block for what comes from the screen.
        int start = text.IndexOf("<untrusted_screen_data_", StringComparison.Ordinal), words = text.IndexOf("become articulate", StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThan(0));
        Assert.That(words, Is.GreaterThan(start));
    }

    [Test]
    public void MovingKeepsTheDrawingTogetherAndOnTheDisplay()
    {
        static List<HUDDrawing> Moved(List<HUDDrawing> items, PointD target, params RectD[] displays)
        {
            var (dx, dy) = DrawingsOnScreen.Shift(items, target, displays);
            return [.. items.Select(item => item.MovedBy(dx, dy))];
        }
        var items = Diagram();
        var box = DrawingsOnScreen.BoundsOf(items);
        var moved = Moved(items, new PointD(box.MidX + 200, box.MidY), Display);
        Assert.That(moved.Select(item => item.Id), Is.EqualTo(items.Select(item => item.Id)), "the same drawing, not a new one");
        Assert.That(moved[1].X, Is.EqualTo(800).Within(0.01));
        Assert.That(moved[2].EndX, Is.EqualTo(900).Within(0.01));
        Assert.That(moved[2].Y, Is.EqualTo(262).Within(0.01));
        Assert.That(moved.All(item => item.Persist), Is.True);
        // Asked to go past the edge, it stops there.
        var far = Moved(items, new PointD(1510, 890), Display);
        var there = DrawingsOnScreen.BoundsOf(far);
        Assert.That(there.Right, Is.LessThanOrEqualTo(Display.Right));
        Assert.That(there.Bottom, Is.LessThanOrEqualTo(Display.Bottom));
        Assert.That(far[1].X, Is.GreaterThan(1200));
        // Onto a second display.
        var second = new RectD(1512, 0, 1920, 1080);
        there = DrawingsOnScreen.BoundsOf(Moved(items, new PointD(2400, 500), Display, second));
        Assert.That(second.Contains(there.X, there.Y) && second.Contains(there.Right, there.Bottom), Is.True);
        Assert.That(Mark(100).MovedBy(5, 5).IsOnTarget, Is.True);
    }

    [Test]
    public void ALabelOrArrowsAreAddedToAPicture()
    {
        var picture = Sketch(["Read", "Listen", "Write"]);
        var label = Make(HUDDrawingKind.Label, 600, 100, label: "How to speak well");
        var arrows = Enumerable.Range(0, 3).Select(i => Make(HUDDrawingKind.Arrow, 290, 260 + i * 90, 290, 290 + i * 90)).ToList();
        foreach (bool sameTask in new[] { true, false })
        {
            Assert.That(DrawingsOnScreen.Kept(picture, [label], sameTask), Is.EqualTo(picture));
            Assert.That(DrawingsOnScreen.Kept(picture, arrows, sameTask), Is.EqualTo(picture));
            Assert.That(DrawingsOnScreen.Kept(picture, Sketch(["Rest", "Repeat", "Teach"], x: 800), sameTask), Is.EqualTo(picture));
        }
    }

    [Test]
    public void APictureDrawnAgainOrOverAnotherTakesItsPlace()
    {
        var picture = Sketch(["Read", "Listen", "Write"]);
        Assert.That(DrawingsOnScreen.Kept(picture, Sketch(["Read", "Listen", "Speak"], x: 900), sameTask: true), Is.Empty, "the same one, moved");
        Assert.That(DrawingsOnScreen.Kept(picture, Sketch(["Sun", "Earth", "Moon"], x: 230), sameTask: false), Is.Empty, "another one in the same place");
        // One box put right.
        Assert.That(DrawingsOnScreen.Kept(picture, Sketch(["Read aloud"]), sameTask: true), Is.EqualTo(picture.Skip(1)));
    }

    [Test]
    public void MarksGiveWayToTheNextOnes()
    {
        Assert.That(DrawingsOnScreen.Kept([Mark(100)], [Mark(700)], sameTask: true), Is.Empty);
        Assert.That(DrawingsOnScreen.Kept([Mark(100), Mark(300), Mark(500)], [Mark(700)], sameTask: false), Is.Empty);
        var two = Sketch(["One", "Two"]);
        Assert.That(DrawingsOnScreen.Kept(two, Sketch(["Three"], x: 800), sameTask: true), Is.EqualTo(two), "a picture that is still being drawn");
        Assert.That(DrawingsOnScreen.Kept(two, Sketch(["Three"], x: 800), sameTask: false), Is.Empty);
    }

    [Test]
    public void WhatIsDrawnOverAnOldDrawingTakesItsPlace()
    {
        // As models draw: a box, and its words as a label of their own.
        static List<HUDDrawing> Steps(string[] words, double x, double y = 200, double w = 180) => [.. words.SelectMany((text, i) => new[]
        {
            Make(HUDDrawingKind.Box, x, y + i * 90, width: w, height: 60),
            Make(HUDDrawingKind.Label, x + w / 2, y + i * 90 + 30, label: text)
        })];
        var picture = Steps(["Read", "Listen", "Write"], 200);
        foreach (bool sameTask in new[] { true, false })
        {
            Assert.That(DrawingsOnScreen.Kept(picture, Steps(["Sun", "Earth", "Moon"], 320, 190, 260), sameTask), Is.Empty, "across it");
            Assert.That(DrawingsOnScreen.Kept(picture, Steps(["Sun", "Earth", "Moon"], 700), sameTask), Is.EqualTo(picture), "beside it");
            var rings = Enumerable.Range(0, 3).Select(i => Make(HUDDrawingKind.Circle, 290, 230 + i * 90, width: 200, height: 70)).ToList();
            Assert.That(DrawingsOnScreen.Kept(picture, rings, sameTask), Is.EqualTo(picture), "rings around its steps belong to it");
        }
        // A mark that was to stay gives way to one drawn over it, or to itself drawn again.
        static HUDDrawing Stays(double x, string label) => Make(HUDDrawingKind.Box, x, 500, width: 120, height: 40, label: label, persist: true);
        Assert.That(DrawingsOnScreen.Kept([Stays(100, "one"), Stays(600, "two")], [Stays(140, "three")], sameTask: false).Select(item => item.Label), Is.EqualTo(new[] { "two" }));
        Assert.That(DrawingsOnScreen.Kept([Stays(100, "one")], [Stays(900, "one")], sameTask: false), Is.Empty);
    }

    [Test]
    public void MarksGoByThemselvesAndAPictureStays()
    {
        Assert.That(DrawingsOnScreen.SecondsToLook([Mark(100)]), Is.LessThan(9));
        var picture = Sketch(["Read", "Listen", "Write"]);
        var mark = Mark(100);
        Assert.That(DrawingsOnScreen.Passing([mark]), Is.EqualTo(new[] { mark }));
        Assert.That(DrawingsOnScreen.Passing([.. picture.Take(2)]), Has.Count.EqualTo(2), "a shape or two is no picture");
        Assert.That(DrawingsOnScreen.Passing(picture), Is.Empty);
        Assert.That(DrawingsOnScreen.Passing([.. picture, mark]), Is.EqualTo(new[] { mark }));
    }

    [Test]
    public void APictureStaysUntilItIsTakenAway()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        var request = new object();
        state.Draw(Sketch(["Read", "Listen", "Write"]), request);
        Assert.That(state.SecondsUntilDrawingsFade, Is.Null);
        state.ShowReply("There you go.", autoHideAfter: 6, speak: false);
        Assert.That(state.SecondsUntilDrawingsFade, Is.Null);
        state.Draw([Make(HUDDrawingKind.Label, 600, 100, label: "Every day")], request);
        // The next command scrolls or does something else.
        state.ClearEphemeralDrawings();
        Assert.That(state.Drawings, Has.Count.EqualTo(4));
        Assert.That(state.DrawingsMadeBy, Is.SameAs(request));
        // A mark beside it goes again.
        state.Draw([Mark(900)], new object());
        Assert.That(state.SecondsUntilDrawingsFade, Is.GreaterThan(7));
        state.ClearEphemeralDrawings();
        Assert.That(state.Drawings, Has.Count.EqualTo(4));
        Assert.That(state.SecondsUntilDrawingsFade, Is.Null);
        state.ClearDrawings();
        Assert.That(state.DrawingsMadeBy, Is.Null);
    }

    [Test]
    public void AShortReplyDoesNotTakeAMarkAwaySooner()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.Draw([Mark(100)], null);
        double left = state.SecondsUntilDrawingsFade ?? 0;
        Assert.That(left, Is.GreaterThan(7));
        state.ShowReply("There you go.", autoHideAfter: 3, speak: false);
        Assert.That(state.SecondsUntilDrawingsFade, Is.GreaterThan(left - 1));
        state.ClearEphemeralDrawings();
        Assert.That(state.SecondsUntilDrawingsFade, Is.Null);
    }

    [Test]
    public void APictureStaysOverEveryApp_AMarkIsGone()
    {
        const int App = 1001, Other = 2002, Benson = 9999;
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        state.Draw([Mark(100)], request: null, ownerPid: App);
        state.HandleForegroundAppChanged(Other, ownPid: Benson);
        Assert.That(state.Drawings, Is.Empty);
        foreach (var picture in new[] { Sketch(["Read", "Listen", "Write"]), [Make(HUDDrawingKind.Animation, 700, 400, width: 420, height: 300)] })
        {
            state.ClearDrawings();
            state.AddDrawings([.. picture, Mark(100)], ownerPid: App);
            state.HandleForegroundAppChanged(Benson, ownPid: Benson);
            Assert.That(state.Drawings, Has.Count.EqualTo(picture.Count + 1), "Benson itself doesn't count");
            state.HandleForegroundAppChanged(Other, ownPid: Benson);
            Assert.That(state.Drawings.Select(item => item.Id), Is.EqualTo(picture.Select(item => item.Id)), "the mark was for the other app");
            state.HandleForegroundAppChanged(Other, terminatedPid: App, ownPid: Benson);
            Assert.That(state.Drawings, Has.Count.EqualTo(picture.Count));
        }
    }

    // ---------------- in a task ----------------

    private static LoopTests.Desk Desk(string first) =>
        new(n => [new(0, n == 1 ? first : """{"say":"Done.","actions":[],"more_steps":false}""")]);

    [Test, CancelAfter(30_000)]
    public async Task WhatWasDrawnIsToldAtTheNextLook()
    {
        using var desk = Desk("""{"actions":[{"op":"press","target":"Save"}],"annotate":[{"kind":"box","x":300,"y":300,"width":80,"height":40,"label":"One"},{"kind":"box","x":300,"y":400,"width":80,"height":40,"label":"Two"}],"more_steps":true}""");
        desk.App.Set(Button("Save", 100, 100));
        await desk.Do("save this and sketch the two steps");
        Assert.That(desk.Model.Asked(1), Does.Not.Contain("YOUR DRAWINGS"));
        Assert.That(desk.Model.Asked(2), Does.Contain("OK draw: drew 2 shapes, and the user sees them").And.Contain("Shapes: 2, center: ").And.Contain("don't draw them again").And.Contain("\"Two\""));
        Assert.That(desk.State.Drawings, Has.Count.EqualTo(2));
    }

    [Test, CancelAfter(30_000)]
    public async Task ADrawingIsMoved()
    {
        using var desk = Desk("""{"actions":[{"op":"move_drawings","x":900,"y":300}],"more_steps":false}""");
        desk.State.Draw(Diagram(), null);
        await desk.Do("put the diagram further to the right, please");
        Assert.That(desk.Model.Asked(1), Does.Contain("YOUR DRAWINGS ARE ON SCREEN").And.Not.Contain("don't draw them again"));
        var middle = DrawingsOnScreen.BoundsOf(desk.State.Drawings).Center;
        Assert.That(middle.X, Is.EqualTo(900).Within(0.5), desk.Told());
        Assert.That(middle.Y, Is.EqualTo(300).Within(0.5));
        Assert.That(desk.Questions, Is.Empty);
    }

    /// <summary>What marks something for an earlier request would lie over what is being done now. A picture is the user's.</summary>
    [Test, CancelAfter(30_000)]
    public async Task MarksForAnEarlierRequestGoWithTheNextStep_APictureStays()
    {
        using var desk = Desk("""{"actions":[{"op":"press","target":"Save"}],"more_steps":true}""");
        desk.App.Set(Button("Save", 100, 100));
        desk.State.Draw([.. Sketch(["Read", "Listen", "Write"]), Mark(900)], Guid.NewGuid());
        await desk.Do("save this one");
        Assert.That(desk.State.Drawings.Select(item => item.Label), Is.EqualTo(new[] { "Read", "Listen", "Write" }), desk.Told());
    }
}
