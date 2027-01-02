using Benson.Core.Models;
using Benson.Core.Security;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;

namespace Benson.Windows.UI;

/// <summary>"Don't ask again" on the card of a message, and behind it for how long. Only a click answers it, never a voice.</summary>
internal sealed class DontAskAgain : WpfControls.Grid
{
    private readonly WpfControls.Button _offer;
    private readonly WpfControls.TextBlock _question;
    private readonly WpfControls.Grid _choices = new();
    private PendingConfirmation? _shown;

    public DontAskAgain(Action<SendPlace, bool> onChosen)
    {
        Margin = new Wpf.Thickness(0, 10, 0, 0);
        void Choose(bool onlyToday)
        {
            if (_shown?.SendsTo is { } place) onChosen(place, onlyToday);
        }
        _offer = StatusPillWindow.MakeConfirmButton(SendPlace.Offer, "#00FFFFFF", "#1CFFFFFF", () => Open(true), isSmall: true);
        _offer.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        _offer.Foreground = WpfHelpers.HexBrush("#ADFFFFFF");
        _question = new WpfControls.TextBlock
        {
            FontFamily = WpfHelpers.UiFont,
            FontSize = 12,
            Foreground = WpfHelpers.HexBrush("#ADFFFFFF"),
            TextWrapping = Wpf.TextWrapping.Wrap,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var today = StatusPillWindow.MakeConfirmButton(SendPlace.ForToday, "#24FFFFFF", "#38FFFFFF", () => Choose(onlyToday: true), isSmall: true);
        var always = StatusPillWindow.MakeConfirmButton(SendPlace.Always, "#24FFFFFF", "#38FFFFFF", () => Choose(onlyToday: false), isSmall: true);
        today.Margin = new Wpf.Thickness(10, 0, 6, 0);
        _choices.ColumnDefinitions.Add(new WpfControls.ColumnDefinition());
        _choices.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        _choices.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        SetColumn(today, 1);
        SetColumn(always, 2);
        foreach (var part in new Wpf.UIElement[] { _question, today, always }) _choices.Children.Add(part);
        Children.Add(_offer);
        Children.Add(_choices);
    }

    public void Show(PendingConfirmation pending)
    {
        if (ReferenceEquals(pending, _shown)) return;
        _shown = pending;
        _question.Text = pending.SendsTo?.Question ?? string.Empty;
        Visibility = pending.SendsTo is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        Open(false);
    }

    private void Open(bool isOpen)
    {
        _offer.Visibility = isOpen ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        _choices.Visibility = isOpen ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
    }
}
