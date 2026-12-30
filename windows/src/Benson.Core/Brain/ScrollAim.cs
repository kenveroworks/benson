using Benson.Core.Models;
using Benson.Core.Vision;

namespace Benson.Core.Brain;

/// <summary>What a scroll did. Without that, the next picture looking the same is a riddle to the model.</summary>
internal static class ScrollAim
{
    internal const string NothingMoved = "nothing moved";

    /// <summary>A page answers the wheel within this time.</summary>
    internal const int AnswerMs = 180;

    /// <summary>What still moves after this time does so by itself.</summary>
    private const int OwnMovementMs = 700;

    /// <summary>
    /// Whether a scroll at <paramref name="at"/> moved anything. Movement around that place is the answer. Movement somewhere
    /// else may be a video, and that goes on when the page has long come to rest.
    /// </summary>
    /// <param name="before">The screen before the scroll. Without a picture there is no telling, and that counts as moved.</param>
    internal static async Task<bool> MovedAsync(ScreenPrint? before, PointD at, Func<ScreenPrint?> takePrint, CancellationToken ct)
    {
        if (before is null) return true;
        long began = Environment.TickCount64;
        do
        {
            await Task.Delay(30, ct).ConfigureAwait(false);
            if (takePrint() is not { } now) return true;
            if (now.MovedSince(before) is { Count: > 0 } moved) return IsAround(moved, at) || await CameToRestAsync(before, now, at, takePrint, ct).ConfigureAwait(false);
        }
        while (Environment.TickCount64 - began < AnswerMs);
        return false;
    }

    private static async Task<bool> CameToRestAsync(ScreenPrint before, ScreenPrint now, PointD at, Func<ScreenPrint?> takePrint, CancellationToken ct)
    {
        var own = new List<RectD>();
        long began = Environment.TickCount64;
        while (Environment.TickCount64 - began < OwnMovementMs)
        {
            await Task.Delay(100, ct).ConfigureAwait(false);
            if (takePrint() is not { } next) return true;
            var still = next.MovedSince(now);
            if (still.Count == 0 || IsAround(next.MovedSince(before), at)) return true;
            own.AddRange(still);
            now = next;
        }
        return Besides(own, now.MovedSince(before)).Any();
    }

    internal static bool IsAround(List<RectD> places, PointD at) =>
        places.Count > 0 && places.Min(p => p.X) <= at.X && places.Max(p => p.Right) >= at.X && places.Min(p => p.Y) <= at.Y && places.Max(p => p.Bottom) >= at.Y;

    /// <summary>The places that moved, without those at or right beside what moves by itself.</summary>
    internal static IEnumerable<RectD> Besides(IReadOnlyList<RectD> own, IEnumerable<RectD> moved) =>
        moved.Where(m => !own.Any(o => new RectD(o.X - o.Width, o.Y - o.Height, o.Width * 3, o.Height * 3).Contains(m.Center)));

    /// <summary>Where else to scroll in a window when nothing moves under the pointer: its middle, then the side away from the pointer.</summary>
    internal static PointD[] OtherPlaces(RectD window, PointD pointer) =>
        [window.Center, new(window.X + window.Width * (pointer.X < window.Center.X ? 0.75 : 0.25), window.Center.Y)];

    /// <summary>Scrolling on for this many turns gets the hint to try another way after all.</summary>
    internal const int MostInARow = 8;

    internal static string Result(bool moved) =>
        moved ? "scrolled" : $"scrolled, but {NothingMoved}: it is at the end already, or nothing scrolls there";

    /// <summary>Nothing but scrolling, and the view went along. Reading on takes as many scrolls as it takes.</summary>
    internal static bool IsScrollingOn(IReadOnlyList<ActionStep> actions, IReadOnlyList<string> results) =>
        actions.Any(a => a.Op == "scroll") && actions.All(a => a.Op == "scroll" || WaitPolicy.OnlyWaits(a.Op)) &&
        !results.Any(r => r.Contains(NothingMoved, StringComparison.Ordinal));
}
