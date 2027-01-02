using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;

namespace Benson.Windows.UI;

/// <summary>Benson Pro in Settings: what is left of the month for who has it, and one quiet card for who doesn't.</summary>
public sealed partial class SettingsWindow
{
    private readonly BensonProAccount _pro;
    private readonly List<Action> _syncPro = [];

    private void ProChanged()
    {
        foreach (var sync in _syncPro) sync();
    }

    /// <summary>Among the cards of the model page.</summary>
    private WpfControls.Border ProCard()
    {
        var words = new CardWords(new CardText(string.Empty, string.Empty, string.Empty));
        var card = CardKit.Card(CardKit.Across(12, new SettingsIcon("persona", CardKit.IconSize), words, ProButtons()));
        void Sync()
        {
            words.Say(new CardText(string.Empty, _pro.Title, _pro.Note, IsProblem: _pro.Trouble is not null));
            card.Visibility = CardKit.Shown(BensonPro.IsOffered(_appState));
        }
        FollowPro(card, Sync);
        return card;
    }

    /// <summary>The same behind Advanced, as a row.</summary>
    private WpfControls.Grid ProRow()
    {
        var note = Words(string.Empty);
        var row = Row(BensonPro.Name, note, ProButtons(canSignOut: true));
        FollowPro(row, () =>
        {
            note.Text = _pro.Note;
            note.Foreground = _pro.Trouble is null ? WpfHelpers.TextSecondaryBrush : WpfHelpers.AccentAmberBrush;
        });
        return row;
    }

    /// <summary>On the Usage page, while Benson works with it: what is used of the month, and the way to more.</summary>
    private Wpf.UIElement[] ProUsage()
    {
        var heading = CardKit.Heading(SettingsCards.ProMonth);
        List<Action> syncs = [];
        var shares = Beside(SettingsCards.Usual, [.. SettingsCards.InPlan.Select(part =>
        {
            var (figure, bar) = (CardKit.Figure(), new ShareBar());
            var card = AmountCard(figure, part.Title, SettingsCards.UsedThisMonth, more: bar);
            syncs.Add(() =>
            {
                var share = _pro.Plan is { Active: true } plan ? part.Of(plan) : null;
                card.Visibility = CardKit.Shown(share is not null);
                if (share is null) return;
                CardKit.Tell(figure, SettingsCards.UsedOf(share, part.IsTime));
                bar.Show(share.Part);
            });
            return card;
        })]);
        var words = new CardWords(new CardText(string.Empty, string.Empty, string.Empty));
        var more = Help(Small(BensonPro.GetMore, _pro.OpenAccount), BensonPro.GetMoreHelp);
        var extra = CardKit.Card(CardKit.Across(12, new SettingsIcon("persona", CardKit.IconSize), words, CardKit.Line(8, more, ProButtons())));
        FollowPro(extra, () =>
        {
            foreach (var sync in syncs) sync();
            words.Say(_pro.Extra);
            more.Visibility = CardKit.Shown(_pro.Plan is { Active: true } && !_pro.NeedsSignIn && !_pro.IsWaiting);
            foreach (var part in new Wpf.UIElement[] { heading, shares, extra }) part.Visibility = CardKit.Shown(_appState.UsesPro);
        });
        return [heading, shares, extra];
    }

    /// <summary>It asks what is left whenever it comes into view.</summary>
    private void FollowPro(Wpf.UIElement part, Action sync)
    {
        _syncPro.Add(sync);
        Follow(sync);
        part.IsVisibleChanged += (_, e) => { if (e.NewValue is true) _ = _pro.RefreshAsync(); };
    }

    private WpfControls.StackPanel ProButtons(bool canSignOut = false)
    {
        var cancel = Small("Cancel", _pro.Cancel);
        var get = Help(Primary(BensonPro.Get, () => _ = SignInToProAsync()), BensonPro.GetHelp);
        var signOut = Help(Small(BensonPro.SignOut, _pro.SignOut), BensonPro.SignOutHelp);
        var account = Help(Small(BensonPro.Account, _pro.OpenAccount), BensonPro.AccountHelp);
        var use = Primary(BensonPro.UseIt, () => _appState.PickProvider(LLMProviderChoice.Pro));
        void Sync()
        {
            bool isWaiting = _pro.IsWaiting, hasPro = _appState.HasPro, isIn = !_pro.NeedsSignIn && !isWaiting;
            cancel.Visibility = CardKit.Shown(isWaiting);
            get.Content = hasPro ? BensonPro.SignIn : BensonPro.Get;
            get.Visibility = CardKit.Shown(_pro.NeedsSignIn && !isWaiting);
            signOut.Visibility = CardKit.Shown(canSignOut && hasPro && !isWaiting);
            account.Visibility = CardKit.Shown(isIn);
            use.Visibility = CardKit.Shown(isIn && !_appState.UsesPro);
        }
        _syncPro.Add(Sync);
        Follow(Sync);
        return CardKit.Line(8, cancel, get, signOut, account, use);
    }

    private async Task SignInToProAsync()
    {
        CancelKeyValidation(clearStatus: true);
        if (!await _pro.SignInAsync() || _disposed) return;
        // This window hides when the browser comes in front, so it comes back when the user is signed in.
        ShowWindow();
    }
}
