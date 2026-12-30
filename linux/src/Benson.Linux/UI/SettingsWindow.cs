using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Benson.Core;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Errands;
using Benson.Core.Images;
using Benson.Core.MCP;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;

namespace Benson.Linux.UI;

/// <summary>Everything the settings window needs from the app, as callbacks so the window stays plain UI.</summary>
internal sealed record SettingsHost(
    AppState State,
    ISecretStore Secrets,
    JarvisMemoryStore Memory,
    IAudioInputDeviceProvider Devices,
    Func<string> PlatformSummary,
    Func<IReadOnlyList<(string Key, string Value)>> Capabilities,
    Func<string> DiagnosticsText,
    Action<string> CopyToClipboard,
    Action OpenCommandBar,
    Action<bool> SetListening,
    Action NewSession,
    Action DownloadParakeet,
    Action RemoveParakeet,
    Action RetryMicrophone,
    Func<string?> MicFailure,
    Func<bool> LaunchAtLogin,
    Func<bool, bool> SetLaunchAtLogin,
    bool UpdatesInstallWhenIdle,
    Action RestartToUpdate,
    Func<Task<string>> InstallGnomeShortcuts,
    Func<string> RefusedShortcuts,
    bool DesktopHoldsShortcuts,
    Action PreviewVoice,
    Action Quit,
    Func<string?>? PrivacyMaskingWarning = null,
    Action? OpenPersonaFile = null,
    IInputInjector? Input = null,
    Func<Uri, Task<bool>>? OpenBrowser = null,
    Func<Task<OpenRouterCatalog.Catalog>>? LoadModels = null,
    Action? OpenMemoryFile = null,
    VoiceShortcutStore? VoiceShortcuts = null,
    Action? OpenShortcutsFile = null,
    Action<string>? OpenFile = null,
    bool SeesInput = true,
    LocalScheduler? Scheduler = null,
    Action<ScheduledItem>? RunScheduled = null,
    SkillEditing? Skills = null,
    Action<AboutBenson.Link>? OpenLink = null,
    UpdateNews? News = null,
    Func<MiniAppWindows?>? MiniApps = null,
    Func<ErrandDesk?>? BackgroundTasks = null,
    Func<string?>? NoOwnBrowser = null,
    ChatGPTSignIn? ChatGPT = null);

/// <summary>
/// Benson's settings, grouped like the Windows app: Setup, Voice, Shortcuts, Skills, Schedule, Privacy &amp; Safety, About. Only the
/// choices people need are settings; speech recognition, Privacy Shield and the rest just work (see AppState's
/// automatic behaviour). The few rarely needed switches sit in the collapsed Advanced section of Setup.
/// </summary>
internal sealed class SettingsWindow : Window
{
    internal static string Version { get; } = typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? BensonInfo.Version;

    private readonly SettingsHost _host;
    private readonly AppState _state;
    private readonly TabControl _tabs = new();
    private readonly OpenRouterSignIn _signIn;
    private readonly ChatGPTSignIn _chatGPT;
    /// <summary>Brings the sign-in buttons on the page up to date.</summary>
    private Action? _syncSignIn;
    /// <summary>They picked a provider here, so a first setup no longer starts on OpenRouter.</summary>
    private bool _providerPicked;
    /// <summary>"Run setup again" was pressed: the Setup page shows what a first setup shows, until it is finished or closed.</summary>
    private bool _runsSetupAgain;
    private TextBlock? _keyStatus;
    /// <summary>What the person chose for "Launch at login" here, so a rebuilt page keeps it.</summary>
    private bool? _launchAtLoginChoice;
    /// <summary>The same for the switch about updates in a first setup, which starts on.</summary>
    private bool _updatesChoice = true;
    // These are on the Voice page, and on the Setup page too until setup is done.
    private readonly List<ComboBox> _wakePhrases = [];
    private readonly List<TextBlock> _voicePackLines = [];
    private readonly List<Button> _voicePackDownloads = [];
    private readonly List<TextBlock> _micLines = [];
    private Button? _voicePackRemove;
    private TextBlock? _shortcutStatus;
    private readonly ShortcutRecorder _recorder;
    private readonly Dictionary<ShortcutUse, ShortcutControls> _shortcutRows = new();
    /// <summary>The key that was pressed for a shortcut, until it is let go.</summary>
    private Avalonia.Input.Key? _chosenKey;
    private TextBlock? _sessionCost;
    private TextBlock? _monthCost, _quarterCost, _providerCost;
    private Control? _providerRow;
    private ContentControl? _updateAvailable;
    private TextBlock? _updateLine;
    private ProgressBar? _updateProgress;
    private Button? _restartToUpdate;
    private SelectableTextBlock? _logText;
    private ScrollViewer? _logScroll;
    private Button? _clearLog;
    private int _logIsWaiting;
    private readonly List<(Control Host, TextBlock Line)> _maskingLines = [];
    private bool _disposed;

    public SettingsWindow(SettingsHost host)
    {
        _host = host;
        _state = host.State;
        _signIn = new OpenRouterSignIn(_state, host.Secrets, host.OpenBrowser ?? (_ => Task.FromResult(false)));
        _signIn.Changed += () => Dispatcher.UIThread.Post(() => _syncSignIn?.Invoke());
        _chatGPT = host.ChatGPT ?? new ChatGPTSignIn(_state, host.OpenBrowser ?? (_ => Task.FromResult(false)));
        _chatGPT.Changed += () => Dispatcher.UIThread.Post(() => _syncSignIn?.Invoke());
        _recorder = new ShortcutRecorder(_state, action => Dispatcher.UIThread.Post(action)) { Input = host.Input };
        _recorder.Changed += SyncShortcuts;
        Width = 640;
        Height = 720;
        MinWidth = 520;
        MinHeight = 480;
        Background = UiKit.PanelBg;
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Closing += (_, e) =>
        {
            if (_disposed) return;
            e.Cancel = true;
            Hide();
        };
        AddHandler(KeyDownEvent, OnShortcutKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnShortcutKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Deactivated += (_, _) => _recorder.Stop();
        PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty || IsVisible) return;
            _recorder.Stop();
            _runsSetupAgain = false;
        };
        _state.PropertyChanged += OnStateChanged;
        _state.LogChanged += OnLogChanged;
        Rebuild();
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.UpdateStatus) or nameof(AppState.AvailableUpdateTag) or nameof(AppState.UpdatesAutomatically))
            Dispatcher.UIThread.Post(RefreshUpdateLine);
        else if (e.PropertyName is nameof(AppState.UsageStats) or nameof(AppState.MonthlyUsageStats))
            Dispatcher.UIThread.Post(ShowSpending);
        else if (e.PropertyName is nameof(AppState.HasChatGPTSignIn) or nameof(AppState.ChatGPTModel))
            Dispatcher.UIThread.Post(() => _syncSignIn?.Invoke());
    }

    public void Rebuild()
    {
        Title = $"{AssistantName.Current} Settings";
        int selected = Math.Max(0, _tabs.SelectedIndex);
        _maskingLines.Clear();
        _wakePhrases.Clear();
        _voicePackLines.Clear();
        _voicePackDownloads.Clear();
        _micLines.Clear();
        _tabs.Items.Clear();
        _tabs.Items.Add(Tab("Setup", BuildSetup()));
        _tabs.Items.Add(Tab("Voice", BuildVoice()));
        _tabs.Items.Add(Tab("Shortcuts", BuildShortcuts()));
        if (_host.Skills is { } skills) _tabs.Items.Add(Tab(SkillSettingsText.PageTitle, new SkillsPage(_state, skills)));
        if (_host.MiniApps?.Invoke() is { } apps) _tabs.Items.Add(Tab(MiniAppsText.Page, new MiniAppsPage(apps)));
        _tabs.Items.Add(Tab("Schedule", new SchedulePage(_host.Scheduler ?? LocalScheduler.Shared, item => _host.RunScheduled?.Invoke(item), _host.Skills?.Store)));
        _tabs.Items.Add(Tab("Privacy & Safety", BuildPrivacy()));
        _tabs.Items.Add(Tab("About", BuildAbout()));
        _tabs.SelectedIndex = Math.Min(selected, _tabs.Items.Count - 1);
        // The tab control is created once and only its pages are rebuilt; re-parenting it would throw.
        Content ??= new DockPanel { Margin = new Thickness(12), Children = { _tabs } };
    }

    public void ShowTab(int index)
    {
        Dispatcher.UIThread.Post(() =>
        {
            Rebuild();
            _tabs.SelectedIndex = Math.Clamp(index, 0, _tabs.Items.Count - 1);
            if (!IsVisible) Show();
            Activate();
        });
    }

    public void ToggleWindow()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible) Hide();
            else ShowTab(_tabs.SelectedIndex);
        });
    }

    private static TabItem Tab(string header, Control content) => new()
    {
        Header = new TextBlock { Text = header, FontSize = 13 },
        Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(0, 10, 6, 10), Children = { content } } }
    };

    // ---------------- Setup ----------------

    private Control BuildSetup()
    {
        var stack = new StackPanel();
        if (!_state.HasUsablePrimaryProvider)
        {
            stack.Children.Add(UiKit.Section("Welcome to Benson",
                UiKit.Text("Add a model provider key below. Benson uses your own key, so you pay the provider directly and nothing to Benson.", 12, UiKit.Muted, wrap: true),
                UiKit.Text(_host.PlatformSummary(), 12, UiKit.Accent, wrap: true)));
        }

        var shown = ShownProvider;
        var providers = new List<(LLMProviderChoice, string)>
        {
            (LLMProviderChoice.OpenRouter, "OpenRouter (recommended)"),
            (LLMProviderChoice.Anthropic, "Anthropic"),
            (LLMProviderChoice.OpenAI, "OpenAI"),
            (LLMProviderChoice.Custom, "Custom / local (advanced)")
        };
        // Not in a first setup: next to the recommended DeepSeek on OpenRouter it would be mistaken for it.
        if (!IsSetup || shown == LLMProviderChoice.DeepSeek) providers.Insert(3, (LLMProviderChoice.DeepSeek, "DeepSeek"));
        var providerCombo = UiKit.Combo(providers, shown.Listed(), v =>
        {
            _signIn.Cancel();
            _chatGPT.Cancel();
            _providerPicked = true;
            _state.PickProvider(v);
            Dispatcher.UIThread.Post(Rebuild);
        });
        providerCombo.Name = "ProviderCombo";

        var account = shown.Listed() switch
        {
            LLMProviderChoice.OpenAI => SecretAccount.OpenAI,
            LLMProviderChoice.OpenRouter => SecretAccount.OpenRouter,
            LLMProviderChoice.DeepSeek => SecretAccount.DeepSeek,
            LLMProviderChoice.Custom => SecretAccount.Custom,
            _ => SecretAccount.Anthropic
        };
        var keyBox = new TextBox { PasswordChar = '\u2022', Watermark = "Paste your API key", MinWidth = 280, FontSize = 12 };
        _keyStatus = UiKit.Text(_host.Secrets.Exists(account) ? "A key is saved in your keyring." : "No key saved yet.", 11.5, UiKit.Muted, wrap: true);
        var keyRow = KeyRow(account, keyBox, _keyStatus);

        var best = UiKit.Text(OpenRouterCatalog.BestInOurTests, 12, UiKit.Accent, wrap: true);
        best.Name = "BestInOurTests";
        var providerSection = UiKit.Section("Model provider", best, UiKit.Row("Provider", providerCombo));
        var providerRows = (StackPanel)providerSection.Child!;
        _syncSignIn = null;
        if (shown == LLMProviderChoice.OpenRouter && !_state.HasOpenRouterKey)
        {
            providerRows.Children.Add(BuildSignIn(keyBox));
            providerRows.Children.Add(UiKit.Text("Or paste a key", 12.5));
        }
        // A first setup offers the plan above the key, and Settings a choice between the two.
        bool isOnPlan = shown.Listed() == LLMProviderChoice.OpenAI && (IsSetup ? ChatGPTSignIn.IsUsed(_state) : shown == LLMProviderChoice.ChatGPT);
        if (shown.Listed() == LLMProviderChoice.OpenAI)
        {
            if (!IsSetup) providerRows.Children.Add(BuildOpenAIAccess(shown));
            if (isOnPlan || (IsSetup && !_state.HasOpenAIKey)) providerRows.Children.Add(BuildChatGPT(keyBox));
            if (IsSetup && !isOnPlan && !_state.HasOpenAIKey) providerRows.Children.Add(UiKit.Text("Or paste a key", 12.5));
        }
        keyRow.IsVisible = _keyStatus.IsVisible = !isOnPlan;
        providerRows.Children.Add(keyRow);
        providerRows.Children.Add(_keyStatus);
        switch (shown)
        {
            case LLMProviderChoice.ChatGPT or LLMProviderChoice.OpenAI when isOnPlan:
                break;
            case LLMProviderChoice.OpenRouter:
                var modelId = TextField(_state.OpenRouterModelId, v => _state.OpenRouterModelId = v);
                providerRows.Children.Add(UiKit.Row("Model", modelId, $"The OpenRouter model ID, for example {OpenRouterCatalog.DefaultModel}."));
                // Beside the two buttons there is no room for so many words.
                providerRows.Children.Add(UiKit.Row("Quick pick", QuickPicks()));
                providerRows.Children.Add(UiKit.Text(OpenRouterCatalog.QuickPickNote, 11, UiKit.Muted, wrap: true));
                // Not in a first setup, which asks for no more than it needs.
                if (_host.LoadModels is { } load && !IsSetup)
                {
                    providerRows.Children.Add(new OpenRouterModelList(_state.OpenRouterModelId, load, id =>
                    {
                        _state.OpenRouterModelId = id;
                        modelId.Text = id;
                    }));
                }
                break;
            case LLMProviderChoice.DeepSeek:
                var note = UiKit.Text(DeepSeekCatalog.NoteFor(_state.DeepSeekModelId), 11.5, UiKit.Muted, wrap: true);
                note.Name = "DeepSeekNote";
                var models = UiKit.Combo(DeepSeekCatalog.SuggestedModels.Select(id => (id, DeepSeekCatalog.DisplayName(id))), _state.DeepSeekModelId, id =>
                {
                    _state.DeepSeekModelId = id;
                    note.Text = DeepSeekCatalog.NoteFor(id);
                });
                models.Name = "DeepSeekModelCombo";
                providerRows.Children.Add(UiKit.Row("Model", models));
                providerRows.Children.Add(note);
                break;
            case LLMProviderChoice.Custom:
                foreach (var row in EndpointRows()) providerRows.Children.Add(row);
                break;
            default:
                providerRows.Children.Add(UiKit.Row("Model", UiKit.Text(TunedModelName(shown), 12, UiKit.Muted), shown.Listed() == LLMProviderChoice.OpenAI ? $"The OpenAI model {AssistantName.Current} uses." : $"The Claude model {AssistantName.Current} uses."));
                if (IsSetup) break;
                providerRows.Children.Add(shown.Listed() == LLMProviderChoice.OpenAI
                    ? UiKit.Row("GPT-6.1 Terra for screenshots", UiKit.Toggle(_state.UseOpenAITerraForVision, v => _state.UseOpenAITerraForVision = v),
                        "Stronger vision on steps with a screenshot, at about 10 times the token price of GPT-6 Luna.")
                    : UiKit.Row("Server-side web search", UiKit.Toggle(_state.EnableAnthropicWebSearch, v => _state.EnableAnthropicWebSearch = v),
                        $"Experimental. Search results arrive in the same reply for $10 per 1,000 searches on top of tokens. {AssistantName.Current}'s own search works without it."));
                break;
        }
        stack.Children.Add(providerSection);
        // Not in a first setup, which asks for no more than it needs.
        if (!IsSetup) stack.Children.Add(BuildHelperModel());
        else stack.Children.Add(BuildVoiceSetup());
        stack.Children.Add(MaskingLine(inSection: true));

        var effort = UiKit.Combo(CoreEnumExtensions.SettingLevels.Select(l => (l, l.DisplayName())), _state.ReasoningEffort.Folded(), v => _state.ReasoningEffort = v);
        effort.Name = "EffortCombo";
        // In a first setup the switch starts on, and Finish setup applies it.
        bool startsOn = _launchAtLoginChoice ?? LaunchAtLoginSetup.StartsOn(_host.LaunchAtLogin(), _state.HasCompletedOnboarding);
        var launchAtLogin = UiKit.Toggle(startsOn, v =>
        {
            _launchAtLoginChoice = v;
            _host.SetLaunchAtLogin(v);
        });
        launchAtLogin.Name = "LaunchAtLogin";
        stack.Children.Add(UiKit.Section("Behaviour",
            UiKit.Row("Effort", effort, _state.ProviderChoice == LLMProviderChoice.DeepSeek ? DeepSeekCatalog.EffortNote : "Fast acts right away, and thinks first only when you ask for a lot at once. Balanced thinks a little before every step. Thorough thinks carefully before every step. It is best for hard tasks, but slower and costs more."),
            UiKit.Row("Show the bar when idle", UiKit.Toggle(_state.AlwaysShowCommandBar, v => _state.AlwaysShowCommandBar = v), $"The resting \"Ask {AssistantName.Current}\" bar at the top of the screen. It goes away while listening is off. Drag it to move it; right-click it to put it back."),
            UiKit.Row(MascotText.Title, UiKit.Toggle(_state.ShowsMascot, v => _state.ShowsMascot = v), MascotText.Detail),
            UiKit.Row("Launch at login", launchAtLogin, $"Opens {AssistantName.Current} when you sign in, so it is always ready.")));
        if (!IsSetup) stack.Children.Add(BuildImages());
        stack.Children.Add(BuildSpending());

        var callMe = new TextBox { Name = "CallMe", Text = _state.CallMe, Watermark = "Optional", MinWidth = 160, FontSize = 12, MaxLength = Personas.LongestName };
        callMe.TextChanged += (_, _) => _state.CallMe = callMe.Text ?? string.Empty;
        var openPersona = UiKit.Button("Open persona.md", () => _host.OpenPersonaFile?.Invoke());
        openPersona.IsVisible = _state.Persona == Persona.Own;
        stack.Children.Add(UiKit.Section($"How {AssistantName.Current} talks",
            UiKit.Row("What should I call you?", callMe, "Your name, \"sir\", \"boss\", or leave it empty."),
            UiKit.Row("Personality", UiKit.Combo(Personas.All.Select(p => (p, p.DisplayName())), _state.Persona, p =>
            {
                _state.Persona = p;
                openPersona.IsVisible = p == Persona.Own;
            }), $"Changes only how replies are worded, never what {AssistantName.Current} does or asks. Sent to your AI model with each request."),
            openPersona));
        if (!IsSetup)
        {
            stack.Children.Add(BuildMemory());
            stack.Children.Add(BuildThingsToTry());
        }

        stack.Children.Add(BuildAdvanced());

        if (IsSetup)
        {
            if (_state.ShouldAskAboutUpdates)
            {
                var question = UiKit.Section(UpdateText.Question, UpdateQuestionWindow.Switch(_updatesChoice, on => _updatesChoice = on, _host.UpdatesInstallWhenIdle));
                question.Name = "UpdateQuestion";
                stack.Children.Add(question);
            }
            stack.Children.Add(UiKit.Button("Finish setup", () =>
            {
                // Finish setup applies the switch they saw, and Benson does not ask again. Whoever moved it elsewhere in
                // Settings meanwhile has already chosen.
                if (_state.ShouldAskAboutUpdates) _state.UpdatesAutomatically = _updatesChoice;
                if (_state.CanUpdateItself) _state.UpdateQuestionAsked = true;
                if (launchAtLogin.IsChecked == true && !_host.LaunchAtLogin()) _host.SetLaunchAtLogin(true);
                _state.HasCompletedOnboarding = true;
                _runsSetupAgain = false;
                Hide();
                _host.OpenCommandBar();
            }, primary: true));
        }
        return stack;
    }

    private bool IsSetup => _runsSetupAgain || !_state.HasCompletedOnboarding;

    /// <summary>A first setup without a key starts on OpenRouter, because signing in is the shortest way.</summary>
    private LLMProviderChoice ShownProvider =>
        !_state.HasCompletedOnboarding && !_providerPicked ? OpenRouterSignIn.FirstShown(_state)
        : _state.ProviderChoice == LLMProviderChoice.Auto ? LLMProviderChoice.Anthropic
        : _state.ProviderChoice;

    /// <summary>The main way to connect OpenRouter: one approval in the browser instead of copying a key.</summary>
    private StackPanel BuildSignIn(TextBox keyBox)
    {
        var note = UiKit.Text(string.Empty, 11.5, UiKit.Muted, wrap: true);
        var start = UiKit.Button(OpenRouterSignIn.Title, () => _ = SignInAsync(keyBox), primary: true);
        var cancel = UiKit.Button("Cancel", _signIn.Cancel);
        _syncSignIn = () =>
        {
            start.Content = _signIn.IsWaiting ? OpenRouterSignIn.Waiting : OpenRouterSignIn.Title;
            start.IsEnabled = !_signIn.IsWaiting;
            cancel.IsVisible = _signIn.IsWaiting;
            note.Text = _signIn.Note;
            note.Foreground = _signIn.Problem is null ? UiKit.Muted : UiKit.Amber;
        };
        _syncSignIn();
        return new StackPanel
        {
            Name = "OpenRouterSignIn",
            Spacing = 5,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { start, cancel } }, note }
        };
    }

    /// <summary>OpenAI by key or on the user's own plan. Only the rows of the one that is chosen show below.</summary>
    private Control BuildOpenAIAccess(LLMProviderChoice shown)
    {
        var access = UiKit.Combo([(LLMProviderChoice.OpenAI, ChatGPTSignIn.ByKey), (LLMProviderChoice.ChatGPT, ChatGPTSignIn.ByPlan)], shown, v =>
        {
            _chatGPT.Cancel();
            _state.ProviderChoice = v;
            Dispatcher.UIThread.Post(Rebuild);
        });
        access.Name = "OpenAIAccessCombo";
        return UiKit.Row(ChatGPTSignIn.AccessTitle, access, ChatGPTSignIn.AccessDetail(shown));
    }

    private ChatGPTPanel BuildChatGPT(TextBox keyBox)
    {
        var panel = new ChatGPTPanel(_state, _chatGPT, _host.OpenBrowser ?? (_ => Task.FromResult(false)), asNewAccount => _ = SignInToChatGPTAsync(keyBox, asNewAccount), IsSetup);
        _syncSignIn = panel.Sync;
        return panel;
    }

    private async Task SignInToChatGPTAsync(TextBox keyBox, bool asNewAccount)
    {
        keyBox.Text = string.Empty;
        if (!await _chatGPT.StartAsync(asNewAccount) || _disposed) return;
        _state.ProviderChoice = LLMProviderChoice.ChatGPT;
        if (IsSetup) _chatGPT.EndWelcome();
        Rebuild();
        // Benson comes back in front of the browser.
        if (IsVisible) Activate();
    }

    private async Task SignInAsync(TextBox keyBox)
    {
        keyBox.Text = string.Empty;
        if (!await _signIn.StartAsync() || _disposed) return;
        Rebuild();
        if (_keyStatus is not null) _keyStatus.Text = OpenRouterSignIn.Done;
        // Benson comes back in front of the browser.
        if (IsVisible) Activate();
    }

    /// <summary>The key of the helper model in use, under a switch between the two.</summary>
    private Control BuildHelperModel()
    {
        var helper = _state.HelperModel;
        var switcher = UiKit.Combo(HelperModels.All.Select(h => (h, h.DisplayName())), helper, h =>
        {
            _state.HelperModel = h;
            Dispatcher.UIThread.Post(Rebuild);
        });
        switcher.Name = "HelperModelCombo";
        var keyBox = new TextBox { PasswordChar = '\u2022', Watermark = $"Paste your {helper.KeyName()}", MinWidth = 280, FontSize = 12 };
        var status = UiKit.Text(_host.Secrets.Exists(helper.Account()) ? "A key is saved in your keyring." : "No key saved yet.", 11.5, UiKit.Muted, wrap: true);
        var section = UiKit.Section(HelperModels.Title,
            UiKit.Row("Model", switcher, HelperModels.Detail(_state.ProviderChoice)),
            KeyRow(helper.Account(), keyBox, status),
            status,
            UiKit.Text(helper.Note(), 11.5, UiKit.Muted, wrap: true));
        section.Name = "HelperModelSection";
        return section;
    }

    private StackPanel KeyRow(SecretAccount account, TextBox keyBox, TextBlock status)
    {
        var save = UiKit.Button("Save key", () => _ = SaveKeyAsync(account, keyBox, status), primary: true);
        var remove = UiKit.Button("Remove", () =>
        {
            _host.Secrets.Delete(account);
            _state.RefreshSecretStatus();
            status.Text = "Key removed.";
        }, destructive: true);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { keyBox, save, remove } };
    }

    private static string TunedModelName(LLMProviderChoice provider) =>
        provider.Listed() == LLMProviderChoice.OpenAI ? "GPT-6 Luna" : "Claude Haiku 5.5";

    /// <summary>
    /// The one Advanced section: the stop shortcut, terminal commands and the browser bridge. Collapsed, and its open
    /// state is not saved.
    /// </summary>
    private Border BuildThingsToTry()
    {
        var rows = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var example in ThingsToTry.Examples)
            rows.Children.Add(UiKit.Row($"\u201C{example.Phrase}\u201D", new Panel(), example.Note));
        rows.Children.Add(UiKit.Text(ThingsToTry.HowToStop(_host.SeesInput), 11.5, UiKit.Muted, wrap: true));
        return Folded("ThingsToTry", ThingsToTry.Title, rows);
    }

    /// <summary>Which AI makes images, how good, and how long they are kept.</summary>
    private Border BuildImages()
    {
        var model = UiKit.Combo(ImageSettingsText.Models, _state.ImageModel, v => _state.ImageModel = v);
        var quality = UiKit.Combo(ImageSettingsText.Qualities, ImageQuality.Of(_state.ImageQuality).Id, v => _state.ImageQuality = v);
        var kept = UiKit.Combo(ImageKeeping.Choices, _state.ImagesKeptMinutes, v => _state.ImagesKeptMinutes = v);
        (model.Name, quality.Name, kept.Name) = ("ImageModelCombo", "ImageQualityCombo", "ImagesKeptCombo");
        return UiKit.Section(ImageSettingsText.Section,
            UiKit.Row(ImageSettingsText.Model, model, ImageSettingsText.ModelDetail),
            UiKit.Row(ImageSettingsText.Quality, quality, ImageSettingsText.QualityDetail),
            UiKit.Row(ImageSettingsText.Keep, kept, ImageSettingsText.KeepDetail));
    }

    /// <summary>What Benson has cost, and the most it may cost in a day.</summary>
    private Border BuildSpending()
    {
        var limit = UiKit.Row("Daily spending limit", UiKit.Combo(DailyLimitChoices(), _state.DailySpendLimitUsd, v => _state.DailySpendLimitUsd = v),
            $"{AssistantName.Current} asks before paid models cost more than this in a day. Today so far: {SpendingGuard.FormatUsd(_state.TodaySpendUsd)}. A command that passes {SpendingGuard.FormatUsd(SpendingGuard.FirstCommandCheckpointUsd)} asks first.");
        (_sessionCost, _monthCost, _quarterCost, _providerCost, _providerRow) = (null, null, null, null, null);
        // Before the first command there is nothing to show.
        if (IsSetup) return UiKit.Section("Spending", limit);
        _sessionCost = UiKit.Text(string.Empty, 12, UiKit.Muted);
        _monthCost = UiKit.Text(string.Empty, 12, UiKit.Muted);
        _quarterCost = UiKit.Text(string.Empty, 12, UiKit.Muted);
        _providerCost = UiKit.Text(string.Empty, 12, UiKit.Muted);
        _providerCost.TextAlignment = TextAlignment.Right;
        _providerRow = UiKit.Row("By provider", _providerCost, "Who the last 30 days were paid to.");
        ShowSpending();
        return UiKit.Section("Spending",
            UiKit.Row("This session", _sessionCost, "Since the current session began."),
            UiKit.Row("Last 30 days", _monthCost, "Estimated from token counts. Models on this computer are free."),
            UiKit.Row("Last 90 days", _quarterCost, "Days from before this was kept are missing at first."),
            _providerRow,
            limit);
    }

    private void ShowSpending()
    {
        if (_sessionCost is { } session) session.Text = _state.UsageStats.FormattedCost;
        if (_monthCost is { } month) month.Text = _state.MonthlyUsageStats.FormattedCost;
        if (_quarterCost is { } quarter) quarter.Text = _state.CostOf90Days;
        if (_providerCost is null || _providerRow is null) return;
        _providerCost.Text = _state.CostByProvider;
        _providerRow.IsVisible = _providerCost.Text.Length > 0;
    }

    private Border BuildMemory()
    {
        var detail = UiKit.Text(JarvisMemoryStore.Detail(_state.UsesMemory), 11, UiKit.Muted, wrap: true);
        var learns = UiKit.Toggle(_state.LearnsFacts, on => _state.LearnsFacts = on);
        learns.IsEnabled = _state.UsesMemory;
        var shortcuts = UiKit.Text(VoiceShortcutStore.Detail, 11, UiKit.Muted, wrap: true);
        var clearShortcuts = UiKit.Button("Clear", () =>
        {
            _host.VoiceShortcuts?.Clear();
            Flash(shortcuts, VoiceShortcutStore.Cleared, () => VoiceShortcutStore.Detail);
        }, destructive: true);
        clearShortcuts.Name = "ClearVoiceShortcuts";
        return UiKit.Section("Memory and voice shortcuts",
            UiKit.Row("Personal memory", UiKit.Toggle(_state.UsesMemory, on =>
            {
                _state.UsesMemory = learns.IsEnabled = on;
                detail.Text = JarvisMemoryStore.Detail(on);
            })),
            detail,
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiKit.Button("Open memory.md", () => _host.OpenMemoryFile?.Invoke()),
                    UiKit.Button("Clear", () =>
                    {
                        _host.Memory.Clear();
                        Flash(detail, JarvisMemoryStore.Cleared, () => JarvisMemoryStore.Detail(_state.UsesMemory));
                    }, destructive: true)
                }
            },
            UiKit.Row(JarvisMemoryStore.LearnsTitle, learns, JarvisMemoryStore.LearnsDetail),
            UiKit.Text(VoiceShortcutStore.Title, 12.5),
            shortcuts,
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { UiKit.Button("Open shortcuts.md", () => _host.OpenShortcutsFile?.Invoke()), clearShortcuts }
            });
    }

    /// <summary>Says for a moment what was done, and then what the line always says.</summary>
    private static void Flash(TextBlock line, string done, Func<string> after)
    {
        line.Text = done;
        DispatcherTimer.RunOnce(() => line.Text = after(), TimeSpan.FromSeconds(2));
    }

    private Control BuildAdvanced()
    {
        var body = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 8, 0, 0),
            Children =
            {
                ShortcutRow(ShortcutUse.Stop, "Stop shortcut", $"Halts whatever {AssistantName.Current} is doing. Esc twice always works on X11."),
                UiKit.Row("Terminal and script commands", UiKit.Toggle(_state.AllowShellCommands, v => _state.AllowShellCommands = v),
                    $"Lets {AssistantName.Current} run short bash commands in a clean environment; risky ones always ask. Its own app and tab shortcuts always work."),
                UiKit.Row("Background mode", UiKit.Toggle(_state.BackgroundModeEnabled, v => _state.BackgroundModeEnabled = v),
                    "Prefers background accessibility actions and scripts, and puts your pointer back after a click."),
                UiKit.Row("Use the browser's debugging port", UiKit.Toggle(_state.EnableBrowserCdp, v => _state.EnableBrowserCdp = v),
                    $"Faster tab switching and page reading in Chrome or Chromium started with --remote-debugging-port. {AssistantName.Current} finds the port itself. Local only.")
            }
        };
        if (!IsSetup)
        {
            body.Children.Add(UiKit.Row("Run setup again", UiKit.Button("Open setup\u2026", () =>
            {
                _runsSetupAgain = true;
                ShowTab(0);
            }), "Shows the first-run page: model, microphone and voice pack."));
        }
        return Folded("AdvancedSection", "Advanced", body);
    }

    /// <summary>A section that starts closed.</summary>
    private static Border Folded(string name, string title, Control body) => new()
    {
        Background = UiKit.CardBg,
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(14, 10),
        Margin = new Thickness(0, 0, 0, 10),
        Child = new Expander
        {
            Name = name,
            Header = UiKit.Text(title, 13.5, UiKit.White, FontWeight.SemiBold),
            IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = body
        }
    };

    /// <summary>The offered daily limits, plus a saved value that is not one of them.</summary>
    private IEnumerable<(double, string)> DailyLimitChoices()
    {
        var values = SpendingGuard.DailyLimitChoicesUsd.ToList();
        if (!values.Contains(_state.DailySpendLimitUsd)) values.Add(_state.DailySpendLimitUsd);
        return values.Order().Select(v => (v, SpendingGuard.FormatUsd(v)));
    }

    private Control QuickPicks()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var pick in OpenRouterCatalog.QuickPicks)
        {
            bool isChosen = pick.Id.Equals(_state.OpenRouterModelId, StringComparison.OrdinalIgnoreCase);
            row.Children.Add(UiKit.Button(pick.Title, () =>
            {
                _state.OpenRouterModelId = pick.Id;
                Dispatcher.UIThread.Post(Rebuild);
            }, primary: isChosen, tip: pick.Id));
        }
        return row;
    }

    /// <summary>A local or custom endpoint: presets, the address, the model, which models it serves, and its click scale.</summary>
    private IEnumerable<Control> EndpointRows()
    {
        var presets = new WrapPanel();
        foreach (var preset in EndpointModels.Presets)
        {
            var chip = UiKit.Button(preset.Title, () =>
            {
                preset.Use(_state);
                Dispatcher.UIThread.Post(Rebuild);
            }, primary: preset.IsChosen(_state), tip: preset.Tip);
            chip.Margin = new Thickness(0, 0, 6, 6);
            presets.Children.Add(chip);
        }
        yield return UiKit.Text("Presets fill in the server and model for you.", 11.5, UiKit.Muted, wrap: true);
        yield return presets;
        var model = TextField(_state.CustomModelId, v => _state.CustomModelId = v);
        var detect = UiKit.Button(EndpointModels.ButtonTitle(_state.CustomBaseUrl), () => { });
        yield return UiKit.Row("Base URL", TextField(_state.CustomBaseUrl, v =>
            {
                _state.CustomBaseUrl = v;
                detect.Content = EndpointModels.ButtonTitle(v);
            }),
            "An OpenAI-compatible endpoint, for example http://localhost:11434/v1 for Ollama.");
        yield return UiKit.Row("Model", model, $"The model ID your endpoint expects. Pick a vision model, because {AssistantName.Current} sends screenshots.");

        var found = new WrapPanel();
        var note = UiKit.Text(string.Empty, 11.5, UiKit.Muted, wrap: true);
        detect.Click += async (_, _) =>
        {
            detect.IsEnabled = false;
            found.Children.Clear();
            note.Text = "Detecting\u2026";
            string address = _state.CustomBaseUrl;
            // Reading the key can wait for the keyring.
            var result = await Task.Run(() => EndpointModels.FindAsync(address, _host.Secrets));
            if (_disposed) return;
            result.Apply(_state);
            model.Text = _state.CustomModelId;
            note.Text = result.Note;
            detect.IsEnabled = true;
            foreach (string id in result.Models)
            {
                var chip = UiKit.Button(id, () =>
                {
                    note.Text = result.Choose(_state, id);
                    model.Text = id;
                }, tip: EndpointModels.PickAVisionModel);
                chip.Margin = new Thickness(0, 0, 6, 6);
                found.Children.Add(chip);
            }
        };
        yield return UiKit.Row("Detect models", detect, "Lists the models served at the Base URL. With none set, it looks for Ollama on this computer.");
        yield return note;
        yield return found;

        var scales = Enum.GetValues<ModelCoordinateSpace>().Select(s => (s, s.ShortLabel()));
        yield return UiKit.Row("Click coordinates", UiKit.Combo(scales, _state.CustomCoordinateSpace, s => _state.CustomCoordinateSpace = s), EndpointModels.CoordinatesNote);
    }

    private TextBox OwnNames()
    {
        var names = new OwnWords(() => _state.OwnWords, words => _state.OwnWords = words);
        var box = new TextBox { Name = "OwnNames", Text = names.Text, Watermark = "for example: Kanvero", MinWidth = 260, FontSize = 12 };
        Avalonia.Automation.AutomationProperties.SetName(box, OwnWords.SettingTitle);
        // One may have been learned since the window was opened.
        box.GotFocus += (_, _) => box.Text = names.Text;
        box.LostFocus += (_, _) => { names.Keep(box.Text ?? string.Empty); box.Text = names.Text; };
        return box;
    }

    private static TextBox TextField(string value, Action<string> onCommit)
    {
        var box = new TextBox { Text = value, MinWidth = 260, FontSize = 12 };
        box.LostFocus += (_, _) =>
        {
            string v = (box.Text ?? string.Empty).Trim();
            if (v.Length > 0) onCommit(v);
        };
        return box;
    }

    private async Task SaveKeyAsync(SecretAccount account, TextBox keyBox, TextBlock status)
    {
        string key = (keyBox.Text ?? string.Empty).Trim();
        if (key.Length == 0) return;
        keyBox.Text = string.Empty;
        status.Text = "Saving to your keyring...";
        bool saved = await Task.Run(() => _host.Secrets.Save(key, account));
        if (!saved)
        {
            status.Text = "Could not save the key. Benson stores keys only in the desktop keyring (GNOME Keyring or KWallet); install and unlock one, or start Benson with BENSON_API_KEY set.";
            return;
        }
        _state.RefreshSecretStatus();
        // A first setup shows OpenRouter before it is the provider in use.
        if (account == SecretAccount.OpenRouter) _state.ProviderChoice = LLMProviderChoice.OpenRouter;
        // Whoever saves a key uses it, and not a plan they are not signed in to.
        if (account == SecretAccount.OpenAI && _state.ProviderChoice == LLMProviderChoice.ChatGPT) _state.ProviderChoice = LLMProviderChoice.OpenAI;
        if (account is SecretAccount.GeminiDecision or SecretAccount.Jev)
        {
            status.Text = "Key saved.";
            return;
        }
        var target = account switch
        {
            SecretAccount.OpenAI => ApiKeyValidationTarget.OpenAI,
            SecretAccount.OpenRouter => ApiKeyValidationTarget.OpenRouter,
            SecretAccount.DeepSeek => ApiKeyValidationTarget.DeepSeek,
            SecretAccount.Custom => ApiKeyValidationTarget.Custom(_state.CustomBaseUrl),
            _ => ApiKeyValidationTarget.Anthropic
        };
        status.Text = "Saved. Checking it with the provider...";
        try
        {
            var result = await ApiKeyValidator.ValidateAsync(target, key);
            status.Text = result.Note;
        }
        catch
        {
            status.Text = "Key saved.";
        }
    }

    // ---------------- Voice ----------------

    /// <summary>What a first setup needs before you can talk to Benson.</summary>
    private Border BuildVoiceSetup()
    {
        var section = UiKit.Section("Voice",
            UiKit.Row("Wake phrase", WakePhrase(), "\"Hey Benson\" is harder to trigger by accident."),
            UiKit.Row("Microphone", UiKit.Button("Retry microphone", _host.RetryMicrophone)),
            MicLine(),
            VoicePackLineText(),
            VoicePackDownload());
        section.Name = "VoiceSetup";
        SyncVoicePackButtons();
        return section;
    }

    /// <param name="ownName">The row for a name of one's own. Without it there is only a choice between the usual ones, and the own name where one is set.</param>
    private ComboBox WakePhrase(Control? ownName = null)
    {
        var usual = WakePhraseChoice.DefaultPresets.Select(p => (WakePhraseChoice.FromPreset(p), WakePhraseChoice.DisplayNameForPreset(p)));
        var current = WakePhraseChoice.From(_state.WakeWord);
        bool offersOwn = ownName is not null || current.IsCustom;
        ComboBox? combo = null;
        combo = UiKit.Combo(offersOwn ? usual.Append((WakePhraseChoice.CustomChoice, "Custom\u2026")) : usual, current, choice =>
        {
            // The phrase stays until another name is typed, so there is always one that Benson listens for.
            if (choice.Preset is { } phrase) _state.WakeWord = phrase;
            if (ownName is not null) ownName.IsVisible = choice.IsCustom;
            foreach (var other in _wakePhrases)
                if (combo!.SelectedIndex < other.ItemCount) other.SelectedIndex = combo.SelectedIndex;
        });
        combo.Name = "WakePhrase";
        if (ownName is not null) ownName.IsVisible = current.IsCustom;
        _wakePhrases.Add(combo);
        return combo;
    }

    private Control OwnWakePhrase()
    {
        var box = TextField(WakePhraseChoice.From(_state.WakeWord).IsCustom ? _state.WakeWord : string.Empty, name => _state.WakeWord = name);
        box.Name = "OwnWakePhrase";
        box.Watermark = "for example: Athena";
        Avalonia.Automation.AutomationProperties.SetName(box, "Custom wake name");
        return UiKit.Row("Custom name", box, "Pick a name of two or more syllables that you do not say often.");
    }

    private TextBlock MicLine()
    {
        var line = UiKit.Text(string.Empty, 11.5, wrap: true);
        ShowMicStatus(line);
        _micLines.Add(line);
        return line;
    }

    private void ShowMicStatus(TextBlock line)
    {
        string? failure = _host.MicFailure();
        line.Text = failure ?? "Microphone ready.";
        line.Foreground = failure is null ? UiKit.Muted : UiKit.ErrorText;
    }

    private TextBlock VoicePackLineText()
    {
        var line = UiKit.Text(VoicePackLine(), 11.5, UiKit.Muted, wrap: true);
        _voicePackLines.Add(line);
        return line;
    }

    private Button VoicePackDownload()
    {
        var button = UiKit.Button("Download voice pack", _host.DownloadParakeet, primary: true);
        _voicePackDownloads.Add(button);
        return button;
    }

    private Control BuildVoice()
    {
        var stack = new StackPanel();
        var ownName = OwnWakePhrase();
        stack.Children.Add(UiKit.Section("Listening",
            UiKit.Row("Listen for the wake word", UiKit.Toggle(_state.IsWakeListeningEnabled, v => _host.SetListening(v)), "Listening pauses by itself while the computer is locked or asleep."),
            UiKit.Row("Wake phrase", WakePhrase(ownName), "\"Hey Benson\" is harder to trigger by accident than the name alone."),
            ownName,
            UiKit.Row("Keep listening for", UiKit.Combo(OpenMicWindow.Choices.Select(m => (m, OpenMicWindow.Label(m))), _state.OpenMicMinutes, m => _state.OpenMicMinutes = m), $"Counted from the last time you used {AssistantName.Current}. After that, say its name again. \"Sleep\" ends it at once."),
            UiKit.Row(OwnWords.SettingTitle, OwnNames(), OwnWords.SettingDetail),
            UiKit.Row("Sound chimes", UiKit.Toggle(_state.EnableChimes, v => _state.EnableChimes = v), $"Subtle sounds when {AssistantName.Current} wakes, finishes a task or needs you to confirm. Reminders always make one.")));

        // Speech recognition picks itself: Earlybird hears the wake phrase and the voice pack transcribes commands.
        var voicePackDownload = VoicePackDownload();
        _voicePackRemove = UiKit.Button("Remove", _host.RemoveParakeet, destructive: true);
        SyncVoicePackButtons();
        stack.Children.Add(UiKit.Section("Speech recognition",
            UiKit.Text("Speech is recognized on this computer. Earlybird hears the wake phrase; the voice pack (Parakeet, in your language) writes down what you say, and Silero speech detection ignores noise.", 12, UiKit.Muted, wrap: true),
            VoicePackLineText(),
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { voicePackDownload, _voicePackRemove }
            }));

        var devices = new List<(string, string)> { (string.Empty, "System default") };
        try { devices.AddRange(_host.Devices.GetInputDevices().Select(d => (d.Id, d.Name + (d.IsDefault ? " (default)" : string.Empty)))); } catch { }
        stack.Children.Add(UiKit.Section("Microphone",
            UiKit.Row("Input", UiKit.Combo(devices, _state.SelectedAudioInputDeviceId ?? string.Empty, v => _state.SelectedAudioInputDeviceId = v.Length == 0 ? null : v),
                "The built-in mic is used instead of a Bluetooth headset's when both are there."),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { UiKit.Button("Retry microphone", _host.RetryMicrophone) } },
            MicLine()));

        var voices = CoreEnumExtensions.OfferedVoices.Select(v => (v, v.DisplayName())).ToArray();
        stack.Children.Add(UiKit.Section("Spoken replies",
            UiKit.Row("Read replies aloud", UiKit.Combo(voices, voices.Any(v => v.v == _state.VoiceReplyChoice) ? _state.VoiceReplyChoice : DarianVoiceChoice.Pico, v => _state.VoiceReplyChoice = v),
                "The named voices run on this computer. System uses speech-dispatcher or eSpeak NG when installed."),
            UiKit.Row("Voice speed", UiKit.Combo(Enum.GetValues<ReplyVoiceSpeed>().Select(s => (s, s.ToString())).ToArray(), _state.ReplyVoiceSpeed, s => _state.ReplyVoiceSpeed = s)),
            new StackPanel { Orientation = Orientation.Horizontal, Children = { UiKit.Button("Preview", _host.PreviewVoice) } }));
        return stack;
    }

    private string VoicePackLine()
    {
        string note = _state.ParakeetStatusNote;
        if (_state.IsParakeetDownloading && !string.IsNullOrWhiteSpace(note)) return note;
        if (!_state.IsEarlybirdAvailable) return $"The Earlybird files are missing, so {AssistantName.Current} cannot hear the wake phrase. Reinstall Benson.";
        var choice = _state.ParakeetModelChoice;
        if (_state.IsParakeetInstalled && _state.IsSileroVadInstalled)
            return $"Ready: Earlybird + {choice.ShortName()} ({(choice == ParakeetModelChoice.EnglishV2 ? "English" : "25 languages")}).";
        if (!string.IsNullOrWhiteSpace(note)) return note;
        return $"Earlybird works now. Download the voice pack ({choice.ShortName()}, {choice.ApproxDownloadLabel()}) for full accuracy.";
    }

    private void SyncVoicePackButtons()
    {
        bool missing = AppState.NeedsVoicePack(_state.NeedsParakeet, _state.IsParakeetInstalled, _state.IsSileroVadInstalled);
        foreach (var download in _voicePackDownloads)
        {
            download.IsVisible = missing;
            download.IsEnabled = !_state.IsParakeetDownloading;
        }
        if (_voicePackRemove is not null) _voicePackRemove.IsVisible = _state.IsParakeetInstalled && !_state.IsParakeetDownloading;
    }

    public void RefreshVoicePack() => Dispatcher.UIThread.Post(() =>
    {
        foreach (var line in _voicePackLines) line.Text = VoicePackLine();
        SyncVoicePackButtons();
    });

    public void RefreshMicStatus() => Dispatcher.UIThread.Post(() =>
    {
        foreach (var line in _micLines) ShowMicStatus(line);
    });

    // ---------------- Shortcuts ----------------

    private Control BuildShortcuts()
    {
        var stack = new StackPanel();
        _shortcutStatus = UiKit.Text(_host.RefusedShortcuts(), 11.5, UiKit.Amber, wrap: true);
        var holdMode = UiKit.Row("When you hold it", UiKit.Combo(Enum.GetValues<PushToTalkMode>().Select(m => (m, m.DisplayName())), _state.PushToTalkMode, m => _state.PushToTalkMode = m),
            "Give a command, or dictate cleaned-up text.");
        holdMode.IsVisible = _state.PushToTalkTrigger != PushToTalkTrigger.Off;
        stack.Children.Add(UiKit.Section("Keyboard",
            ShortcutRow(ShortcutUse.OnOff, $"Turn {AssistantName.Current} on or off", "On, it listens at once and until you turn it off. Off, everything stops and the microphone is off, for its name too."),
            ShortcutRow(ShortcutUse.Mute, "Mute the microphone", $"While {AssistantName.Current} is on. What it is doing goes on, and you can type."),
            ShortcutRow(ShortcutUse.Talk, $"Talk to {AssistantName.Current}",
                "Press to talk and again to stop. Press twice quickly to type instead. Alt + Space opens the window menu in GNOME and Xfce, so Ctrl + Shift + Space is the default here. The stop shortcut is under Setup > Advanced."),
            UiKit.Row("Push to talk", UiKit.Combo(Enum.GetValues<PushToTalkTrigger>().Select(t => (t, t.DisplayName())), _state.PushToTalkTrigger, v =>
            {
                _state.PushToTalkTrigger = v;
                holdMode.IsVisible = v != PushToTalkTrigger.Off;
            }), "Hold this key to speak without the wake phrase."),
            holdMode,
            _shortcutStatus));

        var install = UiKit.Text(string.Empty, 11.5, UiKit.Muted, wrap: true);
        stack.Children.Add(UiKit.Section("Desktop shortcuts",
            UiKit.Text((_host.DesktopHoldsShortcuts
                ? $"On Wayland your desktop holds the shortcuts, not {AssistantName.Current}: it asks you once for each, and may keep the keys it has. Change them in its keyboard settings then. "
                : "") + "The desktop can also run these commands with a key. GNOME can add them in one click; on other desktops add them in the keyboard settings.", 12, UiKit.Muted, wrap: true),
            Mono("benson --talk           talk, again to stop, twice to type\nbenson --command-bar    open the command bar\nbenson --stop           stop Benson\nbenson --on-off         turn Benson on or off\nbenson --mute           mute the microphone, or turn it on again\nbenson --toggle-listening\nbenson --settings"),
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    UiKit.Button("Add GNOME shortcuts", () => _ = Task.Run(async () =>
                    {
                        string msg = await _host.InstallGnomeShortcuts();
                        Dispatcher.UIThread.Post(() => install.Text = msg);
                    }))
                }
            },
            install));
        return stack;
    }

    private sealed record ShortcutControls(Button Keys, Button Remove, Button Usual, TextBlock Note);

    /// <summary>A shortcut the user can set: click the button, press the keys. The cross removes it, the arrow brings back the usual one.</summary>
    private Control ShortcutRow(ShortcutUse use, string title, string detail)
    {
        var keys = UiKit.Button(string.Empty, () => _recorder.Toggle(use));
        keys.MinWidth = 130;
        keys.HorizontalContentAlignment = HorizontalAlignment.Center;
        var remove = UiKit.Button("\u00D7", () => _recorder.Set(use, null), tip: "No key for this");
        var usual = UiKit.Button("\u21BA", () =>
        {
            if (KeyCombo.Standard(use) is { } standard) _recorder.Choose(use, standard);
        }, tip: $"Back to {KeyCombo.Standard(use)?.Name}");
        Avalonia.Automation.AutomationProperties.SetName(remove, $"{title}: remove the shortcut");
        Avalonia.Automation.AutomationProperties.SetName(usual, $"{title}: back to the usual shortcut");
        var note = UiKit.Text(string.Empty, 11.5, UiKit.Muted, wrap: true);
        _shortcutRows[use] = new ShortcutControls(keys, remove, usual, note);
        SyncShortcut(use);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { keys, remove, usual } };
        return new StackPanel { Spacing = 4, Children = { UiKit.Row(title, controls, detail), note } };
    }

    private void SyncShortcuts()
    {
        foreach (var use in _shortcutRows.Keys) SyncShortcut(use);
        RefreshShortcutStatus();
    }

    private void SyncShortcut(ShortcutUse use)
    {
        var row = _shortcutRows[use];
        var combo = _state.KeysFor(use);
        row.Keys.Content = _recorder.ButtonText(use);
        row.Keys.Foreground = _recorder.Recording == use || combo is null ? UiKit.Muted : UiKit.White;
        Avalonia.Automation.AutomationProperties.SetName(row.Keys, $"{KeyCombo.Label(use)}: {combo?.Name ?? "none"}. Press, then press the new keys");
        row.Remove.IsVisible = combo is not null;
        row.Usual.IsVisible = combo != KeyCombo.Standard(use);
        var (text, isProblem) = _recorder.NoteFor(use);
        row.Note.Text = text ?? string.Empty;
        row.Note.Foreground = isProblem ? UiKit.Amber : UiKit.Muted;
        row.Note.IsVisible = text is not null;
    }

    private void OnShortcutKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (_recorder.Recording is null || _recorder.HearsKeysItself)
        {
            // The key that was just chosen is still down. It must not press the button.
            if (_chosenKey == e.Key) e.Handled = true;
            return;
        }
        e.Handled = true;
        if (PressedKeys.From(e.Key, e.KeyModifiers, e.KeySymbol) is not { } keys) return;
        _chosenKey = e.Key;
        _recorder.Pressed(keys);
    }

    private void OnShortcutKeyUp(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (_chosenKey != e.Key) return;
        _chosenKey = null;
        e.Handled = true;
    }

    /// <summary>One line, shown only while Privacy Shield (always on) cannot fully mask secrets here.</summary>
    private Control MaskingLine(bool inSection)
    {
        string? warning = _host.PrivacyMaskingWarning?.Invoke();
        var line = UiKit.Text(warning ?? string.Empty, 11.5, UiKit.Amber, wrap: true);
        Control host = inSection ? UiKit.Section("Privacy Shield", line) : line;
        host.IsVisible = warning is not null;
        _maskingLines.Add((host, line));
        return host;
    }

    public void RefreshPrivacyMasking() => Dispatcher.UIThread.Post(() =>
    {
        string? warning = _host.PrivacyMaskingWarning?.Invoke();
        foreach (var (host, line) in _maskingLines)
        {
            line.Text = warning ?? string.Empty;
            host.IsVisible = warning is not null;
        }
    });

    public void RefreshShortcutStatus() => Dispatcher.UIThread.Post(() => { if (_shortcutStatus is not null) _shortcutStatus.Text = _host.RefusedShortcuts(); });

    private static Control Mono(string text) => new Border
    {
        Background = UiKit.FieldBg,
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 8),
        Child = new SelectableTextBlock { Text = text, FontFamily = new FontFamily("monospace"), FontSize = 11.5, Foreground = UiKit.White, TextWrapping = TextWrapping.Wrap }
    };

    // ---------------- Privacy ----------------

    private Control BuildPrivacy()
    {
        var stack = new StackPanel();
        var hidden = new TextBox
        {
            Name = "HiddenAppsAndSites",
            Text = string.Join(", ", _state.ExcludedEntries()),
            AcceptsReturn = false,
            TextWrapping = TextWrapping.Wrap,
            MinWidth = 300,
            FontSize = 12
        };
        // One list for apps and sites: a web address is kept as its host ("https://online.mybank.com/x" becomes
        // "online.mybank.com").
        hidden.LostFocus += (_, _) =>
        {
            _state.ExcludedPrivacyApps = NormalizedHiddenList(hidden.Text);
            hidden.Text = string.Join(", ", _state.ExcludedEntries());
        };
        stack.Children.Add(UiKit.Section("Privacy Shield",
            UiKit.Text($"Always on. {AssistantName.Current} never looks at or acts in the apps and sites below, password managers and wallets, or bank and password manager sites, and it masks password fields and keys shown on screen.", 12, UiKit.Muted, wrap: true),
            MaskingLine(inSection: false),
            UiKit.Text("Hidden apps and sites (comma separated)", 12),
            hidden));
        stack.Children.Add(UiKit.Section("Conversations",
            UiKit.Row(ConversationMemory.Title, UiKit.Toggle(_state.RemembersConversation, on => _state.RemembersConversation = on), ConversationMemory.Detail)));
        if (_host.BackgroundTasks?.Invoke() is { } tasks)
            stack.Children.Add(UiKit.Section("Background tasks",
                UiKit.Row(OwnBrowserText.Title, UiKit.Button(OwnBrowserText.Clear, () => _ = tasks.ClearAsync(), tip: OwnBrowserText.ClearHelp), OwnBrowserText.Detail)));
        else if (_host.NoOwnBrowser?.Invoke() is { } why)
            stack.Children.Add(UiKit.Section("Background tasks", UiKit.Text(OwnBrowserText.Title, 13), UiKit.Text(why, 12, UiKit.Muted, wrap: true)));
        stack.Children.Add(UiKit.Section("Safety",
            UiKit.Row("Confirm risky actions", UiKit.Toggle(_state.RequireVoiceConfirmation, v => _state.RequireVoiceConfirmation = v),
                "Ask before deleting, buying, sending or changing settings. Anything after reading web or message content always asks.")));
        return stack;
    }

    /// <summary>The hidden list as typed, with each web address kept as its host and repeats dropped.</summary>
    internal static string NormalizedHiddenList(string? typed)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<string>();
        foreach (var raw in SensitiveSites.SplitEntries(typed))
        {
            var entry = SensitiveSites.StoredEntry(raw);
            if (entry.Length > 0 && seen.Add(entry)) entries.Add(entry);
        }
        return string.Join(", ", entries);
    }

    // ---------------- About ----------------

    private Control BuildAbout()
    {
        var stack = new StackPanel();
        var caps = new StackPanel { Spacing = 4 };
        foreach (var (k, v) in _host.Capabilities())
            caps.Children.Add(UiKit.Row(k, UiKit.Text(v, 12, UiKit.Muted)));
        stack.Children.Add(UiKit.Section("This computer", UiKit.Text(_host.PlatformSummary(), 12, UiKit.Accent, wrap: true), caps));

        var copyDiag = UiKit.Button("Copy diagnostics", () => _host.CopyToClipboard(_host.DiagnosticsText()));
        var mcp = JarvisMcpServer.McpConfigSnippet(Environment.ProcessPath);
        stack.Children.Add(UiKit.Section("Diagnostics",
            UiKit.Text("Contains no keys, and what you said is reduced to word counts.", 11.5, UiKit.Muted, wrap: true),
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { copyDiag, UiKit.Button("New session", _host.NewSession) } }));
        stack.Children.Add(BuildLog());
        stack.Children.Add(UiKit.Section("Use Benson from coding agents (MCP)",
            UiKit.Text("Add this to Claude Code, Codex or Grok Build to give them Benson's privacy-shielded eyes and hands:", 12, UiKit.Muted, wrap: true),
            Mono(mcp),
            new StackPanel { Orientation = Orientation.Horizontal, Children = { UiKit.Button("Copy config", () => _host.CopyToClipboard(mcp)) } }));
        _updateAvailable = new ContentControl();
        _updateLine = UiKit.Text(string.Empty, 12, UiKit.Muted, wrap: true);
        _updateProgress = new ProgressBar { IsIndeterminate = true, Height = 3, MinHeight = 3 };
        _restartToUpdate = UiKit.Button(UpdateText.Restart, _host.RestartToUpdate, primary: true);
        _restartToUpdate.HorizontalAlignment = HorizontalAlignment.Left;
        RefreshUpdateLine();
        stack.Children.Add(UiKit.Section($"Benson {Version} for Linux",
            _updateAvailable, _updateLine, _updateProgress, _restartToUpdate,
            UiKit.Row(UpdateText.SwitchTitle, UiKit.Toggle(_state.UpdatesAutomatically, v => _state.UpdatesAutomatically = v), UpdateText.SwitchDetail(_host.UpdatesInstallWhenIdle)),
            new StackPanel { Orientation = Orientation.Horizontal, Children = { UiKit.Button($"Quit {AssistantName.Current}", _host.Quit, destructive: true) } }));
        stack.Children.Add(UiKit.Section("Links",
        [
            UiKit.Row(AboutBenson.WhatIsNew(Version), UiKit.Button("Show", () => _host.News?.ShowAgain(Version)), AboutBenson.WhatIsNewDetail),
            .. AboutBenson.Links.Select(LinkRow)
        ]));
        var credits = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var credit in AboutBenson.Credits(isLinux: true)) credits.Children.Add(CreditRow(credit));
        stack.Children.Add(Folded("Credits", "Credits and licences", credits));
        return stack;
    }

    private Control LinkRow(AboutBenson.Link link)
    {
        var open = UiKit.Button("Open", () => _host.OpenLink?.Invoke(link), tip: link.Url);
        Avalonia.Automation.AutomationProperties.SetName(open, $"{link.Title}: open");
        return UiKit.Row(link.Title, open, link.Detail);
    }

    /// <summary>The licence button opens its text, where one ships with Benson.</summary>
    private Control CreditRow(AboutBenson.Credit credit)
    {
        if (AboutBenson.LicencePath(credit) is not { } text) return UiKit.Row(credit.Name, UiKit.Text(credit.Licence, 12, UiKit.Muted), credit.Detail);
        var read = UiKit.Button(credit.Licence, () => _host.OpenFile?.Invoke(text), tip: "Read the licence");
        Avalonia.Automation.AutomationProperties.SetName(read, $"{credit.Name}: read the {credit.Licence} licence");
        return UiKit.Row(credit.Name, read, credit.Detail);
    }

    private Border BuildLog()
    {
        _logText = new SelectableTextBlock { FontFamily = new FontFamily("monospace"), FontSize = 10.5, Foreground = UiKit.Muted, TextWrapping = TextWrapping.Wrap };
        var scroll = new ScrollViewer { Name = "ActivityLog", MaxHeight = 220, Content = _logText };
        // Shown from its end, where the newest line is.
        scroll.Loaded += (_, _) => scroll.ScrollToEnd();
        _logScroll = scroll;
        Avalonia.Automation.AutomationProperties.SetName(_logScroll, "Activity log");
        _clearLog = UiKit.Button("Clear log", _state.ClearLog, tip: "Clear the activity log (in memory and on disk)");
        ShowLog();
        return UiKit.Section("Recent activity",
            UiKit.Row("Activity log", _clearLog, "The most recent events, newest at the bottom."),
            new Border { Background = UiKit.FieldBg, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8), Child = _logScroll });
    }

    /// <summary>Benson can write many lines at once; the page catches up once.</summary>
    private void OnLogChanged()
    {
        if (Interlocked.Exchange(ref _logIsWaiting, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _logIsWaiting, 0);
            if (IsVisible && !_disposed) ShowLog();
        }, DispatcherPriority.Background);
    }

    private void ShowLog()
    {
        if (_logText is not { } text || _logScroll is not { } scroll || _clearLog is not { } clear) return;
        // Someone who has scrolled up to read is left there.
        bool isAtEnd = scroll.Offset.Y >= scroll.Extent.Height - scroll.Viewport.Height - 4;
        var lines = _state.GetRecentLog();
        text.Text = lines.Count == 0 ? "Nothing yet." : string.Join("\n", lines.TakeLast(60));
        clear.IsVisible = lines.Count > 0;
        if (isAtEnd) Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Background);
    }

    /// <summary>The window is in front, or a text box in it has the cursor. An update must not close it then.</summary>
    internal bool IsInUse => IsVisible && (IsActive || FocusManager?.GetFocusedElement() is TextBox);

    private void RefreshUpdateLine()
    {
        if (_updateProgress is { } progress) progress.IsVisible = _state.UpdateStatus.State is UpdateState.Downloading or UpdateState.Installing;
        if (_restartToUpdate is { } restart) restart.IsVisible = _state.UpdateStatus.State == UpdateState.Ready;
        if (_updateLine is { } line) line.Text = UpdateText.Describe(_state.UpdateStatus, _state.UpdatesAutomatically, _host.UpdatesInstallWhenIdle);
        if (_updateAvailable is not { } place) return;
        string? tag = _state.AvailableUpdateTag;
        place.IsVisible = tag is not null;
        place.Content = tag is null ? null : UiKit.Row(UpdateText.Available(tag),
            UiKit.Button(_state.CanUpdateNow ? UpdateText.UpdateNow : $"{UpdateText.Download} \u2197", () => _ = _host.News?.UpdateAsync(tag), primary: true),
            UpdateText.AvailableDetail(_state.CanUpdateNow));
    }

    public void DisposeWindow()
    {
        _state.PropertyChanged -= OnStateChanged;
        _state.LogChanged -= OnLogChanged;
        _signIn.Cancel();
        _chatGPT.Cancel();
        _recorder.Stop();
        _disposed = true;
        try { Close(); } catch { }
    }
}
