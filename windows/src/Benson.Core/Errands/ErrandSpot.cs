using System.Globalization;
using Benson.Core.Models;

namespace Benson.Core.Errands;

/// <summary>
/// Where the user has put the card of the background browser, and how wide it is. The place is kept as the distance from the
/// nearest corner of the screen: the card grows and shrinks with what it says, and only its far side moves then. All of it in
/// points, with Y down.
/// </summary>
public sealed record ErrandSpot
{
    public const double UsualWidth = 312;
    public const double Narrowest = 220;
    private const double Margin = 16;
    /// <summary>So much of it always stays on the screen when it was pushed over an edge.</summary>
    internal static readonly SizeD Handle = new(90, 34);

    public double Width { get; init; } = UsualWidth;
    internal bool IsRight { get; init; } = true;
    internal bool IsTop { get; init; }
    /// <summary>From that corner into the screen, below zero for a card that hangs over the edge.</summary>
    internal SizeD Inset { get; init; } = new(Margin, Margin);
    /// <summary>The screen it is on (<c>TopBarScreen.Key</c>). Null: the one in use.</summary>
    public string? Display { get; init; }

    /// <summary>After the user has put it at <paramref name="frame"/>.</summary>
    public static ErrandSpot At(RectD frame, double width, RectD screen, string? display)
    {
        bool isRight = frame.MidX > screen.MidX, isTop = frame.MidY < screen.MidY;
        return new ErrandSpot
        {
            Width = width, Display = display, IsRight = isRight, IsTop = isTop,
            Inset = new SizeD(isRight ? screen.Right - frame.Right : frame.Left - screen.Left, isTop ? frame.Top - screen.Top : screen.Bottom - frame.Bottom)
        };
    }

    /// <param name="isWhole">All of it has to be seen, as when it asks something.</param>
    public RectD Frame(SizeD size, RectD screen, bool isWhole = false)
    {
        double Place(double wanted, double length, double low, double high, bool hangs, double handle) =>
            hangs && !isWhole ? Math.Min(Math.Max(wanted, low - length + handle), high - handle) : Math.Max(Math.Min(wanted, high - length), low);
        double x = IsRight ? screen.Right - Inset.Width - size.Width : screen.Left + Inset.Width;
        double y = IsTop ? screen.Top + Inset.Height : screen.Bottom - Inset.Height - size.Height;
        return new RectD(
            Place(x, size.Width, screen.Left, screen.Right, Inset.Width < 0, Handle.Width),
            Place(y, size.Height, screen.Top, screen.Bottom, Inset.Height < 0, Handle.Height), size.Width, size.Height);
    }

    /// <summary>For the settings file: "312,right,bottom,16,16,the display".</summary>
    public string Written => string.Create(CultureInfo.InvariantCulture, $"{Width},{(IsRight ? "right" : "left")},{(IsTop ? "top" : "bottom")},{Inset.Width},{Inset.Height},{Display}");

    public static ErrandSpot Read(string? written)
    {
        // The name of a display may have commas in it.
        string[] parts = (written ?? string.Empty).Split(',', 6);
        static bool IsNumber(string text, out double number) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
        if (parts.Length != 6 || !IsNumber(parts[0], out double width) || !IsNumber(parts[3], out double across) || !IsNumber(parts[4], out double along)) return new ErrandSpot();
        return new ErrandSpot
        {
            Width = Math.Max(Narrowest, width), IsRight = parts[1] == "right", IsTop = parts[2] == "top", Inset = new SizeD(across, along), Display = parts[5].Length > 0 ? parts[5] : null
        };
    }
}

/// <summary>The sides of the card that move while the user pulls at its edge or corner.</summary>
[Flags]
public enum ErrandEdge
{
    None = 0,
    Left = 1,
    Right = 2,
    Top = 4,
    Bottom = 8
}

public static class ErrandEdges
{
    /// <summary>How far a side and a corner reach into the card. The buttons on it begin further in.</summary>
    private const double Thickness = 10, Corner = 16;
    /// <summary>So far along a side it is still the corner.</summary>
    private const double Reach = 32;

    /// <summary>
    /// What the mouse takes hold of at <paramref name="point"/>, or nothing. A corner reaches further in than a side, because
    /// the card is round there.
    /// </summary>
    /// <param name="size">The card's.</param>
    public static ErrandEdge At(PointD point, SizeD size)
    {
        double left = point.X, right = size.Width - point.X, top = point.Y, bottom = size.Height - point.Y;
        double x = Math.Min(left, right), y = Math.Min(bottom, top);
        bool isCorner = (x < Corner && y < Corner) || (Math.Min(x, y) < Thickness && Math.Max(x, y) < Reach);
        var edge = ErrandEdge.None;
        if (isCorner || x < Thickness) edge |= left < right ? ErrandEdge.Left : ErrandEdge.Right;
        if (isCorner || y < Thickness) edge |= bottom < top ? ErrandEdge.Bottom : ErrandEdge.Top;
        return edge;
    }

    /// <summary>
    /// How wide the card is while it is pulled. The picture keeps its shape: <paramref name="words"/> is the height of
    /// everything around it, <paramref name="ratio"/> its width for one point of height.
    /// </summary>
    public static double Width(this ErrandEdge edge, RectD start, SizeD pulledBy, double words, double ratio, RectD screen)
    {
        double across = edge.HasFlag(ErrandEdge.Right) ? pulledBy.Width : edge.HasFlag(ErrandEdge.Left) ? -pulledBy.Width : 0;
        double along = edge.HasFlag(ErrandEdge.Bottom) ? pulledBy.Height * ratio : edge.HasFlag(ErrandEdge.Top) ? -pulledBy.Height * ratio : 0;
        // A corner follows the direction that the mouse went further in.
        double more = Math.Abs(across) < Math.Abs(along) ? along : across;
        double widest = Math.Max(ErrandSpot.Narrowest, Math.Min(screen.Width, (screen.Height - words) * ratio));
        return Math.Round(Math.Min(Math.Max(start.Width + more, ErrandSpot.Narrowest), widest), MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// <paramref name="start"/> in another size, with the side across from the pulled one where it was. Where neither side of a
    /// direction is pulled, the one nearer to the edge of the screen stays.
    /// </summary>
    public static RectD Settled(this ErrandEdge edge, RectD start, SizeD size, RectD screen)
    {
        bool keepsRight = edge.HasFlag(ErrandEdge.Left) || (!edge.HasFlag(ErrandEdge.Right) && start.MidX > screen.MidX);
        bool keepsTop = edge.HasFlag(ErrandEdge.Bottom) || (!edge.HasFlag(ErrandEdge.Top) && start.MidY < screen.MidY);
        return new RectD(keepsRight ? start.Right - size.Width : start.Left, keepsTop ? start.Top : start.Bottom - size.Height, size.Width, size.Height);
    }
}

/// <summary>Shows that the card can be pulled larger, in the corner that moves then.</summary>
/// <param name="IsLeft">In the left corner, for a card that stands on the right of the screen and grows to the left.</param>
public sealed record ErrandCorner(bool IsLeft, bool IsTop)
{
    /// <summary>The card is as round as this, and the mark is drawn in a square of it.</summary>
    public const double Size = 18;
    private const double Inside = 6;

    /// <summary>An arc along the round corner, as both systems draw one.</summary>
    public string Lines
    {
        get
        {
            const double from = 8 * Math.PI / 180;
            double far = Size - ((Size - Inside) * Math.Cos(from)), near = Size - ((Size - Inside) * Math.Sin(from));
            double X(double x) => IsLeft ? x : Size - x;
            double Y(double y) => IsTop ? y : Size - y;
            return string.Create(CultureInfo.InvariantCulture, $"M {X(far):0.###},{Y(near):0.###} A 12,12 0 0 {(IsLeft == IsTop ? 1 : 0)} {X(near):0.###},{Y(far):0.###}");
        }
    }
}

/// <summary>When the cards are only a line each. A question opens them up, and after the answer they are what the user made of them.</summary>
public sealed class ErrandFolding
{
    /// <summary>It opened up for a question by itself.</summary>
    private bool _isOpenForNow;
    /// <summary>The question that the user has put away.</summary>
    private string? _putAway;

    public bool IsFolded { get; private set; }

    /// <param name="question">What is asked at this moment, if anything is.</param>
    public void User(bool folds, string? question) => (IsFolded, _isOpenForNow, _putAway) = (folds, false, folds ? question : null);

    public void Asks(string? question)
    {
        if (question is null)
        {
            if (_isOpenForNow) IsFolded = true;
            (_isOpenForNow, _putAway) = (false, null);
        }
        else if (IsFolded && question != _putAway) (IsFolded, _isOpenForNow) = (false, true);
    }
}
