using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>The icon of a page or a feature in Settings: its sign on a coloured tile, with Benson's rings behind it (see <see cref="SettingsLook"/>).</summary>
internal sealed class SettingsIcon : Control
{
    private static readonly Dictionary<string, Geometry> Shapes = [];

    private readonly SettingsLook.Icon? _icon;

    public SettingsIcon(string id, double size)
    {
        _icon = SettingsLook.Shared.Icons.GetValueOrDefault(id);
        Width = Height = size;
        IsHitTestVisible = false;
    }

    public override void Render(DrawingContext context)
    {
        if (_icon is not { } icon) return;
        double size = Bounds.Width, unit = size / SettingsLook.Side;
        var tone = SettingsLook.Shared.Tones[icon.Tone];
        var tile = new Rect(0, 0, size, size);
        using var clip = context.PushClip(new RoundedRect(tile, size * SettingsLook.Corner));
        context.FillRectangle(UiKit.Hex(tone[0]), tile);
        var middle = new Point(SettingsLook.RingsAt * unit, SettingsLook.RingsAt * unit);
        foreach (var (radius, color, opacity) in SettingsLook.Rings)
            context.DrawEllipse(new SolidColorBrush(Color.Parse(tone[color]), opacity), null, middle, radius * unit, radius * unit);
        double scale = unit * SettingsLook.Share, edge = (size - SettingsLook.Side * scale) / 2;
        using var place = context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(edge, edge));
        foreach (var layer in icon.Layers)
        {
            var color = UiKit.Hex(SettingsLook.Shared.ColorOf(icon, layer));
            var pen = layer.Width is { } width ? new Pen(color, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round) : null;
            context.DrawGeometry(pen is null ? color : null, pen, ShapeOf(layer.Path));
        }
    }

    private static Geometry ShapeOf(string path)
    {
        // "F1": a shape inside another fills it, as on the Mac.
        if (!Shapes.TryGetValue(path, out var shape)) Shapes[path] = shape = Geometry.Parse("F1 " + path);
        return shape;
    }
}
