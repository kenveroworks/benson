using Benson.Core.State;
using Benson.Core.Updates;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfShapes = System.Windows.Shapes;

namespace Benson.Windows.UI;

/// <summary>What is new, or that a new version is out, in the look of Benson's other cards (<see cref="UpdateCard"/>).</summary>
internal sealed class UpdateCardView : WpfControls.Border
{
    private readonly Action<bool> _onAnswer;
    private readonly Action _onLink;
    private UpdateCard? _card;

    public UpdateCardView(Action<bool> onAnswer, Action onLink)
    {
        (_onAnswer, _onLink) = (onAnswer, onLink);
        Width = 340;
        CornerRadius = new Wpf.CornerRadius(26);
        Background = WpfHelpers.BlackBrush;
        BorderBrush = StatusPillWindow.CardBorderBrush;
        BorderThickness = new Wpf.Thickness(1);
        Padding = new Wpf.Thickness(19);
        Margin = new Wpf.Thickness(0, 6, 0, 0);
        HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        Visibility = Wpf.Visibility.Collapsed;
        Effect = WpfHelpers.MakeShadow(blurRadius: 20, shadowDepth: 8, opacity: 0.44);
    }

    public void Show(UpdateCard? card)
    {
        Visibility = card is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        if (card is null || ReferenceEquals(card, _card)) return;
        _card = card;
        Child = Content(card);
    }

    /// <summary>What lies on the mark's rings, as the user likes it.</summary>
    public BensonMark.Figure Figure { get; set; }

    private WpfControls.StackPanel Content(UpdateCard card)
    {
        var header = new WpfControls.DockPanel();
        var mark = new BensonMarkView(22, Figure) { Margin = new Wpf.Thickness(0, 0, 10, 0), VerticalAlignment = Wpf.VerticalAlignment.Top };
        header.Children.Add(mark);
        header.Children.Add(Text(card.Title, 17, "#FFFFFFFF", Wpf.FontWeights.SemiBold));
        var stack = new WpfControls.StackPanel { Children = { header } };
        if (card.Message.Length > 0)
        {
            var message = Text(card.Message, 13, "#ADFFFFFF");
            message.Margin = new Wpf.Thickness(0, 8, 0, 0);
            stack.Children.Add(message);
        }
        if (card.Kind == UpdateCardKind.Updating)
            stack.Children.Add(new WpfControls.ProgressBar { IsIndeterminate = true, Height = 3, BorderThickness = new Wpf.Thickness(0), Margin = new Wpf.Thickness(0, 16, 0, 0) });
        foreach (string line in card.Lines)
        {
            var row = new WpfControls.DockPanel { Margin = new Wpf.Thickness(0, stack.Children.Count == 1 ? 14 : 8, 0, 0) };
            row.Children.Add(new WpfShapes.Ellipse
            {
                Width = 5, Height = 5, Fill = WpfHelpers.HexBrush("#FF0A6EED"), Margin = new Wpf.Thickness(0, 7, 10, 0), VerticalAlignment = Wpf.VerticalAlignment.Top
            });
            row.Children.Add(Text(line, 13.5, "#DBFFFFFF"));
            stack.Children.Add(row);
        }
        if (card.Yes is { } yes)
        {
            var allow = StatusPillWindow.MakeConfirmButton(yes, "#FF0A6EED", "#FF2A84F5", () => _onAnswer(true));
            stack.Children.Add(card.No is { } no
                ? StatusPillWindow.BuildConfirmButtons(StatusPillWindow.MakeConfirmButton(no, "#24FFFFFF", "#38FFFFFF", () => _onAnswer(false)), allow)
                : StatusPillWindow.BuildConfirmButtons(allow));
        }
        if (card.Link is { } link)
        {
            var open = WpfHelpers.MakeModernButton(
                Text(link, 12, "#8CFFFFFF"), _onLink, cornerRadius: 8, padding: new Wpf.Thickness(8, 3, 8, 3), background: WpfHelpers.TransparentBrush,
                hoverBackground: WpfHelpers.HexBrush("#14FFFFFF"), borderBrush: WpfHelpers.TransparentBrush, focusable: false);
            open.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
            open.Margin = new Wpf.Thickness(0, 9, 0, -4);
            open.Cursor = WpfInput.Cursors.Hand;
            Wpf.Automation.AutomationProperties.SetName(open, link);
            stack.Children.Add(open);
        }
        return stack;
    }

    private static WpfControls.TextBlock Text(string text, double size, string color, Wpf.FontWeight? weight = null) => new()
    {
        Text = text,
        FontFamily = WpfHelpers.UiFont,
        FontSize = size,
        FontWeight = weight ?? Wpf.FontWeights.Normal,
        Foreground = WpfHelpers.HexBrush(color),
        TextWrapping = Wpf.TextWrapping.Wrap
    };
}
