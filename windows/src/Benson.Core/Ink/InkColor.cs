using System.Globalization;

namespace Benson.Core.Ink;

/// <summary>The ink for one drawing: light on a dark background and dark on a light one. From 0 to 1.</summary>
public readonly record struct InkColor(double Red, double Green, double Blue)
{
    public InkColor(uint hex) : this((hex >> 16 & 255) / 255.0, (hex >> 8 & 255) / 255.0, (hex & 255) / 255.0) { }

    public double Luminance => 0.2126 * Red + 0.7152 * Green + 0.0722 * Blue;

    public InkColor MixedWith(InkColor other, double t) =>
        new(Red + (other.Red - Red) * t, Green + (other.Green - Green) * t, Blue + (other.Blue - Blue) * t);

    /// <summary>White or black, whichever shows up there. This is what Benson draws with unless a color was asked for.</summary>
    public static InkColor Main(bool onDark) => new(onDark ? 0xFFFFFFu : 0x111111u);

    /// <summary>What an animation lies on, so that it can be followed over any page: a sheet as dark or as light as the page.</summary>
    public static InkColor Paper(bool onDark) => new(onDark ? 0x1C1D21u : 0xFCFBF8u);
    public const double PaperStrength = 0.93;

    /// <summary>The color of a highlighter, which has to shine through.</summary>
    public static InkColor Highlighter(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "blue" or "cyan" or "sky" => new(0x7CC8FFu),
        "green" or "mint" => new(0x7CE38Bu),
        "orange" or "amber" => new(0xFFB347u),
        "red" or "coral" => new(0xFF7D75u),
        "purple" or "violet" => new(0xC49BFFu),
        "pink" or "magenta" => new(0xFF8FC4u),
        { } hex when hex.StartsWith('#') => Named(hex, onDark: true) ?? new InkColor(0xFFDD33u),
        _ => new(0xFFDD33u)
    };

    /// <param name="name">The name of a color, or #RRGGBB.</param>
    /// <returns>Null when it is neither.</returns>
    public static InkColor? Named(string? name, bool onDark)
    {
        string asked = (name ?? string.Empty).Trim().ToLowerInvariant();
        InkColor Pick(uint dark, uint light) => new(onDark ? dark : light);
        switch (asked)
        {
            case "": return null;
            case "blue" or "cyan" or "sky": return Pick(0x9BE0FF, 0x1673D8);
            case "green" or "mint": return Pick(0xA9F5C0, 0x178A4C);
            case "orange" or "amber": return Pick(0xFFD37A, 0xD9780A);
            case "yellow" or "gold": return Pick(0xFFE680, 0xB58100);
            case "red" or "coral": return Pick(0xFF9A94, 0xD63A32);
            case "purple" or "violet": return Pick(0xD3B8FF, 0x7A45D6);
            case "pink" or "magenta": return Pick(0xFFA9D2, 0xCF3E8C);
            case "white" or "black": return Main(onDark);
        }
        string digits = asked.Replace("#", string.Empty);
        if (digits.Length != 6 || !uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint hex)) return null;
        // The color that was asked for, moved only as far as it takes to see it.
        var color = new InkColor(hex);
        if (onDark && color.Luminance < 0.5) return color.MixedWith(new InkColor(0xFFFFFFu), 0.6 - color.Luminance);
        if (!onDark && color.Luminance > 0.4) return color.MixedWith(new InkColor(0x000000u), Math.Min(0.7, color.Luminance));
        return color;
    }
}
