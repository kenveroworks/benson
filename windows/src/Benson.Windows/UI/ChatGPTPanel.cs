using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using static Benson.Windows.UI.ScheduleCard;

namespace Benson.Windows.UI;

/// <summary>OpenAI in Settings: by key or on the user's ChatGPT plan, and for the plan the account, the model and fast mode.</summary>
internal sealed class ChatGPTPanel : WpfControls.StackPanel
{
    private readonly AppState _state;
    private readonly ChatGPTSignIn _signIn;
    private readonly WpfControls.TextBlock _accessDetail = Small(string.Empty);
    private readonly Dictionary<LLMProviderChoice, WpfControls.Button> _access = [];
    private readonly WpfControls.StackPanel _plan = new() { Margin = new Wpf.Thickness(0, 6, 0, 0) };
    private readonly WpfControls.TextBlock _account = new() { FontSize = 11.8 };
    private readonly WpfControls.TextBlock _note = Small(string.Empty);
    private readonly WpfControls.StackPanel _buttons = new() { Orientation = WpfControls.Orientation.Horizontal, Margin = new Wpf.Thickness(0, 0, 0, 8) };
    private readonly WpfControls.Button _start, _another, _cancel, _usage, _signOut, _refresh;
    private readonly WpfControls.StackPanel _signedIn = new();
    private readonly WpfControls.ComboBox _models = WpfHelpers.MakeDarkComboBox();
    private readonly WpfControls.TextBlock _modelNote = Small(string.Empty);
    private readonly WpfControls.Grid _fastRow;
    private readonly WpfControls.TextBlock _fastDetail = Small(string.Empty);
    private readonly WpfControls.CheckBox _fast;
    private readonly WpfControls.Border _welcome;
    private LLMProviderChoice? _shown;
    private bool _isSyncing;

    /// <param name="onSwitch">Runs before the way to use OpenAI changes.</param>
    /// <param name="onSignedIn">Runs after the browser has finished a sign-in.</param>
    public ChatGPTPanel(AppState state, Action onSwitch, Action onSignedIn)
    {
        _state = state;
        _signIn = new ChatGPTSignIn(state, WpfHelpers.OpenInBrowser);
        _signIn.Changed += () => Dispatcher.BeginInvoke(Sync);
        Margin = new Wpf.Thickness(0, 0, 0, 6);

        Children.Add(new WpfControls.TextBlock { Text = ChatGPTSignIn.AccessTitle, FontSize = 11.8, Margin = new Wpf.Thickness(0, 0, 0, 4) });
        var access = SettingsWindow.MakeSegmentedContainer();
        var segments = (WpfControls.Grid)access.Child;
        foreach (var (choice, label) in ((LLMProviderChoice, string)[])[(LLMProviderChoice.OpenAI, ChatGPTSignIn.ByKey), (LLMProviderChoice.ChatGPT, ChatGPTSignIn.ByPlan)])
        {
            var button = SettingsWindow.MakeSegmentButton(label, () => { onSwitch(); _state.ProviderChoice = choice; });
            WpfControls.Grid.SetColumn(button, segments.ColumnDefinitions.Count);
            segments.ColumnDefinitions.Add(new() { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            segments.Children.Add(button);
            _access[choice] = button;
        }
        Children.Add(access);
        _accessDetail.Margin = new Wpf.Thickness(0, 4, 0, 0);
        Children.Add(_accessDetail);

        async void Start(bool asNewAccount)
        {
            if (await _signIn.StartAsync(asNewAccount)) _ = Dispatcher.BeginInvoke(onSignedIn);
        }
        _start = WpfHelpers.MakeModernButton(
            ChatGPTSignIn.Title, () => Start(false), cornerRadius: 6, padding: new Wpf.Thickness(10, 4.5, 10, 4.5), fontSize: 11.5, isPrimary: true);
        _another = Button(ChatGPTSignIn.AnotherAccount, () => Start(true));
        _cancel = Button("Cancel", _signIn.Cancel);
        _usage = Button(ChatGPTSignIn.ManageUsage, OpenUsage);
        _usage.ToolTip = ChatGPTSignIn.ManageUsageHelp;
        _signOut = Button(ChatGPTSignIn.SignOutLabel, () => _ = _signIn.SignOutAsync());
        foreach (var button in (WpfControls.Button[])[_start, _another, _cancel, _usage, _signOut])
        {
            button.Margin = new Wpf.Thickness(0, 0, 6, 0);
            _buttons.Children.Add(button);
        }

        _refresh = Button("\u21BB", () => _ = _signIn.LoadModelsAsync());
        _refresh.ToolTip = ChatGPTSignIn.RefreshModels;
        _refresh.Margin = new Wpf.Thickness(6, 0, 0, 0);
        WpfAutomation.AutomationProperties.SetName(_refresh, ChatGPTSignIn.RefreshModels);
        WpfAutomation.AutomationProperties.SetName(_models, "ChatGPT model");
        _models.SelectionChanged += (_, _) =>
        {
            if (!_isSyncing && _models.SelectedItem is WpfControls.ComboBoxItem { Tag: string id }) _state.ChatGPTModelId = id;
        };
        _fast = WpfHelpers.MakeDarkToggle(state.ChatGPTFastMode, on => { if (!_isSyncing) _state.ChatGPTFastMode = on; });
        WpfAutomation.AutomationProperties.SetName(_fast, ChatGPTSignIn.FastModeTitle);
        _fastRow = Pair(Titled(ChatGPTSignIn.FastModeTitle, _fastDetail), _fast);
        _signedIn.Children.Add(new WpfControls.TextBlock { Text = "Model", FontSize = 11.8, Margin = new Wpf.Thickness(0, 0, 0, 4) });
        var model = Pair(_models, _refresh);
        model.Margin = new Wpf.Thickness(0, 0, 0, 4);
        _signedIn.Children.Add(model);
        _modelNote.Margin = new Wpf.Thickness(0, 0, 0, 8);
        _signedIn.Children.Add(_modelNote);
        _signedIn.Children.Add(_fastRow);

        _welcome = MakeWelcome();
        _plan.Children.Add(_welcome);
        _plan.Children.Add(Titled(_account, _note));
        _plan.Children.Add(_buttons);
        _plan.Children.Add(_signedIn);
        Children.Add(_plan);
        _plan.IsVisibleChanged += (_, e) => { if (e.NewValue is true) _ = _signIn.RefreshAsync(); };
        Sync();
    }

    private static WpfControls.StackPanel Titled(string title, WpfControls.TextBlock detail) => Titled(new WpfControls.TextBlock { Text = title, FontSize = 11.8 }, detail);

    private static WpfControls.StackPanel Titled(WpfControls.TextBlock title, WpfControls.TextBlock detail) =>
        new() { Margin = new Wpf.Thickness(0, 0, 10, 6), Children = { title, detail } };

    private static void OpenUsage() => _ = WpfHelpers.OpenInBrowser(new Uri(ChatGPTOAuth.UsageUrl));

    /// <summary>Shown once, after the first sign-in: what is used from now on.</summary>
    private WpfControls.Border MakeWelcome()
    {
        var done = WpfHelpers.MakeModernButton(ChatGPTSignIn.WelcomeDone, _signIn.EndWelcome, cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11, isPrimary: true);
        done.Margin = new Wpf.Thickness(0, 6, 6, 0);
        var usage = Button(ChatGPTSignIn.ManageUsage, () => { _signIn.EndWelcome(); OpenUsage(); });
        usage.Margin = new Wpf.Thickness(0, 6, 0, 0);
        var text = Small(ChatGPTSignIn.WelcomeText, WpfHelpers.TextSecondaryBrush);
        text.Margin = new Wpf.Thickness(0, 3, 0, 0);
        var box = WpfHelpers.MakeRoundedBorder(
            new WpfControls.StackPanel
            {
                Children =
                {
                    new WpfControls.TextBlock { Text = ChatGPTSignIn.WelcomeTitle, FontSize = 11.8, FontWeight = Wpf.FontWeights.SemiBold, TextWrapping = Wpf.TextWrapping.Wrap },
                    text,
                    new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, Children = { done, usage } }
                }
            },
            cornerRadius: 8, background: WpfHelpers.AccentBlueTintBrush, padding: new Wpf.Thickness(10, 8, 10, 8));
        box.Margin = new Wpf.Thickness(0, 0, 0, 8);
        return box;
    }

    /// <summary>Shows what the app state and the sign-in say now.</summary>
    public void Sync()
    {
        var provider = _state.ProviderChoice;
        // Whoever turns to another provider no longer waits for this one.
        if (_shown is { } before && before != provider) _signIn.Cancel();
        _shown = provider;
        _isSyncing = true;
        try
        {
            Visibility = Shown(provider.Listed() == LLMProviderChoice.OpenAI);
            foreach (var (choice, button) in _access) SettingsWindow.ApplySegmentStyle(button, choice == provider);
            _accessDetail.Text = ChatGPTSignIn.AccessDetail(provider);
            _plan.Visibility = Shown(provider == LLMProviderChoice.ChatGPT);

            bool isSignedIn = _state.HasChatGPTSignIn, isIdle = !_signIn.IsWaiting && !_signIn.IsSigningOut;
            _welcome.Visibility = Shown(_signIn.ShowsWelcome && isSignedIn);
            _account.Text = isSignedIn ? ChatGPTSignIn.SignedInTitle : ChatGPTSignIn.SignedOutTitle;
            _note.Text = _signIn.Note;
            _note.Foreground = _signIn.Problem is null ? WpfHelpers.TextMutedBrush : WpfHelpers.AccentAmberBrush;
            _start.Visibility = Shown(!isSignedIn && !_signIn.IsWaiting);
            // OpenAI ties Benson's registration to one account, so another one needs a new registration.
            _another.Visibility = Shown(!isSignedIn && _signIn.OffersAnotherAccount);
            _another.ToolTip = _signIn.AnotherAccountHelp;
            _cancel.Visibility = Shown(_signIn.IsWaiting);
            _usage.Visibility = _signOut.Visibility = _signedIn.Visibility = Shown(isSignedIn);
            _start.IsEnabled = _signOut.IsEnabled = isIdle;
            _another.IsEnabled = !_signIn.IsSigningOut;

            var models = ChatGPTSignIn.Choices(_state);
            if (!_models.Items.OfType<WpfControls.ComboBoxItem>().Select(static item => (item.Tag as string, item.Content as string))
                    .SequenceEqual(models.Select(static model => ((string?)model.Id, (string?)model.Name))))
            {
                _models.Items.Clear();
                foreach (var model in models) _models.Items.Add(new WpfControls.ComboBoxItem { Content = model.Name, Tag = model.Id });
            }
            _models.SelectedIndex = models.TakeWhile(model => model.Id != _state.ChatGPTModelId).Count();
            _refresh.IsEnabled = !_signIn.IsLoadingModels;
            _modelNote.Text = _signIn.ModelNote;
            _modelNote.Foreground = _signIn.ModelsFailed ? WpfHelpers.AccentAmberBrush : WpfHelpers.TextMutedBrush;
            var fast = _state.ChatGPTModel is { OffersFastMode: true } offers ? offers : null;
            _fastRow.Visibility = Shown(fast is not null);
            if (fast is not null) _fastDetail.Text = ChatGPTSignIn.FastModeDetail(fast);
            _fast.IsChecked = _state.ChatGPTFastMode;
        }
        finally { _isSyncing = false; }
    }

    private static Wpf.Visibility Shown(bool isShown) => isShown ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;

    public void Cancel() => _signIn.Cancel();
}
