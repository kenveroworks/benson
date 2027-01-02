using System.Windows.Shapes;
using Benson.Core.Brain;
using Benson.Core.Live;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using Path = System.Windows.Shapes.Path;

namespace Benson.Windows.UI;

/// <summary>The bar while Benson watches the user do a task: that it watches, how many steps it has noted, and how to pause or end it.</summary>
internal sealed class ShowingBar : WpfControls.StackPanel
{
    private readonly Ellipse _dot = new() { Width = 8, Height = 8, VerticalAlignment = Wpf.VerticalAlignment.Center, Margin = new Wpf.Thickness(0, 0, 8, 0) };
    private static readonly Wpf.Media.Geometry Pencil = WpfHelpers.Freeze(Wpf.Media.Geometry.Parse(BensonMark.PencilPath)), Muted = WpfHelpers.Freeze(Wpf.Media.Geometry.Parse(BensonMark.MutedMicrophonePath)),
        Wave = WpfHelpers.Freeze(Wpf.Media.Geometry.Parse(BensonMark.WavePath));
    /// <summary>What it listens for, in place of the dot: green while it hears, grey while it is muted.</summary>
    private readonly Path _sign = new()
    {
        Width = 12, Height = 12, StrokeThickness = 1.3, StrokeLineJoin = Wpf.Media.PenLineJoin.Round, StrokeStartLineCap = Wpf.Media.PenLineCap.Round, StrokeEndLineCap = Wpf.Media.PenLineCap.Round,
        VerticalAlignment = Wpf.VerticalAlignment.Center, Margin = new Wpf.Thickness(0, 0, 7, 0), Visibility = Wpf.Visibility.Collapsed
    };
    private readonly WpfControls.TextBlock _text = new()
    {
        FontFamily = WpfHelpers.UiFont,
        FontSize = 12.5,
        FontWeight = Wpf.FontWeights.SemiBold,
        Foreground = WpfHelpers.WhiteBrush,
        VerticalAlignment = Wpf.VerticalAlignment.Center,
        MaxWidth = 260,
        TextTrimming = Wpf.TextTrimming.CharacterEllipsis,
        Margin = new Wpf.Thickness(0, 0, 10, 0)
    };
    private readonly WpfControls.Button _pause, _done;
    private bool _isPaused;

    public ShowingBar(Action<ShowingOrder> tell)
    {
        Orientation = WpfControls.Orientation.Horizontal;
        VerticalAlignment = Wpf.VerticalAlignment.Center;
        HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        _pause = Button("Pause", isMain: false, () => tell(_isPaused ? ShowingOrder.GoOn : ShowingOrder.Pause));
        _pause.Margin = new Wpf.Thickness(0, 0, 6, 0);
        Children.Add(_dot);
        Children.Add(_sign);
        Children.Add(_text);
        Children.Add(_pause);
        _done = Button("Done", isMain: true, () => tell(ShowingOrder.Done));
        Children.Add(_done);
    }

    private static WpfControls.Button Button(string name, bool isMain, Action press) => WpfHelpers.MakeModernButton(
        content: name,
        onClick: press,
        cornerRadius: 11,
        padding: new Wpf.Thickness(10, 3, 10, 3),
        background: isMain ? WpfHelpers.WhiteBrush : WpfHelpers.HexBrush("#24FFFFFF"),
        hoverBackground: WpfHelpers.HexBrush(isMain ? "#E8FFFFFF" : "#38FFFFFF"),
        pressedBackground: WpfHelpers.HexBrush(isMain ? "#D0FFFFFF" : "#48FFFFFF"),
        foreground: isMain ? WpfHelpers.BlackBrush : WpfHelpers.HexBrush("#DCFFFFFF"),
        borderBrush: WpfHelpers.TransparentBrush,
        fontSize: 11.5,
        focusable: false);

    /// <summary>The same line while Benson takes notes. Mute is their pause.</summary>
    public void Show(NoteSign sign, bool isMuted)
    {
        bool rests = isMuted && !sign.IsSummingUp;
        _text.Text = rests ? "Muted, no notes" : sign.Text;
        (_dot.Visibility, _sign.Visibility) = (Wpf.Visibility.Collapsed, Wpf.Visibility.Visible);
        (_sign.Data, _sign.Stroke) = rests ? (Muted, WpfHelpers.HexBrush("#80FFFFFF")) : (Pencil, WpfHelpers.HexBrush("#FF5CE08A"));
        _pause.Visibility = Wpf.Visibility.Collapsed;
        (_done.Visibility, _done.Content) = (!sign.IsSummingUp ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed, "Done");
    }

    /// <summary>The same line while the user talks with Benson live.</summary>
    public void Show(LiveSign sign, bool isMuted, string doing)
    {
        _text.Text = sign.Text(isMuted, doing);
        (_dot.Visibility, _sign.Visibility) = (Wpf.Visibility.Collapsed, Wpf.Visibility.Visible);
        (_sign.Data, _sign.Stroke) = (isMuted ? Muted : Wave, WpfHelpers.HexBrush(isMuted || sign.Phase == LivePhase.Connecting ? "#80FFFFFF" : "#FF5CE08A"));
        _pause.Visibility = Wpf.Visibility.Collapsed;
        (_done.Visibility, _done.Content) = (Wpf.Visibility.Visible, "End");
    }

    public void Show(ShowingSign sign)
    {
        _isPaused = sign.IsPaused;
        (_dot.Visibility, _sign.Visibility) = (Wpf.Visibility.Visible, Wpf.Visibility.Collapsed);
        _pause.Visibility = Wpf.Visibility.Visible;
        (_done.Visibility, _done.Content) = (Wpf.Visibility.Visible, "Done");
        _text.Text = sign.Text;
        _dot.Fill = WpfHelpers.HexBrush(sign.IsPaused ? "#80FFFFFF" : "#FFFF5A4F");
        _pause.Content = sign.IsPaused ? "Continue" : "Pause";
    }
}
