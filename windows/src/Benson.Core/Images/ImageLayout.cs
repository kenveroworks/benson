using Benson.Core.Models;
using Benson.Core.State;

namespace Benson.Core.Images;

/// <summary>Where the image's window goes, in pixels, and how large the picture in it is, in points.</summary>
public readonly record struct ImagePlace(RectD Window, SizeD Picture);

/// <summary>The sizes of an image's card, the same as on the Mac (ImageCard.swift), in points.</summary>
public static class ImageLayout
{
    public const double Width = 424, Inset = 12, Header = 46, Field = 36, Note = 15, Corner = 26, PictureCorner = 14;
    /// <summary>The words box and the line under it, with the gaps around them.</summary>
    public const double Footer = 10 + Field + 8 + Note + 12;
    /// <summary>Between the bar and the card that hangs from it.</summary>
    public const double Gap = 12;
    private const double Highest = 380, Lowest = 120, NarrowestLarge = 520;
    /// <summary>While there is no image yet.</summary>
    public static readonly SizeD Waiting = new(4, 3);

    /// <summary>As large as fits in the room, with the same proportions.</summary>
    public static SizeD Fit(SizeD size, SizeD room)
    {
        if (size.Width <= 0 || size.Height <= 0 || room.Width <= 0 || room.Height <= 0) return room;
        double scale = Math.Min(room.Width / size.Width, room.Height / size.Height);
        return new SizeD(Math.Round(size.Width * scale), Math.Round(size.Height * scale));
    }

    /// <param name="picture">Its own size. Null while there is none.</param>
    public static ImagePlace Place(ImageForm form, SizeD? picture, TopBarPlace at)
    {
        var (screen, size, scale) = (at.Screen, picture ?? Waiting, at.Screen.Scale);
        var work = screen.WorkArea;
        if (form == ImageForm.Full) return new ImagePlace(screen.Frame, Fit(size, new SizeD(screen.Frame.Width / scale, screen.Frame.Height / scale)));
        if (form == ImageForm.Large)
        {
            // In the middle of the display, with room to see what lies around it.
            var large = Fit(size, new SizeD(work.Width / scale * 0.78 - 2 * Inset, Math.Max(Lowest, work.Height / scale * 0.86 - Header - Footer)));
            double wide = Math.Max(NarrowestLarge, large.Width + 2 * Inset) * scale, high = (Header + large.Height + Footer) * scale;
            return new ImagePlace(Rounded(work.MidX - wide / 2, work.MidY - high / 2, wide, high), large);
        }
        // A bar that was dragged down leaves less room.
        double room = (at.OpensAbove ? at.WithList.Top - work.Top : work.Bottom - at.WithList.Bottom) / scale - Gap - TopBarGeometry.EdgeMargin - Header - Footer;
        var small = Fit(size, new SizeD(Width - 2 * Inset, Math.Clamp(room, Lowest, Highest)));
        double width = Width * scale, height = (Header + small.Height + Footer) * scale, edge = TopBarGeometry.EdgeMargin * scale;
        double x = Math.Max(work.Left + edge, Math.Min(at.Bar.MidX - width / 2, work.Right - edge - width));
        double y = at.OpensAbove ? at.WithList.Top - Gap * scale - height : at.WithList.Bottom + Gap * scale;
        return new ImagePlace(Rounded(x, y, width, height), small);
    }

    /// <summary>What a click on the picture makes of it.</summary>
    public static ImageForm AfterClick(ImageForm form) => form == ImageForm.Large ? ImageForm.Full : ImageForm.Large;

    private static RectD Rounded(double x, double y, double width, double height) => new(Math.Round(x), Math.Round(y), Math.Round(width), Math.Round(height));
}

/// <summary>The signs on the card's buttons, 10 by 10, drawn as lines.</summary>
public static class ImageSigns
{
    public const string Close = "M 0,0 L 10,10 M 10,0 L 0,10", Before = "M 3.2,0.6 L 0.4,3.4 L 3.2,6.2 M 0.4,3.4 L 6.6,3.4 A 3,3 0 0 1 6.6,9.4 L 2.8,9.4",
        Smaller = "M 6,0 L 6,4 L 10,4 M 4,10 L 4,6 L 0,6", Bigger = "M 6,0 L 10,0 L 10,4 M 4,10 L 0,10 L 0,6",
        Save = "M 5,0 L 5,6.6 M 1.8,3.6 L 5,6.8 L 8.2,3.6 M 0.4,10 L 9.6,10", Folder = "M 0,1 L 3.6,1 L 5,2.6 L 10,2.6 L 10,9 L 0,9 Z", Send = "M 5,9.6 L 5,0.6 M 1.2,4.4 L 5,0.6 L 8.8,4.4";
}
