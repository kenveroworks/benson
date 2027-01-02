using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>The message on its card as a field, once the user has clicked into it. What they write is the <see cref="MessageDraft"/>.</summary>
internal sealed class MessageEditor : Border
{
    public const string Hint = "Ctrl+Enter sends it, Esc leaves it as it was.";
    public const string Leave = "Undo changes";

    private readonly MessageDraft _draft;
    private readonly TextBox _field;

    public MessageEditor(MessageDraft draft, double tallest, Action send)
    {
        _draft = draft;
        CornerRadius = new CornerRadius(13);
        Background = UiKit.Hex("#17FFFFFF");
        BorderBrush = UiKit.Hex("#FF0A6EED");
        BorderThickness = new Thickness(1.5);
        Margin = new Thickness(0, 14, 0, 0);
        IsVisible = false;
        _field = UiKit.Bare(new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 53,
            MaxHeight = tallest - 3,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(11.5, 9.5),
            Foreground = UiKit.White,
            CaretBrush = UiKit.White,
            FontSize = 13
        });
        AutomationProperties.SetName(_field, "The message");
        _field.TextChanged += (_, _) => { if (_draft.IsOpen) _draft.Words = _field.Text ?? string.Empty; };
        // Before the field takes Enter for a new line.
        _field.AddHandler(KeyDownEvent, (_, e) =>
        {
            bool sends = e.Key is Key.Enter && e.KeyModifiers == KeyModifiers.Control;
            if (!sends && e.Key != Key.Escape) return;
            e.Handled = true;
            if (sends) send();
            else _draft.Words = null;
        }, RoutingStrategies.Tunnel);
        Child = _field;
    }

    /// <summary>Shows what is being written, or goes.</summary>
    public void Sync()
    {
        string? words = _draft.Words;
        IsVisible = words is not null;
        if (words is null || _field.Text == words) return;
        _field.Text = words;
        _field.CaretIndex = words.Length;
    }

    public void TakeKeyboard() => _field.Focus();

    public static Avalonia.Controls.Shapes.Path Pencil() => new()
    {
        Data = UiKit.Geo("M0.5,10.5 L1.2,7.7 L8.2,0.7 L10.3,2.8 L3.3,9.8 Z M6.7,2.2 L8.8,4.3"),
        Stroke = UiKit.White,
        StrokeThickness = 1.1,
        StrokeJoin = PenLineJoin.Round,
        Opacity = 0.45,
        IsHitTestVisible = false,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 10, 10, 0)
    };
}
