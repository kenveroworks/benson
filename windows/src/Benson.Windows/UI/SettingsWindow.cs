using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Images;
using Benson.Core.MCP;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Phone;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using Benson.Windows.Hands;
using Benson.Windows.Security;
using Microsoft.Win32;
using Wpf = System.Windows;
using WpfAutomation = System.Windows.Automation;
using WpfControls = System.Windows.Controls;
using WpfData = System.Windows.Data;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;
using WpfPrimitives = System.Windows.Controls.Primitives;
using WpfShapes = System.Windows.Shapes;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>
/// Benson's settings, the same pages as on the Mac and on Linux: General, Features, Model, Voice, Privacy and Usage, and About
/// behind the version. A dark window above the taskbar that goes when something else is clicked, and that tells AppState.PopoverMetrics
/// where it is, so that Benson keeps out of it. Only the choices people need are settings; speech recognition, Privacy Shield and
/// the rest just work (see AppState's automatic behaviour). SettingsWindow.Pages is the window around the pages, SettingsWindow.Cards
/// makes the cards on them, and this part the rows behind the Advanced cards and on the pages of the features.
/// </summary>
public sealed partial class SettingsWindow : Wpf.Window, IDisposable
{
    private readonly AppState _appState;
    private readonly ISecretStore _secrets;
    private readonly JarvisMemoryStore _memory;
    private readonly VoiceShortcutStore _voiceShortcuts;
    private readonly ToDoList? _toDos;
    private readonly PhoneRemote? _phone;
    private readonly ISystemToolsEngine _tools;
    private readonly ITtsPlayer _tts;
    private readonly IScreenVisionEngine _vision;
    private readonly Func<bool> _isEarlybirdAvailable;
    private readonly Action<bool> _onToggleWakeListening;
    private readonly Action _onNewSession;
    private readonly Action _onDownloadParakeet;
    private readonly Action _onRemoveParakeet;
    private readonly Action _onDownloadSileroVad;
    private readonly Action _onRefreshPermissions;
    private readonly Action _onQuit;
    private readonly Action? _onRerunSetup;
    private readonly IAudioInputDeviceProvider? _audioInputDevices;
    private readonly Func<string?>? _getMicFailureDetail;
    private readonly Action? _onRetryMicrophone;

    // Around the pages
    private WpfShapes.Ellipse _statusDot = null!;
    private WpfControls.TextBlock _subtitleText = null!;
    private WpfControls.Border _updateBanner = null!;
    private WpfControls.TextBlock _updateBannerText = null!;
    private WpfControls.TextBlock _updateBannerDetail = null!;
    private WpfControls.Button _updateBannerButton = null!;

    // General
    private readonly ShortcutRecorder _recorder;
    private readonly Dictionary<ShortcutUse, ShortcutControls> _shortcutRows = [];

    // Features
    private readonly Action<ScheduledItem>? _onRunScheduled;

    // Model
    private OpenRouterModelPickerControl _openRouterPicker = null!;
    private readonly Dictionary<LLMProviderChoice, WpfControls.Button> _providerButtons = [];
    /// <summary>With OpenRouter the cards of the models say it themselves.</summary>
    private readonly WpfControls.TextBlock _bestNote = Words(OpenRouterCatalog.BestInOurTests, 12);
    private readonly ChatGPTPanel _chatGPTPanel;
    private KeyRowControls _anthropicKeyRow = null!, _openAIKeyRow = null!, _openRouterKeyRow = null!, _deepSeekKeyRow = null!, _geminiKeyRow = null!, _customKeyRow = null!;
    private readonly OpenRouterSignIn _signIn;
    private Wpf.UIElement _signInPanel = null!;
    private WpfControls.Button _signInBtn = null!, _signInCancelBtn = null!;
    private WpfControls.TextBlock _signInNote = null!;
    private WpfControls.Grid _proRow = null!;
    private SpacedRows _openRouterPanel = null!, _deepSeekPanel = null!, _geminiPanel = null!, _customPanel = null!;
    private readonly List<(EndpointModels.Preset Preset, WpfControls.Button Button)> _presetButtons = [];
    private WpfControls.Button _detectModelsBtn = null!;
    private WpfControls.WrapPanel _foundModelsWrap = null!;
    private WpfControls.TextBlock _endpointStatusText = null!;
    private WpfControls.TextBox _customBaseUrlBox = null!, _customModelIdBox = null!;
    private WpfControls.Border _providerReadinessBanner = null!;
    private WpfControls.TextBlock _providerReadinessText = null!, _providerCompatNote = null!, _keyStatusNote = null!;
    private KeyRowControls _jevKeyRow = null!;
    private WpfControls.TextBlock _helperDetailText = null!, _helperNoteText = null!;

    // Voice
    private WpfControls.ComboBox _micDeviceCombo = null!;
    private WpfControls.TextBlock _speechStatusText = null!, _parakeetNoteText = null!;
    private WpfControls.Button _addVoicePackBtn = null!, _removeParakeetBtn = null!;

    // Privacy
    private readonly SpacedRows _sendPermissions = new();
    private WpfControls.Border _sendPermissionsCard = null!;
    private IReadOnlyList<SendPermission> _shownSendPermissions = [];

    // Usage
    private WpfControls.TextBlock _sessionCostText = null!, _monthCostText = null!, _quarterCostText = null!, _todayTimeText = null!, _monthTimeText = null!;
    private WpfControls.Border _providerCard = null!;
    private WpfControls.StackPanel _providers = null!;
    private Action<int, int> _sayCommands = static (_, _) => { };
    private WpfControls.ScrollViewer _logScroll = null!;
    private WpfControls.TextBlock _logBoxText = null!;
    private WpfControls.Button _clearLogBtn = null!;

    /// <summary>Installs the update that is ready. Set by the app once its updater exists.</summary>
    public Action? OnRestartToUpdate { get; set; }
    /// <summary>"Update now", and the card with what is new. Set by the app too.</summary>
    public UpdateNews? News { get; set; }

    /// <summary>The window is in front, or a text box in it has the cursor. An update must not close it then.</summary>
    public bool IsInUse => IsVisible && (IsActive || WpfInput.FocusManager.GetFocusedElement(this) is WpfControls.TextBox or WpfControls.PasswordBox);

    private readonly string _versionString;
    private bool _isSyncing;
    private bool _suppressDeactivateHide;
    private bool _hasBeenPositioned;
    private bool _isDetectingModels;
    private int _keyValidationGen;
    private CancellationTokenSource? _keyValidationCts;
    private bool _disposed;

    public SettingsWindow(
        AppState appState,
        ISecretStore secrets,
        JarvisMemoryStore memory,
        VoiceShortcutStore voiceShortcuts,
        ISystemToolsEngine tools,
        ITtsPlayer tts,
        IScreenVisionEngine vision,
        Func<bool> isEarlybirdAvailable,
        Action<bool> onToggleWakeListening,
        Action onNewSession,
        Action onDownloadParakeet,
        Action onRemoveParakeet,
        Action onDownloadSileroVad,
        Action onRefreshPermissions,
        Action onQuit,
        Action? onRerunSetup = null,
        IAudioInputDeviceProvider? audioInputDevices = null,
        Func<string?>? getMicFailureDetail = null,
        Action? onRetryMicrophone = null,
        IInputInjector? input = null,
        Action<ScheduledItem>? onRunScheduled = null,
        SkillEditing? skills = null,
        ToDoList? toDos = null,
        PhoneRemote? phone = null,
        VoiceIdSetup.Tools? voiceId = null)
    {
        _phone = phone;
        _voiceIdTools = voiceId;
        _appState = appState;
        _toDos = toDos;
        _onRunScheduled = onRunScheduled;
        _recorder = new ShortcutRecorder(appState, RunOnUi) { Input = input };
        _recorder.Changed += () => RunOnUi(SyncShortcuts);
        _secrets = secrets;
        _memory = memory;
        _voiceShortcuts = voiceShortcuts;
        _tools = tools;
        _tts = tts;
        _vision = vision;
        _isEarlybirdAvailable = isEarlybirdAvailable;
        _onToggleWakeListening = onToggleWakeListening;
        _onNewSession = onNewSession;
        _onDownloadParakeet = onDownloadParakeet;
        _onRemoveParakeet = onRemoveParakeet;
        _onDownloadSileroVad = onDownloadSileroVad;
        _onRefreshPermissions = onRefreshPermissions;
        _onQuit = onQuit;
        _onRerunSetup = onRerunSetup;
        _audioInputDevices = audioInputDevices;
        _getMicFailureDetail = getMicFailureDetail;
        _onRetryMicrophone = onRetryMicrophone;
        _signIn = new OpenRouterSignIn(_appState, _secrets, WpfHelpers.OpenInBrowser);
        _signIn.Changed += () => RunOnUi(SyncSignIn);
        _pro = new BensonProAccount(_appState, _secrets, WpfHelpers.OpenInBrowser);
        _pro.Changed += () => RunOnUi(ProChanged);
        // This window hides when the browser comes in front, so it comes back when the user is signed in.
        _chatGPTPanel = new ChatGPTPanel(_appState, () => CancelKeyValidation(clearStatus: true), ShowWindow);

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        _versionString = ver is not null ? $"v{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "v0.5.8";

        Title = $"{AssistantName.Current} Settings";
        FitToScreen();
        AllowsTransparency = true;
        WindowStyle = Wpf.WindowStyle.None;
        Background = WpfHelpers.TransparentBrush;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = Wpf.ResizeMode.NoResize;
        FontFamily = WpfHelpers.UiFont;
        Foreground = WpfHelpers.TextPrimaryBrush;
        Resources.Add(typeof(WpfPrimitives.ScrollBar), WpfHelpers.SlimScrollBar());

        WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: false);
        WpfHelpers.SetStealthExcludeFromCapture(this, true);

        Content = BuildFrame();
        BuildPages(skills);
        Go(SettingsTab.General);

        LocationChanged += (_, _) =>
        {
            if (IsVisible) _appState.PopoverMetrics.SetPopoverVisible(true, CurrentDipFrame());
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _appState.PopoverMetrics.SetPopoverVisible(true, CurrentDipFrame());
            }
            else
            {
                ClearAllPasswordBoxes();
                _recorder.Stop();
                _appState.PopoverMetrics.SetPopoverVisible(false, null);
            }
        };
        Deactivated += (_, _) =>
        {
            _recorder.Stop();
            if (_suppressDeactivateHide || !IsVisible) return;
            // The menu of the tray icon hands the keyboard back to the window before it, a moment after this one came.
            if (Environment.TickCount64 - _shownAt < JustShownMs)
                Dispatcher.BeginInvoke(WpfThreading.DispatcherPriority.ApplicationIdle, new Action(() => { if (!_disposed && IsVisible) Activate(); }));
            else HideWindow();
        };
        Closing += (_, e) =>
        {
            if (!_disposed)
            {
                e.Cancel = true;
                HideWindow();
            }
        };

        _appState.PropertyChanged += OnAppStatePropertyChanged;
        _appState.DrawingsChanged += OnDrawingsChanged;
        _appState.LogChanged += OnLogChanged;
        _appState.PopoverMetrics.PropertyChanged += OnPopoverMetricsChanged;

        WpfHelpers.EnsureWindowHandle(this);
        RefreshMicDeviceDropdown();
        SyncAllFromState();
        SyncMetricsFromState();
        SyncLogFromState();
    }

    public void RefreshMicStatus()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            RefreshMicDeviceDropdown();
            if (_syncMicrophone is { } sync) Quietly(sync);
        });
    }

    private const int JustShownMs = 700;
    private long _shownAt;

    public void ToggleWindow()
    {
        RunOnUi(() =>
        {
            if (IsVisible) HideWindow();
            else ShowWindow();
        });
    }

    /// <summary>Opens on a page. Where it was left when it comes back by itself or from its own icon (see <see cref="ShowWindow"/>).</summary>
    public void Open(SettingsTab page = SettingsTab.General) => RunOnUi(() =>
    {
        if (_disposed) return;
        Go(page);
        ShowWindow();
    });

    /// <summary>Opens at the switch for phones.</summary>
    public void ShowPhone() => RunOnUi(() =>
    {
        if (_disposed) return;
        if (_featurePages.ContainsKey(SettingsFeature.Phone)) Go(SettingsTab.Features, SettingsFeature.Phone);
        else Go(SettingsTab.Features);
        ShowWindow();
    });

    public void ShowWindow()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;

            _appState.RefreshSecretStatus();
            _appState.IsEarlybirdAvailable = _isEarlybirdAvailable();
            _onRefreshPermissions();
            RefreshMicDeviceDropdown();
            SyncAllFromState();
            SyncMetricsFromState();
            SyncLogFromState();
            SyncWebViews();

            if (!_hasBeenPositioned || !IsPositionOnAnyScreen())
            {
                DockNearBottomRight();
                _hasBeenPositioned = true;
            }

            _suppressDeactivateHide = true;
            if (!IsVisible) _shownAt = Environment.TickCount64;
            try
            {
                Show();
                WpfHelpers.SetStealthExcludeFromCapture(this, true);
                Topmost = true;
                Activate();
                _appState.PopoverMetrics.SetPopoverVisible(true, CurrentDipFrame());
            }
            finally
            {
                Dispatcher.BeginInvoke(WpfThreading.DispatcherPriority.Background, new Action(() =>
                {
                    _suppressDeactivateHide = false;
                }));
            }
        });
    }

    public void HideWindow()
    {
        RunOnUi(() =>
        {
            if (_disposed) return;
            _ask.Close();
            ClearAllPasswordBoxes();
            if (IsVisible) Hide();
            _appState.PopoverMetrics.SetPopoverVisible(false, null);
        });
    }

    protected override void OnDpiChanged(Wpf.DpiScale oldDpi, Wpf.DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (!_disposed)
            WpfHelpers.SetStealthExcludeFromCapture(this, true);
    }

    private void ClearAllPasswordBoxes()
    {
        _anthropicKeyRow.Box.Clear();
        _openAIKeyRow.Box.Clear();
        _openRouterKeyRow.Box.Clear();
        _deepSeekKeyRow.Box.Clear();
        _geminiKeyRow.Box.Clear();
        _customKeyRow.Box.Clear();
        _jevKeyRow.Box.Clear();
    }

    private void DockNearBottomRight()
    {
        FitToScreen();
        var room = WpfHelpers.GetPrimaryScreenInfo().DipWorkArea;
        Left = Math.Max(room.Left + Edge, room.Right - Width - Edge);
        Top = Math.Max(room.Top + Edge, room.Bottom - Height - Edge);
    }

    /// <summary>Its usual size, or what a small screen has room for.</summary>
    private void FitToScreen()
    {
        var room = WpfHelpers.GetPrimaryScreenInfo().DipWorkArea;
        Width = Math.Clamp(room.Width - 2 * Edge, 480, UsualWidth);
        Height = Math.Clamp(room.Height - 2 * Edge, 360, UsualHeight);
    }

    private bool IsPositionOnAnyScreen()
    {
        var pt = new PointD(Left + Width * 0.5, Top + 40);
        return WpfHelpers.GetAllScreensDipBounds().Any(b => b.Contains(pt));
    }

    private RectD CurrentDipFrame() => WpfHelpers.GetWindowPhysicalBounds(this);

    // MARK: - Event Listeners

    private void OnAppStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.GetRecentLog)) return;
        RunOnUi(SyncAllFromState);
    }

    private void OnDrawingsChanged() => RunOnUi(SyncAllFromState);
    private void OnLogChanged() => RunOnUi(SyncLogFromState);

    private void OnPopoverMetricsChanged(object? sender, PropertyChangedEventArgs e)
    {
        RunOnUi(SyncMetricsFromState);
    }

    // MARK: - Sync From State

    private void SyncAllFromState()
    {
        if (_disposed) return;
        Quietly(() =>
        {
            var dotColor = ResolveStatusColor();
            _statusDot.Fill = WpfHelpers.BrushOf(dotColor);
            _statusDot.Effect = WpfHelpers.MakeShadow(blurRadius: 8, shadowDepth: 0, opacity: 0.7, color: dotColor);

            SyncSubtitle();
            ShowVersion();
            ShowSpending();
            _syncCards?.Invoke();
            _clearDrawingsBtn.Visibility = _appState.Drawings.Count > 0 ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;

            bool hasUpdate = !string.IsNullOrEmpty(_appState.AvailableUpdateTag);
            _updateBanner.Visibility = hasUpdate ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            if (hasUpdate)
            {
                _updateBannerText.Text = UpdateText.Available(_appState.AvailableUpdateTag);
                _updateBannerDetail.Text = UpdateText.AvailableDetail(_appState.CanUpdateNow);
                _updateBannerButton.Content = _appState.CanUpdateNow ? UpdateText.UpdateNow : $"{UpdateText.Download} \u2197";
            }

            SyncProvider();
            SyncSpeechStatus();
            SyncShortcuts();
            foreach (var sync in _follow) sync();
        });
    }

    /// <summary>Behind the Advanced card of Model: only what belongs to the provider in use.</summary>
    private void SyncProvider()
    {
        var provider = _appState.ProviderChoice == LLMProviderChoice.Auto ? LLMProviderChoice.Anthropic : _appState.ProviderChoice;
        foreach (var (choice, btn) in _providerButtons)
            ApplySegmentStyle(btn, choice == provider.Listed());

        _chatGPTPanel.Sync();
        _anthropicKeyRow.Row.Visibility = CardKit.Shown(provider == LLMProviderChoice.Anthropic);
        _openAIKeyRow.Row.Visibility = CardKit.Shown(provider == LLMProviderChoice.OpenAI);
        _openRouterPanel.Visibility = CardKit.Shown(provider == LLMProviderChoice.OpenRouter);
        _proRow.Visibility = CardKit.Shown(provider == LLMProviderChoice.Pro);
        _bestNote.Visibility = CardKit.Shown(provider is not (LLMProviderChoice.OpenRouter or LLMProviderChoice.Pro));
        _deepSeekPanel.Visibility = CardKit.Shown(provider == LLMProviderChoice.DeepSeek);
        _geminiPanel.Visibility = CardKit.Shown(provider == LLMProviderChoice.Gemini);
        _customPanel.Visibility = CardKit.Shown(provider == LLMProviderChoice.Custom);

        string? note = provider switch
        {
            LLMProviderChoice.DeepSeek or LLMProviderChoice.Gemini => SettingsCards.ModelNote(_appState),
            LLMProviderChoice.Custom when !_appState.CustomModelId.Contains("haiku-5-5", StringComparison.OrdinalIgnoreCase) => "Experimental",
            _ => null
        };
        CardKit.Say(_providerCompatNote, note);
        _providerCompatNote.Foreground = provider == LLMProviderChoice.Custom ? WpfHelpers.AccentAmberBrush : WpfHelpers.TextMutedBrush;

        var providerDiag = DiagnosticsReport.DiagnoseProvider(
            provider,
            _appState.HasAnthropicKey,
            _appState.HasOpenAIKey,
            _appState.HasOpenRouterKey,
            _appState.HasCustomKey,
            _appState.OpenRouterModelId,
            _appState.CustomBaseUrl,
            _appState.CustomModelId,
            _appState.AnthropicFastModel,
            _appState.OpenAIFastModel,
            hasChatGPTSignIn: _appState.HasChatGPTSignIn,
            _appState.HasDeepSeekKey,
            _appState.DeepSeekModelId,
            _appState.HasGeminiKey,
            _appState.GeminiModelId,
            _appState.HasPro);
        bool hasProblem = !providerDiag.IsReady && !string.IsNullOrWhiteSpace(providerDiag.ProblemMessage);
        _providerReadinessBanner.Visibility = CardKit.Shown(hasProblem);
        // The bar says it too, and there it has to say where.
        if (hasProblem) _providerReadinessText.Text = providerDiag.ProblemMessage!.Replace(" in Settings", string.Empty, StringComparison.Ordinal);

        UpdateKeyRow(_anthropicKeyRow, _appState.HasAnthropicKey, "sk-ant-...");
        UpdateKeyRow(_openAIKeyRow, _appState.HasOpenAIKey, "sk-...");
        UpdateKeyRow(_openRouterKeyRow, _appState.HasOpenRouterKey, "sk-or-v1-...");
        SyncSignIn();
        UpdateKeyRow(_deepSeekKeyRow, _appState.HasDeepSeekKey, "sk-...");
        UpdateKeyRow(_geminiKeyRow, _appState.HasGeminiKey, "From Google AI Studio");
        UpdateKeyRow(_customKeyRow, _appState.HasCustomKey, "Optional for localhost Ollama");
        UpdateKeyRow(_jevKeyRow, _appState.HasJevKey, HelperModels.KeyName);
        _helperDetailText.Text = HelperModels.Detail(provider);
        _helperNoteText.Text = HelperModels.Note;

        foreach (var (preset, button) in _presetButtons)
            ApplyPresetStyle(button, preset.IsChosen(_appState));
        if (!_isDetectingModels)
            _detectModelsBtn.Content = EndpointModels.ButtonTitle(_appState.CustomBaseUrl);
        if (!_customBaseUrlBox.IsKeyboardFocusWithin && _customBaseUrlBox.Text != _appState.CustomBaseUrl)
            _customBaseUrlBox.Text = _appState.CustomBaseUrl;
        if (!_customModelIdBox.IsKeyboardFocusWithin && _customModelIdBox.Text != _appState.CustomModelId)
            _customModelIdBox.Text = _appState.CustomModelId;
    }

    private void SyncMetricsFromState()
    {
        if (_disposed) return;
        _syncHeard?.Invoke();
        SyncSubtitle();
    }

    private void SyncSubtitle()
    {
        string mode = !_appState.IsWakeListeningEnabled ? "Not listening" : _appState.IsSessionAwake ? "Listening" : "Standby";
        int mb = _appState.PopoverMetrics.MemoryMb;
        _subtitleText.Text = mb > 0 ? $"{mode} \u00B7 {mb} MB" : mode;
    }

    private void ShowSpending()
    {
        CardKit.Tell(_sessionCostText, CostParts.Of(_appState.UsageStats.TotalEstimatedUsd).Parts);
        CardKit.Tell(_monthCostText, CostParts.Of(_appState.MonthlyUsageStats.TotalEstimatedUsd).Parts);
        CardKit.Tell(_quarterCostText, CostParts.Of(_appState.CostOf90Days).Parts);
        var (today, month) = (_appState.TimeWithBenson(1), _appState.TimeWithBenson(30));
        CardKit.Tell(_todayTimeText, TimeTogether.Parts(today.Seconds));
        CardKit.Tell(_monthTimeText, TimeTogether.Parts(month.Seconds));
        _sayCommands(today.Commands, month.Commands);
        var paid = SettingsCards.PaidTo(_appState);
        _providers.Children.Clear();
        foreach (var (name, usd) in paid)
        {
            var row = CardKit.Across(8, CardKit.Words(name, 12, WpfHelpers.TextSecondaryBrush, wrap: true), new Wpf.FrameworkElement(), CardKit.Words(CostParts.Of(usd).Text, 12, WpfHelpers.TextPrimaryBrush, Wpf.FontWeights.SemiBold));
            row.Margin = new Wpf.Thickness(0, 2.5, 0, 2.5);
            _providers.Children.Add(row);
        }
        _providerCard.Visibility = CardKit.Shown(paid.Count > 0);
        _syncCosts?.Invoke();
    }

    /// <summary>
    /// Speech recognition picks itself: Earlybird hears the wake phrase and the voice pack (Parakeet) transcribes
    /// commands; Windows Speech takes commands in a language the voice pack does not cover, or everything when the
    /// Earlybird files are missing. This line only says which is in use.
    /// </summary>
    private void SyncSpeechStatus()
    {
        var pkChoice = _appState.ParakeetModelChoice;
        string pkName = pkChoice.ShortName();
        string pkSize = pkChoice.ApproxDownloadLabel();
        bool downloading = _appState.IsParakeetDownloading || _appState.IsSileroVadDownloading;
        bool needsPack = AppState.NeedsVoicePack(_appState.NeedsParakeet, _appState.IsParakeetInstalled, _appState.IsSileroVadInstalled);

        if (_appState.SttMode == STTProviderMode.WindowsLocal)
        {
            _speechStatusText.Text = "Windows Speech ($0 offline; the Earlybird files are missing)";
            _speechStatusText.Foreground = WpfHelpers.AccentAmberBrush;
        }
        else if (_appState.UsesSystemSpeechForCommands)
        {
            _speechStatusText.Text = $"Earlybird hears \"{_appState.WakeWord}\"; {(_appState.SpeechPlan.Picked is null ? "Windows Speech" : TinySpeech.Name)} writes {_appState.SpeechPlan.Picked?.Name ?? LanguageName(_appState.SpeechPlan.PrimaryLanguageTag)} commands ($0 offline)";
            _speechStatusText.Foreground = WpfHelpers.AccentGreenBrush;
        }
        else if (downloading)
        {
            _speechStatusText.Text = string.IsNullOrWhiteSpace(_appState.ParakeetStatusNote)
                ? $"Installing the voice pack ({pkName}, {pkSize})\u2026"
                : _appState.ParakeetStatusNote;
            _speechStatusText.Foreground = WpfHelpers.TextSecondaryBrush;
        }
        else if (!needsPack)
        {
            _speechStatusText.Text = _appState.IsParakeetLoadedInRam
                ? $"Earlybird + {pkName} loaded ($0 offline)"
                : $"Earlybird + {pkName} ready ($0 offline)";
            _speechStatusText.Foreground = WpfHelpers.AccentGreenBrush;
        }
        else
        {
            _speechStatusText.Text = $"Earlybird ready. Get the voice pack ({pkName}, {pkSize}, $0 offline) for full accuracy";
            _speechStatusText.Foreground = WpfHelpers.AccentBlueBrush;
        }

        _addVoicePackBtn.Visibility = needsPack ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _addVoicePackBtn.IsEnabled = !downloading;
        _removeParakeetBtn.Visibility = _appState.IsParakeetInstalled && !_appState.IsParakeetDownloading ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _parakeetNoteText.Visibility = !string.IsNullOrWhiteSpace(_appState.ParakeetStatusNote) && !downloading
            ? Wpf.Visibility.Visible
            : Wpf.Visibility.Collapsed;
        _parakeetNoteText.Text = _appState.ParakeetStatusNote;
    }

    private static string LanguageName(string tag)
    {
        try
        {
            var code = SpeechLanguagePlan.LanguageCode(tag);
            return CultureInfo.GetCultureInfo(code).EnglishName;
        }
        catch
        {
            return tag;
        }
    }

    private void DownloadVoicePack()
    {
        // The Parakeet download also fetches Silero speech detection when it is missing.
        if (_appState.NeedsParakeet && !_appState.IsParakeetInstalled) _onDownloadParakeet();
        else if (!_appState.IsSileroVadInstalled) _onDownloadSileroVad();
    }

    private const int LogLines = 60;

    private void SyncLogFromState()
    {
        if (_disposed) return;
        var lines = _appState.GetRecentLog();
        _clearLogBtn.Visibility = CardKit.Shown(lines.Count > 0);
        _logBoxText.Text = lines.Count == 0 ? SettingsCards.NothingYet : string.Join("\n", lines.TakeLast(LogLines));
        _logScroll.ScrollToEnd();
    }

    private WpfMedia.Color ResolveStatusColor()
    {
        if (!_appState.IsWakeListeningEnabled) return WpfMedia.Color.FromRgb(142, 142, 147);
        return _appState.Phase switch
        {
            JarvisPhase.Sleeping => WpfMedia.Color.FromRgb(48, 209, 88),
            JarvisPhase.Listening => WpfMedia.Color.FromRgb(58, 199, 255),
            JarvisPhase.Thinking => WpfMedia.Color.FromRgb(189, 143, 255),
            JarvisPhase.Acting => WpfMedia.Color.FromRgb(58, 155, 255),
            JarvisPhase.Confirming or JarvisPhase.Paused => WpfMedia.Color.FromRgb(255, 179, 64),
            JarvisPhase.Error => WpfMedia.Color.FromRgb(255, 90, 95),
            _ => WpfMedia.Color.FromRgb(48, 209, 88)
        };
    }

    // MARK: - Rows

    private const double TitleSize = 12.5, DetailSize = 11.5;

    /// <summary>Where the model comes from, with its key, and the key of the small models that help.</summary>
    private SpacedRows BuildModelAdvanced()
    {
        // The recommended one first.
        List<(LLMProviderChoice, string)> all =
        [
            (LLMProviderChoice.OpenRouter, "OpenRouter"), (LLMProviderChoice.Anthropic, "Anthropic"), (LLMProviderChoice.OpenAI, "OpenAI"),
            (LLMProviderChoice.Gemini, "Gemini"), (LLMProviderChoice.DeepSeek, "DeepSeek"), (LLMProviderChoice.Custom, "Custom / local")
        ];
        if (BensonPro.IsOffered(_appState)) all.Insert(0, (LLMProviderChoice.Pro, BensonPro.Name));
        var providers = Segments(all, choice =>
        {
            CancelKeyValidation(clearStatus: true);
            _signIn.Cancel();
            _pro.Cancel();
            _appState.PickProvider(choice);
        }, _providerButtons);

        _anthropicKeyRow = BuildKeyRow(SecretAccount.Anthropic, "Anthropic");
        _openAIKeyRow = BuildKeyRow(SecretAccount.OpenAI, "OpenAI");
        _openRouterKeyRow = BuildKeyRow(SecretAccount.OpenRouter, "OpenRouter");
        _deepSeekKeyRow = BuildKeyRow(SecretAccount.DeepSeek, "DeepSeek");
        _geminiKeyRow = BuildKeyRow(SecretAccount.Gemini, "Gemini");
        _customKeyRow = BuildKeyRow(SecretAccount.Custom, "Custom");
        _signInPanel = MakeSignInPanel();
        _proRow = ProRow();
        _openRouterPanel = Rows(_signInPanel, _openRouterKeyRow.Row, KeyLink("Get an OpenRouter key", "https://openrouter.ai/settings/keys"));
        _deepSeekPanel = Rows(
            _deepSeekKeyRow.Row,
            KeyLink("Get a DeepSeek key", DeepSeekCatalog.KeyUrl));
        _geminiPanel = Rows(
            _geminiKeyRow.Row,
            KeyLink("Get a Gemini key", GeminiCatalog.KeyUrl));
        _customPanel = BuildEndpoint();

        _providerReadinessText = Words(string.Empty, DetailSize, WpfHelpers.AccentAmberBrush);
        _providerReadinessBanner = Warning(_providerReadinessText);
        _providerCompatNote = Words(string.Empty);
        _keyStatusNote = Words(string.Empty, DetailSize, WpfHelpers.AccentGreenBrush);
        _providerCompatNote.Visibility = _keyStatusNote.Visibility = Wpf.Visibility.Collapsed;

        _helperDetailText = Words(string.Empty);
        _helperNoteText = Words(string.Empty);
        _jevKeyRow = BuildKeyRow(SecretAccount.Jev, "Jev");
        var helper = Section(null, Row(HelperModels.Title, _helperDetailText), _jevKeyRow.Row, _helperNoteText);
        Follow(() => helper.Visibility = CardKit.Shown(HelperModels.IsOffered(_appState.ProviderChoice, _appState.HasJevKey)));
        var ofQuickPicks = CardKit.Note(OpenRouterCatalog.QuickPickNote);
        Follow(() => ofQuickPicks.Visibility = CardKit.Shown(_appState.ProviderChoice == LLMProviderChoice.OpenRouter));
        return CardKit.Stack(
            Section("Provider and key",
                _bestNote, providers, _proRow, _chatGPTPanel,
                _anthropicKeyRow.Row, _openAIKeyRow.Row, _openRouterPanel, _deepSeekPanel, _geminiPanel, _customPanel,
                _providerReadinessBanner, _providerCompatNote, _keyStatusNote),
            helper,
            ofQuickPicks);
    }

    /// <summary>A server of the user's own, or one Benson has no button for.</summary>
    private SpacedRows BuildEndpoint()
    {
        var presets = new WpfControls.WrapPanel();
        foreach (var preset in EndpointModels.Presets)
        {
            var chip = MakePresetChip(preset);
            presets.Children.Add(chip);
            _presetButtons.Add((preset, chip));
        }
        _detectModelsBtn = Small(EndpointModels.ButtonTitle(_appState.CustomBaseUrl), DetectModels);
        _detectModelsBtn.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
        _foundModelsWrap = new WpfControls.WrapPanel { Visibility = Wpf.Visibility.Collapsed };
        _endpointStatusText = Words(string.Empty);
        _endpointStatusText.Visibility = Wpf.Visibility.Collapsed;

        WpfControls.Grid Field(string title, string detail, string hint, string now, Action<string> keep, out WpfControls.TextBox box)
        {
            var (holder, field, _) = WpfHelpers.MakeDarkTextBox(hint, now, width: 300);
            WpfAutomation.AutomationProperties.SetName(field, title);
            OnCommit(field, () => { if (!_isSyncing) keep((field.Text ?? string.Empty).Trim()); });
            box = field;
            return Row(title, detail, holder);
        }

        return Rows(
            Words("Presets fill in the server and model for you."),
            presets,
            Field("Base URL", "Any server that speaks the OpenAI way.", EndpointModels.OllamaBaseUrl, _appState.CustomBaseUrl, v => _appState.CustomBaseUrl = v, out _customBaseUrlBox),
            Field("Model", "Pick one that can see pictures.", "qwen3.5:9b", _appState.CustomModelId, v => _appState.CustomModelId = v, out _customModelIdBox),
            _detectModelsBtn,
            _foundModelsWrap,
            _endpointStatusText,
            _customKeyRow.Row);
    }

    /// <summary>Speech recognition picks itself; this only says which engine is in use.</summary>
    private WpfControls.Border BuildSpeech()
    {
        _speechStatusText = Words(string.Empty);
        _addVoicePackBtn = Small("Get Voice Pack", DownloadVoicePack);
        _addVoicePackBtn.ToolTip = "Parakeet (speech in your language) and Silero speech detection, a one-time offline download";
        _removeParakeetBtn = Small("Remove", _onRemoveParakeet, isDestructive: true);
        _removeParakeetBtn.ToolTip = "Remove the Parakeet voice pack (Earlybird alone is less accurate)";
        _parakeetNoteText = Words(string.Empty);
        _parakeetNoteText.Visibility = Wpf.Visibility.Collapsed;
        Wpf.UIElement[] rows = [Row("Recognized on this computer", _speechStatusText, Side(_addVoicePackBtn, _removeParakeetBtn)), _parakeetNoteText];
        return Section("Speech recognition", [.. _appState.Languages.IsOffered ? LanguageRows() : [], .. rows]);
    }

    /// <summary>For who is not understood well: their own language, with a recognizer made for it.</summary>
    private Wpf.UIElement[] LanguageRows()
    {
        var languages = _appState.Languages;
        var pick = Combo(SpokenLanguageSetup.Title, SpokenLanguageSetup.Choices(_appState.SpeechPlan), () => _appState.SpokenLanguage, languages.Pick);
        var note = Words(string.Empty);
        var again = Small(SpokenLanguageSetup.TryAgain, () => languages.Pick(_appState.SpokenLanguage));
        var row = Side(note, again);
        Follow(() =>
        {
            note.Text = _appState.SpokenLanguageNote ?? string.Empty;
            row.Visibility = CardKit.Shown(_appState.SpokenLanguageNote is not null);
            again.Visibility = CardKit.Shown(_appState.SpokenLanguageFailed);
        });
        return [Row(SpokenLanguageSetup.Title, SpokenLanguageSetup.Detail, pick), row];
    }

    /// <summary>Where messages go without a question, each with the way back.</summary>
    private void FillSendPermissions()
    {
        var places = _appState.SendPermissions;
        _sendPermissionsCard.Visibility = CardKit.Shown(places.Count > 0);
        if (places.SequenceEqual(_shownSendPermissions)) return;
        _shownSendPermissions = places;
        _sendPermissions.Children.Clear();
        if (places.Count == 0) return;
        _sendPermissions.Children.Add(Label(SendPermission.Title));
        foreach (var place in places) _sendPermissions.Children.Add(Row(place.Name, place.HowLong, Small(SendPermission.TakeBack, () => _appState.AskBeforeSendingTo(place.Id))));
    }

    /// <summary>Which AI makes images, how good, and how long they are kept.</summary>
    private WpfControls.Border BuildImages()
    {
        static void ShowImages()
        {
            try { using var _ = Process.Start(new ProcessStartInfo(ImageKeeping.Folder()) { UseShellExecute = true }); }
            catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException) { }
        }
        return Section(null,
            Row(ImageSettingsText.Model, ImageSettingsText.ModelDetail, Combo(ImageSettingsText.Model, ImageSettingsText.Models, () => _appState.ImageModel, v => _appState.ImageModel = v)),
            Row(ImageSettingsText.Quality, ImageSettingsText.QualityDetail, Combo(ImageSettingsText.Quality, ImageSettingsText.Qualities, () => ImageQuality.Of(_appState.ImageQuality).Id, v => _appState.ImageQuality = v)),
            Row(ImageSettingsText.Keep, ImageSettingsText.KeepDetail, Side(Small(ImageSettingsText.Folder, ShowImages), Combo(ImageSettingsText.Keep, ImageKeeping.Choices, () => _appState.ImagesKeptMinutes, v => _appState.ImagesKeptMinutes = v))));
    }

    /// <summary>Version, links, and the work of others that is in Benson. The licence button opens its text.</summary>
    private SpacedRows BuildAbout()
    {
        WpfControls.Button Act(string title, string label, Action act, string? toolTip = null)
        {
            var button = Small(label, act);
            button.ToolTip = toolTip;
            WpfAutomation.AutomationProperties.SetName(button, $"{title}: {label}");
            return button;
        }
        string news = AboutBenson.WhatIsNew(_versionString);
        return Page(
            Section(null, Row($"Benson {_versionString} for Windows", AboutBenson.Tagline, Small($"Quit {AssistantName.Current}", _onQuit, isDestructive: true))),
            Section("Links",
            [
                Row(news, AboutBenson.WhatIsNewDetail, Act(news, "Show", () => News?.ShowAgain(_versionString))),
                .. AboutBenson.Links.Select(link => Row(link.Title, link.Detail, Act(link.Title, "Open", () => WpfHelpers.OpenInBrowser(link, _appState), link.Url)))
            ]),
            Folded("Credits and licences", [.. AboutBenson.Credits(isLinux: false).Select(credit => Row(credit.Name, credit.Detail, AboutBenson.LicencePath(credit) is { } text
                ? Act(credit.Name, credit.Licence, () => _tools.OpenFileInDefaultEditor(text), "Read the licence")
                : Words(credit.Licence)))]));
    }

    /// <summary>Whether phones may use Benson, how they get here, the code for a new one, and which there are.</summary>
    private WpfControls.Border BuildPhone(PhoneRemote phone)
    {
        var isOn = Switch(PhoneRemote.Title, phone.IsOn, on => _ = phone.SwitchAsync(on));
        var way = Combo(PhoneRemote.Way, Enum.GetValues<PhoneWay>().Select(static w => (w, PhoneRemote.NameOf(w))), phone.Path, w => _ = phone.GoAsync(w));
        var detail = Words(string.Empty);
        var problem = Words(string.Empty, 12, WpfHelpers.HexBrush("#FFFFC069"));
        var phones = new SpacedRows();
        var code = new WpfControls.Border { Background = WpfMedia.Brushes.White, CornerRadius = new Wpf.CornerRadius(10), Padding = new Wpf.Thickness(14), Margin = new Wpf.Thickness(0, 0, 14, 0) };
        var scan = Words(PhoneRemote.Scan, 12);
        (scan.VerticalAlignment, scan.MaxWidth) = (Wpf.VerticalAlignment.Center, 320);
        var codeRow = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, Children = { code, scan } };
        var add = Small(PhoneRemote.AddOne, phone.Add);
        add.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
        string? drawn = null;
        Wpf.UIElement[] more = [Row(PhoneRemote.Way, detail, way), phones, problem, codeRow, add];
        void Sync()
        {
            Quietly(() =>
            {
                isOn.IsChecked = phone.IsOn;
                SelectComboByTag(way, phone.Path);
            });
            detail.Text = PhoneRemote.DetailOf(phone.Path);
            problem.Text = phone.Problem ?? string.Empty;
            if (phone.Code != drawn) code.Child = (drawn = phone.Code) is { } text && QrCode.Of(text) is { } qr ? Drawn(qr) : null;
            phones.Children.Clear();
            foreach (var one in phone.Phones)
                phones.Children.Add(Row(one.Name, PhoneRemote.LastUsed(one, DateTime.Now), Small(PhoneRemote.Unpair, () => phone.Remove(one), isDestructive: true)));
            foreach (var part in more) part.Visibility = CardKit.Shown(phone.IsOn);
            if (!phone.IsOn) return;
            problem.Visibility = CardKit.Shown(phone.Problem is not null);
            codeRow.Visibility = CardKit.Shown(code.Child is not null);
            add.Visibility = CardKit.Shown(!phone.ShowsCode);
        }
        Sync();
        phone.Changed += () => RunOnUi(Sync);
        var page = Section(null, [Row(PhoneRemote.Title, PhoneRemote.Detail, isOn), .. more]);
        page.IsVisibleChanged += (_, _) => phone.Watch(page.IsVisible);
        return page;
    }

    /// <summary>One square of the code is four points wide, and the white around it belongs to it.</summary>
    private static Wpf.UIElement Drawn(QrCode qr)
    {
        var dark = new WpfMedia.GeometryGroup { FillRule = WpfMedia.FillRule.Nonzero };
        for (int y = 0; y < qr.Size; y++)
            for (int x = 0; x < qr.Size; x++)
                if (qr[x, y]) dark.Children.Add(new WpfMedia.RectangleGeometry(new Wpf.Rect(x, y, 1, 1)));
        return new WpfShapes.Path { Data = dark, Fill = WpfMedia.Brushes.Black, Stretch = WpfMedia.Stretch.Fill, Width = qr.Size * 4, Height = qr.Size * 4 };
    }

    // MARK: - Actions

    private void OpenMicrophonePrivacySettings()
    {
        if (_tools is WindowsSystemToolsEngine winTools)
        {
            try { winTools.OpenWindowsMicrophonePrivacySettings(); } catch { }
            return;
        }

        try
        {
            using var _ = Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private async void DetectModels()
    {
        if (_isDetectingModels || _disposed) return;
        _isDetectingModels = true;
        _detectModelsBtn.IsEnabled = false;
        _detectModelsBtn.Content = "Detecting\u2026";
        _foundModelsWrap.Children.Clear();
        _foundModelsWrap.Visibility = Wpf.Visibility.Collapsed;
        SetEndpointStatus(string.Empty);

        try
        {
            var found = await EndpointModels.FindAsync(_appState.CustomBaseUrl, _secrets);
            if (_disposed) return;
            found.Apply(_appState);
            foreach (var model in found.Models)
            {
                var chip = WpfHelpers.MakeModernButton(model, () => SetEndpointStatus(found.Choose(_appState, model)),
                    cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11.5, toolTip: EndpointModels.PickAVisionModel);
                chip.Margin = new Wpf.Thickness(0, 0, 4, 4);
                _foundModelsWrap.Children.Add(chip);
            }
            if (found.Models.Count > 0) _foundModelsWrap.Visibility = Wpf.Visibility.Visible;
            SetEndpointStatus(found.Note);
        }
        finally
        {
            _isDetectingModels = false;
            if (!_disposed)
            {
                _detectModelsBtn.IsEnabled = true;
                _detectModelsBtn.Content = EndpointModels.ButtonTitle(_appState.CustomBaseUrl);
            }
        }
    }

    private void SetEndpointStatus(string text)
    {
        _endpointStatusText.Text = text;
        _endpointStatusText.Visibility = string.IsNullOrEmpty(text) ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
    }

    private void ShowKeyStatus(string message, bool isError = false, WpfMedia.Brush? foreground = null)
    {
        _keyStatusNote.Text = message;
        _keyStatusNote.Foreground = foreground ?? (isError ? WpfHelpers.AccentRedBrush : WpfHelpers.AccentGreenBrush);
        _keyStatusNote.Visibility = Wpf.Visibility.Visible;
    }

    private void CancelKeyValidation(bool clearStatus = false)
    {
        _keyValidationGen++;
        try { _keyValidationCts?.Cancel(); } catch { }
        try { _keyValidationCts?.Dispose(); } catch { }
        _keyValidationCts = null;
        if (clearStatus)
        {
            _keyStatusNote.Text = string.Empty;
            _keyStatusNote.Visibility = Wpf.Visibility.Collapsed;
        }
    }

    private void ValidateSavedKeyAsync(SecretAccount account, string rawKey, string friendlyName)
    {
        ApiKeyValidationTarget? target = account switch
        {
            SecretAccount.Anthropic => ApiKeyValidationTarget.Anthropic,
            SecretAccount.OpenAI => ApiKeyValidationTarget.OpenAI,
            SecretAccount.OpenRouter => ApiKeyValidationTarget.OpenRouter,
            SecretAccount.DeepSeek => ApiKeyValidationTarget.DeepSeek,
            SecretAccount.Gemini => ApiKeyValidationTarget.Gemini,
            SecretAccount.Custom => ApiKeyValidationTarget.Custom(_appState.CustomBaseUrl),
            _ => null
        };

        if (target is null)
        {
            ShowKeyStatus($"{friendlyName} key saved.");
            return;
        }

        CancelKeyValidation(clearStatus: false);
        int gen = _keyValidationGen;
        var cts = new CancellationTokenSource();
        _keyValidationCts = cts;
        var ct = cts.Token;

        ShowKeyStatus($"{friendlyName} key saved. Checking...", foreground: WpfHelpers.TextSecondaryBrush);

        _ = Task.Run(async () =>
        {
            ApiKeyCheckResult result;
            try
            {
                result = await ApiKeyValidator.ValidateAsync(target, rawKey, ct: ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                result = ApiKeyCheckResult.Inconclusive("network error");
            }

            RunOnUi(() =>
            {
                if (_disposed || gen != _keyValidationGen) return;
                var brush = result.IsProblem
                    ? WpfHelpers.AccentAmberBrush
                    : result.Status == ApiKeyCheckStatus.Valid
                        ? WpfHelpers.AccentGreenBrush
                        : WpfHelpers.TextSecondaryBrush;
                ShowKeyStatus(result.Note, isError: result.IsProblem, foreground: brush);
                if (result.Status is ApiKeyCheckStatus.Valid or ApiKeyCheckStatus.Rejected) KeyChanged(result.Status == ApiKeyCheckStatus.Valid);
            });
        });
    }

    private void RefreshMicDeviceDropdown()
    {
        if (_disposed) return;
        bool prevSync = _isSyncing;
        _isSyncing = true;
        try
        {
            string selectedId = _appState.SelectedAudioInputDeviceId ?? string.Empty;
            _micDeviceCombo.Items.Clear();
            _micDeviceCombo.Items.Add(new WpfControls.ComboBoxItem
            {
                Content = "System default",
                Tag = string.Empty
            });

            IReadOnlyList<AudioInputDeviceInfo> devices = [];
            try
            {
                if (_audioInputDevices is not null)
                    devices = _audioInputDevices.GetInputDevices();
            }
            catch
            {
                devices = [];
            }

            bool foundSelected = string.IsNullOrEmpty(selectedId);
            foreach (var dev in devices)
            {
                string suffix = dev.IsBluetooth
                    ? " [Bluetooth]"
                    : dev.IsBuiltIn
                        ? " [Built-in]"
                        : string.Empty;
                if (dev.IsDefault)
                    suffix += " (Default)";
                _micDeviceCombo.Items.Add(new WpfControls.ComboBoxItem
                {
                    Content = $"{dev.Name}{suffix}",
                    Tag = dev.Id
                });
                if (!foundSelected && string.Equals(dev.Id, selectedId, StringComparison.OrdinalIgnoreCase))
                    foundSelected = true;
            }

            if (!foundSelected)
            {
                _micDeviceCombo.Items.Add(new WpfControls.ComboBoxItem
                {
                    Content = "Saved device (disconnected)",
                    Tag = selectedId
                });
            }

            SelectComboByTag(_micDeviceCombo, selectedId);
        }
        finally
        {
            _isSyncing = prevSync;
        }
    }

    private void CopyDiagnosticsReport()
    {
        var provider = _appState.ProviderChoice == LLMProviderChoice.Auto
            ? LLMProviderChoice.Anthropic
            : _appState.ProviderChoice;
        string readiness = DiagnosticsReport.ProviderReadinessSummary(
            provider,
            _appState.HasAnthropicKey,
            _appState.HasOpenAIKey,
            _appState.HasOpenRouterKey,
            _appState.HasCustomKey,
            _appState.OpenRouterModelId,
            _appState.CustomBaseUrl,
            _appState.CustomModelId,
            _appState.AnthropicFastModel,
            _appState.OpenAIFastModel,
            hasChatGPTSignIn: _appState.HasChatGPTSignIn,
            _appState.HasDeepSeekKey,
            _appState.DeepSeekModelId,
            _appState.HasGeminiKey,
            _appState.GeminiModelId,
            _appState.HasPro);

        var perms = _appState.Permissions;
        var build = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.5.8";
        var activeModel = provider switch
        {
            LLMProviderChoice.OpenAI => _appState.OpenAIFastModel,
            LLMProviderChoice.ChatGPT => _appState.ChatGPTModelId,
            LLMProviderChoice.OpenRouter => _appState.OpenRouterModelId,
            LLMProviderChoice.DeepSeek => _appState.DeepSeekModelId,
            LLMProviderChoice.Gemini => _appState.GeminiModelId,
            LLMProviderChoice.Pro => _appState.ProModelId,
            LLMProviderChoice.Custom => string.IsNullOrWhiteSpace(_appState.CustomModelId) ? "(unset)" : _appState.CustomModelId,
            _ => _appState.AnthropicFastModel
        };

        var settingsRows = new List<(string Key, string Value)>
        {
            ("provider", $"{provider} ({readiness})"),
            ("effort", _appState.ReasoningEffort.DisplayName()),
            ("speech", _appState.UsesSystemSpeechForCommands
                ? $"earlybird + {(_appState.SpeechPlan.Picked is null ? "windows speech" : "tinyasr")} ({_appState.SpeechPlan.PrimaryLanguage})"
                : _appState.SttMode == STTProviderMode.WindowsLocal ? "windows speech" : $"earlybird + {_appState.ParakeetModelChoice.ShortName().ToLowerInvariant()}"),
            ("voice_reply", _appState.VoiceReplyChoice.ToString()),
            ("listening_enabled", _appState.ListeningEnabled ? "on" : "off"),
            ("paused_for_lock", _appState.IsListeningPausedForLock ? "yes" : "no"),
            ("mic_selection", string.IsNullOrWhiteSpace(_appState.SelectedAudioInputDeviceId) ? "system_default" : "custom_device"),
            ("confirm_risky_actions", _appState.RequireVoiceConfirmation ? "on" : "off"),
            ("hidden_sites", SensitiveSites.UserSites(_appState.ExcludedEntries()).Count.ToString(CultureInfo.InvariantCulture)),
            ("browser_hidden_for_site", SensitiveSiteGuard.Shared.HiddenBrowsers.Count > 0 ? "yes" : "no"),
            ("terminal_and_script_commands", _appState.AllowShellCommands ? "on" : "off"),
            ("top_bar", $"{_appState.StatusPillPlacement}, moved on {_appState.TopBarSpots.Count} displays")
        };

        var modelRows = new List<(string Key, string Value)>
        {
            ("active_model", activeModel),
            ("openrouter_messages_api", provider == LLMProviderChoice.OpenRouter
                ? (OpenRouterCatalog.UsesAnthropicMessagesApi(_appState.OpenRouterModelId) ? "yes" : "no")
                : "n/a"),
            ("earlybird", _appState.IsEarlybirdAvailable ? (_appState.IsEarlybirdLoadedInRam ? "loaded" : "available") : "missing"),
            ("parakeet", _appState.IsParakeetInstalled ? (_appState.IsParakeetLoadedInRam ? "loaded" : "installed") : "not_installed"),
            ("silero_vad", _appState.IsSileroVadInstalled ? (_appState.IsSileroVadLoaded ? "loaded" : "installed") : "not_installed")
        };

        var permRows = new List<(string Key, string Value)>
        {
            ("microphone", perms.Microphone ? "granted" : "missing"),
            ("speech", perms.SpeechRecognition ? "ready" : "missing"),
            ("accessibility", perms.Accessibility ? "ready" : "missing"),
            ("screen_capture", perms.ScreenRecording ? "ready" : "missing")
        };

        string? lastError = _appState.LastErrorMessage;
        string? micFail = null;
        try { micFail = _getMicFailureDetail?.Invoke(); } catch { }
        if (string.IsNullOrWhiteSpace(lastError) && !string.IsNullOrWhiteSpace(micFail))
            lastError = micFail;

        var snapshot = new DiagnosticsSnapshot(
            AppVersion: _versionString,
            Build: build,
            OsVersion: Environment.OSVersion.VersionString,
            Settings: settingsRows,
            Models: modelRows,
            Permissions: permRows,
            Timings: StageTimingRecorder.Shared.Recent(),
            LastError: lastError,
            RecentLog: _appState.GetRecentLog());

        string rendered = DiagnosticsReport.Render(snapshot);
        try { Wpf.Clipboard.SetText(rendered); }
        catch { _tools.SetClipboard(rendered); }
    }

    private static void OpenExternalUrl(string url)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    // MARK: - Sign in with OpenRouter

    /// <summary>The main way to connect OpenRouter: one approval in the browser instead of copying a key.</summary>
    private SpacedRows MakeSignInPanel()
    {
        _signInBtn = WpfHelpers.MakeModernButton(OpenRouterSignIn.Title, () => _ = SignInAsync(), cornerRadius: 6, padding: new Wpf.Thickness(12, 5, 12, 5), fontSize: 12.5, isPrimary: true);
        _signInCancelBtn = Small("Cancel", _signIn.Cancel);
        _signInNote = Words(string.Empty);
        return Rows(Side(_signInBtn, _signInCancelBtn), _signInNote);
    }

    /// <summary>The button stands there until there is a key.</summary>
    private void SyncSignIn()
    {
        bool waiting = _signIn.IsWaiting;
        _signInPanel.Visibility = _appState.HasOpenRouterKey ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        _signInBtn.Content = waiting ? OpenRouterSignIn.Waiting : OpenRouterSignIn.Title;
        _signInBtn.IsEnabled = !waiting;
        _signInCancelBtn.Visibility = waiting ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _signInNote.Text = _signIn.Note;
        _signInNote.Foreground = _signIn.Problem is null ? WpfHelpers.TextSecondaryBrush : WpfHelpers.AccentAmberBrush;
        _syncSource?.Invoke();
    }

    private async Task SignInAsync()
    {
        CancelKeyValidation(clearStatus: true);
        _openRouterKeyRow.Box.Clear();
        if (!await _signIn.StartAsync() || _disposed) return;
        // This window hides when the browser comes in front, so it comes back with the good news.
        ShowKeyStatus(OpenRouterSignIn.Done);
        KeyChanged(works: true);
        ShowWindow();
    }

    // MARK: - Small Widget Builders

    private sealed record KeyRowControls(
        WpfControls.Grid Row,
        WpfControls.PasswordBox Box,
        WpfControls.TextBlock Placeholder,
        WpfControls.Button SaveBtn,
        WpfControls.Button ClearBtn);

    private KeyRowControls BuildKeyRow(SecretAccount account, string friendlyName)
    {
        var (holder, pb, ph) = WpfHelpers.MakeDarkPasswordBox("Enter key\u2026", fontSize: TitleSize);
        holder.Width = 240;
        WpfAutomation.AutomationProperties.SetName(pb, $"{friendlyName} key");

        void DoSave()
        {
            var raw = (pb.Password ?? string.Empty).Trim();
            if (raw.Length == 0) return;
            if (_secrets.Save(raw, account))
            {
                pb.Clear();
                _appState.RefreshSecretStatus();
                if (account != SecretAccount.Jev) KeyChanged(works: null);
                ValidateSavedKeyAsync(account, raw, friendlyName);
            }
            else
            {
                ClearAllPasswordBoxes();
                _appState.RefreshSecretStatus();
                string detail = _secrets is WindowsCredentialStore winStore && winStore.LastWin32Error != 0
                    ? $" (Win32 error {winStore.LastWin32Error})"
                    : string.Empty;
                ShowKeyStatus($"Failed to save {friendlyName} key to Windows Credential Manager{detail}.", isError: true);
            }
        }

        void DoClear()
        {
            CancelKeyValidation(clearStatus: false);
            bool ok = _secrets.Delete(account);
            pb.Clear();
            _appState.RefreshSecretStatus();
            if (account != SecretAccount.Jev) KeyChanged(works: null);
            string detail = !ok && _secrets is WindowsCredentialStore winStore && winStore.LastWin32Error != 0
                ? $" (Win32 error {winStore.LastWin32Error})"
                : string.Empty;
            ShowKeyStatus(
                ok ? $"{friendlyName} key removed." : $"Failed to remove {friendlyName} key from Windows Credential Manager{detail}.",
                isError: !ok);
        }

        var saveBtn = WpfHelpers.MakeModernButton("Save", DoSave, cornerRadius: 6, padding: new Wpf.Thickness(10, 4, 10, 4), fontSize: 12, isPrimary: true);
        saveBtn.IsEnabled = false;
        var clearBtn = Small("Clear", DoClear, isDestructive: true);

        pb.PasswordChanged += (_, _) => saveBtn.IsEnabled = !string.IsNullOrWhiteSpace(pb.Password);
        pb.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { DoSave(); e.Handled = true; } };

        return new KeyRowControls(Row($"{friendlyName} key", string.Empty, Side(holder, saveBtn, clearBtn)), pb, ph, saveBtn, clearBtn);
    }

    private static WpfControls.Button KeyLink(string label, string address)
    {
        var link = WpfHelpers.MakeModernButton($"{label} \u2197", () => OpenExternalUrl(address), cornerRadius: 6, padding: new Wpf.Thickness(0, 1, 6, 1),
            background: WpfHelpers.TransparentBrush, hoverBackground: WpfHelpers.TransparentBrush, pressedBackground: WpfHelpers.TransparentBrush,
            foreground: WpfHelpers.AccentBlueBrush, borderBrush: WpfHelpers.TransparentBrush, fontSize: 12, fontWeight: Wpf.FontWeights.Normal);
        link.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
        return link;
    }

    private static void UpdateKeyRow(KeyRowControls row, bool isSaved, string unsavedPlaceholder)
    {
        row.Placeholder.Text = isSaved ? "Saved \u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022" : unsavedPlaceholder;
        row.Placeholder.Foreground = isSaved ? WpfHelpers.AccentGreenBrush : WpfHelpers.TextMutedBrush;
        row.ClearBtn.Visibility = isSaved ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
    }

    internal static WpfControls.Border MakeSegmentedContainer()
    {
        return new WpfControls.Border
        {
            CornerRadius = new Wpf.CornerRadius(8),
            Background = WpfHelpers.HexBrush("#FF191C23"),
            BorderBrush = WpfHelpers.HexBrush("#18FFFFFF"),
            BorderThickness = new Wpf.Thickness(0.75),
            Padding = new Wpf.Thickness(2),
            Child = new WpfControls.Grid()
        };
    }

    internal static WpfControls.Button MakeSegmentButton(string text, Action onClick, double fontSize = 12)
    {
        return WpfHelpers.MakeModernButton(
            content: text,
            onClick: onClick,
            cornerRadius: 6,
            padding: new Wpf.Thickness(4, 4, 4, 4),
            background: WpfHelpers.TransparentBrush,
            hoverBackground: WpfHelpers.HexBrush("#18FFFFFF"),
            pressedBackground: WpfHelpers.HexBrush("#28FFFFFF"),
            foreground: WpfHelpers.TextSecondaryBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            borderThickness: 0,
            fontSize: fontSize,
            fontWeight: Wpf.FontWeights.Medium);
    }

    internal static void ApplySegmentStyle(WpfControls.Button btn, bool selected)
    {
        btn.Background = selected ? WpfHelpers.AccentBlueBrush : WpfHelpers.TransparentBrush;
        btn.Foreground = selected ? WpfHelpers.WhiteBrush : WpfHelpers.TextSecondaryBrush;
        btn.FontWeight = selected ? Wpf.FontWeights.SemiBold : Wpf.FontWeights.Medium;
    }

    private WpfControls.Button MakePresetChip(EndpointModels.Preset preset)
    {
        var btn = WpfHelpers.MakeModernButton(preset.Title, () =>
        {
            preset.Use(_appState);
            _foundModelsWrap.Children.Clear();
            SetEndpointStatus(string.Empty);
        }, cornerRadius: 6, padding: new Wpf.Thickness(9, 3.5, 9, 3.5), fontSize: 12, toolTip: preset.Tip);
        btn.Margin = new Wpf.Thickness(0, 0, 4, 4);
        return btn;
    }

    private static void ApplyPresetStyle(WpfControls.Button btn, bool selected)
    {
        btn.Background = selected ? WpfHelpers.AccentBlueTintBrush : WpfHelpers.HexBrush("#1CFFFFFF");
        btn.Foreground = selected ? WpfHelpers.HexBrush("#FF80CCFF") : WpfHelpers.TextPrimaryBrush;
    }

    private const double ControlWidth = 180;

    private static SpacedRows Page(params Wpf.UIElement[] sections) => CardKit.Stack(sections);

    private static SpacedRows Rows(params Wpf.UIElement[] rows)
    {
        var stack = new SpacedRows();
        foreach (var row in rows) stack.Children.Add(row);
        return stack;
    }

    /// <summary>A card with a few rows. Without a title where the page has said it.</summary>
    private static WpfControls.Border Section(string? title, params Wpf.UIElement[] rows)
    {
        var stack = Rows(rows);
        if (title is not null)
        {
            var line = Words(title, 13.5, WpfHelpers.WhiteBrush);
            line.FontWeight = Wpf.FontWeights.SemiBold;
            stack.Children.Insert(0, line);
        }
        return Card(stack);
    }

    /// <summary>A card that starts closed.</summary>
    private static WpfControls.Border Folded(string title, params Wpf.UIElement[] rows)
    {
        var body = Rows(rows);
        body.Margin = new Wpf.Thickness(0, 12, 0, 0);
        return Card(MakeDarkExpander(title, body));
    }

    private static WpfControls.Border Card(Wpf.UIElement content)
    {
        var card = CardKit.Card(content);
        card.Padding = new Wpf.Thickness(14, 12, 14, 12);
        return card;
    }

    private static WpfControls.Border Warning(Wpf.UIElement content)
    {
        var banner = WpfHelpers.MakeRoundedBorder(content, cornerRadius: 7, background: WpfHelpers.HexBrush("#24FFB340"), borderBrush: WpfHelpers.HexBrush("#59FFB340"), borderThickness: 0.75, padding: new Wpf.Thickness(9, 6, 9, 6));
        banner.Visibility = Wpf.Visibility.Collapsed;
        return banner;
    }

    private static SettingWords Words(string text, double size = DetailSize, WpfMedia.Brush? ink = null) => new()
    {
        Text = text, FontSize = size, Foreground = ink ?? WpfHelpers.TextSecondaryBrush, TextWrapping = Wpf.TextWrapping.Wrap
    };

    private static SettingWords Label(string text) => Words(text, TitleSize, WpfHelpers.TextPrimaryBrush);

    /// <summary>A name with a line under it, and on the right what belongs to it.</summary>
    private static WpfControls.Grid Row(string title, WpfControls.TextBlock? detail, Wpf.FrameworkElement? side = null)
    {
        var words = new WpfControls.StackPanel { VerticalAlignment = Wpf.VerticalAlignment.Center, Children = { Label(title) } };
        if (detail is not null)
        {
            detail.Margin = new Wpf.Thickness(0, 1, 0, 0);
            words.Children.Add(detail);
        }
        var row = new WpfControls.Grid { Children = { words } };
        if (side is null) return row;
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto, MaxWidth = 430 });
        words.Margin = new Wpf.Thickness(0, 0, 16, 0);
        side.VerticalAlignment = Wpf.VerticalAlignment.Center;
        WpfControls.Grid.SetColumn(side, 1);
        row.Children.Add(side);
        return row;
    }

    private static WpfControls.Grid Row(string title, string detail, Wpf.FrameworkElement? side = null) => Row(title, detail.Length > 0 ? Words(detail) : null, side);

    /// <summary>Things beside each other.</summary>
    private static WpfControls.StackPanel Side(params Wpf.UIElement[] parts)
    {
        var row = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal };
        foreach (var part in parts)
        {
            if (row.Children.Count > 0 && part is Wpf.FrameworkElement { Margin: { Left: 0, Right: 0 } } next) next.Margin = new Wpf.Thickness(6, 0, 0, 0);
            row.Children.Add(part);
        }
        return row;
    }

    private WpfControls.CheckBox Switch(string name, bool isOn, Action<bool> turn)
    {
        var toggle = WpfHelpers.MakeDarkToggle(isOn, on => { if (!_isSyncing) turn(on); });
        WpfAutomation.AutomationProperties.SetName(toggle, name);
        return toggle;
    }

    private WpfControls.Grid SwitchRow(string title, string detail, Func<bool> now, Action<bool> turn) => Row(title, detail, Switch(title, now, turn));

    /// <summary>It stands beside Benson's name, where it is always in reach, and with the rest about listening on Voice.</summary>
    private WpfControls.CheckBox ListeningSwitch() => Switch("Listen for the wake word", () => _appState.IsWakeListeningEnabled, Listen);

    private void Listen(bool on)
    {
        _appState.IsListeningPausedForLock = false;
        _appState.ListeningEnabled = on;
        _onToggleWakeListening(on);
    }

    private static WpfControls.Button Small(string text, Action act, bool isDestructive = false) =>
        WpfHelpers.MakeModernButton(text, act, cornerRadius: 6, padding: new Wpf.Thickness(10, 4, 10, 4), fontSize: 12, fontWeight: Wpf.FontWeights.Medium, isDestructive: isDestructive);

    private WpfControls.ComboBox Combo<T>(string name, IEnumerable<(T Value, string Label)> choices, T now, Action<T> pick, double width = ControlWidth) where T : notnull
    {
        var combo = WpfHelpers.MakeDarkComboBox(TitleSize);
        combo.Width = width;
        WpfAutomation.AutomationProperties.SetName(combo, name);
        foreach (var (value, label) in choices) combo.Items.Add(new WpfControls.ComboBoxItem { Content = label, Tag = value });
        SelectComboByTag(combo, now);
        combo.SelectionChanged += (_, _) => { if (!_isSyncing && combo.SelectedItem is WpfControls.ComboBoxItem { Tag: T picked }) pick(picked); };
        return combo;
    }

    /// <summary>A few choices beside each other, one of them lit (see <see cref="ApplySegmentStyle"/>).</summary>
    private static WpfControls.Border Segments<T>(IEnumerable<(T Value, string Label)> choices, Action<T> pick, Dictionary<T, WpfControls.Button> buttons) where T : notnull
    {
        var holder = MakeSegmentedContainer();
        var grid = (WpfControls.Grid)holder.Child;
        foreach (var (value, label) in choices)
        {
            var button = buttons[value] = MakeSegmentButton(label, () => pick(value));
            WpfControls.Grid.SetColumn(button, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            grid.Children.Add(button);
        }
        return holder;
    }

    /// <summary>What was typed counts on Enter, and when the cursor leaves.</summary>
    private static void OnCommit(WpfControls.TextBox box, Action keep)
    {
        box.LostKeyboardFocus += (_, _) => keep();
        box.KeyDown += (_, e) =>
        {
            if (e.Key != WpfInput.Key.Enter) return;
            keep();
            e.Handled = true;
        };
    }

    private void CopyText(string text)
    {
        try { Wpf.Clipboard.SetText(text); }
        catch { _tools.SetClipboard(text); }
    }

    private sealed record ShortcutControls(WpfControls.Button Keys, WpfControls.Button Remove, WpfControls.Button Usual, WpfControls.TextBlock Note);

    /// <summary>A shortcut the user can set: click the button, press the keys. The cross removes it, the arrow brings back the usual one.</summary>
    private SpacedRows ShortcutRow(ShortcutUse use, string title, string detail)
    {
        var keys = Small(string.Empty, () => _recorder.Toggle(use));
        keys.MinWidth = 120;
        var remove = Small("\u00D7", () => _recorder.Set(use, null));
        remove.ToolTip = "No key for this";
        var usual = Small("\u21BA", () =>
        {
            if (KeyCombo.Standard(use) is { } standard) _recorder.Choose(use, standard);
        });
        usual.ToolTip = $"Back to {KeyCombo.Standard(use)?.Name}";
        WpfAutomation.AutomationProperties.SetName(remove, $"{title}: remove the shortcut");
        WpfAutomation.AutomationProperties.SetName(usual, $"{title}: back to the usual shortcut");
        var note = Words(string.Empty);
        _shortcutRows[use] = new ShortcutControls(keys, remove, usual, note);
        return Rows(Row(title, detail, Side(usual, remove, keys)), note);
    }

    private void SyncShortcuts()
    {
        foreach (var (use, row) in _shortcutRows)
        {
            var combo = _appState.KeysFor(use);
            row.Keys.Content = _recorder.ButtonText(use);
            row.Keys.Foreground = _recorder.Recording == use || combo is null ? WpfHelpers.TextSecondaryBrush : WpfHelpers.TextPrimaryBrush;
            WpfAutomation.AutomationProperties.SetName(row.Keys, $"{KeyCombo.Label(use)}: {combo?.Name ?? "none"}. Click, then press the new keys");
            row.Remove.Visibility = combo is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
            row.Usual.Visibility = combo == KeyCombo.Standard(use) ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
            var (text, isProblem) = _recorder.NoteFor(use);
            row.Note.Text = text ?? string.Empty;
            row.Note.Foreground = isProblem ? WpfHelpers.AccentAmberBrush : WpfHelpers.TextSecondaryBrush;
            row.Note.Visibility = text is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        }
        foreach (var sync in _shortcutCards) sync();
    }

    private static void SelectComboByTag(WpfControls.ComboBox combo, object value)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is WpfControls.ComboBoxItem item && Equals(item.Tag, value))
            {
                if (combo.SelectedIndex != i) combo.SelectedIndex = i;
                return;
            }
        }
    }

    private static WpfControls.Expander MakeDarkExpander(string headerText, Wpf.UIElement content)
    {
        var chevron = new WpfControls.TextBlock
        {
            Text = "\u25B8",
            FontSize = 11,
            Foreground = WpfHelpers.TextSecondaryBrush,
            Margin = new Wpf.Thickness(0, 0, 6, 0),
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var title = new SettingWords
        {
            Text = headerText,
            FontSize = 13,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.TextPrimaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var headerRow = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal };
        headerRow.Children.Add(chevron);
        headerRow.Children.Add(title);

        var toggleTemplate = new WpfControls.ControlTemplate(typeof(WpfPrimitives.ToggleButton));
        var cp = new Wpf.FrameworkElementFactory(typeof(WpfControls.ContentPresenter));
        cp.SetValue(Wpf.FrameworkElement.HorizontalAlignmentProperty, Wpf.HorizontalAlignment.Left);
        cp.SetValue(Wpf.FrameworkElement.VerticalAlignmentProperty, Wpf.VerticalAlignment.Center);
        var headerWrap = new Wpf.FrameworkElementFactory(typeof(WpfControls.Border));
        headerWrap.SetValue(WpfControls.Border.BackgroundProperty, WpfHelpers.TransparentBrush);
        headerWrap.SetValue(WpfControls.Border.PaddingProperty, new Wpf.Thickness(0, 2, 0, 2));
        headerWrap.AppendChild(cp);
        toggleTemplate.VisualTree = headerWrap;

        var expTemplate = new WpfControls.ControlTemplate(typeof(WpfControls.Expander));
        var stack = new Wpf.FrameworkElementFactory(typeof(WpfControls.StackPanel));
        var headerToggle = new Wpf.FrameworkElementFactory(typeof(WpfPrimitives.ToggleButton));
        headerToggle.SetValue(WpfControls.Control.TemplateProperty, toggleTemplate);
        headerToggle.SetValue(Wpf.FrameworkElement.CursorProperty, WpfInput.Cursors.Hand);
        headerToggle.SetValue(Wpf.UIElement.FocusableProperty, false);
        headerToggle.SetValue(WpfControls.ContentControl.ContentProperty, new Wpf.TemplateBindingExtension(WpfControls.HeaderedContentControl.HeaderProperty));
        headerToggle.SetBinding(WpfPrimitives.ToggleButton.IsCheckedProperty, new WpfData.Binding("IsExpanded")
        {
            Mode = WpfData.BindingMode.TwoWay,
            RelativeSource = WpfData.RelativeSource.TemplatedParent
        });
        var bodySite = new Wpf.FrameworkElementFactory(typeof(WpfControls.ContentPresenter)) { Name = "ExpandSite" };
        bodySite.SetValue(Wpf.UIElement.VisibilityProperty, Wpf.Visibility.Collapsed);
        stack.AppendChild(headerToggle);
        stack.AppendChild(bodySite);
        expTemplate.VisualTree = stack;

        var expandedTrigger = new Wpf.Trigger { Property = WpfControls.Expander.IsExpandedProperty, Value = true };
        expandedTrigger.Setters.Add(new Wpf.Setter(Wpf.UIElement.VisibilityProperty, Wpf.Visibility.Visible, "ExpandSite"));
        expTemplate.Triggers.Add(expandedTrigger);

        var exp = new WpfControls.Expander
        {
            Header = headerRow,
            Content = content,
            Template = expTemplate,
            // WPF gives an Expander its own black text, and the rows inside inherit it.
            Foreground = WpfHelpers.TextPrimaryBrush,
            IsExpanded = false
        };
        exp.Expanded += (_, _) => chevron.Text = exp.IsExpanded ? "\u25BE" : "\u25B8";
        exp.Collapsed += (_, _) => chevron.Text = exp.IsExpanded ? "\u25BE" : "\u25B8";
        return exp;
    }

    private void BuildUpdateBanner()
    {
        var grid = new WpfControls.Grid();
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        var icon = new WpfControls.TextBlock
        {
            Text = "\u2B07",
            FontSize = 11.5,
            FontWeight = Wpf.FontWeights.Bold,
            Foreground = WpfHelpers.AccentBlueBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 7, 0)
        };
        var title = new SettingWords { FontSize = 12.5, FontWeight = Wpf.FontWeights.Medium, Foreground = WpfHelpers.TextPrimaryBrush };
        var detail = new SettingWords { FontSize = 11, Foreground = WpfHelpers.TextSecondaryBrush, TextWrapping = Wpf.TextWrapping.Wrap };
        var label = new WpfControls.StackPanel { VerticalAlignment = Wpf.VerticalAlignment.Center, Children = { title, detail } };
        var btn = WpfHelpers.MakeModernButton(
            UpdateText.UpdateNow,
            () => { if (_appState.AvailableUpdateTag is { } tag) _ = News?.UpdateAsync(tag); },
            cornerRadius: 6,
            padding: new Wpf.Thickness(10, 4, 10, 4),
            fontSize: 12,
            isPrimary: true);
        btn.VerticalAlignment = Wpf.VerticalAlignment.Center;
        btn.Margin = new Wpf.Thickness(8, 0, 0, 0);

        WpfControls.Grid.SetColumn(icon, 0);
        WpfControls.Grid.SetColumn(label, 1);
        WpfControls.Grid.SetColumn(btn, 2);
        grid.Children.Add(icon);
        grid.Children.Add(label);
        grid.Children.Add(btn);

        var border = WpfHelpers.MakeRoundedBorder(
            child: grid,
            cornerRadius: 10,
            background: WpfHelpers.HexBrush("#1E3A9BFF"),
            borderBrush: WpfHelpers.HexBrush("#403A9BFF"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(12, 8, 10, 8));
        (_updateBanner, _updateBannerText, _updateBannerDetail, _updateBannerButton) = (border, title, detail, btn);
    }

    private void FlashLater(int ms, Action action)
    {
        var timer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(ms)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_disposed) action();
        };
        timer.Start();
    }

    private void RunOnUi(Action action)
    {
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelKeyValidation();
        _signIn.Cancel();
        _pro.Cancel();
        _chatGPTPanel.Cancel();
        _recorder.Stop();
        try { _openRouterPicker.Dispose(); } catch { }
        _appState.PropertyChanged -= OnAppStatePropertyChanged;
        _appState.DrawingsChanged -= OnDrawingsChanged;
        _appState.LogChanged -= OnLogChanged;
        _appState.PopoverMetrics.PropertyChanged -= OnPopoverMetricsChanged;
        _appState.PopoverMetrics.SetPopoverVisible(false, null);

        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            void Cleanup()
            {
                try { ClearAllPasswordBoxes(); } catch { }
                try { Close(); } catch { }
            }
            if (Dispatcher.CheckAccess()) Cleanup();
            else Dispatcher.BeginInvoke(Cleanup);
        }
    }
}
