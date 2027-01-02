using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Path = Avalonia.Controls.Shapes.Path;

namespace Benson.Linux.UI;

// The small pictures in Settings. Each shows what its setting does, and follows it.

/// <summary>The bar at the top of the screen, as it looks with what is switched on.</summary>
internal sealed class BarPicture : Border
{
    /// <summary>As wide as the bar itself.</summary>
    private const double Wide = 276;
    private readonly AppState _state;
    private readonly BensonMarkView _mark = new(26);
    private readonly TextBlock _keys = UiKit.Text(string.Empty, 10.5, UiKit.Muted), _asks = UiKit.Text(string.Empty, 12.5, UiKit.Hex("#9EFFFFFF"));
    private readonly Border _bar, _chip, _tip;

    public BarPicture(AppState state)
    {
        _state = state;
        _chip = new Border { Background = UiKit.Hex("#14FFFFFF"), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2), Child = _keys, VerticalAlignment = VerticalAlignment.Center };
        _asks.Margin = new Thickness(10, 0, 8, 0);
        Grid.SetColumn(_asks, 1);
        Grid.SetColumn(_chip, 2);
        _bar = new Border
        {
            Width = Wide, Height = 42, CornerRadius = new CornerRadius(21), Background = UiKit.Black, Padding = new Thickness(8, 0, 12, 0),
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 6, Blur = 16, Color = Color.Parse("#47000000") }),
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { _mark, _asks, _chip } }
        };
        var bulb = new Path { Data = UiKit.Geo(Tips.Bulb), Fill = UiKit.Hex("#FFFFD15C"), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        var words = UiKit.Text(string.Empty, 11.5, UiKit.Hex("#A8FFFFFF"));
        words.Inlines = [new Run(Tips.Word) { FontWeight = FontWeight.SemiBold, Foreground = UiKit.Hex("#EBFFFFFF") }, new Run(SettingsCards.TipInPicture)];
        var close = new Path { Data = UiKit.Geo("M 0,0 L 7,7 M 7,0 L 0,7"), Stroke = UiKit.Hex("#A8FFFFFF"), StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(close, 2);
        _tip = new Border
        {
            Width = Wide - 24, Background = UiKit.Black, BorderBrush = UiKit.Hex("#1FFFFFFF"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(11, 6, 11, 7),
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { bulb, words, close } }
        };
        foreach (var part in new[] { _bar, _tip }) part.Transitions = [new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromSeconds(0.2) }];
        Height = 136;
        CornerRadius = new CornerRadius(CardKit.Radius - 1, CardKit.Radius - 1, 0, 0);
        Background = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
            GradientStops = [new GradientStop(Color.Parse("#8FD1FF"), 0), new GradientStop(Color.Parse("#3B87ED"), 0.5), new GradientStop(Color.Parse("#295ED1"), 1)]
        };
        IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        Child = new StackPanel { Spacing = 7, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Children = { _bar, _tip } };
        Sync();
    }

    public void Sync()
    {
        _mark.Figure = _state.MarkFigure;
        _asks.Text = SettingsCards.Bar;
        _keys.Text = _state.KeysFor(ShortcutUse.Talk)?.Name ?? string.Empty;
        _chip.IsVisible = _keys.Text.Length > 0;
        _bar.Opacity = _state.AlwaysShowCommandBar ? 1 : 0;
        // It comes below the bar.
        _tip.Opacity = _state.AlwaysShowCommandBar && _state.ShowsTips ? 1 : 0;
    }
}

internal static class SettingsPictures
{
    /// <summary>A loudspeaker with two waves, 12 by 11.</summary>
    public static Canvas Loudspeaker(IBrush color) => new()
    {
        Width = 12, Height = 11, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        Children =
        {
            new Path { Data = UiKit.Geo("M 0,4 L 2.4,4 L 5.6,1.2 L 5.6,9.8 L 2.4,7 L 0,7 Z"), Fill = color },
            new Path { Data = UiKit.Geo("M 7.6,3.4 C 8.8,4.6 8.8,6.4 7.6,7.6 M 9.4,1.7 C 11.6,3.9 11.6,7.1 9.4,9.3"), Stroke = color, StrokeThickness = 1.2, StrokeLineCap = PenLineCap.Round }
        }
    };

    /// <summary>The question Benson asks before something risky.</summary>
    public static Border Question()
    {
        static Border Answer(string word, IBrush color) => new()
        {
            Background = color, CornerRadius = new CornerRadius(7), Padding = new Thickness(0, 4),
            Child = new TextBlock { Text = word, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = UiKit.White, HorizontalAlignment = HorizontalAlignment.Center }
        };
        var allow = Answer(SettingsCards.Yes, CardKit.Blue);
        Grid.SetColumn(allow, 1);
        var picture = new Border
        {
            Width = 174, Background = UiKit.Hex("#FF0F0F0F"), CornerRadius = new CornerRadius(12), Padding = new Thickness(11), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    UiKit.Text(SettingsCards.Question, 11.5, UiKit.White, FontWeight.SemiBold), UiKit.Text(SettingsCards.QuestionText, 11, UiKit.Hex("#9EFFFFFF")),
                    new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 6, Margin = new Thickness(0, 5, 0, 0), Children = { Answer(SettingsCards.Deny, UiKit.Hex("#2EFFFFFF")), allow } }
                }
            }
        };
        AutomationProperties.SetAccessibilityView(picture, AccessibilityView.Raw);
        return picture;
    }

    /// <summary>One step of talking with Benson: what happens, a picture of it, and the choice.</summary>
    public static Border Step(int number, string step, Control picture, CardWords words, Control choice)
    {
        var ground = new Border { Height = 88, CornerRadius = new CornerRadius(9), Background = UiKit.Hex("#17F0654F"), IsHitTestVisible = false, Child = picture };
        (picture.HorizontalAlignment, picture.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        AutomationProperties.SetAccessibilityView(ground, AccessibilityView.Raw);
        // The choices of all three stand in one line.
        DockPanel.SetDock(choice, Dock.Bottom);
        choice.Margin = new Thickness(0, 9, 0, 0);
        return CardKit.Card(new DockPanel
        {
            Children = { choice, new StackPanel { Spacing = 9, VerticalAlignment = VerticalAlignment.Top, Children = { UiKit.Words($"{number}. {step}", 11.5, CardKit.Coral, FontWeight.SemiBold), ground, words } } }
        });
    }

    public static Path Arrow() => new()
    {
        Data = UiKit.Geo("M 0,5 L 11,5 M 7,1 L 11,5 L 7,9"), Stroke = UiKit.Faint, StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
        Width = 13, Height = 10, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
    };

    /// <summary>A few bars of five, with what they are about at the left.</summary>
    public static StackPanel Bars(params (string Title, int Filled, IBrush Color)[] rows)
    {
        var stack = new StackPanel { Spacing = 5, Margin = new Thickness(0, 2, 0, 0) };
        foreach (var (title, filled, color) in rows)
        {
            var name = UiKit.Text(title, 11, UiKit.Muted);
            name.Width = 36;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Children = { name } };
            for (int i = 0; i < 5; i++)
                row.Children.Add(new Border { Width = 18, Height = 7, CornerRadius = new CornerRadius(3.5), VerticalAlignment = VerticalAlignment.Center, Background = i < filled ? color : CardKit.Rest });
            stack.Children.Add(row);
        }
        AutomationProperties.SetAccessibilityView(stack, AccessibilityView.Raw);
        return stack;
    }

    /// <summary>The keys of a shortcut, drawn as keys. Many of them get smaller rather than cut off.</summary>
    public static Viewbox Keys(IReadOnlyList<string> caps)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (string cap in caps)
        {
            var text = UiKit.Text(cap, cap.Length > 1 ? 12.5 : 15, UiKit.White, FontWeight.SemiBold);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            row.Children.Add(new Panel
            {
                Children =
                {
                    new Border { Background = UiKit.Hex("#FF101113"), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 2, 0, 0) },
                    new Border
                    {
                        Height = 34, MinWidth = 36, Margin = new Thickness(0, 0, 0, 2), Padding = new Thickness(cap.Length > 1 ? 10 : 5, 0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
                        BorderBrush = UiKit.Hex("#2EFFFFFF"), Child = text,
                        Background = new LinearGradientBrush
                        {
                            StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                            GradientStops = [new GradientStop(Color.Parse("#57585C"), 0), new GradientStop(Color.Parse("#45464A"), 1)]
                        }
                    }
                }
            });
        }
        return new Viewbox { Child = row, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left, MaxHeight = 36 };
    }

    /// <summary>A dashed place where keys would be.</summary>
    public static Panel NoKeys(string words, IBrush color)
    {
        var text = UiKit.Text(words, 12.5, color, FontWeight.Medium);
        text.Margin = new Thickness(12, 0);
        return new Panel
        {
            Height = 34, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 2),
            Children = { new Rectangle { Stroke = color, StrokeThickness = 1, StrokeDashArray = [4, 3], RadiusX = 8, RadiusY = 8, Opacity = 0.6 }, text }
        };
    }
}

/// <summary>Something that is said, by the user or by Benson.</summary>
internal sealed class SpeechBubble : Border
{
    private readonly TextBlock _text;
    private readonly Canvas _aloud = SettingsPictures.Loudspeaker(UiKit.Muted);

    public SpeechBubble(string text, bool isMine)
    {
        _text = UiKit.Text(text, 13.5, UiKit.White, FontWeight.SemiBold);
        _aloud.IsVisible = false;
        Padding = new Thickness(13, 7);
        CornerRadius = isMine ? new CornerRadius(14, 14, 4, 14) : new CornerRadius(14, 14, 14, 4);
        Background = isMine ? UiKit.Hex("#FFE0523D") : UiKit.Hex("#FF2B2D33");
        if (!isMine) (BorderBrush, BorderThickness) = (CardKit.Edge, new Thickness(1));
        MaxWidth = 150;
        // One long name is cut at its end.
        Child = isMine ? _text : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _text, _aloud } };
    }

    public string Text { get => _text.Text ?? string.Empty; set => _text.Text = value; }
    public bool IsAloud { set => _aloud.IsVisible = value; }
}

/// <summary>A clock with as much of an hour filled as Benson keeps listening.</summary>
internal sealed class MinutesRing : Panel
{
    private readonly Arc _filled = new() { Width = 61, Height = 61, StartAngle = -90, Stroke = UiKit.Hex("#FFE0523D"), StrokeThickness = 7, StrokeLineCap = PenLineCap.Round };
    private readonly TextBlock _text = UiKit.Text(string.Empty, 15, UiKit.White, FontWeight.SemiBold);

    public MinutesRing(int minutes)
    {
        (Width, Height) = (61, 61);
        _text.HorizontalAlignment = HorizontalAlignment.Center;
        Children.Add(new Ellipse { Stroke = UiKit.Hex("#17FFFFFF"), StrokeThickness = 7 });
        Children.Add(_filled);
        Children.Add(_text);
        Minutes = minutes;
    }

    public int Minutes
    {
        set
        {
            _filled.SweepAngle = 360 * SettingsCards.RingShare(value);
            _text.Text = SettingsCards.RingText(value);
        }
    }
}

/// <summary>How loud it is now, while Benson listens. It opens no microphone itself.</summary>
internal sealed class MicrophoneBars : Control
{
    private readonly AppState _state;
    private bool _hears = true;

    public MicrophoneBars(AppState state)
    {
        _state = state;
        Height = SettingsCards.MicBarsHigh;
        Width = SettingsCards.MicShape.Count * (SettingsCards.MicBarWide + SettingsCards.MicBarGap) - SettingsCards.MicBarGap;
        IsHitTestVisible = false;
        AttachedToVisualTree += (_, _) => _state.PopoverMetrics.PropertyChanged += Heard;
        DetachedFromVisualTree += (_, _) => _state.PopoverMetrics.PropertyChanged -= Heard;
    }

    /// <summary>Grey and still when the microphone gives nothing.</summary>
    public bool Hears { set { _hears = value; InvalidateVisual(); } }

    private void Heard(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PopoverMetricsState.MicLevel)) Dispatcher.UIThread.Post(InvalidateVisual);
    }

    public override void Render(DrawingContext context)
    {
        bool isListening = _hears && _state.HearsAnswers;
        var color = isListening ? CardKit.Green : UiKit.Hex("#2EFFFFFF");
        double x = 0;
        foreach (double share in SettingsCards.MicShape)
        {
            double high = SettingsCards.MicBarHigh(share, isListening, _state.PopoverMetrics.MicLevel);
            context.DrawRectangle(color, null, new Rect(x, (Bounds.Height - high) / 2, SettingsCards.MicBarWide, high), SettingsCards.MicBarWide / 2, SettingsCards.MicBarWide / 2);
            x += SettingsCards.MicBarWide + SettingsCards.MicBarGap;
        }
    }
}

/// <summary>An app or a website Benson never looks at: a tile with its first letter or a globe, its name, and a cross while the pointer is on it.</summary>
internal sealed class HiddenThing : Panel
{
    public const double Wide = 78, Side = 38;

    public HiddenThing(string name, Action remove)
    {
        (Name, Tag, Width, Background) = ("HiddenThing", name, Wide, Brushes.Transparent);
        Control sign = SensitiveSites.SiteHostFromEntry(name) is null
            ? new TextBlock { Text = SettingsCards.FirstLetter(name), FontSize = 16, FontWeight = FontWeight.Bold, Foreground = UiKit.White }
            : new Path { Data = UiKit.Geo(Globe), Stroke = UiKit.White, StrokeThickness = 1.3 };
        (sign.HorizontalAlignment, sign.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        var tile = new Border { Width = Side - 4, Height = Side - 4, Margin = new Thickness(2), CornerRadius = new CornerRadius(9), Background = UiKit.Hex("#FF526180"), Child = sign };
        var words = UiKit.Text(name, 11.5, wrap: true);
        (words.TextAlignment, words.MaxLines, words.TextTrimming, words.HorizontalAlignment) = (TextAlignment.Center, 2, TextTrimming.CharacterEllipsis, HorizontalAlignment.Center);
        var cross = CardKit.Cross(SettingsCards.StopHiding(name), remove, UiKit.White);
        (cross.Background, cross.Opacity, cross.Margin) = (UiKit.Hex("#FF595B61"), 0, new Thickness(Side - 6, 0, 0, 0));
        (cross.HorizontalAlignment, cross.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Top);
        void Sync() => cross.Opacity = IsPointerOver || cross.IsFocused ? 1 : 0;
        PointerEntered += (_, _) => Sync();
        PointerExited += (_, _) => Sync();
        cross.GotFocus += (_, _) => Sync();
        cross.LostFocus += (_, _) => Sync();
        ToolTip.SetTip(this, name);
        Children.Add(new StackPanel { Spacing = 5, Margin = new Thickness(0, 4, 0, 0), Children = { tile, words } });
        Children.Add(cross);
    }

    private const string Globe = "M 8,0.7 C 12,0.7 15.3,4 15.3,8 C 15.3,12 12,15.3 8,15.3 C 4,15.3 0.7,12 0.7,8 C 0.7,4 4,0.7 8,0.7 Z M 0.9,8 L 15.1,8 M 8,0.7 C 11.5,4.4 11.5,11.6 8,15.3 M 8,0.7 C 4.5,4.4 4.5,11.6 8,15.3";

    /// <summary>The place for one more.</summary>
    public static Button Another(Func<string, bool> hide)
    {
        var button = UiKit.Button(string.Empty, () => { });
        var words = UiKit.Text(SettingsCards.Add, 11.5, UiKit.Muted);
        words.HorizontalAlignment = HorizontalAlignment.Center;
        button.Content = new StackPanel
        {
            Spacing = 5,
            Children =
            {
                new Panel
                {
                    Width = Side - 4, Height = Side - 4, Margin = new Thickness(2),
                    Children =
                    {
                        new Rectangle { Stroke = UiKit.Hex("#66FFFFFF"), StrokeThickness = 1.3, StrokeDashArray = [4, 3], RadiusX = 9, RadiusY = 9 },
                        new Path { Data = UiKit.Geo("M 6,0 L 6,12 M 0,6 L 12,6"), Stroke = UiKit.Muted, StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    }
                },
                words
            }
        };
        (button.Name, button.Width, button.Padding, button.Background) = ("HideAnother", Wide, new Thickness(0, 4, 0, 0), UiKit.Transparent);
        (button.VerticalAlignment, button.HorizontalContentAlignment) = (VerticalAlignment.Top, HorizontalAlignment.Center);
        AutomationProperties.SetName(button, "Hide another app or website");
        return CardKit.Asks(button, SettingsCards.HideExample, SettingsCards.Hide, hide);
    }
}
