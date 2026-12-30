using System.Diagnostics;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Vision;

namespace Benson.Core.Brain;

/// <summary>
/// "Keep scrolling": the page moves on at one pace, as under a resting hand, until the user says something, uses the mouse
/// or the keyboard themselves, or the page ends.
/// </summary>
internal sealed class SteadyScroll(int lines)
{
    internal const string Spoke = "kept scrolling until the user spoke";
    internal const string TookOver = "kept scrolling until the user took over";
    internal const string PageEnd = "kept scrolling to the end of the page";
    internal const string OtherApp = "kept scrolling until another app came to the front";
    internal const string LongEnough = "kept scrolling for ten minutes";

    /// <summary>Lines a second. A window shows about 30 lines, so this goes through one in seven seconds.</summary>
    internal const int UsualLines = 4;
    private const int LongestMs = 600_000;
    /// <summary>Nothing on the screen moved for this long: the page ended. A feed takes a moment to load more.</summary>
    private const int StillMs = 3_000;
    private const double PixelsPerLine = 28;

    /// <summary>Positive goes up, as in every scroll event.</summary>
    internal double PixelsPerSecond { get; } = (lines > 0 ? 1 : -1) * Math.Clamp(Math.Abs((double)lines), 1, 20) * PixelsPerLine;

    /// <summary>Whole pixels for the time that went by; the rest is kept for the next time.</summary>
    /// <param name="smallest">The least that the wheel can be turned by, see <see cref="IInputInjector.SmallestScrollPixels"/>.</param>
    internal int Pixels(double seconds, ref double rest, int smallest = 1)
    {
        rest += PixelsPerSecond * Math.Min(seconds, 0.1);
        int whole = (int)(rest / smallest) * smallest;
        rest -= whole;
        return whole;
    }

    /// <summary>"Keep scrolling", with a direction or without: nothing in it is left for the model.</summary>
    internal static ScrollDirection? Asked(string command, ScrollDirection? last)
    {
        string[] words = [.. VoiceHoldPolicy.Words(command).Where(w => w is not ("please" or "just" or "now" or "okay" or "ok" or "and" or "then" or "for" or "me" or "on"))];
        if (words is not ["keep", "scrolling", ..]) return null;
        string[] way = [.. words.Skip(2).Where(w => w != "back")];
        return way switch
        {
            ["down"] => ScrollDirection.Down,
            ["up"] => ScrollDirection.Up,
            [] => last is ScrollDirection.Up ? ScrollDirection.Up : ScrollDirection.Down,
            _ => null
        };
    }

    /// <param name="start">Where to put the pointer first. Null leaves it where it is.</param>
    /// <param name="ended">Why to stop, if so.</param>
    /// <returns>What ended it, in words for the model.</returns>
    internal async Task<string> RunAsync(
        IInputInjector input, PointD? start, Func<PointD[]> otherPlaces, Func<int> frontPid, Func<ScreenPrint?> takePrint, Func<string?> ended, CancellationToken ct)
    {
        if (start is { } at) await input.GlideMouseAsync(at, ct).ConfigureAwait(false);
        int front = frontPid();
        // What moves before the wheel turns, such as a video, does so by itself.
        var seen = takePrint();
        await Task.Delay(120, ct).ConfigureAwait(false);
        var still = takePrint();
        List<RectD> own = still is null || seen is null ? [] : still.MovedSince(seen);
        // Around the pointer it is the page itself, not yet at rest.
        if (ScrollAim.IsAround(own, input.CurrentMouseLocation())) own = [];
        seen = still;
        long began = Environment.TickCount64, movedAt = began, lookedAt = began, placedAt = began;
        bool hasMoved = false;
        Queue<PointD>? places = start is null ? null : [];
        using var isOver = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var turning = TurnWheelAsync(input, isOver.Token);
        try
        {
            while (true)
            {
                await Task.Delay(80, ct).ConfigureAwait(false);
                if (ended() is { } end) return end;
                if (input.LastHumanInputAt > began || input.LastHumanScrollAt > began) return TookOver;
                if (frontPid() != front) return OtherApp;
                long now = Environment.TickCount64;
                if (now - began > LongestMs) return LongEnough;
                if (now - lookedAt < 500) continue;
                lookedAt = now;
                var shown = takePrint();
                // Without a picture there is no telling, so it goes on.
                if (shown is null || seen is null || ScrollAim.Besides(own, shown.MovedSince(seen)).Any())
                {
                    movedAt = now;
                    hasMoved = true;
                }
                seen = shown;
                // The pointer rests on something that does not scroll, such as a tab.
                if (!hasMoved && now - placedAt > 900 && (places ??= new(otherPlaces())).TryDequeue(out var place))
                {
                    placedAt = now;
                    await input.GlideMouseAsync(place, ct).ConfigureAwait(false);
                }
                if (now - movedAt >= StillMs) return PageEnd;
            }
        }
        finally
        {
            isOver.Cancel();
            try { await turning.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>A few pixels at a time, apart from the looking so that nothing there makes the page stutter.</summary>
    private async Task TurnWheelAsync(IInputInjector input, CancellationToken ct)
    {
        double rest = 0;
        long last = Stopwatch.GetTimestamp();
        while (true)
        {
            await Task.Delay(16, ct).ConfigureAwait(false);
            long now = Stopwatch.GetTimestamp();
            int pixels = Pixels(Stopwatch.GetElapsedTime(last, now).TotalSeconds, ref rest, input.SmallestScrollPixels);
            last = now;
            if (pixels != 0) await input.ScrollSmoothAsync(0, pixels, 1, ct: ct).ConfigureAwait(false);
        }
    }
}
