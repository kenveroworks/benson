using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Benson.Core.State;
using Benson.Core.Updates;

namespace Benson.Linux.UI;

/// <summary>What is new, or that a new version is out, in the look of Benson's other cards (<see cref="UpdateCard"/>).</summary>
internal sealed class UpdateCardView : Border
{
    private readonly Action<bool> _onAnswer;
    private readonly Action _onLink;
    private UpdateCard? _card;

    public UpdateCardView(Action<bool> onAnswer, Action onLink)
    {
        (_onAnswer, _onLink) = (onAnswer, onLink);
        Width = 340;
        Background = UiKit.Black;
        BorderBrush = UiKit.Hex("#21FFFFFF");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(26);
        Padding = new Thickness(19);
        Margin = new Thickness(0, 6, 0, 0);
        IsVisible = false;
    }

    public void Show(UpdateCard? card)
    {
        IsVisible = card is not null;
        if (card is null || ReferenceEquals(card, _card)) return;
        _card = card;
        Child = Content(card);
    }

    /// <summary>What lies on the mark's rings, as the user likes it.</summary>
    public BensonMark.Figure Figure { get; set; }

    private StackPanel Content(UpdateCard card)
    {
        var mark = new BensonMarkView(22) { Figure = Figure, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        var stack = new StackPanel { Children = { new DockPanel { Children = { mark, UiKit.Text(card.Title, 17, weight: FontWeight.SemiBold, wrap: true) } } } };
        if (card.Message.Length > 0)
        {
            var message = UiKit.Text(card.Message, 13, UiKit.Hex("#ADFFFFFF"), wrap: true);
            message.Margin = new Thickness(0, 8, 0, 0);
            stack.Children.Add(message);
        }
        if (card.Kind == UpdateCardKind.Updating) stack.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, MinHeight = 3, Margin = new Thickness(0, 16, 0, 0) });
        int before = stack.Children.Count;
        foreach (string line in card.Lines)
        {
            var dot = new Ellipse { Width = 5, Height = 5, Fill = UiKit.Hex("#FF0A6EED"), Margin = new Thickness(0, 7, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            stack.Children.Add(new DockPanel
            {
                Margin = new Thickness(0, stack.Children.Count == before ? 14 : 8, 0, 0),
                Children = { dot, UiKit.Text(line, 13.5, UiKit.Hex("#DBFFFFFF"), wrap: true) }
            });
        }
        if (card.Yes is { } yes)
        {
            var allow = TopBarWindow.ConfirmButton(yes, "#FF0A6EED", () => _onAnswer(true));
            var buttons = card.No is { } no
                ? TopBarWindow.ConfirmButtons(TopBarWindow.ConfirmButton(no, "#24FFFFFF", () => _onAnswer(false)), allow)
                : TopBarWindow.ConfirmButtons(allow);
            // Equally wide, unless the font is a wide one and a button needs more for its words.
            foreach (var button in buttons.Children.OfType<Button>())
            {
                var words = UiKit.Text((string)button.Content!, button.FontSize, weight: button.FontWeight);
                words.Measure(Size.Infinity);
                buttons.ColumnDefinitions[Grid.GetColumn(button)].MinWidth = Math.Ceiling(words.DesiredSize.Width) + 24;
            }
            stack.Children.Add(buttons);
        }
        if (card.Link is { } link)
        {
            var open = UiKit.Button(link, _onLink);
            open.Background = Brushes.Transparent;
            open.Foreground = UiKit.Hex("#8CFFFFFF");
            open.HorizontalAlignment = HorizontalAlignment.Center;
            open.Margin = new Thickness(0, 9, 0, -4);
            open.Cursor = new Cursor(StandardCursorType.Hand);
            stack.Children.Add(open);
        }
        return stack;
    }
}
