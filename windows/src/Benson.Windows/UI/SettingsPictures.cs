using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using WpfDocuments = System.Windows.Documents;
using WpfMedia = System.Windows.Media;
using WpfShapes = System.Windows.Shapes;

namespace Benson.Windows.UI;

// The small pictures in Settings. Each shows what its setting does, and follows it.

/// <summary>The bar at the top of the screen, as it looks with what is switched on.</summary>
internal sealed class BarPicture : WpfControls.Border
{
    private const double Wide = 252, High = 42;
    private readonly AppState _state;
    private readonly BensonMarkView _mark = new(26);
    private readonly WpfControls.TextBlock _keys = CardKit.Text(string.Empty, 10.5, WpfHelpers.TextSecondaryBrush), _asks = CardKit.Text(string.Empty, 13.5, WpfHelpers.TextSecondaryBrush, Wpf.FontWeights.SemiBold);
    private readonly WpfControls.Border _chip;
    private readonly WpfControls.Grid _bar;
    private readonly WpfControls.Border _tip;
    private bool? _showsBar, _showsTip;

    public BarPicture(AppState state)
    {
        _state = state;
        _chip = new WpfControls.Border { Background = WpfHelpers.HexBrush("#14FFFFFF"), CornerRadius = new Wpf.CornerRadius(5), Padding = new Wpf.Thickness(6, 2, 6, 2), Child = _keys };
        var parts = CardKit.Across(10, _mark, _asks, _chip);
        parts.Margin = new Wpf.Thickness(8, 0, 12, 0);
        _bar = new WpfControls.Grid { Width = Wide, Height = High, Children = { CardKit.ShadowOf(WpfMedia.Brushes.Black, High / 2, blur: 16, depth: 6, strength: 0.3), parts } };
        var bulb = CardKit.Drawing(Tips.Bulb, WpfHelpers.HexBrush("#FFFFD15C"));
        var words = CardKit.Text(string.Empty, 11.5, WpfHelpers.HexBrush("#A8FFFFFF"));
        words.Inlines.Add(new WpfDocuments.Run(Tips.Word) { FontWeight = Wpf.FontWeights.SemiBold, Foreground = WpfHelpers.HexBrush("#EBFFFFFF") });
        words.Inlines.Add(new WpfDocuments.Run(SettingsCards.TipInPicture));
        _tip = new WpfControls.Border
        {
            Width = Wide - 24, Margin = new Wpf.Thickness(0, 7, 0, 0), Background = WpfMedia.Brushes.Black, BorderBrush = CardKit.Edge, BorderThickness = new Wpf.Thickness(1), CornerRadius = new Wpf.CornerRadius(14),
            Padding = new Wpf.Thickness(11, 6, 11, 7), Child = CardKit.Across(7, bulb, words, CardKit.Drawing("M 0,0 L 7,7 M 7,0 L 0,7", WpfHelpers.HexBrush("#A8FFFFFF"), 1.5))
        };
        Height = 136;
        CornerRadius = new Wpf.CornerRadius(CardKit.Radius - 1, CardKit.Radius - 1, 0, 0);
        Background = WpfHelpers.Freeze(new WpfMedia.LinearGradientBrush(
            [
                new WpfMedia.GradientStop(WpfHelpers.HexColor("#FF8FD1FF"), 0), new WpfMedia.GradientStop(WpfHelpers.HexColor("#FF3B87ED"), 0.5), new WpfMedia.GradientStop(WpfHelpers.HexColor("#FF295ED1"), 1)
            ], new Wpf.Point(0, 0), new Wpf.Point(1, 1)));
        IsHitTestVisible = false;
        Child = new WpfControls.StackPanel { VerticalAlignment = Wpf.VerticalAlignment.Center, HorizontalAlignment = Wpf.HorizontalAlignment.Center, Children = { _bar, _tip } };
        Sync();
    }

    public void Sync()
    {
        _mark.Figure = _state.MarkFigure;
        _asks.Text = SettingsCards.Bar;
        _keys.Text = _state.KeysFor(ShortcutUse.Talk)?.Name ?? string.Empty;
        _chip.Visibility = CardKit.Shown(_keys.Text.Length > 0);
        Fade(_bar, _state.AlwaysShowCommandBar, ref _showsBar);
        // It comes below the bar.
        Fade(_tip, _state.AlwaysShowCommandBar && _state.ShowsTips, ref _showsTip);
    }

    private void Fade(Wpf.UIElement part, bool isShown, ref bool? before)
    {
        if (before == isShown) return;
        CardKit.Glide(part, OpacityProperty, isShown ? 1 : 0, before is null || !IsVisible ? 0 : 0.2);
        before = isShown;
    }
}

internal static class SettingsPictures
{
    /// <summary>A loudspeaker with two waves, 12 by 11.</summary>
    public static WpfControls.Canvas Loudspeaker(WpfMedia.Brush color) => new()
    {
        Width = 12, Height = 11, VerticalAlignment = Wpf.VerticalAlignment.Center, HorizontalAlignment = Wpf.HorizontalAlignment.Center,
        Children =
        {
            CardKit.Drawing("M 0,4 L 2.4,4 L 5.6,1.2 L 5.6,9.8 L 2.4,7 L 0,7 Z", color),
            CardKit.Drawing("M 7.6,3.4 C 8.8,4.6 8.8,6.4 7.6,7.6 M 9.4,1.7 C 11.6,3.9 11.6,7.1 9.4,9.3", color, 1.2)
        }
    };

    private const string Red = "#FFE0523D";
    /// <summary>What the user says, and what Benson does with it.</summary>
    public static readonly WpfMedia.SolidColorBrush Mine = WpfHelpers.HexBrush(Red);

    /// <summary>The question Benson asks before something risky.</summary>
    public static WpfControls.Border Question()
    {
        static WpfControls.Border Answer(string word, WpfMedia.Brush color, int column)
        {
            var text = CardKit.Text(word, 11, WpfHelpers.WhiteBrush, Wpf.FontWeights.SemiBold);
            text.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
            var answer = new WpfControls.Border { Background = color, CornerRadius = new Wpf.CornerRadius(7), Padding = new Wpf.Thickness(0, 4, 0, 4), Margin = new Wpf.Thickness(column * 6, 0, 0, 0), Child = text };
            WpfControls.Grid.SetColumn(answer, column);
            return answer;
        }
        return new WpfControls.Border
        {
            Width = 174, Background = WpfHelpers.HexBrush("#FF0F0F0F"), CornerRadius = new Wpf.CornerRadius(12), Padding = new Wpf.Thickness(11), IsHitTestVisible = false,
            Child = CardKit.Stack(3,
                CardKit.Text(SettingsCards.Question, 11.5, WpfHelpers.WhiteBrush, Wpf.FontWeights.SemiBold), CardKit.Text(SettingsCards.QuestionText, 11, WpfHelpers.TextSecondaryBrush),
                new WpfControls.Grid
                {
                    Margin = new Wpf.Thickness(0, 5, 0, 0), ColumnDefinitions = { new WpfControls.ColumnDefinition(), new WpfControls.ColumnDefinition() },
                    Children = { Answer(SettingsCards.Deny, WpfHelpers.HexBrush("#2EFFFFFF"), 0), Answer(SettingsCards.Yes, CardKit.Blue, 1) }
                })
        };
    }

    /// <summary>One step of talking with Benson: what happens, a picture of it, and the choice.</summary>
    public static WpfControls.Border Step(int number, string step, Wpf.FrameworkElement picture, CardWords words, Wpf.FrameworkElement choice)
    {
        (picture.HorizontalAlignment, picture.VerticalAlignment) = (Wpf.HorizontalAlignment.Center, Wpf.VerticalAlignment.Center);
        var ground = new WpfControls.Border { Height = 88, CornerRadius = new Wpf.CornerRadius(9), Background = WpfHelpers.HexBrush("#17F0654F"), IsHitTestVisible = false, Child = picture };
        // The choices of all three stand in one line.
        WpfControls.DockPanel.SetDock(choice, WpfControls.Dock.Bottom);
        choice.Margin = new Wpf.Thickness(0, 9, 0, 0);
        var top = CardKit.Stack(9, CardKit.Words($"{number}. {step}", 11.5, CardKit.Coral, Wpf.FontWeights.SemiBold), ground, words);
        top.VerticalAlignment = Wpf.VerticalAlignment.Top;
        return CardKit.Card(new WpfControls.DockPanel { Children = { choice, top } });
    }

    public static WpfShapes.Path Arrow() => CardKit.Drawing("M 0,5 L 11,5 M 7,1 L 11,5 L 7,9", WpfHelpers.TextMutedBrush, 1.6);

    /// <summary>A few bars of five, with what they are about at the left.</summary>
    public static SpacedRows Bars(params (string Title, int Filled, WpfMedia.Brush Color)[] rows)
    {
        var stack = new SpacedRows(5) { Margin = new Wpf.Thickness(0, 2, 0, 0) };
        foreach (var (title, filled, color) in rows)
        {
            var name = CardKit.Text(title, 11, WpfHelpers.TextSecondaryBrush);
            name.Width = 36;
            stack.Children.Add(CardKit.Line(3, [name, .. Enumerable.Range(0, 5).Select(i => new WpfControls.Border
            {
                Width = 18, Height = 7, CornerRadius = new Wpf.CornerRadius(3.5), VerticalAlignment = Wpf.VerticalAlignment.Center, Background = i < filled ? color : CardKit.Rest
            })]));
        }
        return stack;
    }

    /// <summary>The keys of a shortcut, drawn as keys. Many of them get smaller rather than cut off.</summary>
    public static WpfControls.Viewbox Keys(IReadOnlyList<string> caps) => new()
    {
        Child = CardKit.Line(6, [.. caps.Select(Key)]), Stretch = WpfMedia.Stretch.Uniform, StretchDirection = WpfControls.StretchDirection.DownOnly,
        HorizontalAlignment = Wpf.HorizontalAlignment.Left, MaxHeight = 36
    };

    private static WpfControls.Grid Key(string cap)
    {
        var text = CardKit.Text(cap, cap.Length > 1 ? 12.5 : 15, WpfHelpers.WhiteBrush, Wpf.FontWeights.SemiBold);
        text.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        double beside = cap.Length > 1 ? 10 : 5;
        return new WpfControls.Grid
        {
            Children =
            {
                new WpfControls.Border { Background = WpfHelpers.HexBrush("#FF101113"), CornerRadius = new Wpf.CornerRadius(8), Margin = new Wpf.Thickness(0, 2, 0, 0) },
                new WpfControls.Border
                {
                    Height = 34, MinWidth = 36, Margin = new Wpf.Thickness(0, 0, 0, 2), Padding = new Wpf.Thickness(beside, 0, beside, 0), CornerRadius = new Wpf.CornerRadius(8), BorderThickness = new Wpf.Thickness(1),
                    BorderBrush = WpfHelpers.HexBrush("#2EFFFFFF"), Child = text,
                    Background = WpfHelpers.Freeze(new WpfMedia.LinearGradientBrush(WpfHelpers.HexColor("#FF57585C"), WpfHelpers.HexColor("#FF45464A"), 90))
                }
            }
        };
    }

    /// <summary>A dashed place where keys would be.</summary>
    public static WpfControls.Grid NoKeys(string words, WpfMedia.Brush color)
    {
        var text = CardKit.Text(words, 12.5, color, Wpf.FontWeights.Medium);
        text.Margin = new Wpf.Thickness(12, 0, 12, 0);
        return new WpfControls.Grid { Height = 34, HorizontalAlignment = Wpf.HorizontalAlignment.Left, Margin = new Wpf.Thickness(0, 0, 0, 2), Children = { Dashes(color, 1, 8, 0.6), text } };
    }

    public static WpfShapes.Rectangle Dashes(WpfMedia.Brush color, double width, double corner, double opacity = 1) => new()
    {
        Stroke = color, StrokeThickness = width, StrokeDashArray = [4, 3], RadiusX = corner, RadiusY = corner, Opacity = opacity
    };
}

/// <summary>Something that is said, by the user or by Benson.</summary>
internal sealed class SpeechBubble : WpfControls.Border
{
    private readonly WpfControls.TextBlock _text;
    private readonly WpfControls.Canvas _aloud = SettingsPictures.Loudspeaker(WpfHelpers.TextSecondaryBrush);

    public SpeechBubble(string text, bool isMine)
    {
        // One long name is cut at its end.
        _text = CardKit.Text(text, 13.5, WpfHelpers.WhiteBrush, Wpf.FontWeights.SemiBold);
        _aloud.Visibility = Wpf.Visibility.Collapsed;
        Padding = new Wpf.Thickness(13, 7, 13, 7);
        CornerRadius = isMine ? new Wpf.CornerRadius(14, 14, 4, 14) : new Wpf.CornerRadius(14, 14, 14, 4);
        Background = isMine ? SettingsPictures.Mine : WpfHelpers.HexBrush("#FF2B2D33");
        if (!isMine) (BorderBrush, BorderThickness) = (CardKit.Edge, new Wpf.Thickness(1));
        MaxWidth = 150;
        Child = isMine ? _text : CardKit.Line(6, _text, _aloud);
    }

    public string Text { get => _text.Text; set => _text.Text = value; }
    public bool IsAloud { set => _aloud.Visibility = CardKit.Shown(value); }
}

/// <summary>A clock with as much of an hour filled as Benson keeps listening.</summary>
internal sealed class MinutesRing : WpfControls.Grid
{
    private const double Side = 61, Line = 7;
    private readonly WpfShapes.Path _filled = new() { Stroke = SettingsPictures.Mine, StrokeThickness = Line, StrokeStartLineCap = WpfMedia.PenLineCap.Round, StrokeEndLineCap = WpfMedia.PenLineCap.Round };
    private readonly WpfControls.TextBlock _text = CardKit.Text(string.Empty, 15, WpfHelpers.WhiteBrush, Wpf.FontWeights.SemiBold);

    public MinutesRing(int minutes)
    {
        (Width, Height) = (Side, Side);
        _text.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        Children.Add(new WpfShapes.Ellipse { Stroke = WpfHelpers.HexBrush("#17FFFFFF"), StrokeThickness = Line });
        Children.Add(_filled);
        Children.Add(_text);
        Minutes = minutes;
    }

    public int Minutes
    {
        set
        {
            double share = SettingsCards.RingShare(value), angle = share * 2 * Math.PI;
            const double middle = Side / 2, radius = (Side - Line) / 2;
            if (share >= 1) _filled.Data = new WpfMedia.EllipseGeometry(new Wpf.Point(middle, middle), radius, radius);
            else
            {
                // From the top, the way a clock goes.
                var arc = new WpfMedia.StreamGeometry();
                using (var pen = arc.Open())
                {
                    pen.BeginFigure(new Wpf.Point(middle, middle - radius), isFilled: false, isClosed: false);
                    pen.ArcTo(new Wpf.Point(middle + radius * Math.Sin(angle), middle - radius * Math.Cos(angle)), new Wpf.Size(radius, radius), 0, share > 0.5, WpfMedia.SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
                }
                _filled.Data = arc;
            }
            _text.Text = SettingsCards.RingText(value);
        }
    }
}

/// <summary>How loud it is now, while Benson listens. It opens no microphone itself.</summary>
internal sealed class MicrophoneBars : Wpf.FrameworkElement
{
    private readonly AppState _state;
    private bool _hears = true;

    public MicrophoneBars(AppState state)
    {
        _state = state;
        Height = SettingsCards.MicBarsHigh;
        Width = SettingsCards.MicShape.Count * (SettingsCards.MicBarWide + SettingsCards.MicBarGap) - SettingsCards.MicBarGap;
        IsHitTestVisible = false;
    }

    /// <summary>Grey and still when the microphone gives nothing.</summary>
    public bool Hears { set { _hears = value; InvalidateVisual(); } }

    protected override void OnRender(WpfMedia.DrawingContext context)
    {
        bool isListening = _hears && _state.HearsAnswers;
        var color = isListening ? CardKit.Green : WpfHelpers.HexBrush("#2EFFFFFF");
        double x = 0;
        foreach (double share in SettingsCards.MicShape)
        {
            double high = SettingsCards.MicBarHigh(share, isListening, _state.PopoverMetrics.MicLevel);
            context.DrawRoundedRectangle(color, null, new Wpf.Rect(x, (ActualHeight - high) / 2, SettingsCards.MicBarWide, high), SettingsCards.MicBarWide / 2, SettingsCards.MicBarWide / 2);
            x += SettingsCards.MicBarWide + SettingsCards.MicBarGap;
        }
    }
}

/// <summary>An app or a website Benson never looks at: a tile with its first letter or a globe, its name, and a cross while the pointer is on it.</summary>
internal sealed class HiddenThing : WpfControls.Grid
{
    private const double Wide = 78, Side = 38;
    private const string Globe = "M 8,0.7 C 12,0.7 15.3,4 15.3,8 C 15.3,12 12,15.3 8,15.3 C 4,15.3 0.7,12 0.7,8 C 0.7,4 4,0.7 8,0.7 Z M 0.9,8 L 15.1,8 M 8,0.7 C 11.5,4.4 11.5,11.6 8,15.3 M 8,0.7 C 4.5,4.4 4.5,11.6 8,15.3";

    public HiddenThing(string name, Action remove)
    {
        (Width, Background, ToolTip) = (Wide, WpfHelpers.TransparentBrush, name);
        VerticalAlignment = Wpf.VerticalAlignment.Top;
        Wpf.FrameworkElement sign = SensitiveSites.SiteHostFromEntry(name) is null
            ? CardKit.Text(SettingsCards.FirstLetter(name), 16, WpfHelpers.WhiteBrush, Wpf.FontWeights.Bold)
            : CardKit.Drawing(Globe, WpfHelpers.WhiteBrush, 1.3);
        sign.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        var tile = new WpfControls.Border { Width = Side - 4, Height = Side - 4, Margin = new Wpf.Thickness(2), CornerRadius = new Wpf.CornerRadius(9), Background = WpfHelpers.HexBrush("#FF526180"), Child = sign };
        // Two lines of the name at most.
        var words = CardKit.Words(name, 11.5, WpfHelpers.TextPrimaryBrush);
        (words.TextWrapping, words.TextAlignment, words.HorizontalAlignment) = (Wpf.TextWrapping.Wrap, Wpf.TextAlignment.Center, Wpf.HorizontalAlignment.Center);
        (words.LineHeight, words.LineStackingStrategy, words.MaxHeight) = (15, Wpf.LineStackingStrategy.BlockLineHeight, 30);
        var cross = CardKit.Cross(SettingsCards.StopHiding(name), remove, WpfHelpers.WhiteBrush);
        (cross.Background, cross.Opacity, cross.Margin) = (WpfHelpers.HexBrush("#FF595B61"), 0, new Wpf.Thickness(Side - 6, 0, 0, 0));
        (cross.HorizontalAlignment, cross.VerticalAlignment) = (Wpf.HorizontalAlignment.Center, Wpf.VerticalAlignment.Top);
        void Sync() => cross.Opacity = IsMouseOver || cross.IsKeyboardFocused ? 1 : 0;
        MouseEnter += (_, _) => Sync();
        MouseLeave += (_, _) => Sync();
        cross.IsKeyboardFocusedChanged += (_, _) => Sync();
        var column = CardKit.Stack(5, tile, words);
        column.Margin = new Wpf.Thickness(0, 4, 0, 5);
        Children.Add(column);
        Children.Add(cross);
    }

    /// <summary>The place for one more.</summary>
    /// <param name="ask">Gets the button that was clicked.</param>
    public static WpfControls.Button Another(Action<WpfControls.Button> ask)
    {
        var words = CardKit.Text(SettingsCards.Add, 11.5, WpfHelpers.TextSecondaryBrush);
        words.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        var plus = CardKit.Drawing("M 6,0 L 6,12 M 0,6 L 12,6", WpfHelpers.TextSecondaryBrush, 1.6);
        plus.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        var tile = new WpfControls.Grid { Width = Side - 4, Height = Side - 4, Margin = new Wpf.Thickness(2), Children = { SettingsPictures.Dashes(WpfHelpers.HexBrush("#66FFFFFF"), 1.3, 9), plus } };
        WpfControls.Button button = null!;
        button = WpfHelpers.MakeModernButton(CardKit.Stack(5, tile, words), () => ask(button), cornerRadius: 9, padding: new Wpf.Thickness(0, 4, 0, 4),
            background: WpfHelpers.TransparentBrush, borderBrush: WpfHelpers.TransparentBrush);
        (button.Width, button.VerticalAlignment) = (Wide, Wpf.VerticalAlignment.Top);
        WpfAutomation.AutomationProperties.SetName(button, "Hide another app or website");
        return button;
    }
}
