using Benson.Core.State;
using Wpf = System.Windows;
using WpfMedia = System.Windows.Media;

namespace Benson.Windows.UI;

/// <summary>The icon of a page or a feature in Settings: its sign on a coloured tile, with Benson's rings behind it (see <see cref="SettingsLook"/>).</summary>
internal sealed class SettingsIcon : Wpf.FrameworkElement
{
    private static readonly Dictionary<string, WpfMedia.Geometry> Shapes = [];

    private readonly SettingsLook.Icon? _icon;

    public SettingsIcon(string id, double size)
    {
        _icon = SettingsLook.Shared.Icons.GetValueOrDefault(id);
        Width = Height = size;
        IsHitTestVisible = false;
    }

    protected override void OnRender(WpfMedia.DrawingContext context)
    {
        if (_icon is not { } icon) return;
        double size = ActualWidth, unit = size / SettingsLook.Side, corner = size * SettingsLook.Corner;
        var tone = SettingsLook.Shared.Tones[icon.Tone];
        var tile = new Wpf.Rect(0, 0, size, size);
        context.PushClip(new WpfMedia.RectangleGeometry(tile, corner, corner));
        context.DrawRectangle(WpfHelpers.HexBrush(tone[0]), null, tile);
        var middle = new Wpf.Point(SettingsLook.RingsAt * unit, SettingsLook.RingsAt * unit);
        foreach (var (radius, color, opacity) in SettingsLook.Rings)
            context.DrawEllipse(new WpfMedia.SolidColorBrush(WpfHelpers.HexBrush(tone[color]).Color) { Opacity = opacity }, null, middle, radius * unit, radius * unit);
        double scale = unit * SettingsLook.Share, edge = (size - SettingsLook.Side * scale) / 2;
        context.PushTransform(new WpfMedia.MatrixTransform(scale, 0, 0, scale, edge, edge));
        foreach (var layer in icon.Layers)
        {
            var color = WpfHelpers.HexBrush(SettingsLook.Shared.ColorOf(icon, layer));
            var pen = layer.Width is { } width
                ? new WpfMedia.Pen(color, width) { StartLineCap = WpfMedia.PenLineCap.Round, EndLineCap = WpfMedia.PenLineCap.Round, LineJoin = WpfMedia.PenLineJoin.Round }
                : null;
            context.DrawGeometry(pen is null ? color : null, pen, ShapeOf(layer.Path));
        }
        context.Pop();
        context.Pop();
    }

    private static WpfMedia.Geometry ShapeOf(string path)
    {
        // "F1": a shape inside another fills it, as on the Mac.
        if (!Shapes.TryGetValue(path, out var shape)) Shapes[path] = shape = WpfHelpers.Freeze(WpfMedia.Geometry.Parse("F1 " + path));
        return shape;
    }
}
