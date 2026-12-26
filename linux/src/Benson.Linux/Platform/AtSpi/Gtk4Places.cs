using System.Collections.Concurrent;
using Benson.Core.Models;

namespace Benson.Linux.Platform.AtSpi;

/// <summary>
/// Where the parts of GTK 4 apps are on screen. Such an app says of everything only where it is in its window, and of what
/// is in an open menu or list where it would be if that lay in the window as well, while it is an X window of its own.
/// A reading finds out where each part really is and leaves it here, so that a single one can be asked for later.
/// </summary>
/// <param name="originOf">Where the content of an X window starts on screen, or null when the window is not on screen.</param>
internal sealed class Gtk4Places(Func<nuint, PointD?> originOf)
{
    /// <summary>The X window that a part is in, how far it lies there from where the app says, and how many pixels one unit of the app is.</summary>
    public readonly record struct Home(nuint Window, double X, double Y, int Scale)
    {
        /// <summary>
        /// A field for a number has "-" and "+" at its end, which the app does not mention. Each is about as wide as the field
        /// is high, and the middle of the whole is often one of them.
        /// </summary>
        public bool IsForNumber { get; init; }

        public RectD OnScreen(RectD told, PointD origin)
        {
            double width = IsForNumber && told.Width > told.Height * 2.5 ? told.Width - told.Height * 2 : told.Width;
            return new(origin.X + (told.X + X) * Scale, origin.Y + (told.Y + Y) * Scale, width * Scale, told.Height * Scale);
        }
    }

    /// <summary>The home of what is on screen, but nobody knows where.</summary>
    public static readonly Home Nowhere = new(0, 0, 0, 1);

    private const int Most = 20_000;
    private const int LargestScale = 4;
    private readonly ConcurrentDictionary<AtspiRef, Home> _homes = new();
    private readonly ConcurrentDictionary<string, Home> _fronts = new(StringComparer.Ordinal);

    public void Put(AtspiRef part, Home home)
    {
        if (_homes.Count >= Most) _homes.Clear();
        _homes[part] = home;
    }

    /// <summary>The app's window that is in use. What nobody has placed yet is in this one.</summary>
    public void PutFront(AtspiRef frame, Home home)
    {
        Put(frame, home);
        _fronts[frame.Bus] = home;
    }

    public Home? HomeOf(AtspiRef part) => _homes.TryGetValue(part, out var home) || _fronts.TryGetValue(part.Bus, out home) ? home : null;

    public PointD? OriginOf(nuint window) => originOf(window);

    /// <summary>The place on screen of a part that says to be at <paramref name="told"/>. Null when that is not known or its window has closed.</summary>
    public RectD? OnScreen(AtspiRef part, RectD told) =>
        HomeOf(part) is { } home && originOf(home.Window) is { } origin ? home.OnScreen(told, origin) : null;

    /// <summary>How many pixels one unit of the app is when a window of the size it tells is as large as this one on screen. 0 when it is another window.</summary>
    public static int ScaleOf(RectD told, RectD onScreen)
    {
        const double near = 2;
        for (int scale = 1; scale <= LargestScale; scale++)
            if (Math.Abs(told.Width * scale - onScreen.Width) <= near * scale && Math.Abs(told.Height * scale - onScreen.Height) <= near * scale) return scale;
        return 0;
    }
}
