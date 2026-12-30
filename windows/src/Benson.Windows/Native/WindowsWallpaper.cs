using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Benson.Core.Images;

namespace Benson.Windows.Native;

/// <summary>The picture on the desktop.</summary>
internal sealed class WindowsWallpaper : IWallpaper
{
    /// <summary>What the desktop is painted from: the right way up, and also there when the picture changes every day.</summary>
    private static string Painted => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Themes", "TranscodedWallpaper");

    public Task<byte[]?> NowAsync(CancellationToken ct) => Task.Run(() => Its(static d => FileNow(d)) is { Length: > 0 } file ? Read(Painted) ?? Read(file) : null, ct);

    public bool Put(string file) => Its(d =>
    {
        if (d.SetWallpaper(null, file) < 0) return "";
        d.SetPosition(Fill);
        return file;
    }) == file;

    private static string? Its(Func<IDesktopWallpaper, string?> what)
    {
        object? made = null;
        try
        {
            made = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"), throwOnError: true)!);
            return made is IDesktopWallpaper wallpaper ? what(wallpaper) : null;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException) { return null; }
        finally { if (made is not null) Marshal.ReleaseComObject(made); }
    }

    /// <summary>The same on all displays, else the one on the first. Empty for a plain colour.</summary>
    private static string? FileNow(IDesktopWallpaper wallpaper)
    {
        if (wallpaper.GetWallpaper(null, out string? all) >= 0 && all is { Length: > 0 }) return all;
        return wallpaper.GetMonitorDevicePathAt(0, out string? first) >= 0 && first is { Length: > 0 } && wallpaper.GetWallpaper(first, out string? its) >= 0 ? its : null;
    }

    /// <summary>No larger than it has to be.</summary>
    internal static byte[]? Read(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            BitmapSource picture = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            double scale = Math.Min(1, (double)IWallpaper.LongestSide / Math.Max(picture.PixelWidth, picture.PixelHeight));
            if (scale < 1) picture = new TransformedBitmap(picture, new ScaleTransform(scale, scale));
            var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using var made = new MemoryStream();
            encoder.Save(made);
            return made.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or COMException or ArgumentException) { return null; }
    }

    private const int Fill = 4;

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        [PreserveSig] int SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] string file);
        [PreserveSig] int GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitor, [MarshalAs(UnmanagedType.LPWStr)] out string? file);
        [PreserveSig] int GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string? monitor);
        void _VtblGap0_4();
        [PreserveSig] int SetPosition(int position);
    }
}
