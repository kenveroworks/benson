using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>Benson's own pointer shows where the next press goes, and nothing waits for it.</summary>
public class PointerJourneyTests
{
    private static readonly PointD Start = new(100, 700), End = new(1500, 200);

    [Test]
    public void ItLeavesQuicklyAndArrivesGently()
    {
        Assert.That(PointerJourney.At(Start, End, 0), Is.EqualTo(Start));
        Assert.That(PointerJourney.At(Start, End, 1), Is.EqualTo(End));
        var way = Enumerable.Range(0, 11).Select(i => PointerJourney.At(Start, End, i / 10.0)).ToList();
        var left = way.Select(p => p.DistanceTo(End)).ToList();
        Assert.That(left, Is.Ordered.Descending);
        Assert.That(way[0].DistanceTo(way[1]), Is.GreaterThan(way[8].DistanceTo(way[9]) * 5));
    }

    [Test]
    public void AFarTargetTakesLongerButNeverLong()
    {
        Assert.That(PointerJourney.DurationMs(Start, Start), Is.Zero);
        Assert.That(PointerJourney.DurationMs(Start, End, still: true), Is.Zero, "less movement was asked for");
        double near = PointerJourney.DurationMs(new(0, 0), new(60, 0)), far = PointerJourney.DurationMs(Start, End);
        Assert.That(near, Is.InRange(80, 120));
        Assert.That(far, Is.InRange(near, 250));
    }

    [Test, CancelAfter(10_000)]
    public async Task ThePressShowsOnceThePointerIsThere_AndTheCallerNeverWaits(CancellationToken ct)
    {
        using var folder = new TempFolder();
        var state = new AppState(new InMemorySecretStore(), earlybirdAvailable: false, settingsPath: folder.File("settings.json"), eventsLogPath: folder.File("events.log"));
        var seen = new List<PointD>();
        state.CursorOverlay.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CursorOverlayState.AgentCursorPoint) && state.CursorOverlay.AgentCursorPoint is { } p) lock (seen) seen.Add(p);
        };

        var clock = System.Diagnostics.Stopwatch.StartNew();
        state.ShowAgentCursor(End, from: Start);
        state.ShowAgentPress();
        Assert.That(clock.ElapsedMilliseconds, Is.LessThan(60));
        Assert.That(state.CursorOverlay.AgentCursorClickTick, Is.Zero, "it is still on its way");

        while (state.CursorOverlay.AgentCursorClickTick == 0) await Task.Delay(5, ct);
        lock (seen)
        {
            Assert.That(seen[^1], Is.EqualTo(End));
            Assert.That(seen.Count, Is.GreaterThan(4), "the way there is seen");
            Assert.That(seen.All(p => p.X >= Start.X - 30 && p.X <= End.X + 30), Is.True);
        }
        Assert.That(state.CursorOverlay.RecentAreas().Any(a => a.Contains(End)), Is.True);
        Assert.That(state.CursorOverlay.RecentAreas().Any(a => !a.Contains(End)), Is.True, "where it came from is remembered for a moment");

        state.HideAgentCursor();
        Assert.That(state.CursorOverlay.AgentCursorPoint, Is.Null);
    }

    private sealed class TempFolder : IDisposable
    {
        private readonly string _path = Directory.CreateTempSubdirectory("benson-pointer-").FullName;
        public string File(string name) => Path.Combine(_path, name);
        public void Dispose() { try { Directory.Delete(_path, true); } catch { } }
    }
}
