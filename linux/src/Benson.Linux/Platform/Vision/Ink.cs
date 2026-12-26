using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Benson.Core.Models;

namespace Benson.Linux.Platform.Vision;

/// <summary>
/// The writing on a picture, whatever its colours: black, and all else white, one byte for each pixel. The ground of a place is
/// the grey that most of it has, and only what differs from it stays. A page that is dimmed behind a dialog says the same as
/// before, and so does a line that is marked. And light words on a dark ground are mostly not read at all as they are.
/// </summary>
internal sealed class Ink
{
    public const int Tile = 16;
    private const int Step = 4, Shades = 256 / Step, OwnWeight = 3, LeastContrast = 80;
    // A page that is dimmed differs by a few shades, because colours are whole numbers. Another letter differs by far more.
    private const int SameUpTo = 32;
    private const byte Dark = 128;

    private readonly int[] _darkIn;

    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }
    public int Columns => Across(Width);
    public int Rows => Across(Height);

    private Ink(int width, int height, byte[] pixels, int[] darkIn) => (Width, Height, Pixels, _darkIn) = (width, height, pixels, darkIn);

    private static int Across(int length) => (length + Tile - 1) / Tile;

    public ReadOnlySpan<byte> Row(int y, int from, int length) => Pixels.AsSpan(y * Width + from, length);

    public static Ink Of(RawFrame frame, int threads)
    {
        int width = frame.Width, height = frame.Height, columns = Across(width), rows = Across(height);
        var side = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) };
        var pixels = GC.AllocateUninitializedArray<byte>(width * height);
        var counts = new ushort[columns * rows * Shades];
        // Most of a screen is plain. For those tiles their only shade, for all others none.
        var plain = new int[columns * rows];
        Parallel.For(0, rows, side, r =>
        {
            int top = r * Tile, bottom = Math.Min(height, top + Tile);
            for (int y = top; y < bottom; y++) ToGrey(MemoryMarshal.Cast<byte, uint>(frame.Bgra.AsSpan(y * frame.Stride, width * 4)), pixels.AsSpan(y * width, width));
            for (int c = 0, x = 0; c < columns; c++, x += Tile)
            {
                int t = r * columns + c, length = Math.Min(Tile, width - x);
                byte first = pixels[top * width + x];
                var count = counts.AsSpan(t * Shades, Shades);
                plain[t] = first;
                for (int y = top; y < bottom; y++)
                {
                    var some = pixels.AsSpan(y * width + x, length);
                    int unlike = some.IndexOfAnyExcept(first);
                    if (unlike < 0) { count[first / Step] += (ushort)length; continue; }
                    plain[t] = -1;
                    count[first / Step] += (ushort)unlike;
                    foreach (byte g in some[unlike..]) count[g / Step]++;
                }
            }
        });

        var strongest = new byte[columns * rows];
        Parallel.For(0, rows, side, r =>
        {
            Span<ushort> sum = stackalloc ushort[Shades];
            for (int c = 0; c < columns; c++)
            {
                int t = r * columns + c, up = Math.Max(0, r - 1), down = Math.Min(rows - 1, r + 1), left = Math.Max(0, c - 1), right = Math.Min(columns - 1, c + 1);
                if (plain[t] >= 0)
                {
                    bool all = true;
                    for (int y = up; y <= down && all; y++) all = !plain.AsSpan(y * columns + left, right - left + 1).ContainsAnyExcept(plain[t]);
                    if (all) continue;
                }
                sum.Clear();
                for (int y = up; y <= down; y++)
                    for (int x = left; x <= right; x++) Add(sum, counts.AsSpan((y * columns + x) * Shades, Shades), y == r && x == c ? OwnWeight : 1);
                int most = 0;
                for (int s = 1; s < Shades; s++)
                    if (sum[s] > sum[most]) most = s;
                byte ground = (byte)(most * Step + Step / 2), strong = 0;
                for (int y = r * Tile; y < Math.Min(height, (r + 1) * Tile); y++)
                    strong = Math.Max(strong, Subtract(pixels.AsSpan(y * width + c * Tile, Math.Min(Tile, width - c * Tile)), ground));
                strongest[t] = strong < Step ? (byte)0 : strong;
            }
        });

        // Pale writing becomes as black as any other.
        var darkIn = new int[columns * rows];
        Parallel.For(0, rows, side, r =>
        {
            Span<byte> shade = stackalloc byte[256];
            for (int c = 0, x0 = 0; c < columns; c++, x0 += Tile)
            {
                int t = r * columns + c, dark = 0, length = Math.Min(Tile, width - x0);
                if (strongest[t] == 0)
                {
                    for (int y = r * Tile; y < Math.Min(height, (r + 1) * Tile); y++) pixels.AsSpan(y * width + x0, length).Fill(255);
                    continue;
                }
                int black = LeastContrast;
                for (int y = Math.Max(0, r - 1); y <= Math.Min(rows - 1, r + 1); y++)
                    for (int x = Math.Max(0, c - 1); x <= Math.Min(columns - 1, c + 1); x++) black = Math.Max(black, strongest[y * columns + x]);
                for (int ink = 0; ink <= strongest[t]; ink++) shade[ink] = ink < Step ? (byte)255 : (byte)(255 - Math.Min(255, ink * 255 / black));
                for (int y = r * Tile; y < Math.Min(height, (r + 1) * Tile); y++)
                    foreach (ref byte p in pixels.AsSpan(y * width + x0, length))
                    {
                        p = shade[p];
                        if (p < Dark) dark++;
                    }
                darkIn[t] = dark;
            }
        });
        return new Ink(width, height, pixels, darkIn);
    }

    private static void ToGrey(ReadOnlySpan<uint> bgra, Span<byte> grey)
    {
        int x = 0;
        ref uint from = ref MemoryMarshal.GetReference(bgra);
        ref byte to = ref MemoryMarshal.GetReference(grey);
        for (; x <= bgra.Length - 16; x += 16)
        {
            var low = Vector128.Narrow(Four(ref from, x), Four(ref from, x + 4));
            var high = Vector128.Narrow(Four(ref from, x + 8), Four(ref from, x + 12));
            Vector128.Narrow(low, high).StoreUnsafe(ref to, (nuint)x);
        }
        for (; x < bgra.Length; x++) grey[x] = (byte)((51 * (bgra[x] & 255) + 128 * (bgra[x] >> 8 & 255) + 77 * (bgra[x] >> 16 & 255)) >> 8);

        static Vector128<uint> Four(ref uint from, int at)
        {
            var (p, one) = (Vector128.LoadUnsafe(ref from, (nuint)at), Vector128.Create(255u));
            return ((p & one) * 51 + ((p >>> 8 & one) << 7) + (p >>> 16 & one) * 77) >>> 8;
        }
    }

    private static void Add(Span<ushort> sum, ReadOnlySpan<ushort> more, int times)
    {
        for (int s = 0; s < sum.Length; s += Vector128<ushort>.Count)
        {
            var some = Vector128.Create(more[s..]);
            (Vector128.Create((ReadOnlySpan<ushort>)sum[s..]) + (times == 1 ? some : some * (ushort)times)).CopyTo(sum[s..]);
        }
    }

    /// <summary>Leaves how much each pixel differs from the ground, and tells the most.</summary>
    private static byte Subtract(Span<byte> some, byte ground)
    {
        if (!some.ContainsAnyExcept(some[0]))
        {
            byte all = (byte)Math.Abs(some[0] - ground);
            some.Fill(all);
            return all;
        }
        byte most = 0;
        foreach (ref byte p in some)
        {
            p = (byte)Math.Abs(p - ground);
            if (p > most) most = p;
        }
        return most;
    }

    /// <summary>A place where nothing was read.</summary>
    public static byte[] Nothing(int width, int height)
    {
        var white = new byte[width * height];
        Array.Fill(white, (byte)255);
        return white;
    }

    /// <summary>For each tile, whether it says something else than it did in this writing.</summary>
    public bool[] Changed(byte[] before)
    {
        int columns = Columns;
        var changed = new bool[columns * Rows];
        for (int y = 0; y < Height; y++)
        {
            ReadOnlySpan<byte> a = Row(y, 0, Width), b = before.AsSpan(y * Width, Width);
            if (a.SequenceEqual(b)) continue;
            for (int c = 0, at = y / Tile * columns; c < columns; c++, at++)
            {
                int x = c * Tile, end = Math.Min(x + Tile, Width);
                if (changed[at] || a[x..end].SequenceEqual(b[x..end])) continue;
                for (; x < end; x++)
                    if (Math.Abs(a[x] - b[x]) > SameUpTo) { changed[at] = true; break; }
            }
        }
        return changed;
    }

    /// <summary>Unmarks the tiles that a place touches, and says whether there were any.</summary>
    public bool Unmark(bool[] tiles, RectI place)
    {
        bool any = false;
        for (int r = Math.Max(0, place.Y / Tile); r < Rows && r * Tile < place.Bottom; r++)
            for (int c = Math.Max(0, place.X / Tile); c < Columns && c * Tile < place.Right; c++)
            {
                any |= tiles[r * Columns + c];
                tiles[r * Columns + c] = false;
            }
        return any;
    }

    /// <summary>Whether most of what is written in these parts is something else now.</summary>
    public bool MostlyDiffers(Ink before, IEnumerable<RectI> parts)
    {
        var changed = Changed(before.Pixels);
        int differs = 0, written = 0;
        foreach (var p in parts)
            for (int r = p.Y / Tile; r * Tile < p.Bottom; r++)
                for (int c = p.X / Tile; c * Tile < p.Right; c++)
                {
                    int at = r * Columns + c;
                    if (changed[at]) differs++;
                    if (_darkIn[at] > 0 || before._darkIn[at] > 0) written++;
                }
        return differs * 2 > written;
    }

    /// <summary>What was read before, with these parts of this writing in it, and white where reading failed.</summary>
    public byte[] Over(byte[] before, IEnumerable<RectI> read, IEnumerable<RectI> failed)
    {
        var pixels = (byte[])before.Clone();
        foreach (var p in read)
            for (int y = p.Y; y < p.Bottom; y++) Row(y, p.X, p.Width).CopyTo(pixels.AsSpan(y * Width + p.X));
        foreach (var p in failed)
            for (int y = p.Y; y < p.Bottom; y++) pixels.AsSpan(y * Width + p.X, p.Width).Fill(255);
        return pixels;
    }

    public bool IsBlank(RectI part)
    {
        for (int y = part.Y; y < part.Bottom; y++)
            if (Row(y, part.X, part.Width).ContainsAnyInRange((byte)0, (byte)(255 - SameUpTo - 1))) return false;
        return true;
    }

    /// <summary>
    /// About how many milliseconds a reader needs for a part, measured with Tesseract 4 and 5: some for each tile, to find the
    /// lines, and more for what is written in it.
    /// </summary>
    public double Work(RectI part)
    {
        int dark = 0, tiles = 0;
        for (int r = part.Y / Tile; r * Tile < part.Bottom; r++)
            for (int c = part.X / Tile; c * Tile < part.Right; c++, tiles++) dark += _darkIn[r * Columns + c];
        return tiles * 0.035 + dark * 0.003;
    }

    public int DarkInRow(int y, int from, int length)
    {
        int dark = 0;
        foreach (byte p in Row(y, from, length))
            if (p < Dark) dark++;
        return dark;
    }

    /// <summary>
    /// A part for the program that reads the words, in the simplest format there is, because packing a whole screen as PNG takes
    /// longer than anything else about it.
    /// </summary>
    public byte[] ToPgm(RectI part, int scale)
    {
        int width = part.Width * scale, height = part.Height * scale;
        byte[] header = System.Text.Encoding.ASCII.GetBytes($"P5\n{width} {height}\n255\n");
        var pgm = new byte[header.Length + width * height];
        header.CopyTo(pgm, 0);
        if (scale == 1)
        {
            for (int y = 0; y < part.Height; y++) Row(part.Y + y, part.X, part.Width).CopyTo(pgm.AsSpan(header.Length + y * width));
            return pgm;
        }

        // Twice as large, and smooth between two pixels: each new one is three quarters of the nearest and one of the next.
        byte[] above = new byte[width], here = new byte[width], below = new byte[width];
        bool aboveIsBlank = Widen(part.Y, here), hereIsBlank = aboveIsBlank, belowIsBlank = hereIsBlank;
        here.CopyTo(above, 0);
        for (int y = 0; y < part.Height; y++)
        {
            belowIsBlank = Widen(part.Y + Math.Min(y + 1, part.Height - 1), below);
            Mix(here, above, hereIsBlank && aboveIsBlank, pgm.AsSpan(header.Length + 2 * y * width, width));
            Mix(here, below, hereIsBlank && belowIsBlank, pgm.AsSpan(header.Length + (2 * y + 1) * width, width));
            (above, here, below, aboveIsBlank, hereIsBlank) = (here, below, above, hereIsBlank, belowIsBlank);
        }
        return pgm;

        bool Widen(int y, Span<byte> to)
        {
            var from = Row(y, part.X, part.Width);
            if (!from.ContainsAnyExcept((byte)255))
            {
                to.Fill(255);
                return true;
            }
            for (int x = 0; x < from.Length; x++)
            {
                int three = 3 * from[x] + 2;
                to[2 * x] = (byte)((three + from[Math.Max(0, x - 1)]) >> 2);
                to[2 * x + 1] = (byte)((three + from[Math.Min(from.Length - 1, x + 1)]) >> 2);
            }
            return false;
        }

        static void Mix(ReadOnlySpan<byte> near, ReadOnlySpan<byte> far, bool isBlank, Span<byte> to)
        {
            if (isBlank) { to.Fill(255); return; }
            int x = 0;
            var two = Vector128.Create((ushort)2);
            for (; x <= to.Length - Vector128<byte>.Count; x += Vector128<byte>.Count)
            {
                var (a, b) = (Vector128.Create(near[x..]), Vector128.Create(far[x..]));
                var low = (Vector128.WidenLower(a) * 3 + Vector128.WidenLower(b) + two) >>> 2;
                var high = (Vector128.WidenUpper(a) * 3 + Vector128.WidenUpper(b) + two) >>> 2;
                Vector128.Narrow(low, high).CopyTo(to[x..]);
            }
            for (; x < to.Length; x++) to[x] = (byte)((3 * near[x] + far[x] + 2) >> 2);
        }
    }
}
