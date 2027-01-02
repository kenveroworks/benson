using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>One small line under the bar while Benson works: something it can do as well. Not a card, and never spoken.</summary>
internal sealed class TipLine : Border
{
    private const double Gap = 6;
    private readonly AppState _state;
    private readonly TextBlock _words = UiKit.Text(string.Empty, 11.5, UiKit.Hex("#A8FFFFFF"), wrap: true);

    public TipLine(AppState state)
    {
        _state = state;
        Name = "TipLine";
        IsVisible = false;
        Background = UiKit.Black;
        BorderBrush = UiKit.Hex("#1FFFFFFF");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(11, 6, 4, 7);
        HorizontalAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetName(this, "Tip");
        _words.Background = Brushes.Transparent;
        _words.Margin = new Thickness(0, 1, 4, 0);
        _words.PointerReleased += (_, e) => Press(e, _state.FollowIdea);
        var close = new Border
        {
            Width = 22,
            Height = 20,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = UiKit.Geo("M 0,0 L 7,7 M 7,0 L 0,7"), Stroke = UiKit.Hex("#A8FFFFFF"), StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        AutomationProperties.SetName(close, "Close the tip");
        close.PointerReleased += (_, e) => Press(e, () => _state.Idea = null);
        var bulb = new Avalonia.Controls.Shapes.Path
        {
            Data = UiKit.Geo(Tips.Bulb), Fill = UiKit.Hex("#FFFFD15C"), IsHitTestVisible = false, Margin = new Thickness(0, 3, 7, 0), VerticalAlignment = VerticalAlignment.Top
        };
        Grid.SetColumn(_words, 1);
        Grid.SetColumn(close, 2);
        Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { bulb, _words, close } };
        var stop = new MenuItem { Header = Tips.StopAll };
        stop.Click += (_, _) => _state.ShowsTips = false;
        ContextMenu = new ContextMenu { ItemsSource = new[] { stop } };
    }

    /// <summary>How far it goes on from what is above it, or below it.</summary>
    public double Sync(double width, bool mayShow, bool above)
    {
        IsVisible = mayShow && _state.Idea is not null;
        if (!IsVisible || _state.Idea is not { } tip) return 0;
        Width = width;
        Margin = above ? new Thickness(0, 0, 0, Gap) : new Thickness(0, Gap, 0, 0);
        _words.Cursor = tip.Button() is null ? Cursor.Default : new Cursor(StandardCursorType.Hand);
        _words.Inlines = [new Run(Tips.Word) { FontWeight = FontWeight.SemiBold, Foreground = UiKit.Hex("#EBFFFFFF") }, new Run(tip.Text())];
        if (tip.Button() is { } button) _words.Inlines.Add(new Run($"  {button}") { Foreground = UiKit.Hex("#FF73ADFF") });
        Measure(Size.Infinity);
        return DesiredSize.Height;
    }

    private static void Press(PointerReleasedEventArgs e, Action act)
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        e.Handled = true;
        act();
    }
}
