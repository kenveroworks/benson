using Benson.Core.Models;

namespace Benson.Linux.Platform.Vision;

/// <summary>
/// The words on screen, for the Privacy Shield and for finding text. Reading a whole screen takes a few hundred milliseconds,
/// so that is done once. After it only the parts that say something else are read again, each with the whole lines it belongs to.
/// The writing is compared pixel by pixel, so nothing that is new on screen is ever taken for read.
/// </summary>
/// <param name="recognize">Reads a part of a picture. Its lines lie in that part, from 0 to 1.</param>
/// <param name="readers">How many read side by side. Large parts are cut for them.</param>
internal sealed class ScreenText(Func<Ink, RectI, CancellationToken, Task<List<OcrLine>?>> recognize, int readers)
{
    private const int Tile = Ink.Tile;
    // Changes that close to each other are one, counted in tiles: words of a line stand further apart than its letters.
    private const int NearAcross = 4, NearDown = 1;
    public const int MostParts = 4;
    private const int Margin = 10;
    // Milliseconds of work that are worth a reader of their own.
    private const int WorthCutting = 25;
    // A part is cut at its quietest row, looked for so many pixels up and down.
    private const int NearCut = 24;
    // A screen, and the part of one that was zoomed into.
    private const int MostKept = 2;

    /// <summary>What is known of a place.</summary>
    /// <param name="Frame">The last picture of it, when all of that was read.</param>
    /// <param name="Writing">What was read, and white where nothing was.</param>
    private sealed record Page(RawFrame? Frame, RectD Bounds, byte[] Writing, List<OcrLine> Lines);

    private sealed record Ahead(RectD Bounds, Ink Ink, List<RectI> Parts, CancellationTokenSource Stop);

    private readonly SemaphoreSlim _oneAtATime = new(1);
    private readonly List<Page> _pages = [];
    private int _forgotten;
    private long _usedAt;
    private volatile Ahead? _ahead;
    // Places that were read while they moved, and those that wait for their rest. Null when nobody knows.
    private readonly List<RectI> _early = [];
    private List<RectI>? _waiting;

    /// <summary>
    /// Null when nothing is known. When some of it cannot be read, that is missing, and is read the next time. The picture is
    /// kept, so its pixels must not be written over.
    /// </summary>
    public async Task<List<OcrLine>?> ReadAsync(RawFrame frame, CancellationToken ct)
    {
        Ink? ink = null;
        if (_ahead is { } ahead) StopIfOutdated(ahead, frame, ink = Ink.Of(frame, readers));
        await _oneAtATime.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _early.Clear();
            _waiting = null;
            var (page, forgotten) = Known(frame);
            if (IsSame(page.Frame, frame)) return page.Lines;
            ink ??= Ink.Of(frame, readers);
            return await ReadNowAsync(frame, ink, page, PartsToRead(ink.Changed(page.Writing), ink, page.Lines), isAll: true, forgotten, ct).ConfigureAwait(false);
        }
        finally { _oneAtATime.Release(); }
    }

    /// <summary>
    /// Begins to read what is new in a picture that will probably be looked at in a moment. A place that moves is read when it
    /// is first seen, because most changes are done at once, and from then on only when it rests. Only after a yes is the
    /// picture kept.
    /// </summary>
    /// <param name="moved">Where the screen has just moved.</param>
    /// <param name="leftOut">Places that this picture does not show: Benson's own windows are painted over in it.</param>
    public bool ReadAhead(RawFrame frame, IReadOnlyList<RectD>? moved = null, IReadOnlyList<RectD>? leftOut = null)
    {
        var moving = (moved ?? []).Select(m => InPicture(m, frame)).ToList();
        if (!_oneAtATime.Wait(0))
        {
            _waiting = null;
            if (moving.Count > 0 && _ahead is { } ahead) StopIfOutdated(ahead, frame, Ink.Of(frame, readers));
            return false;
        }
        bool begins = false;
        try
        {
            var wait = moving.FindAll(m => AnyOverlaps(_early, m));
            // A film on a page moves all the time.
            bool onlyThat = moving.Count > 0 && wait.Count == moving.Count && _waiting is { } before && before.TrueForAll(moving.Contains);
            _waiting = wait;
            if (onlyThat) return false;

            var (page, forgotten) = Known(frame);
            if (IsSame(page.Frame, frame)) return false;
            var ink = Ink.Of(frame, readers);
            var changed = ink.Changed(page.Writing);
            foreach (var place in leftOut ?? []) ink.Unmark(changed, InPicture(place, frame));
            int left = wait.Count(place => ink.Unmark(changed, place));
            var parts = PartsToRead(changed, ink, page.Lines);
            if (parts.Count == 0) return false;
            _early.AddRange(moving);
            var stop = new CancellationTokenSource();
            _ahead = new Ahead(frame.Bounds, ink, parts, stop);
            begins = true;
            _ = Task.Run(async () =>
            {
                try { await ReadNowAsync(frame, ink, page, parts, isAll: left == 0, forgotten, stop.Token).ConfigureAwait(false); }
                finally
                {
                    _ahead = null;
                    _oneAtATime.Release();
                }
            });
            return true;
        }
        finally
        {
            if (!begins) _oneAtATime.Release();
        }
    }

    /// <summary>Forgets what was read, with the pictures.</summary>
    /// <param name="unusedForMs">Only when nothing was read for so long.</param>
    public void Forget(int unusedForMs = 0)
    {
        lock (_pages)
        {
            if (Environment.TickCount64 - _usedAt < unusedForMs) return;
            _pages.Clear();
            _forgotten++;
        }
    }

    private (Page Page, int Forgotten) Known(RawFrame frame)
    {
        lock (_pages)
        {
            _usedAt = Environment.TickCount64;
            return (_pages.Find(p => IsOf(p, frame)) ?? new Page(null, frame.Bounds, Ink.Nothing(frame.Width, frame.Height), []), _forgotten);
        }
    }

    private static bool IsOf(Page page, RawFrame frame) => page.Bounds == frame.Bounds && page.Writing.Length == frame.Width * frame.Height;

    private static bool IsSame(RawFrame? a, RawFrame b) =>
        a is not null && a.Width == b.Width && a.Height == b.Height && a.Stride == b.Stride && a.Bgra.AsSpan(0, b.Stride * b.Height).SequenceEqual(b.Bgra.AsSpan(0, b.Stride * b.Height));

    /// <summary>What is read ahead is given up when most of it says something else by now.</summary>
    private static void StopIfOutdated(Ahead ahead, RawFrame frame, Ink now)
    {
        if (ahead.Bounds == frame.Bounds && now.Pixels.Length == ahead.Ink.Pixels.Length && now.MostlyDiffers(ahead.Ink, ahead.Parts)) ahead.Stop.Cancel();
    }

    /// <param name="isAll">Whether these parts are all that is new in the picture.</param>
    private async Task<List<OcrLine>?> ReadNowAsync(RawFrame frame, Ink ink, Page page, List<RectI> parts, bool isAll, int forgotten, CancellationToken ct)
    {
        var shares = Cut(ink, parts, readers);
        var read = await Task.WhenAll(shares.Select(async part =>
        {
            if (ink.IsBlank(part)) return [];
            var crop = WithMargin(part, ink);
            var found = await recognize(ink, crop, ct).ConfigureAwait(false);
            return found?.Select(l => l with { NormalizedBounds = Placed(l.NormalizedBounds, crop, ink), Words = l.Words?.Select(w => w with { NormalizedBounds = Placed(w.NormalizedBounds, crop, ink) }).ToList() })
                // What only shows in the margin was read before, as a whole.
                .Where(l => HoldsMiddleOf(part, PlaceOf(l, ink))).ToList();
        })).ConfigureAwait(false);
        List<OcrLine> lines = [.. page.Lines.Where(l => !AnyOverlaps(shares, PlaceOf(l, ink))).Concat(read.SelectMany(r => r ?? [])).OrderBy(l => l.NormalizedBounds.Y).ThenBy(l => l.NormalizedBounds.X)];
        var writing = ink.Over(page.Writing, shares.Where((_, i) => read[i] is not null), shares.Where((_, i) => read[i] is null));
        bool isRead = Array.TrueForAll(read, r => r is not null);
        lock (_pages)
        {
            if (forgotten == _forgotten)
            {
                _pages.RemoveAll(p => IsOf(p, frame));
                _pages.Add(new Page(isRead && isAll ? frame : null, frame.Bounds, writing, lines));
                if (_pages.Count > MostKept) _pages.RemoveAt(0);
            }
        }
        return isRead || lines.Count > 0 ? lines : null;
    }

    /// <summary>Cuts the parts that take long, so that all readers end at about the same time.</summary>
    internal static List<RectI> Cut(Ink ink, List<RectI> parts, int readers)
    {
        if (parts.Count == 0) return [];
        var work = parts.ConvertAll(ink.Work);
        var shares = parts.ConvertAll(_ => 1);
        for (int left = readers - parts.Count; left > 0; left--)
        {
            int longest = Enumerable.Range(0, parts.Count).MaxBy(i => work[i] / shares[i]);
            if (work[longest] / (shares[longest] + 1) < WorthCutting) break;
            shares[longest]++;
        }

        var cut = new List<RectI>();
        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            int top = part.Y, share = 1;
            double done = 0;
            for (int y = part.Y; share < shares[i] && y < part.Bottom - NearCut; y += Tile)
            {
                done += ink.Work(part with { Y = y, Height = Math.Min(Tile, part.Bottom - y) });
                if (done < work[i] * share / shares[i]) continue;
                share++;
                int row = QuietestRow(ink, part, y + Tile);
                if (row - top < NearCut || part.Bottom - row < NearCut) continue;
                cut.Add(part with { Y = top, Height = row - top });
                top = row;
            }
            cut.Add(part with { Y = top, Height = part.Bottom - top });
        }
        return cut;
    }

    /// <summary>The row near this one that goes through the least, so that no line of words is cut.</summary>
    private static int QuietestRow(Ink ink, RectI part, int near)
    {
        int best = near, least = int.MaxValue;
        for (int y = Math.Max(part.Y, near - NearCut); y < Math.Min(part.Bottom, near + NearCut); y++)
        {
            int dark = ink.DarkInRow(y, part.X, part.Width);
            if (dark < least || (dark == least && Math.Abs(y - near) < Math.Abs(best - near))) (best, least) = (y, dark);
        }
        return best;
    }

    /// <summary>
    /// The boxes that have to be read, with the whole lines they touch or go on with: what is typed after "Password:" says
    /// nothing without it. All of the picture when it is most of it.
    /// </summary>
    /// <param name="changed">For each tile, whether it says something else now.</param>
    internal static List<RectI> PartsToRead(bool[] changed, Ink ink, IReadOnlyList<OcrLine> known)
    {
        var parts = Regions(changed, ink);
        var all = new RectI(0, 0, ink.Width, ink.Height);
        if (parts.Count == 0) return parts;
        if (IsMostOf(all, parts)) return [all];
        var lines = known.Select(l => PlaceOf(l, ink)).ToList();
        bool grew = true;
        while (grew)
        {
            grew = false;
            for (int i = 0; i < parts.Count; i++)
            {
                foreach (var line in lines.Where(l => Overlap(WithNeighbours(parts[i]), l) && !Holds(parts[i], l))) (parts[i], grew) = (Around(parts[i], line), true);
            }
            for (int i = parts.Count - 1; i > 0; i--)
            {
                int other = parts.FindIndex(0, i, p => Overlap(p, parts[i]));
                if (other < 0) continue;
                (parts[other], grew) = (Around(parts[other], parts[i]), true);
                parts.RemoveAt(i);
            }
            if (!grew && parts.Count > MostParts)
            {
                int a = 0, b = 0;
                long least = long.MaxValue;
                for (int i = 1; i < parts.Count; i++)
                    for (int j = 0; j < i; j++)
                        if (Area(Around(parts[i], parts[j])) - Area(parts[i]) - Area(parts[j]) is var more && more < least) (a, b, least) = (i, j, more);
                parts[b] = Around(parts[a], parts[b]);
                parts.RemoveAt(a);
                grew = true;
            }
        }
        return IsMostOf(all, parts) ? [all] : parts;
    }

    private static bool IsMostOf(RectI all, List<RectI> parts) => parts.Sum(Area) * 2 > Area(all);

    /// <summary>The boxes around tiles that lie close together.</summary>
    private static List<RectI> Regions(bool[] tiles, Ink ink)
    {
        int columns = ink.Columns, rows = ink.Rows;
        var marked = (bool[])tiles.Clone();
        var parts = new List<RectI>();
        var next = new Stack<int>();
        for (int i = 0; i < marked.Length; i++)
        {
            if (!marked[i]) continue;
            int left = columns, top = rows, right = 0, bottom = 0;
            marked[i] = false;
            next.Push(i);
            while (next.TryPop(out int at))
            {
                var (row, column) = Math.DivRem(at, columns);
                (left, top, right, bottom) = (Math.Min(left, column), Math.Min(top, row), Math.Max(right, column + 1), Math.Max(bottom, row + 1));
                for (int y = Math.Max(0, row - NearDown); y <= Math.Min(rows - 1, row + NearDown); y++)
                    for (int x = Math.Max(0, column - NearAcross); x <= Math.Min(columns - 1, column + NearAcross); x++)
                    {
                        if (!marked[y * columns + x]) continue;
                        marked[y * columns + x] = false;
                        next.Push(y * columns + x);
                    }
            }
            parts.Add(new RectI(left * Tile, top * Tile, Math.Min(right * Tile, ink.Width) - left * Tile, Math.Min(bottom * Tile, ink.Height) - top * Tile));
        }
        return parts;
    }

    private static RectI InPicture(RectD place, RawFrame frame)
    {
        double across = frame.Width / frame.Bounds.Width, down = frame.Height / frame.Bounds.Height;
        int x = (int)Math.Floor((place.X - frame.Bounds.X) * across), y = (int)Math.Floor((place.Y - frame.Bounds.Y) * down);
        return new RectI(x, y, (int)Math.Ceiling((place.Right - frame.Bounds.X) * across) - x, (int)Math.Ceiling((place.Bottom - frame.Bounds.Y) * down) - y);
    }

    private static RectI PlaceOf(OcrLine line, Ink ink)
    {
        var b = line.NormalizedBounds;
        int x = (int)Math.Floor(b.X * ink.Width), y = (int)Math.Floor(b.Y * ink.Height);
        return new RectI(x, y, (int)Math.Ceiling(b.Right * ink.Width) - x, (int)Math.Ceiling(b.Bottom * ink.Height) - y);
    }

    private static RectD Placed(RectD inPart, RectI part, Ink ink) => new(
        (part.X + inPart.X * part.Width) / ink.Width, (part.Y + inPart.Y * part.Height) / ink.Height, inPart.Width * part.Width / ink.Width, inPart.Height * part.Height / ink.Height);

    private static RectI WithMargin(RectI part, Ink ink)
    {
        int x = Math.Max(0, part.X - Margin), y = Math.Max(0, part.Y - Margin);
        return new RectI(x, y, Math.Min(ink.Width, part.Right + Margin) - x, Math.Min(ink.Height, part.Bottom + Margin) - y);
    }

    private static RectI WithNeighbours(RectI part) => part with { X = part.X - NearAcross * Tile, Width = part.Width + 2 * NearAcross * Tile };
    private static bool AnyOverlaps(List<RectI> places, RectI other) => places.Exists(p => Overlap(p, other));
    private static bool Overlap(RectI a, RectI b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;
    private static bool Holds(RectI a, RectI b) => a.X <= b.X && a.Y <= b.Y && a.Right >= b.Right && a.Bottom >= b.Bottom;
    private static bool HoldsMiddleOf(RectI a, RectI b) => Holds(a, new RectI(b.X + b.Width / 2, b.Y + b.Height / 2, 1, 1));
    private static long Area(RectI r) => (long)r.Width * r.Height;

    private static RectI Around(RectI a, RectI b)
    {
        int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new RectI(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }
}
