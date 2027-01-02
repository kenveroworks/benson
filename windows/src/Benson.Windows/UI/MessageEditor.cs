using System.Windows.Automation;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;
using WpfShapes = System.Windows.Shapes;

namespace Benson.Windows.UI;

/// <summary>The message on its card as a field, once the user has clicked into it. What they write is the <see cref="MessageDraft"/>.</summary>
internal sealed class MessageEditor : WpfControls.Border
{
    public const string Hint = "Ctrl+Enter sends it, Esc leaves it as it was.";
    public const string Leave = "Undo changes";

    private readonly MessageDraft _draft;
    private readonly WpfControls.TextBox _field;

    public MessageEditor(MessageDraft draft, double tallest, Action send)
    {
        _draft = draft;
        CornerRadius = new Wpf.CornerRadius(13);
        Background = WpfHelpers.HexBrush("#17FFFFFF");
        BorderBrush = WpfHelpers.HexBrush("#FF0A6EED");
        BorderThickness = new Wpf.Thickness(1.5);
        Margin = new Wpf.Thickness(0, 14, 0, 0);
        Visibility = Wpf.Visibility.Collapsed;
        _field = new WpfControls.TextBox
        {
            AcceptsReturn = true,
            TextWrapping = Wpf.TextWrapping.Wrap,
            VerticalScrollBarVisibility = WpfControls.ScrollBarVisibility.Auto,
            MinHeight = 53,
            MaxHeight = tallest - 3,
            Background = WpfHelpers.TransparentBrush,
            BorderThickness = new Wpf.Thickness(0),
            // The field has 2 of its own on each side.
            Padding = new Wpf.Thickness(9.5, 9.5, 9.5, 9.5),
            Foreground = WpfHelpers.WhiteBrush,
            CaretBrush = WpfHelpers.WhiteBrush,
            FontFamily = WpfHelpers.UiFont,
            FontSize = 13
        };
        AutomationProperties.SetName(_field, "The message");
        _field.TextChanged += (_, _) => { if (_draft.IsOpen) _draft.Words = _field.Text; };
        _field.PreviewKeyDown += (_, e) =>
        {
            bool sends = e.Key == WpfInput.Key.Enter && WpfInput.Keyboard.Modifiers == WpfInput.ModifierKeys.Control;
            if (!sends && e.Key != WpfInput.Key.Escape) return;
            e.Handled = true;
            if (sends) send();
            else _draft.Words = null;
        };
        Child = _field;
    }

    /// <summary>Shows what is being written, or goes.</summary>
    public void Sync()
    {
        string? words = _draft.Words;
        Visibility = words is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        if (words is null || _field.Text == words) return;
        _field.Text = words;
        _field.CaretIndex = words.Length;
    }

    public void TakeKeyboard()
    {
        _field.Focus();
        WpfInput.Keyboard.Focus(_field);
    }

    public static WpfShapes.Path Pencil() => new()
    {
        Data = WpfMedia.Geometry.Parse("M0.5,10.5 L1.2,7.7 L8.2,0.7 L10.3,2.8 L3.3,9.8 Z M6.7,2.2 L8.8,4.3"),
        Stroke = WpfHelpers.WhiteBrush,
        StrokeThickness = 1.1,
        StrokeLineJoin = WpfMedia.PenLineJoin.Round,
        Opacity = 0.45,
        IsHitTestVisible = false,
        HorizontalAlignment = Wpf.HorizontalAlignment.Right,
        VerticalAlignment = Wpf.VerticalAlignment.Top,
        Margin = new Wpf.Thickness(0, 11, 11, 0)
    };
}
