using System.ComponentModel;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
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
using Benson.Core.Phone;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using Benson.Linux.Platform.Tools;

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
    ChatGPTSignIn? ChatGPT = null,
    BensonProAccount? Pro = null,
    ToDoList? ToDos = null,
    PhoneRemote? Phone = null,
    Func<(bool Sees, bool Clicks)>? CanDo = null,
    VoiceIdSetup.Tools? VoiceId = null);

/// <summary>
/// Benson's settings, the same pages as on the Mac and on Windows: General, Features, Model, Voice, Privacy and Usage, and About
/// behind the version. Only the choices people need are settings; speech recognition, Privacy Shield and the rest just work
/// (see AppState's automatic behaviour). What is rarely needed is behind the Advanced card at the end of a page.
/// This part holds the setup, the pages of the features and About; SettingsWindow.Cards.cs the pages of cards, and
/// SettingsWindow.Pages.cs the window around them.
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    internal static string Version { get; } = typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? BensonInfo.Version;

    private readonly SettingsHost _host;
    private readonly AppState _state;
    private StackPanel _sendPermissions = new();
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
    private TextBlock? _monthCost, _quarterCost;
    private StackPanel? _providerCost;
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
        _signIn.Changed += () => Dispatcher.UIThread.Post(() =>
        {
            _syncSignIn?.Invoke();
            _syncSource?.Invoke();
        });
        _pro = host.Pro ?? new BensonProAccount(_state, host.Secrets, host.OpenBrowser ?? (_ => Task.FromResult(false)));
        _pro.Changed += () => Dispatcher.UIThread.Post(() => _syncPro?.Invoke());
        _chatGPT = host.ChatGPT ?? new ChatGPTSignIn(_state, host.OpenBrowser ?? (_ => Task.FromResult(false)));
        _chatGPT.Changed += () => Dispatcher.UIThread.Post(() => _syncSignIn?.Invoke());
        _recorder = new ShortcutRecorder(_state, action => Dispatcher.UIThread.Post(action)) { Input = host.Input };
        _recorder.Changed += SyncShortcuts;
        Width = 880;
        Height = 690;
        MinWidth = SettingsCards.NarrowestWindow;
        MinHeight = 480;
        Background = UiKit.PanelBg;
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        CardKit.Dress(this);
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
            if (e.Property != IsVisibleProperty) return;
            HearLevel();
            if (IsVisible) return;
            _recorder.Stop();
            _voiceIdPage?.End();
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
        else if (e.PropertyName is nameof(AppState.UsageStats) or nameof(AppState.MonthlyUsageStats) or nameof(AppState.TimeWithBenson))
            Dispatcher.UIThread.Post(ShowSpending);
        else if (e.PropertyName is nameof(AppState.HasChatGPTSignIn) or nameof(AppState.ChatGPTModel))
            Dispatcher.UIThread.Post(() => _syncSignIn?.Invoke());
        else if (e.PropertyName is nameof(AppState.SendPermissions))
            Dispatcher.UIThread.Post(FillSendPermissions);
        else if (e.PropertyName is nameof(AppState.UsesMemory) or nameof(AppState.TakesNotesInCalls) or nameof(AppState.UseVoiceId) or nameof(AppState.VoiceId) or nameof(AppState.UsesLive))
            Dispatcher.UIThread.Post(() => _syncCards?.Invoke());
        else if (e.PropertyName is nameof(AppState.SpokenLanguageNote) or nameof(AppState.SpokenLanguageInUse))
            Dispatcher.UIThread.Post(() => { _syncLanguage?.Invoke(); RefreshVoicePack(); });
        else if (e.PropertyName is nameof(AppState.LastErrorMessage))
            Dispatcher.UIThread.Post(() => _syncSource?.Invoke());
        else if (e.PropertyName is nameof(AppState.IsMuted) or nameof(AppState.IsWakeListeningEnabled) or nameof(AppState.IsSessionAwake) or nameof(AppState.IsListeningPausedForLock))
            Dispatcher.UIThread.Post(() => _syncMicrophone?.Invoke());
    }

    // ---------------- Setup ----------------

    /// <summary>What a first setup needs, on one page.</summary>
    private StackPanel BuildSetup()
    {
        var stack = new StackPanel();
        if (!_state.HasUsablePrimaryProvider)
        {
            stack.Children.Add(UiKit.Section("Welcome to Benson",
                UiKit.Words(BensonPro.IsOffered(_state) ? "With Benson Pro the AI is included. Or use your own key, and pay its provider directly." : "Add a model provider key below. Benson uses your own key, so you pay the provider directly and nothing to Benson.", 12, UiKit.Muted, wrap: true),
                UiKit.Words(_host.PlatformSummary(), 12, CardKit.Link, wrap: true)));
        }
        AddModel(stack);
        stack.Children.Add(BuildVoiceSetup());
        stack.Children.Add(MaskingLine(inSection: true));
        var launch = LaunchAtLogin();
        stack.Children.Add(UiKit.Section("Behaviour", EffortRow(), BarRow(), MascotRow(), LaunchRow(launch)));
        stack.Children.Add(BuildYou());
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
            if (launch.IsChecked == true && !_host.LaunchAtLogin()) _host.SetLaunchAtLogin(true);
            _state.HasCompletedOnboarding = true;
            _runsSetupAgain = false;
            Hide();
            _host.OpenCommandBar();
        }, primary: true));
        return stack;
    }

    // ---------------- Model ----------------

    /// <summary>The model for a first setup, its provider and the key.</summary>
    private void AddModel(StackPanel stack)
    {
        // The others name theirs below the provider.
        if (ShownProvider == LLMProviderChoice.OpenRouter)
        {
            var models = CardKit.Stack(CardKit.Heading(SettingsCards.WhichAI), ModelCards(), CardKit.Note(OpenRouterCatalog.QuickPickNote));
            models.Margin = new Thickness(0, 0, 0, 14);
            stack.Children.Add(models);
        }
        AddProvider(stack);
    }

    /// <summary>The provider and its key, and what else it needs.</summary>
    private void AddProvider(StackPanel stack)
    {
        var shown = ShownProvider;
        var providers = new List<(LLMProviderChoice, string)>
        {
            (LLMProviderChoice.OpenRouter, "OpenRouter (recommended)"),
            (LLMProviderChoice.Anthropic, "Anthropic"),
            (LLMProviderChoice.OpenAI, "OpenAI"),
            (LLMProviderChoice.Gemini, "Gemini"),
            (LLMProviderChoice.Custom, "Custom / local (advanced)")
        };
        // Not in a first setup: next to the recommended DeepSeek on OpenRouter it would be mistaken for it.
        if (!IsSetup || shown == LLMProviderChoice.DeepSeek) providers.Insert(4, (LLMProviderChoice.DeepSeek, "DeepSeek"));
        if (BensonPro.IsOffered(_state)) providers.Insert(0, (LLMProviderChoice.Pro, BensonPro.Name));
        var providerCombo = UiKit.Combo(providers, shown.Listed(), v =>
        {
            _signIn.Cancel();
            _pro.Cancel();
            _chatGPT.Cancel();
            _providerPicked = true;
            _state.PickProvider(v);
            Dispatcher.UIThread.Post(Rebuild);
        });
        providerCombo.Name = "ProviderCombo";
        // There is no key to paste.
        if (shown == LLMProviderChoice.Pro)
        {
            _keyStatus = null;
            _keyBox = null;
            _syncSignIn = null;
            stack.Children.Add(UiKit.Section(BensonPro.Name, UiKit.Row("Provider", providerCombo), ProRow()));
            return;
        }

        var account = shown.Listed() switch
        {
            LLMProviderChoice.OpenAI => SecretAccount.OpenAI,
            LLMProviderChoice.OpenRouter => SecretAccount.OpenRouter,
            LLMProviderChoice.DeepSeek => SecretAccount.DeepSeek,
            LLMProviderChoice.Gemini => SecretAccount.Gemini,
            LLMProviderChoice.Custom => SecretAccount.Custom,
            _ => SecretAccount.Anthropic
        };
        var keyBox = new TextBox { PasswordChar = '\u2022', Watermark = "Paste your API key", MinWidth = 280, FontSize = 12 };
        _keyBox = keyBox;
        _keyStatus = UiKit.Words(_host.Secrets.Exists(account) ? "A key is saved in your keyring." : "No key saved yet.", 11.5, UiKit.Muted, wrap: true);
        var keyRow = KeyRow(account, keyBox, _keyStatus);

        var best = UiKit.Words(OpenRouterCatalog.BestInOurTests, 12, CardKit.Link, wrap: true);
        best.Name = "BestInOurTests";
        // With OpenRouter the cards of the models say it themselves.
        bool isOpenRouter = shown == LLMProviderChoice.OpenRouter;
        var providerSection = isOpenRouter ? UiKit.Section("Provider and key", UiKit.Row("Provider", providerCombo)) : UiKit.Section("Provider and key", best, UiKit.Row("Provider", providerCombo));
        var providerRows = (StackPanel)providerSection.Child!;
        _syncSignIn = null;
        if (shown == LLMProviderChoice.OpenRouter && !_state.HasOpenRouterKey)
        {
            providerRows.Children.Add(BuildSignIn(keyBox));
            providerRows.Children.Add(UiKit.Words("Or paste a key", 12.5));
        }
        // A first setup offers the plan above the key, and Settings a choice between the two.
        bool isOnPlan = shown.Listed() == LLMProviderChoice.OpenAI && (IsSetup ? ChatGPTSignIn.IsUsed(_state) : shown == LLMProviderChoice.ChatGPT);
        if (shown.Listed() == LLMProviderChoice.OpenAI)
        {
            if (!IsSetup) providerRows.Children.Add(BuildOpenAIAccess(shown));
            if (isOnPlan || (IsSetup && !_state.HasOpenAIKey)) providerRows.Children.Add(BuildChatGPT(keyBox));
            if (IsSetup && !isOnPlan && !_state.HasOpenAIKey) providerRows.Children.Add(UiKit.Words("Or paste a key", 12.5));
        }
        keyRow.IsVisible = _keyStatus.IsVisible = !isOnPlan;
        providerRows.Children.Add(keyRow);
        providerRows.Children.Add(_keyStatus);
        // What a free key means has to be read before it is pasted.
        if (shown == LLMProviderChoice.Gemini)
        {
            var ofKey = UiKit.Words($"{GeminiCatalog.WhereKeys} {GeminiCatalog.Note}", 11.5, UiKit.Muted, wrap: true);
            ofKey.Name = "GeminiNote";
            providerRows.Children.Add(ofKey);
        }
        switch (shown)
        {
            case LLMProviderChoice.ChatGPT or LLMProviderChoice.OpenAI when isOnPlan:
                break;
            case LLMProviderChoice.OpenRouter:
                break;
            case LLMProviderChoice.DeepSeek when _page is null:
                var note = UiKit.Words(DeepSeekCatalog.NoteFor(_state.DeepSeekModelId), 11.5, UiKit.Muted, wrap: true);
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
            case LLMProviderChoice.Gemini when _page is null:
                var ofGoogle = UiKit.Combo(GeminiCatalog.SuggestedModels.Select(id => (id, GeminiCatalog.DisplayName(id))), _state.GeminiModelId, id => _state.GeminiModelId = id);
                ofGoogle.Name = "GeminiModelCombo";
                providerRows.Children.Add(UiKit.Row("Model", ofGoogle));
                break;
            case LLMProviderChoice.Custom:
                foreach (var row in EndpointRows()) providerRows.Children.Add(row);
                break;
            // In Settings the cards say which model it is.
            case not (LLMProviderChoice.DeepSeek or LLMProviderChoice.Gemini) when _page is null:
                providerRows.Children.Add(UiKit.Row("Model", UiKit.Words(TunedModelName(shown), 12, UiKit.Muted), shown.Listed() == LLMProviderChoice.OpenAI ? $"The OpenAI model {AssistantName.Current} uses." : $"The Claude model {AssistantName.Current} uses."));
                break;
        }
        stack.Children.Add(providerSection);
    }

    private Control EffortRow()
    {
        var effort = UiKit.Combo(CoreEnumExtensions.SettingLevels.Select(l => (l, l.DisplayName())), _state.ReasoningEffort.Folded(), v => _state.ReasoningEffort = v);
        effort.Name = "EffortCombo";
        return UiKit.Row("Effort", effort, _state.ProviderChoice == LLMProviderChoice.DeepSeek ? DeepSeekCatalog.EffortNote
            : "Fast acts right away. Balanced thinks a little before every step. Thorough thinks carefully: best for hard tasks, but slower and costs more.");
    }

    private ToggleSwitch LaunchAtLogin()
    {
        // In a first setup the switch starts on, and Finish setup applies it.
        bool startsOn = _launchAtLoginChoice ?? LaunchAtLoginSetup.StartsOn(_host.LaunchAtLogin(), _state.HasCompletedOnboarding);
        var launch = UiKit.Toggle(startsOn, v =>
        {
            _launchAtLoginChoice = v;
            _host.SetLaunchAtLogin(v);
        });
        launch.Name = "LaunchAtLogin";
        return launch;
    }

    private static Control LaunchRow(ToggleSwitch launch) => UiKit.Row("Launch at login", launch, $"Opens {AssistantName.Current} when you sign in, so it is always ready.");

    private Control BarRow() => UiKit.Row("Show the bar when idle", UiKit.Toggle(_state.AlwaysShowCommandBar, v => _state.AlwaysShowCommandBar = v),
        $"The \"Ask {AssistantName.Current}\" bar at the top of the screen. Drag it to move it; right-click it to put it back.");

    private Control MascotRow() => UiKit.Row(MascotText.Title, UiKit.Toggle(_state.ShowsMascot, v => _state.ShowsMascot = v), MascotText.Detail);

    private TextBox CallMe()
    {
        var callMe = new TextBox { Name = "CallMe", Text = _state.CallMe, Watermark = "Nothing", MinWidth = 160, FontSize = 12, MaxLength = Personas.LongestName };
        AutomationProperties.SetName(callMe, $"What {AssistantName.Current} calls you");
        callMe.TextChanged += (_, _) => _state.CallMe = callMe.Text ?? string.Empty;
        return callMe;
    }

    /// <param name="write">Opens the file for a personality of one's own.</param>
    private ComboBox PersonalityChoice(Button write) => UiKit.Combo(Personas.All.Select(p => (p, p.DisplayName())), _state.Persona, p =>
    {
        _state.Persona = p;
        write.IsVisible = p == Persona.Own;
    });

    private Border BuildYou()
    {
        var write = UiKit.Button("Open persona.md", () => _host.OpenPersonaFile?.Invoke());
        write.IsVisible = _state.Persona == Persona.Own;
        return UiKit.Section("You",
            UiKit.Row($"What {AssistantName.Current} calls you", CallMe(), "Your name, \"sir\", \"boss\", anything."),
            UiKit.Row("Personality", PersonalityChoice(write), $"Changes only how replies are worded, never what {AssistantName.Current} does or asks."),
            write);
    }

    private bool IsSetup => _runsSetupAgain || !_state.HasCompletedOnboarding;

    /// <summary>What a first setup without a key starts on: see <see cref="OpenRouterSignIn.FirstShown"/>.</summary>
    private LLMProviderChoice ShownProvider =>
        !_state.HasCompletedOnboarding && !_providerPicked ? OpenRouterSignIn.FirstShown(_state)
        : _state.ProviderChoice == LLMProviderChoice.Auto ? LLMProviderChoice.Anthropic
        : _state.ProviderChoice;

    /// <summary>The main way to connect OpenRouter: one approval in the browser instead of copying a key.</summary>
    private StackPanel BuildSignIn(TextBox keyBox)
    {
        var note = UiKit.Words(string.Empty, 11.5, UiKit.Muted, wrap: true);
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

    private async Task SignInAsync(TextBox? keyBox)
    {
        if (keyBox is not null) keyBox.Text = string.Empty;
        if (!await _signIn.StartAsync() || _disposed) return;
        KeyChanged(works: true);
        Rebuild();
        if (_keyStatus is not null) _keyStatus.Text = OpenRouterSignIn.Done;
        // Benson comes back in front of the browser.
        if (IsVisible) Activate();
    }

    /// <summary>Jev and its key.</summary>
    private IEnumerable<Control> HelperModelRows()
    {
        var keyBox = new TextBox { PasswordChar = '\u2022', Watermark = $"Paste your {HelperModels.KeyName}", MinWidth = 280, FontSize = 12 };
        var status = UiKit.Words(_host.Secrets.Exists(SecretAccount.Jev) ? "A key is saved in your keyring." : "No key saved yet.", 11.5, UiKit.Muted, wrap: true);
        yield return UiKit.Row(HelperModels.Title, new Panel(), HelperModels.Detail(_state.ProviderChoice));
        yield return KeyRow(SecretAccount.Jev, keyBox, status);
        yield return status;
        yield return UiKit.Words(HelperModels.Note, 11.5, UiKit.Muted, wrap: true);
    }

    private StackPanel KeyRow(SecretAccount account, TextBox keyBox, TextBlock status)
    {
        var save = UiKit.Button("Save key", () => _ = SaveKeyAsync(account, keyBox, status), primary: true);
        var remove = UiKit.Button("Remove", () =>
        {
            _host.Secrets.Delete(account);
            _state.RefreshSecretStatus();
            KeyChanged(works: null);
            status.Text = "Key removed.";
        }, destructive: true);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { keyBox, save, remove } };
    }

    private static string TunedModelName(LLMProviderChoice provider) =>
        provider.Listed() == LLMProviderChoice.OpenAI ? "GPT-6 Luna" : "Claude Haiku 5.5";

    /// <summary>Which AI makes images, how good, and how long they are kept.</summary>
    private Border BuildImages()
    {
        var model = UiKit.Combo(ImageSettingsText.Models, _state.ImageModel, v => _state.ImageModel = v);
        var quality = UiKit.Combo(ImageSettingsText.Qualities, ImageQuality.Of(_state.ImageQuality).Id, v => _state.ImageQuality = v);
        var kept = UiKit.Combo(ImageKeeping.Choices, _state.ImagesKeptMinutes, v => _state.ImagesKeptMinutes = v);
        var show = UiKit.Button(ImageSettingsText.Folder, static () => Task.Run(static () => ProcessRunner.FindOnPath("xdg-open") is { } xdg && ProcessRunner.LaunchDetached([xdg, ImageKeeping.Folder()])));
        (model.Name, quality.Name, kept.Name) = ("ImageModelCombo", "ImageQualityCombo", "ImagesKeptCombo");
        return UiKit.Section(null,
            UiKit.Row(ImageSettingsText.Model, model, ImageSettingsText.ModelDetail),
            UiKit.Row(ImageSettingsText.Quality, quality, ImageSettingsText.QualityDetail),
            UiKit.Row(ImageSettingsText.Keep, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { show, kept } }, ImageSettingsText.KeepDetail));
    }

    private void ShowSpending()
    {
        if (_sessionCost is { } session) CardKit.Tell(session, CostParts.Of(_state.UsageStats.TotalEstimatedUsd).Parts);
        if (_monthCost is { } month) CardKit.Tell(month, CostParts.Of(_state.MonthlyUsageStats.TotalEstimatedUsd).Parts);
        if (_quarterCost is { } quarter) CardKit.Tell(quarter, CostParts.Of(_state.CostOf90Days).Parts);
        _syncLimit?.Invoke();
        _syncTime?.Invoke();
        if (_providerCost is null || _providerRow is null) return;
        var paid = SettingsCards.PaidTo(_state);
        _providerCost.Children.Clear();
        foreach (var (name, usd) in paid)
        {
            var sum = UiKit.Words(CostParts.Of(usd).Text, 12, UiKit.White, FontWeight.SemiBold);
            Grid.SetColumn(sum, 1);
            _providerCost.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { UiKit.Words(name, 12, UiKit.Muted, wrap: true), sum } });
        }
        _providerRow.IsVisible = paid.Count > 0;
    }

    private StackPanel BuildMemory()
    {
        var detail = UiKit.Words(JarvisMemoryStore.Detail(_state.UsesMemory), 11, UiKit.Muted, wrap: true);
        var learns = UiKit.Toggle(_state.LearnsFacts, on => _state.LearnsFacts = on);
        learns.IsEnabled = _state.UsesMemory;
        var shortcuts = UiKit.Words(VoiceShortcutStore.Detail, 11, UiKit.Muted, wrap: true);
        var clearShortcuts = UiKit.Button("Clear", () =>
        {
            _host.VoiceShortcuts?.Clear();
            Flash(shortcuts, VoiceShortcutStore.Cleared, () => VoiceShortcutStore.Detail);
        }, destructive: true);
        clearShortcuts.Name = "ClearVoiceShortcuts";
        var clear = UiKit.Button("Clear", () =>
        {
            _host.Memory.Clear();
            Flash(detail, JarvisMemoryStore.Cleared, () => JarvisMemoryStore.Detail(_state.UsesMemory));
        }, destructive: true);
        return new StackPanel
        {
            Children =
            {
                UiKit.Section("What it remembers",
                    UiKit.Row("Personal memory", UiKit.Toggle(_state.UsesMemory, on =>
                    {
                        _state.UsesMemory = learns.IsEnabled = on;
                        detail.Text = JarvisMemoryStore.Detail(on);
                    })),
                    detail,
                    Side(UiKit.Button("Open memory.md", () => _host.OpenMemoryFile?.Invoke()), clear),
                    UiKit.Row(JarvisMemoryStore.LearnsTitle, learns, JarvisMemoryStore.LearnsDetail),
                    Footer(SettingsFeature.Memory)),
                UiKit.Section(VoiceShortcutStore.Title,
                    shortcuts,
                    Side(UiKit.Button("Open shortcuts.md", () => _host.OpenShortcutsFile?.Invoke()), clearShortcuts))
            }
        };
    }

    private StackPanel BuildToDos(ToDoList list)
    {
        // A way to the list when it was put away.
        var show = UiKit.Button(string.Empty, () => { if (list.IsShown) list.Hide(); else list.Show(); });
        show.Name = "ShowToDos";
        void Sync() => (show.Content, show.IsEnabled) = (list.IsShown ? "Hide the list" : "Show the list", list.Tasks.Count > 0);
        void Changed() => Dispatcher.UIThread.Post(Sync);
        Sync();
        var section = UiKit.Section(null, UiKit.Row("The list", show, "Its + adds one by typing."));
        section.AttachedToLogicalTree += (_, _) => list.Changed += Changed;
        section.DetachedFromLogicalTree += (_, _) => list.Changed -= Changed;
        return new StackPanel { Children = { section, SayIt(SettingsFeature.ToDo) } };
    }

    private Border BuildCallNotes() => UiKit.Section(null,
        UiKit.Row(JarvisOrchestrator.CallNotesTitle, UiKit.Toggle(_state.TakesNotesInCalls, on => _state.TakesNotesInCalls = on), JarvisOrchestrator.CallNotesDetail),
        ShortcutRow(ShortcutUse.Notes, JarvisOrchestrator.NotesKeyTitle, JarvisOrchestrator.NotesKeyDetail),
        UiKit.Row(CallOffer.Title, UiKit.Toggle(_state.SuggestsCallNotes, on => _state.SuggestsCallNotes = on), CallOffer.SettingDetail));

    private static StackPanel Side(params Control[] parts)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.AddRange(parts);
        return row;
    }

    /// <summary>Says for a moment what was done, and then what the line always says.</summary>
    private static void Flash(TextBlock line, string done, Func<string> after)
    {
        line.Text = done;
        DispatcherTimer.RunOnce(() => line.Text = after(), TimeSpan.FromSeconds(2));
    }

    /// <summary>A section that starts closed.</summary>
    private static Border Folded(string name, string title, Control body)
    {
        var fold = new Expander
        {
            Name = name,
            Header = UiKit.Text(title, 13.5, UiKit.White, FontWeight.SemiBold),
            IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0, 4, 0, 8),
            Content = body
        };
        // The card around it is box enough.
        foreach (string state in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            fold.Resources[$"ExpanderHeaderBackground{state}"] = Brushes.Transparent;
            fold.Resources[$"ExpanderHeaderBorderBrush{state}"] = Brushes.Transparent;
            fold.Resources[$"ExpanderChevronBackground{state}"] = Brushes.Transparent;
        }
        fold.Resources["ExpanderContentBackground"] = fold.Resources["ExpanderContentBorderBrush"] = Brushes.Transparent;
        fold.Resources["ExpanderHeaderPadding"] = new Thickness(0);
        return new Border
        {
            Background = CardKit.Ground,
            BorderBrush = CardKit.Edge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(CardKit.Radius),
            Padding = new Thickness(13, 0),
            Margin = new Thickness(0, 0, 0, 10),
            Child = fold
        };
    }

    /// <summary>The offered daily limits, plus a saved value that is not one of them.</summary>
    private IEnumerable<(double, string)> DailyLimitChoices()
    {
        var values = SpendingGuard.DailyLimitChoicesUsd.ToList();
        if (!values.Contains(_state.DailySpendLimitUsd)) values.Add(_state.DailySpendLimitUsd);
        return values.Order().Select(v => (v, SpendingGuard.FormatUsd(v)));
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
        yield return UiKit.Words("Presets fill in the server and model for you.", 11.5, UiKit.Muted, wrap: true);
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
        var note = UiKit.Words(string.Empty, 11.5, UiKit.Muted, wrap: true);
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
        if (account == SecretAccount.Jev)
        {
            status.Text = "Key saved.";
            return;
        }
        KeyChanged(works: null);
        var target = account switch
        {
            SecretAccount.OpenAI => ApiKeyValidationTarget.OpenAI,
            SecretAccount.OpenRouter => ApiKeyValidationTarget.OpenRouter,
            SecretAccount.DeepSeek => ApiKeyValidationTarget.DeepSeek,
            SecretAccount.Gemini => ApiKeyValidationTarget.Gemini,
            SecretAccount.Custom => ApiKeyValidationTarget.Custom(_state.CustomBaseUrl),
            _ => ApiKeyValidationTarget.Anthropic
        };
        status.Text = "Saved. Checking it with the provider...";
        try
        {
            var result = await ApiKeyValidator.ValidateAsync(target, key);
            status.Text = result.Note;
            if (result.Status is ApiKeyCheckStatus.Valid or ApiKeyCheckStatus.Rejected) KeyChanged(result.Status == ApiKeyCheckStatus.Valid);
        }
        catch
        {
            status.Text = "Key saved.";
        }
    }

    /// <param name="works">What the provider said to the key in use. Null while nobody asked it.</param>
    private void KeyChanged(bool? works)
    {
        _state.ForgetKeyProblem();
        (_proved, _refused) = (works == true ? _state.ProviderChoice : null, works == false ? _state.ProviderChoice : null);
        _syncSource?.Invoke();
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

    /// <param name="ownName">The field for a name of one's own. Without it there is only a choice between the usual ones, and the own name where one is set.</param>
    private ComboBox WakePhrase(Control? ownName = null)
    {
        var usual = WakePhraseChoice.DefaultPresets.Select(p => (WakePhraseChoice.FromPreset(p), WakePhraseChoice.DisplayNameForPreset(p)));
        var current = WakePhraseChoice.From(_state.WakeWord);
        bool offersOwn = ownName is not null || current.IsCustom;
        ComboBox? combo = null;
        combo = UiKit.Combo(offersOwn ? usual.Append((WakePhraseChoice.CustomChoice, SettingsCards.AnotherName)) : usual, current, choice =>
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

    private TextBox OwnWakePhrase()
    {
        var box = TextField(WakePhraseChoice.From(_state.WakeWord).IsCustom ? _state.WakeWord : string.Empty, name => _state.WakeWord = name);
        (box.Name, box.Watermark, box.MinWidth) = ("OwnWakePhrase", SettingsCards.ForExample, 0);
        AutomationProperties.SetName(box, SettingsCards.AnotherName);
        return box;
    }

    private TextBlock MicLine()
    {
        var line = UiKit.Words(string.Empty, 11.5, wrap: true);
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
        var line = UiKit.Words(VoicePackLine(), 11.5, UiKit.Muted, wrap: true);
        _voicePackLines.Add(line);
        return line;
    }

    private Button VoicePackDownload()
    {
        var button = UiKit.Button("Download voice pack", _host.DownloadParakeet, primary: true);
        _voicePackDownloads.Add(button);
        return button;
    }

    private string VoicePackLine()
    {
        string note = _state.ParakeetStatusNote;
        if (_state.IsParakeetDownloading && !string.IsNullOrWhiteSpace(note)) return note;
        if (!_state.IsEarlybirdAvailable) return $"The Earlybird files are missing, so {AssistantName.Current} cannot hear the wake phrase. Reinstall Benson.";
        if (_state.SpeechPlan.Picked is { } picked) return $"Ready: Earlybird + {TinySpeech.Name} ({picked.Name}).";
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
        _syncVoicePack?.Invoke();
    });

    public void RefreshMicStatus() => Dispatcher.UIThread.Post(() =>
    {
        foreach (var line in _micLines) ShowMicStatus(line);
        _syncMicrophone?.Invoke();
    });

    // ---------------- Shortcuts ----------------

    /// <summary>The desktop can also run these with a key of its own.</summary>
    private StackPanel BuildDesktopShortcuts()
    {
        var install = UiKit.Words(string.Empty, 11.5, UiKit.Muted, wrap: true);
        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                UiKit.Row("Shortcuts of the desktop", UiKit.Button("Add GNOME shortcuts", () => _ = Task.Run(async () =>
                {
                    string msg = await _host.InstallGnomeShortcuts();
                    Dispatcher.UIThread.Post(() => install.Text = msg);
                })), "Your desktop can run these commands with a key. On other desktops add them in the keyboard settings."),
                Mono("benson --talk           talk, again to stop, twice to type\nbenson --command-bar    open the command bar\nbenson --stop           stop Benson\nbenson --on-off         turn Benson on or off\nbenson --mute           mute the microphone, or turn it on again\nbenson --notes          take notes of this call, again for the summary\nbenson --toggle-listening\nbenson --settings"),
                install
            }
        };
    }

    private sealed record ShortcutControls(Button Keys, Button Remove, Button Usual, TextBlock Note);

    /// <summary>A shortcut the user can set: click the button, press the keys. The cross removes it, the arrow brings back the usual one.</summary>
    private Control ShortcutRow(ShortcutUse use, string title, string? detail)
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
        var note = UiKit.Words(string.Empty, 11.5, UiKit.Muted, wrap: true);
        _shortcutRows[use] = new ShortcutControls(keys, remove, usual, note);
        SyncShortcut(use);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { keys, remove, usual } };
        return new StackPanel { Spacing = 4, Children = { UiKit.Row(title, controls, detail), note } };
    }

    private void SyncShortcuts()
    {
        foreach (var use in _shortcutRows.Keys) SyncShortcut(use);
        foreach (var sync in _shortcutCards) sync();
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
        var line = UiKit.Words(warning ?? string.Empty, 11.5, UiKit.Amber, wrap: true);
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

    public void RefreshShortcutStatus() => Dispatcher.UIThread.Post(ShowShortcutStatus);

    private void ShowShortcutStatus()
    {
        if (_shortcutStatus is not { } line) return;
        line.Text = _host.RefusedShortcuts();
        line.IsVisible = !string.IsNullOrEmpty(line.Text);
    }

    private static Control Mono(string text) => new Border
    {
        Background = UiKit.FieldBg,
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 8),
        Child = new SelectableTextBlock { Text = text, FontFamily = new FontFamily("monospace"), FontSize = 11.5, Foreground = UiKit.White, TextWrapping = TextWrapping.Wrap }
    };

    // ---------------- Phone ----------------

    private Control BuildPhone(PhoneRemote phone)
    {
        var way = UiKit.Combo(Enum.GetValues<PhoneWay>().Select(w => (w, PhoneRemote.NameOf(w))), phone.Path, w => { _ = phone.GoAsync(w); });
        way.Name = "PhoneWay";
        var wayDetail = UiKit.Words(string.Empty, 11, UiKit.Muted, wrap: true);
        var problem = UiKit.Words(string.Empty, 12, UiKit.Amber, wrap: true);
        problem.Name = "PhoneProblem";
        var code = new Border { Background = UiKit.White, CornerRadius = new CornerRadius(10), Padding = new Thickness(14), Name = "PhoneCode" };
        var scan = UiKit.Words(PhoneRemote.Scan, 12, UiKit.Muted, wrap: true);
        scan.VerticalAlignment = VerticalAlignment.Center;
        var codeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { code, scan } };
        var phones = new StackPanel { Spacing = 8 };
        var add = UiKit.Button(PhoneRemote.AddOne, phone.Add);
        (add.Name, add.HorizontalAlignment) = ("AddPhone", HorizontalAlignment.Left);
        string? drawn = null;
        var more = new StackPanel { Spacing = 8, Children = { UiKit.Row(PhoneRemote.Way, way), wayDetail, phones, problem, codeRow, add } };
        void Sync()
        {
            more.IsVisible = phone.IsOn;
            wayDetail.Text = PhoneRemote.DetailOf(phone.Path);
            (problem.Text, problem.IsVisible) = (phone.Problem, phone.Problem is not null);
            if (phone.Code != drawn) code.Child = (drawn = phone.Code) is { } text && QrCode.Of(text) is { } qr ? Drawn(qr) : null;
            codeRow.IsVisible = code.Child is not null;
            add.IsVisible = !phone.ShowsCode;
            phones.IsVisible = phone.Phones.Count > 0;
            phones.Children.Clear();
            foreach (var one in phone.Phones)
                phones.Children.Add(UiKit.Row(one.Name, UiKit.Button(PhoneRemote.Unpair, () => phone.Remove(one), destructive: true), PhoneRemote.LastUsed(one, DateTime.Now)));
        }
        Sync();
        void Changed() => Dispatcher.UIThread.Post(Sync);
        void Look(object? sender, AvaloniaPropertyChangedEventArgs e) { if (e.Property == IsVisibleProperty) phone.Watch(IsVisible); }
        var section = UiKit.Section(null, UiKit.Row(PhoneRemote.Title, UiKit.Toggle(phone.IsOn, on => { _ = phone.SwitchAsync(on); }), PhoneRemote.Detail), more);
        section.AttachedToLogicalTree += (_, _) =>
        {
            phone.Changed += Changed;
            PropertyChanged += Look;
            phone.Watch(IsVisible);
        };
        section.DetachedFromLogicalTree += (_, _) =>
        {
            phone.Changed -= Changed;
            PropertyChanged -= Look;
            phone.Watch(false);
        };
        return section;
    }

    /// <summary>One square of the code is four points wide, and the white around it belongs to it.</summary>
    private static Control Drawn(QrCode qr)
    {
        var dark = new StringBuilder();
        for (int y = 0; y < qr.Size; y++)
            for (int x = 0; x < qr.Size; x++)
                if (qr[x, y]) dark.Append(CultureInfo.InvariantCulture, $"M{x},{y}h1v1h-1z");
        return new Avalonia.Controls.Shapes.Path { Data = UiKit.Geo(dark.ToString()), Fill = UiKit.Black, Stretch = Stretch.Fill, Width = qr.Size * 4, Height = qr.Size * 4 };
    }

    /// <summary>Where messages go without a question, each with the way back.</summary>
    private void FillSendPermissions()
    {
        var places = _state.SendPermissions;
        if (_sendPermissionsCard is { } card) card.IsVisible = places.Count > 0;
        _sendPermissions.Children.Clear();
        _sendPermissions.Children.Add(UiKit.Words(SettingsCards.ToldNotToAsk, 13.5, UiKit.White, FontWeight.SemiBold));
        foreach (var place in places)
            _sendPermissions.Children.Add(UiKit.Row(SettingsCards.SendingIn(place.Name), UiKit.Button(SendPermission.TakeBack, () => _state.AskBeforeSendingTo(place.Id)), place.HowLong));
    }

    // ---------------- About ----------------

    private Control BuildAbout()
    {
        var stack = new StackPanel();
        _updateAvailable = new ContentControl();
        _updateLine = UiKit.Words(string.Empty, 12, UiKit.Muted, wrap: true);
        _updateProgress = new ProgressBar { IsIndeterminate = true, Height = 3, MinHeight = 3 };
        _restartToUpdate = UiKit.Button(UpdateText.Restart, _host.RestartToUpdate, primary: true);
        _restartToUpdate.HorizontalAlignment = HorizontalAlignment.Left;
        RefreshUpdateLine();
        stack.Children.Add(UiKit.Section($"Benson {Version} for Linux",
            _updateAvailable, _updateLine, _updateProgress, _restartToUpdate,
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
        if (AboutBenson.LicencePath(credit) is not { } text) return UiKit.Row(credit.Name, UiKit.Words(credit.Licence, 12, UiKit.Muted), credit.Detail);
        var read = UiKit.Button(credit.Licence, () => _host.OpenFile?.Invoke(text), tip: "Read the licence");
        Avalonia.Automation.AutomationProperties.SetName(read, $"{credit.Name}: read the {credit.Licence} licence");
        return UiKit.Row(credit.Name, read, credit.Detail);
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
        text.Text = lines.Count == 0 ? SettingsCards.NothingYet : string.Join("\n", lines.TakeLast(60));
        clear.IsVisible = lines.Count > 0;
        if (isAtEnd) Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Background);
    }

    /// <summary>The window is in front, or a text box in it has the cursor. An update must not close it then.</summary>
    internal bool IsInUse => IsVisible && (IsActive || FocusManager?.GetFocusedElement() is TextBox);

    private void RefreshUpdateLine()
    {
        ShowVersion();
        _syncUpdate?.Invoke();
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
        _pro.Cancel();
        _chatGPT.Cancel();
        _recorder.Stop();
        _disposed = true;
        try { Close(); } catch { }
    }
}
