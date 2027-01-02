using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Benson.Core.Models;
using Benson.Core.Security;

namespace Benson.Linux.UI;

/// <summary>"Don't ask again" on the card of a message, and behind it for how long. Only a click answers it, never a voice.</summary>
internal sealed class DontAskAgain : Panel
{
    private readonly Button _offer;
    private readonly TextBlock _question = UiKit.Text(string.Empty, 12, UiKit.Hex("#ADFFFFFF"), wrap: true);
    private readonly Grid _choices;
    private PendingConfirmation? _shown;

    public DontAskAgain(Action<SendPlace, bool> onChosen)
    {
        Margin = new Thickness(0, 10, 0, 0);
        void Choose(bool onlyToday)
        {
            if (_shown?.SendsTo is { } place) onChosen(place, onlyToday);
        }
        _offer = TopBarWindow.ConfirmButton(SendPlace.Offer, "#00FFFFFF", () => Open(true), isSmall: true);
        _offer.HorizontalAlignment = HorizontalAlignment.Center;
        _offer.FontWeight = FontWeight.Medium;
        _offer.Foreground = UiKit.Hex("#ADFFFFFF");
        var today = TopBarWindow.ConfirmButton(SendPlace.ForToday, "#24FFFFFF", () => Choose(onlyToday: true), isSmall: true);
        var always = TopBarWindow.ConfirmButton(SendPlace.Always, "#24FFFFFF", () => Choose(onlyToday: false), isSmall: true);
        Grid.SetColumn(today, 1);
        Grid.SetColumn(always, 2);
        _choices = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6, Children = { _question, today, always } };
        Children.AddRange([_offer, _choices]);
    }

    public void Show(PendingConfirmation pending)
    {
        if (ReferenceEquals(pending, _shown)) return;
        _shown = pending;
        _question.Text = pending.SendsTo?.Question ?? string.Empty;
        IsVisible = pending.SendsTo is not null;
        Open(false);
    }

    private void Open(bool isOpen) => (_offer.IsVisible, _choices.IsVisible) = (!isOpen, isOpen);
}
