using System.Runtime.InteropServices;
using Benson.Core.Models;

namespace Benson.Windows.Hands;

/// <summary>Copies the screen into the same piece of memory again and again, for looking many times a second whether something moves.</summary>
internal sealed unsafe class ScreenReader : IDisposable
{
    private const uint SourceCopy = 0x00CC0020;

    private IntPtr _screen, _memory, _picture, _before;
    private byte* _pixels;

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>Blue, green, red and one unused byte for each pixel, from the top left. Valid until the next reading.</summary>
    public ReadOnlySpan<byte> Pixels => new(_pixels, Width * Height * 4);

    public bool Read(RectD place)
    {
        int width = (int)place.Width, height = (int)place.Height;
        if (width <= 0 || height <= 0) return false;
        if (width != Width || height != Height)
        {
            Dispose();
            _screen = GetDC(IntPtr.Zero);
            _memory = CreateCompatibleDC(_screen);
            var header = new BITMAPINFOHEADER { Size = sizeof(BITMAPINFOHEADER), Width = width, Height = -height, Planes = 1, BitCount = 32 };
            _picture = CreateDIBSection(_screen, ref header, 0, out _pixels, IntPtr.Zero, 0);
            if (_picture == IntPtr.Zero || _pixels == null)
            {
                Dispose();
                return false;
            }
            _before = SelectObject(_memory, _picture);
            (Width, Height) = (width, height);
        }
        bool copied = BitBlt(_memory, 0, 0, width, height, _screen, (int)place.X, (int)place.Y, SourceCopy);
        // What was drawn so far may still wait in a queue.
        GdiFlush();
        if (!copied) Dispose();
        return copied;
    }

    public void Dispose()
    {
        if (_before != IntPtr.Zero) SelectObject(_memory, _before);
        if (_picture != IntPtr.Zero) DeleteObject(_picture);
        if (_memory != IntPtr.Zero) DeleteDC(_memory);
        if (_screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, _screen);
        _before = _picture = _memory = _screen = IntPtr.Zero;
        _pixels = null;
        Width = Height = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER info, uint usage, out byte* pixels, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr what);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr what);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr to, int x, int y, int width, int height, IntPtr from, int fromX, int fromY, uint how);
}
