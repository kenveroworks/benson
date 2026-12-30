using Benson.Core.Models;

namespace Benson.Core.Ink;

/// <summary>Keeps the page of one screen between redraws: what is behind it is looked at once, when something new is drawn.</summary>
public sealed class InkPageStore
{
    private IReadOnlyList<HUDDrawing> _items = [];
    private SizeD _screen;

    public InkPage Page { get; private set; } = InkPage.Empty;

    /// <summary>Where the same drawing was before it was moved, seen from where it is now. It slides from there.</summary>
    public PointD CameFrom { get; private set; }

    /// <summary>The parameters are those of <see cref="InkPage.Compose"/>.</summary>
    /// <returns>False when nothing has changed, so that what is being drawn goes on.</returns>
    public bool Update(IReadOnlyList<HUDDrawing> items, SizeD screen, Func<string, double, SizeD> textSize, Func<RectD, double?> luminance, RectD? bar = null)
    {
        bool isSameScreen = screen == _screen;
        if (isSameScreen && items.SequenceEqual(_items)) return false;
        bool isSame = isSameScreen && items.Count > 0 && items.Select(item => item.Id).SequenceEqual(_items.Select(item => item.Id));
        // What the user drags is there already and does not slide.
        bool isMoved = isSame && items.Zip(_items).Any(pair => (pair.First.X, pair.First.Y) != (pair.Second.X, pair.Second.Y));
        CameFrom = isMoved ? new PointD(_items[0].Placed.X - items[0].Placed.X, _items[0].Placed.Y - items[0].Placed.Y) : PointD.Zero;
        Page = InkPage.Compose(items, screen, isSameScreen ? _items.Select(item => item.Id).ToHashSet() : null, textSize, luminance, bar, isSame && !isMoved ? Page.Aside : null,
            isSameScreen && items.Any(item => _items.Any(old => old.Id == item.Id)) ? Page.IsAsAsked : null);
        (_items, _screen) = ([.. items], screen);
        return true;
    }
}
