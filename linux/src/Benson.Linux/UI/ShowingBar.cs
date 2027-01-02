using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Benson.Core.Brain;
using Benson.Core.Live;
using Benson.Core.State;
using Path = Avalonia.Controls.Shapes.Path;

namespace Benson.Linux.UI;

/// <summary>The bar while Benson watches the user do a task: that it watches, how many steps it has noted, and how to pause or end it.</summary>
internal sealed class ShowingBar : StackPanel
{
    private readonly Ellipse _dot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private static readonly Geometry Pencil = UiKit.Geo(BensonMark.PencilPath), Muted = UiKit.Geo(BensonMark.MutedMicrophonePath), Wave = UiKit.Geo(BensonMark.WavePath);
    /// <summary>What it listens for, in place of the dot: green while it hears, grey while it is muted.</summary>
    private readonly Path _sign = new() { Width = 12, Height = 12, StrokeThickness = 1.3, StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly TextBlock _text = UiKit.Text(string.Empty, 12.5);
    private readonly Button _pause, _done;
    private bool _isPaused;

    public ShowingBar(Action<ShowingOrder> tell)
    {
        Orientation = Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Center;
        Spacing = 8;
        (_text.VerticalAlignment, _text.MaxWidth, _text.TextTrimming) = (VerticalAlignment.Center, 260, TextTrimming.CharacterEllipsis);
        _pause = UiKit.Button("Pause", () => tell(_isPaused ? ShowingOrder.GoOn : ShowingOrder.Pause));
        _done = UiKit.Button("Done", () => tell(ShowingOrder.Done));
        Children.AddRange([_dot, _sign, _text, _pause, _done]);
    }

    /// <summary>The same line while Benson takes notes. Mute is their pause.</summary>
    public void Show(NoteSign sign, bool isMuted)
    {
        bool rests = isMuted && !sign.IsSummingUp;
        _text.Text = rests ? "Muted, no notes" : sign.Text;
        (_dot.IsVisible, _sign.IsVisible) = (false, true);
        (_sign.Data, _sign.Stroke) = rests ? (Muted, UiKit.Hex("#80FFFFFF")) : (Pencil, UiKit.Hex("#FF5CE08A"));
        _pause.IsVisible = false;
        (_done.IsVisible, _done.Content) = (!sign.IsSummingUp, "Done");
    }

    /// <summary>The same line while the user talks with Benson live.</summary>
    public void Show(LiveSign sign, bool isMuted, string doing)
    {
        _text.Text = sign.Text(isMuted, doing);
        (_dot.IsVisible, _sign.IsVisible) = (false, true);
        (_sign.Data, _sign.Stroke) = (isMuted ? Muted : Wave, UiKit.Hex(isMuted || sign.Phase == LivePhase.Connecting ? "#80FFFFFF" : "#FF5CE08A"));
        _pause.IsVisible = false;
        (_done.IsVisible, _done.Content) = (true, "End");
    }

    public void Show(ShowingSign sign)
    {
        _isPaused = sign.IsPaused;
        (_dot.IsVisible, _sign.IsVisible) = (true, false);
        _pause.IsVisible = true;
        (_done.IsVisible, _done.Content) = (true, "Done");
        _text.Text = sign.Text;
        _dot.Fill = UiKit.Hex(sign.IsPaused ? "#80FFFFFF" : "#FFFF5A4F");
        _pause.Content = sign.IsPaused ? "Continue" : "Pause";
    }
}
