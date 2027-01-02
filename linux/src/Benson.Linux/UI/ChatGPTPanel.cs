using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;

namespace Benson.Linux.UI;

/// <summary>
/// OpenAI on the user's ChatGPT plan. In Settings: the account, the model and fast mode. In a first setup: one button, and what is
/// connected once it has worked.
/// </summary>
internal sealed class ChatGPTPanel : StackPanel
{
    private readonly AppState _state;
    private readonly ChatGPTSignIn _signIn;
    private readonly bool _isSetup;
    private readonly TextBlock _account = UiKit.Words(string.Empty, 12.5);
    private readonly TextBlock _note = UiKit.Words(string.Empty, 11, UiKit.Muted, wrap: true);
    private readonly Button _start, _another, _cancel, _usage, _signOut, _refresh;
    private readonly StackPanel _signedIn = new() { Spacing = 8 };
    private readonly ContentControl _models = new();
    private readonly TextBlock _modelNote = UiKit.Words(string.Empty, 11, UiKit.Muted, wrap: true);
    private readonly TextBlock _fastDetail = UiKit.Words(string.Empty, 11, UiKit.Muted, wrap: true);
    private readonly Control _fastRow;
    private readonly Border _welcome;
    private (string Chosen, string Names)? _shownModels;

    /// <param name="start">Starts a sign-in, with another account when true.</param>
    public ChatGPTPanel(AppState state, ChatGPTSignIn signIn, Func<Uri, Task<bool>> openBrowser, Action<bool> start, bool isSetup)
    {
        (_state, _signIn, _isSetup) = (state, signIn, isSetup);
        Name = "ChatGPTPanel";
        Spacing = 8;
        void OpenUsage() => _ = openBrowser(new Uri(ChatGPTOAuth.UsageUrl));

        _start = UiKit.Button(ChatGPTSignIn.Title, () => start(false), primary: true);
        _another = UiKit.Button(ChatGPTSignIn.AnotherAccount, () => start(true));
        _cancel = UiKit.Button("Cancel", signIn.Cancel);
        _usage = UiKit.Button(ChatGPTSignIn.ManageUsage, OpenUsage, tip: ChatGPTSignIn.ManageUsageHelp);
        _signOut = UiKit.Button(ChatGPTSignIn.SignOutLabel, () => _ = signIn.SignOutAsync());
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _start, _another, _cancel, _usage, _signOut } };

        _refresh = UiKit.Button("\u21BB", () => _ = signIn.LoadModelsAsync(), tip: ChatGPTSignIn.RefreshModels);
        AutomationProperties.SetName(_refresh, ChatGPTSignIn.RefreshModels);
        _signedIn.Children.Add(Line(UiKit.Words("Model", 12.5), _modelNote,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _models, _refresh } }));
        var fast = UiKit.Toggle(state.ChatGPTFastMode, on => state.ChatGPTFastMode = on);
        AutomationProperties.SetName(fast, ChatGPTSignIn.FastModeTitle);
        _fastRow = Line(UiKit.Words(ChatGPTSignIn.FastModeTitle, 12.5), _fastDetail, fast);
        _signedIn.Children.Add(_fastRow);

        _welcome = MakeWelcome(OpenUsage);
        Children.Add(_welcome);
        if (isSetup)
        {
            Children.Add(_account);
            Children.Add(buttons);
            Children.Add(_note);
        }
        else
        {
            Children.Add(Line(_account, _note, buttons));
            Children.Add(_signedIn);
        }
        Sync();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ = _isSetup ? _signIn.RefreshAccountAsync() : _signIn.RefreshAsync();
    }

    private static Grid Line(TextBlock title, TextBlock detail, Control control)
    {
        var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        line.Children.Add(new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { title, detail } });
        Grid.SetColumn(control, 1);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new Thickness(12, 0, 0, 0);
        line.Children.Add(control);
        return line;
    }

    /// <summary>Shown once, after the first sign-in: what is used from now on.</summary>
    private Border MakeWelcome(Action openUsage) => new()
    {
        Name = "ChatGPTWelcome",
        Background = UiKit.Hex("#2E63B3FF"),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 9),
        Child = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                UiKit.Words(ChatGPTSignIn.WelcomeTitle, 12.5, weight: FontWeight.SemiBold, wrap: true),
                UiKit.Words(ChatGPTSignIn.WelcomeText, 11.5, UiKit.Muted, wrap: true),
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        UiKit.Button(ChatGPTSignIn.WelcomeDone, _signIn.EndWelcome, primary: true),
                        UiKit.Button(ChatGPTSignIn.ManageUsage, () => { _signIn.EndWelcome(); openUsage(); })
                    }
                }
            }
        }
    };

    /// <summary>Shows what the app state and the sign-in say now.</summary>
    public void Sync()
    {
        bool isSignedIn = _state.HasChatGPTSignIn, isWaiting = _signIn.IsWaiting, isIdle = !isWaiting && !_signIn.IsSigningOut;
        // A first setup says it in its own words.
        _welcome.IsVisible = _signIn.ShowsWelcome && isSignedIn && !_isSetup;
        _account.Text = !_isSetup ? isSignedIn ? ChatGPTSignIn.SignedInTitle : ChatGPTSignIn.SignedOutTitle : $"\u2713 {_signIn.Connected}";
        _account.IsVisible = !_isSetup || isSignedIn;
        _note.Text = !_isSetup ? _signIn.Note : isSignedIn ? ChatGPTSignIn.SetupDone : _signIn.SetupNote;
        _note.Foreground = _signIn.Problem is null ? UiKit.Muted : UiKit.Amber;
        _start.Content = _isSetup && isWaiting ? OpenRouterSignIn.Waiting : ChatGPTSignIn.Title;
        _start.IsVisible = !isSignedIn && (_isSetup || !isWaiting);
        // OpenAI ties Benson's registration to one account, so another one needs a new registration.
        _another.IsVisible = !isSignedIn && _signIn.OffersAnotherAccount && (!_isSetup || isWaiting || _signIn.Problem is not null);
        ToolTip.SetTip(_another, _signIn.AnotherAccountHelp);
        _cancel.IsVisible = isWaiting;
        _usage.IsVisible = isSignedIn;
        _signOut.IsVisible = isSignedIn && !_isSetup;
        _start.IsEnabled = _signOut.IsEnabled = isIdle;
        _another.IsEnabled = !_signIn.IsSigningOut;

        _signedIn.IsVisible = isSignedIn;
        var models = ChatGPTSignIn.Choices(_state);
        var shown = (_state.ChatGPTModelId, string.Join('\n', models.Select(static model => $"{model.Id} {model.Name}")));
        if (_shownModels != shown)
        {
            _shownModels = shown;
            var combo = UiKit.Combo(models.Select(static model => (model.Id, model.Name)), _state.ChatGPTModelId, id => _state.ChatGPTModelId = id);
            combo.Name = "ChatGPTModelCombo";
            AutomationProperties.SetName(combo, "ChatGPT model");
            _models.Content = combo;
        }
        _refresh.IsEnabled = !_signIn.IsLoadingModels;
        _modelNote.Text = _signIn.ModelNote;
        _modelNote.Foreground = _signIn.ModelsFailed ? UiKit.Amber : UiKit.Muted;
        var offers = _state.ChatGPTModel is { OffersFastMode: true } model ? model : null;
        _fastRow.IsVisible = offers is not null;
        if (offers is not null) _fastDetail.Text = ChatGPTSignIn.FastModeDetail(offers);
    }
}
