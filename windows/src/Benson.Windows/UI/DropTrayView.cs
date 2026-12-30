using System.IO;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfImaging = System.Windows.Media.Imaging;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;

namespace Benson.Windows.UI;

/// <summary>
/// What lies on the bar, in rows next to it: pictures as pictures, everything else with its name. Pointing at one shows the X
/// that takes it away again (<see cref="BarDrop"/>).
/// </summary>
internal sealed class DropTrayView : WpfControls.Decorator
{
    private readonly BarDrop _drop;
    private IReadOnlyList<DroppedThing> _shown = [];
    private bool _isInUse;

    public DropTrayView(BarDrop drop)
    {
        _drop = drop;
        Margin = new Wpf.Thickness(0, 6, 0, 0);
        HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        Visibility = Wpf.Visibility.Collapsed;
        Wpf.Automation.AutomationProperties.SetName(this, "Dropped on the bar");
    }

    /// <param name="isInUse">They went along with a request: nothing to take away any more.</param>
    public void Show(IReadOnlyList<DroppedThing> items, bool isInUse)
    {
        Visibility = items.Count == 0 ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        if (isInUse == _isInUse && items.SequenceEqual(_shown)) return;
        (_shown, _isInUse) = (items, isInUse);
        var rows = new WpfControls.StackPanel();
        foreach (var row in BarDrop.Rows(items))
        {
            var line = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, HorizontalAlignment = Wpf.HorizontalAlignment.Center, Margin = new Wpf.Thickness(0, rows.Children.Count == 0 ? 0 : BarDrop.Gap, 0, 0) };
            foreach (var item in row)
            {
                var tile = Tile(item);
                tile.Margin = new Wpf.Thickness(line.Children.Count == 0 ? 0 : BarDrop.Gap, 0, 0, 0);
                line.Children.Add(tile);
            }
            rows.Children.Add(line);
        }
        Child = rows;
    }

    private WpfControls.Grid Tile(DroppedThing item)
    {
        var picture = item.IsPicture ? Small(item.Path!, (int)BarDrop.Tile * 3) : null;
        var shape = new Wpf.CornerRadius(13);
        // The ring lies on top, so that a picture has it too.
        var face = new WpfControls.Border
        {
            CornerRadius = shape,
            Background = picture is null ? WpfHelpers.BlackBrush : new WpfMedia.ImageBrush(picture) { Stretch = WpfMedia.Stretch.UniformToFill },
            Child = picture is not null ? null : item.IsPicture ? Sign(item) : Named(item)
        };
        var ring = new WpfControls.Border { CornerRadius = shape, BorderThickness = new Wpf.Thickness(0.85), BorderBrush = WpfHelpers.HexBrush("#29FFFFFF"), IsHitTestVisible = false };
        var remove = WpfHelpers.MakeModernButton(
            new WpfControls.TextBlock { Text = "\u2715", FontSize = 7.5, FontWeight = Wpf.FontWeights.Bold, Foreground = WpfHelpers.WhiteBrush },
            () => _drop.Remove(item.Id), cornerRadius: 8.5, padding: new Wpf.Thickness(0), background: WpfHelpers.HexBrush("#FF454545"),
            hoverBackground: WpfHelpers.HexBrush("#FF5E5E5E"), borderBrush: WpfHelpers.HexBrush("#33FFFFFF"), focusable: false);
        (remove.Width, remove.Height) = (17, 17);
        remove.HorizontalAlignment = Wpf.HorizontalAlignment.Right;
        remove.VerticalAlignment = Wpf.VerticalAlignment.Top;
        remove.Margin = new Wpf.Thickness(0, 3.5, 3.5, 0);
        remove.Cursor = WpfInput.Cursors.Hand;
        remove.ToolTip = "Remove";
        remove.Opacity = 0;
        Wpf.Automation.AutomationProperties.SetName(remove, $"Remove {item.Name}");
        var tile = new WpfControls.Grid { Width = BarDrop.WidthOf(item), Height = BarDrop.Tile, ToolTip = item.Name, Children = { face, ring, remove } };
        if (_isInUse)
        {
            tile.Children.Remove(remove);
            tile.Children.Add(new WpfControls.Border { CornerRadius = shape, Background = WpfHelpers.HexBrush("#66000000"), IsHitTestVisible = false });
        }
        tile.MouseEnter += (_, _) => remove.Opacity = 1;
        tile.MouseLeave += (_, _) => remove.Opacity = 0;
        return tile;
    }

    private static WpfControls.DockPanel Named(DroppedThing item)
    {
        WpfControls.TextBlock Line(string text, double size, string color) => new()
        {
            Text = text, FontSize = size, Foreground = WpfHelpers.HexBrush(color), TextTrimming = Wpf.TextTrimming.CharacterEllipsis
        };
        var icon = Sign(item);
        icon.Margin = new Wpf.Thickness(8, 0, 9, 0);
        WpfControls.DockPanel.SetDock(icon, WpfControls.Dock.Left);
        var title = Line(item.Title, 11.5, "#F2FFFFFF");
        title.FontWeight = Wpf.FontWeights.SemiBold;
        return new WpfControls.DockPanel
        {
            Children =
            {
                icon,
                new WpfControls.StackPanel { VerticalAlignment = Wpf.VerticalAlignment.Center, Margin = new Wpf.Thickness(0, 0, 10, 0), Children = { title, Line(item.Kind, 10, "#8CFFFFFF") } }
            }
        };
    }

    /// <summary>The sign of a kind of file on its color, as people know them: a PDF is red, a table green.</summary>
    private static WpfControls.Border Sign(DroppedThing item)
    {
        var (glyph, color) = item.Path is null ? ("\uE8E4", "#FF3A9BFF") : Directory.Exists(item.Path) ? ("\uE8B7", "#FF3A9BFF")
            : Path.GetExtension(item.Path).ToLowerInvariant() switch
            {
                ".pdf" => ("\uEA90", "#FFF2504B"),
                ".xlsx" or ".xls" or ".ods" or ".csv" or ".tsv" or ".numbers" => ("\uE8A9", "#FF2FA866"),
                ".pptx" or ".ppt" or ".odp" or ".key" => ("\uE786", "#FFF08A24"),
                ".mp3" or ".wav" or ".m4a" or ".flac" or ".ogg" or ".aac" or ".wma" => ("\uE8D6", "#FFE4539B"),
                ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm" or ".wmv" => ("\uE714", "#FF8B5CF6"),
                ".cs" or ".js" or ".ts" or ".py" or ".swift" or ".java" or ".c" or ".cpp" or ".h" or ".go" or ".rs" or ".html" or ".css" or ".json" or ".xml" or ".ps1" or ".sh"
                    => ("\uE943", "#FF5B6472"),
                ".zip" or ".7z" or ".rar" or ".gz" or ".tar" => ("\uE7B8", "#FF5B6472"),
                _ => item.IsPicture ? ("\uE91B", "#FF3A9BFF") : ("\uE8A5", "#FF3A9BFF")
            };
        return new WpfControls.Border
        {
            Width = 30, Height = 30, CornerRadius = new Wpf.CornerRadius(8), Background = WpfHelpers.HexBrush(color),
            HorizontalAlignment = Wpf.HorizontalAlignment.Center, VerticalAlignment = Wpf.VerticalAlignment.Center,
            Child = new WpfControls.TextBlock
            {
                Text = glyph, FontFamily = new WpfMedia.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, Foreground = WpfHelpers.WhiteBrush,
                HorizontalAlignment = Wpf.HorizontalAlignment.Center, VerticalAlignment = Wpf.VerticalAlignment.Center
            }
        };
    }

    // ---------------- what was dropped ----------------

    public static bool Takes(Wpf.IDataObject data) =>
        data.GetDataPresent(Wpf.DataFormats.FileDrop) || data.GetDataPresent(VirtualFile) || data.GetDataPresent(Wpf.DataFormats.Bitmap) || data.GetDataPresent(Wpf.DataFormats.UnicodeText);

    public static IReadOnlyList<DroppedThing> Things(Wpf.IDataObject data)
    {
        if (data.GetData(Wpf.DataFormats.FileDrop) is string[] { Length: > 0 } paths) return [.. paths.Take(BarDrop.Most).Select(DroppedThing.File)];
        // A picture out of a web page has its address with it: the picture is what was meant.
        if ((FromAnApp(data) ?? FromBitmap(data)) is { } file) return [DroppedThing.File(file)];
        return DroppedThing.Words(data.GetData(Wpf.DataFormats.UnicodeText) as string) is { } words ? [words] : [];
    }

    private const string VirtualFile = "FileGroupDescriptorW";

    /// <summary>Browsers and mail programs hand over a file that is on no disk yet: its name in one place, its contents in another.</summary>
    private static string? FromAnApp(Wpf.IDataObject data)
    {
        try
        {
            if (data.GetData(VirtualFile) is not MemoryStream about || data.GetData("FileContents") is not MemoryStream { Length: > 0 } contents) return null;
            byte[] bytes = about.ToArray();
            // The number of files, then for each a record with its name at byte 72, 260 characters long.
            if (bytes.Length < 4 + 72 + 520) return null;
            string name = System.Text.Encoding.Unicode.GetString(bytes, 4 + 72, 520).Split('\0')[0];
            name = string.Concat(Path.GetFileName(name).Split(Path.GetInvalidFileNameChars()));
            return Keep(name.Length == 0 ? "File" : name, contents.ToArray());
        }
        catch (Exception) { return null; }
    }

    private static string? FromBitmap(Wpf.IDataObject data)
    {
        try
        {
            if (data.GetData(Wpf.DataFormats.Bitmap, true) is not WpfImaging.BitmapSource source) return null;
            var encoder = new WpfImaging.PngBitmapEncoder { Frames = { WpfImaging.BitmapFrame.Create(source) } };
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return Keep("Picture.png", stream.ToArray());
        }
        catch (Exception) { return null; }
    }

    /// <summary>Emptied each time Benson starts, so nothing piles up.</summary>
    private static readonly Lazy<string> Place = new(() =>
    {
        string folder = Path.Combine(Path.GetTempPath(), "Benson Drops");
        try { Directory.Delete(folder, recursive: true); } catch (Exception) { }
        return folder;
    });

    private static string Keep(string name, byte[] contents)
    {
        string folder = Path.Combine(Place.Value, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        File.WriteAllBytes(path, contents);
        return path;
    }

    // ---------------- pictures ----------------

    /// <summary>For the AI. Works on any thread.</summary>
    public static BarDrop.Picture? ForTheModel(string path, int side)
    {
        if (Small(path, side) is not { } small) return null;
        var encoder = new WpfImaging.JpegBitmapEncoder { QualityLevel = 82, Frames = { WpfImaging.BitmapFrame.Create(small) } };
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return new BarDrop.Picture(stream.ToArray(), small.PixelWidth, small.PixelHeight);
    }

    private static WpfImaging.BitmapSource? Small(string path, int side)
    {
        try
        {
            using var file = File.OpenRead(path);
            var first = WpfImaging.BitmapDecoder.Create(file, WpfImaging.BitmapCreateOptions.IgnoreColorProfile, WpfImaging.BitmapCacheOption.OnLoad).Frames[0];
            double scale = Math.Min(1, (double)side / Math.Max(first.PixelWidth, first.PixelHeight));
            var turned = new WpfMedia.TransformGroup { Children = { new WpfMedia.ScaleTransform(scale, scale), new WpfMedia.RotateTransform(TurnOf(first)) } };
            var small = new WpfImaging.WriteableBitmap(new WpfImaging.TransformedBitmap(first, turned));
            small.Freeze();
            return small;
        }
        catch (Exception) { return null; }
    }

    /// <summary>A phone writes down how it was held.</summary>
    private static double TurnOf(WpfImaging.BitmapFrame frame)
    {
        try
        {
            return (frame.Metadata as WpfImaging.BitmapMetadata)?.GetQuery("System.Photo.Orientation") is ushort held ? held switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 } : 0;
        }
        catch (Exception) { return 0; }
    }
}
