using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>Benson Pro in Settings and setup: what is left of the month for who has it, and one quiet card for who doesn't.</summary>
internal sealed partial class SettingsWindow
{
    private readonly BensonProAccount _pro;
    private Action? _syncPro;

    /// <summary>Among the cards of the model page.</summary>
    private Border ProCard()
    {
        var words = new CardWords(new CardText(string.Empty, _pro.Title, _pro.Note)) { VerticalAlignment = VerticalAlignment.Center };
        var side = ProButtons();
        side.Margin = new Thickness(8, 0, 0, 0);
        _syncPro += () => words.Say(_pro.Note, _pro.Trouble is not null);
        Grid.SetColumn(words, 1);
        Grid.SetColumn(side, 2);
        var card = CardKit.Card(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Children = { new SettingsIcon("persona", CardKit.IconSize), words, side } });
        card.Name = "ProCard";
        LookAtPro();
        return card;
    }

    /// <summary>The same behind Advanced and in a first setup, where a key would be.</summary>
    private StackPanel ProRow()
    {
        var note = UiKit.Words(string.Empty, 11.5, UiKit.Muted, wrap: true);
        var buttons = ProButtons(canSignOut: !IsSetup);
        _syncPro += () =>
        {
            note.Text = _pro.Note;
            note.Foreground = _pro.Trouble is null ? UiKit.Muted : UiKit.Amber;
        };
        LookAtPro();
        return new StackPanel { Name = "ProRow", Spacing = 5, Children = { buttons, note } };
    }

    /// <summary>On the Usage page, while Benson works with it: what is used of the month, and the way to more.</summary>
    private Control[] ProUsage()
    {
        var shares = Beside(SettingsCards.Usual, [.. SettingsCards.InPlan.Select(part =>
        {
            var (figure, bar) = (CardKit.Figure(), new ShareBar());
            var card = AmountCard(figure, part.Title, SettingsCards.UsedThisMonth, more: bar);
            _syncPro += () =>
            {
                var share = _pro.Plan is { Active: true } plan ? part.Of(plan) : null;
                card.IsVisible = share is not null;
                if (share is null) return;
                CardKit.Tell(figure, SettingsCards.UsedOf(share, part.IsTime));
                bar.Show(share.Part);
            };
            return card;
        })]);
        var words = new CardWords(_pro.Extra) { VerticalAlignment = VerticalAlignment.Center };
        var more = UiKit.Button(BensonPro.GetMore, _pro.OpenAccount, tip: BensonPro.GetMoreHelp);
        var side = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Children = { more, ProButtons() } };
        _syncPro += () =>
        {
            words.Say(_pro.Extra);
            more.IsVisible = _pro.Plan is { Active: true } && !_pro.NeedsSignIn && !_pro.IsWaiting;
        };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(side, 2);
        var extra = CardKit.Card(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Children = { new SettingsIcon("persona", CardKit.IconSize), words, side } });
        extra.Name = "ProUsage";
        LookAtPro();
        return [CardKit.Heading(SettingsCards.ProMonth), shares, extra];
    }

    /// <summary>After everything of it is there.</summary>
    private void LookAtPro()
    {
        _syncPro?.Invoke();
        _ = _pro.RefreshAsync();
    }

    private StackPanel ProButtons(bool canSignOut = false)
    {
        var cancel = UiKit.Button("Cancel", _pro.Cancel);
        var get = UiKit.Button(BensonPro.Get, () => _ = SignInToProAsync(), primary: true);
        get.Name = "GetPro";
        var signOut = UiKit.Button(BensonPro.SignOut, () =>
        {
            _pro.SignOut();
            Rebuild();
        });
        var account = UiKit.Button(BensonPro.Account, _pro.OpenAccount);
        var use = UiKit.Button(BensonPro.UseIt, () =>
        {
            _state.PickProvider(LLMProviderChoice.Pro);
            Dispatcher.UIThread.Post(Rebuild);
        }, primary: true);
        ToolTip.SetTip(get, BensonPro.GetHelp);
        ToolTip.SetTip(signOut, BensonPro.SignOutHelp);
        ToolTip.SetTip(account, BensonPro.AccountHelp);
        _syncPro += () =>
        {
            bool isWaiting = _pro.IsWaiting, hasPro = _state.HasPro, isIn = !_pro.NeedsSignIn && !isWaiting;
            cancel.IsVisible = isWaiting;
            get.Content = hasPro ? BensonPro.SignIn : BensonPro.Get;
            get.IsVisible = _pro.NeedsSignIn && !isWaiting;
            signOut.IsVisible = canSignOut && hasPro && !isWaiting;
            account.IsVisible = isIn;
            use.IsVisible = isIn && !_state.UsesPro;
        };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { cancel, get, signOut, account, use } };
    }

    private async Task SignInToProAsync()
    {
        if (!await _pro.SignInAsync() || _disposed) return;
        Rebuild();
        // Benson comes back in front of the browser.
        if (IsVisible) Activate();
    }
}
