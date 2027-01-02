using System.Windows.Automation;
using System.Windows.Documents;
using Benson.Core.State;
using Path = System.Windows.Shapes.Path;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;

namespace Benson.Windows.UI;

/// <summary>One small line under the bar while Benson works: something it can do as well. Not a card, and never spoken.</summary>
internal sealed class TipLine : WpfControls.Border
{
    private const double Gap = 6;
    private readonly AppState _state;
    private readonly WpfControls.TextBlock _words = new()
    {
        FontFamily = WpfHelpers.UiFont,
        FontSize = 11.5,
        Foreground = WpfHelpers.HexBrush("#A8FFFFFF"),
        Background = WpfHelpers.TransparentBrush,
        TextWrapping = Wpf.TextWrapping.Wrap,
        Margin = new Wpf.Thickness(0, 1, 4, 0)
    };

    public TipLine(AppState state)
    {
        _state = state;
        Visibility = Wpf.Visibility.Collapsed;
        Background = WpfHelpers.BlackBrush;
        BorderBrush = WpfHelpers.HexBrush("#24FFFFFF");
        BorderThickness = new Wpf.Thickness(0.9);
        CornerRadius = new Wpf.CornerRadius(14);
        Padding = new Wpf.Thickness(11, 6, 4, 7);
        HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        Effect = WpfHelpers.MakeShadow(blurRadius: 14, shadowDepth: 4, opacity: 0.34);
        AutomationProperties.SetName(this, "Tip");
        _words.MouseLeftButtonUp += (_, e) => Press(e, _state.FollowIdea);
        var close = new WpfControls.Border
        {
            Width = 22,
            Height = 20,
            Background = WpfHelpers.TransparentBrush,
            Cursor = WpfInput.Cursors.Hand,
            VerticalAlignment = Wpf.VerticalAlignment.Top,
            Child = new Path
            {
                Data = WpfHelpers.Freeze(WpfMedia.Geometry.Parse("M 0,0 L 7,7 M 7,0 L 0,7")), Stroke = WpfHelpers.HexBrush("#A8FFFFFF"), StrokeThickness = 1.5,
                StrokeStartLineCap = WpfMedia.PenLineCap.Round, StrokeEndLineCap = WpfMedia.PenLineCap.Round,
                HorizontalAlignment = Wpf.HorizontalAlignment.Center, VerticalAlignment = Wpf.VerticalAlignment.Center
            }
        };
        AutomationProperties.SetName(close, "Close the tip");
        close.MouseLeftButtonUp += (_, e) => Press(e, () => _state.Idea = null);
        var bulb = new Path
        {
            Data = WpfHelpers.Freeze(WpfMedia.Geometry.Parse(Tips.Bulb)), Fill = WpfHelpers.HexBrush("#FFFFD15C"), IsHitTestVisible = false,
            Margin = new Wpf.Thickness(0, 3, 7, 0), VerticalAlignment = Wpf.VerticalAlignment.Top
        };
        var row = new WpfControls.Grid();
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        WpfControls.Grid.SetColumn(_words, 1);
        WpfControls.Grid.SetColumn(close, 2);
        row.Children.Add(bulb);
        row.Children.Add(_words);
        row.Children.Add(close);
        Child = row;
        var stop = new WpfControls.MenuItem { Header = Tips.StopAll };
        stop.Click += (_, _) => _state.ShowsTips = false;
        var menu = new WpfControls.ContextMenu();
        menu.Items.Add(stop);
        // This window is never the active one, so a click elsewhere does not close the menu.
        menu.MouseLeave += (_, _) => menu.IsOpen = false;
        ContextMenu = menu;
    }

    /// <summary>How far it goes on from what is above it, or below it.</summary>
    public double Sync(double width, bool mayShow, bool above)
    {
        Visibility = mayShow && _state.Idea is not null ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        if (Visibility != Wpf.Visibility.Visible || _state.Idea is not { } tip) return 0;
        Width = width;
        Margin = above ? new Wpf.Thickness(0, 0, 0, Gap) : new Wpf.Thickness(0, Gap, 0, 0);
        _words.Cursor = tip.Button() is null ? WpfInput.Cursors.Arrow : WpfInput.Cursors.Hand;
        _words.Inlines.Clear();
        _words.Inlines.Add(new Run(Tips.Word) { FontWeight = Wpf.FontWeights.SemiBold, Foreground = WpfHelpers.HexBrush("#EBFFFFFF") });
        _words.Inlines.Add(new Run(tip.Text()));
        if (tip.Button() is { } button) _words.Inlines.Add(new Run($"  {button}") { Foreground = WpfHelpers.HexBrush("#FF73ADFF") });
        Measure(new Wpf.Size(double.PositiveInfinity, double.PositiveInfinity));
        return DesiredSize.Height;
    }

    private static void Press(WpfInput.MouseButtonEventArgs e, Action act)
    {
        e.Handled = true;
        act();
    }
}
