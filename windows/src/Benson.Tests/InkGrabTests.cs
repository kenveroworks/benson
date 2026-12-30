using Benson.Core.Brain;
using Benson.Core.Ink;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>The user can drag what Benson has drawn. The same as on the Mac (InkGrabTests.swift).</summary>
[TestFixture]
public sealed class InkGrabTests
{
    private static readonly SizeD Screen = new(1512, 982);

    private static SizeD Size(string text, double size)
    {
        var lines = text.Split('\n');
        return new SizeD(lines.Max(line => line.Length) * size * 0.5, lines.Length * size * 1.3);
    }

    private static InkPage Page(IReadOnlyList<HUDDrawing> items, Func<RectD, double?>? luminance = null, RectD? bar = null, double? aside = null) =>
        InkPage.Compose(items, Screen, null, Size, luminance ?? (_ => 0.1), bar, aside);

    private static HUDDrawing Make(HUDDrawingKind kind, double x, double y, double width = 48, double height = 48, string? label = null, double? endX = null, double? endY = null) =>
        new(Guid.NewGuid(), kind, x, y, endX, endY, width, height, label);

    /// <summary>The point of its line that is furthest to the left. A line drawn by hand is never exactly where it was asked for.</summary>
    private static PointD LeftOf(Guid id, InkPage page) =>
        page.Parts.Where(p => p.Item == id).Select(p => p.Shape).OfType<InkStroke>().SelectMany(s => s.Line.Points).MinBy(p => p.X);

    private static List<HUDDrawing> Diagram() =>
    [
        Make(HUDDrawingKind.Label, 700, 250, label: "How to speak well"),
        Make(HUDDrawingKind.Box, 600, 300, 200, 60, "Read"),
        Make(HUDDrawingKind.Arrow, 700, 362, endX: 700, endY: 398),
        Make(HUDDrawingKind.Box, 600, 400, 200, 60, "Write")
    ];

    [Test]
    public void OnlyInkCanBeTaken()
    {
        var ring = Make(HUDDrawingKind.Box, 400, 400, 300, 200) with { IsOnTarget = true };
        var wash = Make(HUDDrawingKind.Highlight, 900, 400, 200, 26) with { IsOnTarget = true };
        var words = Make(HUDDrawingKind.Label, 700, 700, label: "Look here");
        var page = Page([ring, wash, words]);
        Guid? At(double x, double y) => InkGrab.ItemAt(new PointD(x, y), page, Size);
        var side = LeftOf(ring.Id, page);
        Assert.That(At(side.X, side.Y), Is.EqualTo(ring.Id));
        Assert.That(At(side.X - 3, side.Y), Is.EqualTo(ring.Id));
        // The button that it is around can still be pressed, and highlighted words can be selected.
        Assert.That(At(550, 500), Is.Null);
        Assert.That(At(1000, 413), Is.Null);
        Assert.That(At(100, 100), Is.Null);
        Assert.That(At(700, 700) ?? At(700, 680), Is.EqualTo(words.Id));
    }

    [Test]
    public void AMarkedButtonStillTakesAPressUpToItsEdge()
    {
        // As Benson lays them around a button of 80 by 24, and under some words, which the end of the line touches.
        var button = new RectD(700, 500, 80, 24);
        var words = new RectD(200, 300, 120, 18);
        for (int i = 0; i < 40; i++)
        {
            bool isNamed = i % 2 == 0;
            var ring = Make(HUDDrawingKind.Box, button.X - 8, button.Y - 5, button.Width + 16, button.Height + 10) with { IsOnTarget = isNamed };
            var line = Make(HUDDrawingKind.Underline, words.X, words.Y, words.Width, words.Height, endX: words.Right, endY: words.Bottom) with { IsOnTarget = isNamed };
            var page = Page([ring, line]);
            Guid? At(double x, double y) => InkGrab.ItemAt(new PointD(x, y), page, Size);
            for (double x = button.X + 2; x <= button.Right - 2; x += 4)
                Assert.That(At(x, button.Y + 2) ?? At(x, button.MidY) ?? At(x, button.Bottom - 2), Is.Null, $"{x}");
            for (double x = words.X + 2; x <= words.Right - 2; x += 4)
                Assert.That(At(x, words.MidY) ?? At(x, words.Bottom - 5), Is.Null, $"{x}");
            var side = LeftOf(ring.Id, page);
            Assert.That(At(side.X, side.Y), Is.EqualTo(ring.Id));
            Assert.That(At(side.X - 7, side.Y), Is.Null);
        }
        // A picture of its own is easier to take hold of.
        var picture = Diagram();
        var drawn = Page(picture);
        var edge = LeftOf(picture[1].Id, drawn);
        Assert.That(InkGrab.ItemAt(new PointD(edge.X - 7, edge.Y), drawn, Size), Is.EqualTo(picture[1].Id));
    }

    [Test]
    public void TheAreasCoverAllInkThatCanBeTakenAndLittleElse()
    {
        List<HUDDrawing> items = [.. Diagram(), Make(HUDDrawingKind.Circle, 1100, 600, 200, 160) with { IsOnTarget = true }, Make(HUDDrawingKind.Highlight, 200, 700, 200, 26) with { IsOnTarget = true }];
        var page = Page(items);
        var areas = InkGrab.Areas(page, Size);
        int inside = 0, extra = 0;
        for (double x = 0; x < Screen.Width; x += 7)
            for (double y = 0; y < Screen.Height; y += 7)
            {
                var p = new PointD(x, y);
                bool isCovered = areas.Any(r => r.InsetBy(-3, -3).Contains(p));
                if (InkGrab.ItemAt(p, page, Size) is not null)
                {
                    inside++;
                    Assert.That(isCovered, Is.True, $"{p}");
                }
                else if (isCovered) extra++;
            }
        Assert.That(inside, Is.GreaterThan(200));
        Assert.That(extra, Is.LessThan(inside));
        Assert.That(areas, Has.Count.LessThan(4000));
    }

    [Test]
    public void APictureStaysTogetherAndAMarkGoesByItself()
    {
        Guid one = Guid.NewGuid(), other = Guid.NewGuid();
        List<HUDDrawing> first = [.. Diagram().Select(item => item with { Sheet = one })], second = [.. Diagram().Select(item => item with { Sheet = other })];
        var mark = Make(HUDDrawingKind.Circle, 200, 200) with { IsOnTarget = true, Sheet = one };
        List<HUDDrawing> all = [.. first, .. second, mark];
        Assert.That(InkGrab.Group(first[1].Id, all), Is.EquivalentTo(first.Select(item => item.Id)));
        Assert.That(InkGrab.Group(second[0].Id, all), Is.EquivalentTo(second.Select(item => item.Id)));
        Assert.That(InkGrab.Group(mark.Id, all), Is.EquivalentTo(new[] { mark.Id }));
    }

    [Test]
    public void DraggedInkKeepsItsLook()
    {
        var items = Diagram();
        List<HUDDrawing> dragged = [.. items.Select(item => item.DraggedBy(-580, 160))];
        InkPage before = Page(items), after = Page(dragged);
        Assert.That(after.Parts.Select(part => part.Id), Is.EqualTo(before.Parts.Select(part => part.Id)));
        foreach (var (a, b) in before.Areas.Zip(after.Areas))
        {
            Assert.That(b.X - a.X, Is.EqualTo(-580).Within(0.01));
            Assert.That(b.Y - a.Y, Is.EqualTo(160).Within(0.01));
            Assert.That(b.Width, Is.EqualTo(a.Width).Within(0.01));
        }
        // Black or white is chosen for the place where it lies now.
        Assert.That(Page(dragged, r => r.MidX < 400 ? 0.9 : 0.1).Parts.All(part => !part.OnDark), Is.True);
        Assert.That(items[1].DraggedBy(-580, 160).DraggedBy(-580, 160).Dragged, Is.EqualTo(new PointD(-1160, 320)));
    }

    [Test]
    public void ItStaysOnTheScreen()
    {
        var box = new RectD(100, 100, 400, 300);
        Assert.That(InkGrab.Kept(new PointD(50, -20), box, Screen), Is.EqualTo(new PointD(50, -20)));
        Assert.That(InkGrab.Kept(new PointD(-500, 5000), box, Screen), Is.EqualTo(new PointD(-94, 576)));
        // What hangs over the edge already is not pushed back by a touch.
        Assert.That(InkGrab.Kept(PointD.Zero, box with { X = -100 }, Screen), Is.EqualTo(PointD.Zero));
    }

    [Test]
    public void EverythingElseKnowsWhereItIsNow()
    {
        var items = Diagram();
        List<HUDDrawing> dragged = [.. items.Select(item => item.DraggedBy(300, 200))];
        Assert.That(DrawingsOnScreen.BoundsOf(dragged).X, Is.EqualTo(DrawingsOnScreen.BoundsOf(items).X + 300).Within(0.01));
        Assert.That(dragged[1].Placed.X, Is.EqualTo(900));
        Assert.That(dragged[2].Placed.EndY, Is.EqualTo(598));
        Assert.That(dragged[1].MovedBy(1, 1).X, Is.EqualTo(901));
        Assert.That(dragged[1].Placed.Dragged, Is.EqualTo(PointD.Zero));
        // Something drawn where it was before leaves it alone; drawn over it now, it takes its place.
        static List<HUDDrawing> Three(double x, double y) => [.. new[] { "One", "Two", "Six" }.Select((word, i) => Make(HUDDrawingKind.Box, x, y + i * 80, 200, 60, word))];
        Assert.That(DrawingsOnScreen.Kept(dragged, Three(560, 290), sameTask: false), Has.Count.EqualTo(4));
        Assert.That(DrawingsOnScreen.Kept(dragged, Three(860, 490), sameTask: false), Is.Empty);
    }

    [Test]
    public void WhatIsAddedToAPictureBelongsToIt()
    {
        var sheet = Guid.NewGuid();
        List<HUDDrawing> old = [.. Diagram().Select(item => item with { Sheet = sheet })];
        HUDDrawing near = Make(HUDDrawingKind.Label, 760, 500, label: "every day"), far = Make(HUDDrawingKind.Label, 1400, 900, label: "far away");
        Assert.That(DrawingsOnScreen.SheetFor([near], old, sameTask: false), Is.EqualTo(sheet));
        Assert.That(DrawingsOnScreen.SheetFor([far], old, sameTask: false), Is.Null);
        Assert.That(DrawingsOnScreen.SheetFor([far], old, sameTask: true), Is.EqualTo(sheet));
        Assert.That(DrawingsOnScreen.SheetFor(Diagram(), [], sameTask: true), Is.Null);
    }

    [Test]
    public void DraggedInkDoesNotSlideAndKeepsItsDistanceToTheBar()
    {
        var store = new InkPageStore();
        List<HUDDrawing> items = [.. Diagram().Select(item => item.MovedBy(0, -180))];
        var bar = new RectD(500, 30, 420, 60);
        bool Update(IReadOnlyList<HUDDrawing> now, RectD? over) => store.Update(now, Screen, Size, _ => 0.1, over);
        Assert.That(Update(items, bar), Is.True);
        double top = store.Page.Areas.Min(r => r.Top);
        Assert.That(store.Page.Aside, Is.Not.Zero, "it stood under the bar");
        // The bar is gone by the time it is let go: it still lies exactly where the hand put it.
        List<HUDDrawing> dragged = [.. items.Select(item => item.DraggedBy(60, 40))];
        Assert.That(Update(dragged, null), Is.True);
        Assert.That(store.CameFrom, Is.EqualTo(PointD.Zero));
        Assert.That(store.Page.Seconds, Is.Zero);
        Assert.That(store.Page.Areas.Min(r => r.Top), Is.EqualTo(top + 40).Within(0.01));
        // Moved by Benson after that, it slides from where it lay.
        Assert.That(Update([.. dragged.Select(item => item.MovedBy(0, 50))], null), Is.True);
        Assert.That(store.CameFrom, Is.EqualTo(new PointD(0, -50)));
    }

    // ---- the user's hand ----

    private sealed class Desk : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"benson-grab-{Guid.NewGuid():N}.json");
        public AppState State { get; }
        public InkHand Hand { get; }
        public bool IsActing { get; set; }
        public PointD Offset { get; private set; }
        /// <summary>Two displays side by side. The second one has twice the pixels.</summary>
        public static readonly RectD First = new(0, 0, 1512, 982), Second = new(1512, 0, 3024, 1964);

        public Desk()
        {
            State = new AppState(new InMemorySecretStore(), settingsPath: _path, eventsLogPath: _path + ".log");
            Hand = new InkHand(State, SheetAt, Size, () => IsActing);
        }

        public InkSheet? SheetAt(PointD p)
        {
            RectD screen = First.Contains(p) ? First : Second;
            double scale = screen == First ? 1 : 2;
            if (!screen.Contains(p)) return null;
            List<HUDDrawing> here = [.. State.Drawings.Where(item => screen.Contains(item.X, item.Y)).Select(item => item with
            {
                X = (item.X - screen.X) / scale, Y = (item.Y - screen.Y) / scale, EndX = (item.EndX - screen.X) / scale, EndY = (item.EndY - screen.Y) / scale,
                Width = item.Width / scale, Height = item.Height / scale, Dragged = new PointD(item.Dragged.X / scale, item.Dragged.Y / scale)
            })];
            return new InkSheet(Page(here), screen, scale, (_, d) => Offset = d);
        }

        public RectD Ink(RectD screen) => InkGrab.BoundsOf(State.Drawings.Select(item => item.Id).ToHashSet(), SheetAt(screen.Center)!.Page, Size);

        public void Dispose()
        {
            State.ClearDrawings();
            foreach (string file in new[] { _path, _path + ".log" }) if (File.Exists(file)) File.Delete(file);
        }
    }

    [Test]
    public void TheHandTakesThePictureAndPutsItDown()
    {
        using var desk = new Desk();
        desk.State.Draw(Diagram(), null);
        var before = desk.Ink(Desk.First);
        // On the words of the title.
        var at = new PointD(700, before.Top + 12);
        Assert.That(desk.Hand.IsOver(at), Is.True);
        desk.Hand.Press(at);
        desk.Hand.Drag(new PointD(at.X + 2, at.Y + 1));
        Assert.That(desk.State.IsDraggingDrawings, Is.False, "a hand is never quite still");
        desk.Hand.Drag(new PointD(at.X + 80, at.Y + 40));
        Assert.That(desk.State.IsDraggingDrawings, Is.True);
        Assert.That(desk.Offset, Is.EqualTo(new PointD(80, 40)));
        Assert.That(desk.Hand.HasChosen, Is.True, "a drag shows the X too");
        Assert.That(desk.Hand.Release(new PointD(at.X + 100, at.Y + 50)), Is.True);
        Assert.That(desk.State.IsDraggingDrawings, Is.False);
        var after = desk.Ink(Desk.First);
        Assert.That((after.X - before.X, after.Y - before.Y), Is.EqualTo((100.0, 50.0)).Within(0.01));
        // Again from there, and further than the screen goes.
        at = new PointD(at.X + 100, at.Y + 50);
        desk.Hand.Press(at);
        Assert.That(desk.Hand.Release(new PointD(at.X, at.Y + 3000)), Is.True);
        Assert.That(desk.Ink(Desk.First).Bottom, Is.EqualTo(Desk.First.Height - 6).Within(0.01));
    }

    [Test]
    public void AClickIsNoDrag()
    {
        using var desk = new Desk();
        desk.State.Draw(Diagram(), null);
        var at = new PointD(700, desk.Ink(Desk.First).Top + 12);
        desk.Hand.Press(at);
        Assert.That(desk.Hand.Release(new PointD(at.X + 1, at.Y)), Is.True, "the app below hears nothing of it");
        Assert.That(desk.State.Drawings.All(item => item.Dragged == PointD.Zero), Is.True);
        desk.Hand.Press(new PointD(20, 20));
        Assert.That(desk.Hand.IsHolding, Is.False);
        Assert.That(desk.Hand.Release(new PointD(200, 200)), Is.False);
    }

    private static InkChoice? Chosen(Desk desk, RectD screen) =>
        desk.SheetAt(screen.Center) is { } sheet ? InkGrab.Choice(desk.Hand.ChosenOn(screen), sheet.Page, sheet.Size, Size) : null;

    private static void Click(Desk desk, PointD p)
    {
        desk.Hand.Press(p);
        desk.Hand.Release(p);
    }

    [Test]
    public void AClickChoosesAPictureAndItsXTakesItAway()
    {
        using var desk = new Desk();
        desk.State.Draw(Diagram(), null);
        desk.State.Draw([Make(HUDDrawingKind.Label, 1300, 900, label: "far away")], null);
        int changes = 0;
        desk.Hand.ChosenChanged += () => changes++;
        var before = desk.State.Drawings;
        var picture = before.Where(item => item.Label != "far away").Select(item => item.Id).ToHashSet();
        var ink = InkGrab.BoundsOf(picture, desk.SheetAt(Desk.First.Center)!.Page, Size);
        var at = new PointD(700, ink.Top + 12);
        Assert.That(Chosen(desk, Desk.First), Is.Null);
        Click(desk, at);
        Assert.That(desk.State.Drawings, Is.EqualTo(before), "a click takes nothing away");
        Assert.That(desk.Hand.ChosenOn(Desk.First), Is.EquivalentTo(picture));
        Assert.That(desk.Hand.ChosenOn(Desk.Second), Is.Empty);
        var choice = Chosen(desk, Desk.First)!;
        Assert.That(choice.Box, Is.EqualTo(ink));
        Assert.That(choice.Cross, Is.EqualTo(new PointD(ink.Right + InkGrab.Margin, ink.Top - InkGrab.Margin)));
        Click(desk, at);
        Assert.That(changes, Is.EqualTo(1), "it is chosen already");

        // The X lies beside the ink and takes a press all the same. Let go somewhere else, it does nothing.
        Assert.That(desk.Hand.IsOver(choice.Cross) && desk.Hand.IsOnCross(choice.Cross), Is.True);
        desk.Hand.Press(choice.Cross);
        Assert.That(desk.Hand.IsHolding, Is.False);
        Assert.That(desk.Hand.Release(new PointD(20, 20)), Is.True);
        Assert.That(desk.State.Drawings, Is.EqualTo(before));
        // A press beside it ends the choice, and is for the app.
        desk.Hand.Press(new PointD(20, 20));
        Assert.That(desk.Hand.Release(new PointD(20, 20)), Is.False);
        Assert.That(desk.Hand.HasChosen, Is.False);
        Assert.That(desk.Hand.IsOver(choice.Cross), Is.False);

        Click(desk, at);
        desk.Hand.Press(choice.Cross);
        Assert.That(desk.Hand.Release(choice.Cross), Is.True);
        Assert.That(desk.State.Drawings.Select(item => item.Label), Is.EqualTo(new[] { "far away" }));
        Assert.That(desk.Hand.HasChosen, Is.False);
    }

    [Test]
    public void TheXComesAlongWithADragAndGoesWhenBensonWorks()
    {
        using var desk = new Desk();
        desk.State.Draw(Diagram(), null);
        var at = new PointD(700, desk.Ink(Desk.First).Top + 12);
        Click(desk, at);
        var before = Chosen(desk, Desk.First)!.Cross;
        desk.Hand.Press(at);
        desk.Hand.Release(new PointD(at.X + 100, at.Y + 50));
        var after = Chosen(desk, Desk.First)!.Cross;
        Assert.That((after.X - before.X, after.Y - before.Y), Is.EqualTo((100.0, 50.0)).Within(0.01));
        // Onto the other display.
        at = new PointD(at.X + 100, at.Y + 50);
        desk.Hand.Press(at);
        desk.Hand.Release(new PointD(2600, at.Y));
        Assert.That(Chosen(desk, Desk.First), Is.Null);
        Assert.That(Chosen(desk, Desk.Second), Is.Not.Null);

        // Its press and the start of the work cross: nothing is taken away, and the app hears nothing of the click.
        var sheet = desk.SheetAt(Desk.Second.Center)!;
        var local = Chosen(desk, Desk.Second)!.Cross;
        var cross = new PointD(sheet.Screen.X + local.X * sheet.Scale, sheet.Screen.Y + local.Y * sheet.Scale);
        Assert.That(desk.Hand.IsOnCross(cross), Is.True);
        desk.Hand.Press(cross);
        desk.State.Phase = JarvisPhase.Acting;
        Assert.That(desk.Hand.Release(cross), Is.True);
        Assert.That(desk.State.Drawings, Has.Count.EqualTo(4));
        desk.Hand.Press(cross);
        Assert.That(desk.Hand.Release(cross), Is.False);
        Assert.That(desk.Hand.HasChosen, Is.False);
    }

    [Test]
    public void TheXIsAlwaysOnTheScreen()
    {
        foreach (var (x, y) in new[] { (60.0, 40.0), (1450.0, 40.0), (1450.0, 940.0), (60.0, 940.0) })
        {
            var item = Make(HUDDrawingKind.Circle, x, y, 90, 60);
            var cross = InkGrab.Choice(new HashSet<Guid> { item.Id }, Page([item]), Screen, Size)!.Cross;
            Assert.That(new RectD(0, 0, Screen.Width, Screen.Height).InsetBy(InkGrab.CrossRadius, InkGrab.CrossRadius).Contains(cross), Is.True, $"{x}, {y}");
        }
        Assert.That(InkGrab.Choice(new HashSet<Guid> { Guid.NewGuid() }, Page(Diagram()), Screen, Size), Is.Null, "it is gone");
    }

    [Test]
    public void BensonsOwnClicksNeverTakeADrawing()
    {
        using var desk = new Desk();
        desk.State.Draw(Diagram(), null);
        var at = new PointD(700, desk.Ink(Desk.First).Top + 12);
        foreach (var phase in new[] { JarvisPhase.Thinking, JarvisPhase.Acting, JarvisPhase.Confirming })
        {
            desk.State.Phase = phase;
            desk.Hand.Press(at);
            Assert.That(desk.Hand.IsHolding, Is.False, phase.ToString());
        }
        foreach (var phase in new[] { JarvisPhase.Sleeping, JarvisPhase.Listening, JarvisPhase.Error })
        {
            desk.State.Phase = phase;
            desk.IsActing = true;
            Assert.That(desk.Hand.IsFree, Is.False, phase.ToString());
            desk.IsActing = false;
            Assert.That(desk.Hand.IsFree, Is.True, phase.ToString());
        }
    }

    [Test]
    public void OnAnotherDisplayItIsLaidOutForThatOne()
    {
        using var desk = new Desk();
        desk.State.Draw(Diagram(), null);
        var at = new PointD(700, desk.Ink(Desk.First).Top + 12);
        desk.Hand.Press(at);
        Assert.That(desk.Hand.Release(new PointD(1600, at.Y)), Is.True);
        Assert.That(desk.State.Drawings.All(item => item.Dragged == PointD.Zero && item.IsDrawn), Is.True);
        var now = DrawingsOnScreen.BoundsOf(desk.State.Drawings);
        Assert.That(now.Left, Is.GreaterThanOrEqualTo(Desk.Second.Left));
        Assert.That(desk.State.Drawings.Select(item => item.Sheet).Distinct().Count(), Is.EqualTo(1));
        Assert.That(Page([.. desk.State.Drawings]).Seconds, Is.Zero, "the user has seen it drawn");
        // What is added there comes to the same picture, and that is drawn.
        desk.State.Draw([Make(HUDDrawingKind.Label, now.MidX, now.Bottom + 30, label: "every day")], null);
        Assert.That(desk.State.Drawings, Has.Count.EqualTo(5));
        Assert.That(desk.State.Drawings.Select(item => item.Sheet).Distinct().Count(), Is.EqualTo(1));
        Assert.That(Page([.. desk.State.Drawings]).Seconds, Is.GreaterThan(0));
    }
}
