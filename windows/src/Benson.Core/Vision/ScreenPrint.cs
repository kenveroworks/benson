using Benson.Core.Models;

namespace Benson.Core.Vision;

/// <summary>
/// A light copy of the screen, every fourth pixel in grey, taken many times a second while Benson waits. Two of them tell
/// where something moved. A blinking caret is too small to count.
/// </summary>
public sealed class ScreenPrint
{
    private const int Step = 4;
    private const int TilePixels = 60;
    private const int MinDifference = 20;
    private const int MinSamples = 8;

    private readonly byte[] _grey;
    private readonly int _columns, _rows;
    private readonly RectD _bounds;
    private readonly IReadOnlyList<RectD> _leftOut;

    private ScreenPrint(byte[] grey, int columns, int rows, RectD bounds, IReadOnlyList<RectD> leftOut) => (_grey, _columns, _rows, _bounds, _leftOut) = (grey, columns, rows, bounds, leftOut);

    /// <param name="bounds">Where this picture is on the desktop.</param>
    /// <param name="leftOut">Places that are not looked at: Benson's own windows, and those that are hidden from it.</param>
    public static ScreenPrint? Of(ReadOnlySpan<byte> bgra, int width, int height, int stride, RectD bounds, IReadOnlyList<RectD>? leftOut = null)
    {
        int columns = width / Step, rows = height / Step;
        if (columns < 1 || rows < 1 || bgra.Length < (long)(rows * Step - 1) * stride + width * 4L - Step * 4L) return null;
        var grey = new byte[columns * rows];
        for (int y = 0, i = 0; y < rows; y++)
        {
            var line = bgra.Slice(y * Step * stride, columns * Step * 4);
            for (int x = 0; x < line.Length; x += Step * 4) grey[i++] = (byte)((line[x] + 2 * line[x + 1] + line[x + 2]) >> 2);
        }
        return new ScreenPrint(grey, columns, rows, bounds, leftOut ?? []);
    }

    /// <summary>
    /// The places, in tiles of 60 by 60 pixels, that look different in <paramref name="other"/>. Everything when the two
    /// do not show the same screen. A place that either of them leaves out never counts, so a window of Benson's own that
    /// opens or closes is no movement.
    /// </summary>
    public List<RectD> MovedSince(ScreenPrint other)
    {
        if (other._columns != _columns || other._rows != _rows || other._bounds != _bounds) return [_bounds];
        var moved = new List<RectD>();
        const int tile = TilePixels / Step;
        double scaleX = _bounds.Width / (_columns * Step), scaleY = _bounds.Height / (_rows * Step);
        for (int top = 0; top < _rows; top += tile)
        {
            int height = Math.Min(tile, _rows - top);
            if (_grey.AsSpan(top * _columns, height * _columns).SequenceEqual(other._grey.AsSpan(top * _columns, height * _columns))) continue;
            for (int left = 0; left < _columns; left += tile)
            {
                int width = Math.Min(tile, _columns - left), different = 0;
                for (int y = top; y < top + height && different < MinSamples; y++)
                {
                    int at = y * _columns + left;
                    for (int x = at; x < at + width; x++)
                        if (Math.Abs(_grey[x] - other._grey[x]) > MinDifference) different++;
                }
                if (different < MinSamples) continue;
                var place = new RectD(_bounds.X + left * Step * scaleX, _bounds.Y + top * Step * scaleY, width * Step * scaleX, height * Step * scaleY);
                if (!_leftOut.Any(place.Intersects) && !other._leftOut.Any(place.Intersects)) moved.Add(place);
            }
        }
        return moved;
    }
}
