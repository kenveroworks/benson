using Benson.Core.Ink;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>A mark stays on what it marks while that is scrolled. A picture that Benson drew stays on the screen.</summary>
[TestFixture]
public sealed class MarkFollowerTests
{
    private sealed class Page(RectD box) : IMarkedThing
    {
        public RectD? Box = box;
        public RectD View = new(0, 0, 1000, 800);
        public (RectD? Frame, RectD? View) Look() => (Box, View);
    }

    private static HUDDrawing Circle(double x, double y, bool isOnTarget = true) =>
        new(Guid.NewGuid(), HUDDrawingKind.Circle, x, y, Width: 60, Height: 60, Persist: true) { IsOnTarget = isOnTarget };

    private static async Task<bool> Until(Func<bool> isSo)
    {
        for (int i = 0; i < 300; i++)
        {
            if (isSo()) return true;
            await Task.Delay(10);
        }
        return false;
    }

    private string _folder = string.Empty;
    [SetUp] public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("benson-marks-").FullName;
    [TearDown] public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

    private (AppState State, ScriptedApp App) Desk(Page page)
    {
        var state = new AppState(new InMemorySecretStore(), settingsPath: Path.Combine(_folder, "settings.json"), eventsLogPath: Path.Combine(_folder, "events.log"));
        var app = new ScriptedApp(new WallClock()) { Marked = page };
        _ = new MarkFollower(state, app, action => { lock (state) action(); }, TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(2));
        return (state, app);
    }

    [Test, CancelAfter(20_000)]
    public async Task AMarkGoesWithItsPage()
    {
        var page = new Page(new(100, 300, 80, 20));
        var (state, app) = Desk(page);
        var mark = Circle(140, 310);
        var picture = Circle(700, 100, isOnTarget: false);
        state.Draw([mark, picture], Guid.NewGuid());
        HUDDrawing Now(HUDDrawing item) => state.Drawings.First(d => d.Id == item.Id).Placed;
        Assert.That(await Until(() => app.LookedFor > 0), Is.True);

        page.Box = new(100, 180, 80, 20);
        Assert.That(await Until(() => Now(mark).Y == 190), Is.True, $"{Now(mark).Y}");
        Assert.That((Now(mark).X, Now(picture).X, Now(picture).Y), Is.EqualTo((140.0, 700.0, 100.0)));

        page.Box = new(100, -60, 80, 20);
        Assert.That(await Until(() => Now(mark).IsAway), Is.True, "scrolled out of sight");
        page.Box = new(100, 300, 80, 20);
        Assert.That(await Until(() => Now(mark) is { IsAway: false, Y: 310 }), Is.True, "and back");

        page.Box = new(100, 250, 80, 20);
        await Until(() => Now(mark).Y == 260);
        page.Box = null;
        Assert.That(await Until(() => state.Drawings.All(item => item.Id != mark.Id)), Is.True, "gone with what it marked");
        Assert.That(state.Drawings, Has.Count.EqualTo(1));
    }

    [Test, CancelAfter(20_000)]
    public async Task WhatNeverMovedStaysWhenTheAppDoesNotAnswer()
    {
        var page = new Page(new(100, 300, 80, 20));
        var (state, app) = Desk(page);
        state.Draw([Circle(140, 310)], Guid.NewGuid());
        await Until(() => app.LookedFor > 0);
        page.Box = null;
        await Task.Delay(150);
        Assert.That(state.Drawings, Has.Count.EqualTo(1));
    }

    /// <summary>At the edge of a page only what can be seen of a thing is told: one side stands still there.</summary>
    [Test]
    public void AtTheEdgeOfAPage() =>
        Assert.That(MarkFollower.Shift(new(0, 100, 50, 60), new(0, 80, 50, 40)), Is.EqualTo(new PointD(0, -40)));
}
