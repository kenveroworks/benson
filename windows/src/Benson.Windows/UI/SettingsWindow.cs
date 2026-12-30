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
/// Sleek dark 444×600 borderless rounded Settings popover window docked above the Windows taskbar.
/// Mirrors SettingsView.swift cards and reports visibility/frame into AppState.PopoverMetrics.
/// Only the choices people need are settings; speech recognition, Privacy Shield and the rest just work
/// (see AppState's automatic behaviour). Rarely needed switches sit under "Show advanced".
/// </summary>
public sealed partial class SettingsWindow : Wpf.Window, IDisposable
{
    private const double PopoverWidth = 444.0;
    private const double PopoverHeight = 600.0;

    private readonly AppState _appState;
    private readonly ISecretStore _secrets;
    private readonly JarvisMemoryStore _memory;
    private readonly VoiceShortcutStore _voiceShortcuts;
    private readonly ISystemToolsEngine _tools;
    private readonly ITtsPlayer _tts;
    private readonly IScreenVisionEngine _vision;
    private readonly Func<bool> _isEarlybirdAvailable;
    private readonly Action _onOpenCommandBar;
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

    // Header
    private readonly WpfShapes.Ellipse _statusDot;
    private readonly WpfControls.Border _usageCapsule;
    private readonly WpfControls.TextBlock _usageCapsuleText;
    private readonly WpfControls.TextBlock _subtitleText;
    private readonly WpfControls.CheckBox _wakeToggle;
    private readonly WpfControls.Button _cmdBarButton;
    private readonly WpfControls.Border _updateBanner;
    private readonly WpfControls.TextBlock _updateBannerText;
    private readonly WpfControls.TextBlock _updateBannerDetail;
    private readonly WpfControls.Button _updateBannerButton;

    // Session bar
    private readonly WpfControls.TextBlock _sessionIcon;
    private readonly WpfControls.TextBlock _sessionLabel;
    private readonly WpfControls.Button _clearDrawingsBtn;
    private readonly WpfControls.Button _newSessionBtn;

    // API Keys card
    private readonly Dictionary<LLMProviderChoice, WpfControls.Button> _providerButtons = [];
    private readonly WpfControls.Border _modelBadge;
    private readonly WpfControls.TextBlock _modelBadgeText;
    private readonly KeyRowControls _anthropicKeyRow;
    private readonly KeyRowControls _openAIKeyRow;
    private readonly WpfControls.StackPanel _openRouterPanel;
    private readonly KeyRowControls _openRouterKeyRow;
    private readonly OpenRouterModelPickerControl _openRouterPicker;
    private readonly OpenRouterSignIn _signIn;
    private readonly ChatGPTPanel _chatGPTPanel;
    private WpfControls.StackPanel? _signInPanel;
    private WpfControls.Button? _signInBtn;
    private WpfControls.Button? _signInCancelBtn;
    private WpfControls.TextBlock? _signInNote;
    private readonly WpfControls.StackPanel _deepSeekPanel;
    private readonly KeyRowControls _deepSeekKeyRow;
    private readonly Dictionary<string, WpfControls.Button> _deepSeekModelButtons = [];
    private readonly WpfControls.StackPanel _customKeyCardPanel;
    private readonly KeyRowControls _customKeyCardRow;
    private readonly WpfControls.Border _providerReadinessBanner;
    private readonly WpfControls.TextBlock _providerReadinessText;
    private readonly WpfControls.TextBlock _providerCompatNote;
    private readonly WpfControls.TextBlock _keyStatusNote;
    private readonly Dictionary<ReasoningEffortLevel, WpfControls.Button> _effortButtons = [];
    private readonly WpfControls.TextBlock _effortNoteText;

    // Listening card
    private readonly WpfControls.TextBox _wakeWordBox;
    private readonly WpfControls.ProgressBar _micBar;
    private readonly WpfControls.TextBlock _micIcon;
    private readonly WpfControls.TextBlock _lastHeardText;
    private readonly WpfControls.ComboBox _micDeviceCombo;
    private readonly WpfControls.Border _micFailureBanner;
    private readonly WpfControls.TextBlock _micFailureText;
    private readonly WpfControls.TextBlock _speechStatusText;
    private readonly WpfControls.Button _addVoicePackBtn;
    private readonly WpfControls.Button _removeParakeetBtn;
    private readonly WpfControls.TextBlock _parakeetNoteText;
    private WpfControls.ComboBox? _voiceCombo;
    private WpfControls.ComboBox? _voiceSpeedCombo;
    private WpfControls.Grid? _voiceSpeedRow;
    private readonly WpfControls.Button _voicePreviewBtn;
    private readonly WpfControls.TextBlock _voiceNoteText;

    // Privacy & Safety card
    private readonly WpfControls.TextBlock _privacySubtitleText;
    private readonly WpfControls.WrapPanel _blockedAppsWrap;
    private readonly WpfControls.TextBox _addBlockedAppBox;
    private readonly Action<ScheduledItem>? _onRunScheduled;
    private readonly WpfControls.TextBlock _blockedAppsNote;
    private readonly WpfControls.CheckBox _confirmRiskyToggle;
    private string _lastBlockedAppsCsv = "\0";

    // Permissions card
    private readonly PermPillControls _permMic;
    private readonly PermPillControls _permSpeech;
    private readonly PermPillControls _permAx;
    private readonly PermPillControls _permScreen;
    private readonly WpfControls.TextBlock _hotkeyHintText;

    // More settings expander
    private readonly WpfControls.CheckBox _chimesToggle;
    private readonly WpfControls.ComboBox _pttTriggerCombo;
    private readonly WpfControls.Grid _pttModeRow;
    private readonly WpfControls.ComboBox _pttModeCombo;
    private readonly WpfControls.CheckBox _stealthToggle;
    private readonly WpfControls.CheckBox _launchAtLoginToggle;
    private readonly WpfControls.TextBlock _launchAtLoginSubtitle;
    private readonly WpfControls.CheckBox _updatesToggle;
    private readonly WpfControls.TextBlock _updatesSubtitle;
    private readonly WpfControls.ProgressBar _updateProgress = new()
    {
        IsIndeterminate = true, Height = 3, BorderThickness = new Wpf.Thickness(0), Margin = new Wpf.Thickness(0, 0, 0, 8), Visibility = Wpf.Visibility.Collapsed
    };
    private WpfControls.Button? _restartToUpdate;

    /// <summary>Installs the update that is ready. Set by the app once its updater exists.</summary>
    public Action? OnRestartToUpdate { get; set; }
    /// <summary>"Update now", and the card with what is new. Set by the app too.</summary>
    public UpdateNews? News { get; set; }

    /// <summary>The window is in front, or a text box in it has the cursor. An update must not close it then.</summary>
    public bool IsInUse => IsVisible && (IsActive || WpfInput.FocusManager.GetFocusedElement(this) is WpfControls.TextBox or WpfControls.PasswordBox);
    private readonly WpfControls.CheckBox _alwaysShowCommandBarToggle;
    private WpfControls.CheckBox? _mascotToggle;
    private WpfControls.CheckBox? _remembersConversationToggle;
    private WpfControls.CheckBox? _learnsToggle;
    private WpfControls.ComboBox? _dailyLimitCombo;
    private Wpf.FrameworkElement? _spentRow, _providerRow;
    private WpfControls.TextBlock? _spentText, _providerText;
    private WpfControls.ComboBox? _keepListeningCombo;
    private readonly List<(WpfControls.ComboBox Combo, Func<object> Now)> _imageCombos = [];
    private WpfControls.ComboBox? _personaCombo;
    private WpfControls.TextBox? _callMeBox;
    private readonly WpfControls.CheckBox _memoryToggle;
    private readonly WpfControls.TextBlock _memorySubtitleText;
    private readonly WpfControls.Button _copyDiagnosticsBtn;
    private readonly WpfControls.TextBlock _footerInfoText;
    private readonly WpfControls.Button _clearLogBtn;
    private readonly WpfControls.Border _logBoxBorder;
    private readonly WpfControls.TextBlock _logBoxText;

    // "Show advanced" (not saved: it only reveals the switches below)
    private readonly WpfControls.CheckBox _backgroundModeToggle;
    private readonly ShortcutRecorder _recorder;
    private readonly Dictionary<ShortcutUse, ShortcutControls> _shortcutRows = new();
    private readonly WpfControls.CheckBox _systemAudioEarToggle;
    private readonly WpfControls.CheckBox _shellScriptsToggle;
    private readonly WpfControls.CheckBox _browserCdpToggle;
    private readonly Wpf.UIElement _cdpPortContainer;
    private readonly WpfControls.TextBox _cdpPortBox;
    private readonly Wpf.UIElement _openAITerraVisionRow;
    private readonly WpfControls.CheckBox _openAITerraVisionToggle;
    private readonly Wpf.UIElement _anthropicWebSearchRow;
    private readonly WpfControls.CheckBox _anthropicWebSearchToggle;
    private readonly WpfControls.CheckBox _useCustomEndpointToggle;
    private readonly WpfControls.StackPanel _customEndpointPanel;
    private readonly List<(EndpointModels.Preset Preset, WpfControls.Button Button)> _presetButtons = [];
    private readonly Dictionary<ModelCoordinateSpace, WpfControls.Button> _customCoordButtons = [];
    private readonly WpfControls.TextBlock _customCoordNoteText;
    private readonly WpfControls.Button _detectModelsBtn;
    private readonly WpfControls.WrapPanel _foundModelsWrap;
    private readonly WpfControls.TextBlock _endpointStatusText;
    private readonly WpfControls.TextBox _customBaseUrlBox;
    private readonly WpfControls.TextBox _customModelIdBox;
    private readonly Dictionary<HelperModelChoice, WpfControls.Button> _helperButtons = [];
    private readonly Dictionary<HelperModelChoice, KeyRowControls> _helperKeyRows = [];
    private readonly WpfControls.TextBlock _helperDetailText;
    private readonly WpfControls.TextBlock _helperNoteText;
    private readonly WpfControls.Button _copyMcpBtn;

    private readonly string _versionString;
    private readonly string _defaultBrowser;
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
        Action onOpenCommandBar,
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
        SkillEditing? skills = null)
    {
        _appState = appState;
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
        _onOpenCommandBar = onOpenCommandBar;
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
        // This window hides when the browser comes in front, so it comes back when the user is signed in.
        _chatGPTPanel = new ChatGPTPanel(_appState, () => CancelKeyValidation(clearStatus: true), ShowWindow);

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        _versionString = ver is not null ? $"v{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "v0.5.8";
        _defaultBrowser = SafeDefaultBrowser();

        Title = $"{AssistantName.Current} Settings";
        Width = PopoverWidth;
        Height = PopoverHeight;
        AllowsTransparency = true;
        WindowStyle = Wpf.WindowStyle.None;
        Background = WpfHelpers.TransparentBrush;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = Wpf.ResizeMode.NoResize;
        FontFamily = WpfHelpers.UiFont;
        Foreground = WpfHelpers.TextPrimaryBrush;

        WpfHelpers.ApplyOverlayWindowStyles(this, clickThrough: false, noActivate: false);
        WpfHelpers.SetStealthExcludeFromCapture(this, true);

        var contentStack = new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Vertical,
            Margin = new Wpf.Thickness(15, 14, 15, 16)
        };

        // 1. Header
        var header = BuildHeader(out _statusDot, out _usageCapsule, out _usageCapsuleText, out _subtitleText, out _cmdBarButton, out _wakeToggle);
        header.Margin = new Wpf.Thickness(0, 0, 0, 10);
        contentStack.Children.Add(header);

        (var updateBanner, var updateBannerText, _updateBannerDetail, _updateBannerButton) = BuildUpdateBanner();
        _updateBanner = updateBanner;
        _updateBannerText = updateBannerText;
        _updateBanner.Margin = new Wpf.Thickness(0, 0, 0, 10);
        _updateBanner.Visibility = Wpf.Visibility.Collapsed;
        contentStack.Children.Add(_updateBanner);

        // 2. Session bar
        var sessionBar = BuildSessionBar(out _sessionIcon, out _sessionLabel, out _clearDrawingsBtn, out _newSessionBtn);
        sessionBar.Margin = new Wpf.Thickness(0, 0, 0, 10);
        contentStack.Children.Add(sessionBar);

        // 3. API Keys card
        var apiCard = BuildApiCard(
            out _modelBadge, out _modelBadgeText,
            out _anthropicKeyRow, out _openAIKeyRow,
            out _openRouterPanel, out _openRouterKeyRow, out _openRouterPicker,
            out _deepSeekPanel, out _deepSeekKeyRow,
            out _customKeyCardPanel, out _customKeyCardRow,
            out _providerReadinessBanner, out _providerReadinessText,
            out _providerCompatNote, out _keyStatusNote, out _helperDetailText, out _helperNoteText, out _effortNoteText);
        apiCard.Margin = new Wpf.Thickness(0, 0, 0, 10);
        contentStack.Children.Add(apiCard);

        contentStack.Children.Add(BuildImagesCard());

        // 4. Listening card (speech recognition picks itself)
        var listeningCard = BuildListeningCard(
            out _wakeWordBox, out _micIcon, out _micBar, out _lastHeardText,
            out _micDeviceCombo, out _micFailureBanner, out _micFailureText,
            out _speechStatusText, out _addVoicePackBtn, out _removeParakeetBtn, out _parakeetNoteText,
            out _voicePreviewBtn, out _voiceNoteText);
        listeningCard.Margin = new Wpf.Thickness(0, 0, 0, 10);
        contentStack.Children.Add(listeningCard);

        // Skills card
        if (skills is not null)
        {
            var skillsCard = WpfHelpers.MakeSectionCard(SkillSettingsText.PageTitle, new SkillsCard(_appState, skills));
            skillsCard.Margin = new Wpf.Thickness(0, 0, 0, 10);
            contentStack.Children.Add(skillsCard);
        }

        contentStack.Children.Add(BuildMiniAppsCard());

        // Schedule card
        var scheduleCard = WpfHelpers.MakeSectionCard(ScheduleText.Title, new ScheduleCard(LocalScheduler.Shared, item => _onRunScheduled?.Invoke(item), skills?.Store));
        scheduleCard.Margin = new Wpf.Thickness(0, 0, 0, 10);
        contentStack.Children.Add(scheduleCard);

        // 5. Privacy & Safety card (Privacy Shield is always on)
        var privacyCard = BuildPrivacyCard(
            out _privacySubtitleText, out _blockedAppsWrap, out _addBlockedAppBox, out _blockedAppsNote, out _confirmRiskyToggle);
        privacyCard.Margin = new Wpf.Thickness(0, 0, 0, 10);
        contentStack.Children.Add(privacyCard);

        // 6. Permissions card
        var permCard = BuildPermissionsCard(out _permMic, out _permSpeech, out _permAx, out _permScreen, out _hotkeyHintText);
        permCard.Margin = new Wpf.Thickness(0, 0, 0, 10);
        contentStack.Children.Add(permCard);

        // 7. Collapsible More Settings & Activity Log, with "Show advanced" inside
        var more = BuildMoreExpander(
            out _chimesToggle, out _pttTriggerCombo, out _pttModeRow, out _pttModeCombo,
            out _stealthToggle,
            out _launchAtLoginToggle, out _launchAtLoginSubtitle,
            out _updatesToggle, out _updatesSubtitle,
            out _alwaysShowCommandBarToggle,
            out _memoryToggle, out _memorySubtitleText, out _copyDiagnosticsBtn,
            out _backgroundModeToggle,
            out _systemAudioEarToggle, out _shellScriptsToggle,
            out _browserCdpToggle, out _cdpPortContainer, out _cdpPortBox,
            out _openAITerraVisionRow, out _openAITerraVisionToggle, out _anthropicWebSearchRow, out _anthropicWebSearchToggle,
            out _useCustomEndpointToggle, out _customEndpointPanel,
            out _detectModelsBtn, out _foundModelsWrap, out _endpointStatusText,
            out _customBaseUrlBox, out _customModelIdBox, out _customCoordNoteText,
            out _copyMcpBtn,
            out _footerInfoText, out _clearLogBtn, out _logBoxBorder, out _logBoxText);
        contentStack.Children.Add(more);

        var scroll = new WpfControls.ScrollViewer
        {
            Content = contentStack,
            VerticalScrollBarVisibility = WpfControls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = WpfControls.ScrollBarVisibility.Disabled,
            PanningMode = WpfControls.PanningMode.VerticalOnly,
            CanContentScroll = false
        };

        var outer = new WpfControls.Border
        {
            Background = WpfHelpers.HexBrush("#F714161B"),
            BorderBrush = WpfHelpers.HexBrush("#2AFFFFFF"),
            BorderThickness = new Wpf.Thickness(1),
            CornerRadius = new Wpf.CornerRadius(14),
            SnapsToDevicePixels = true,
            Child = scroll
        };

        // Keep window draggable from the header area without blocking buttons/toggles
        header.Background = WpfHelpers.TransparentBrush;
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == WpfInput.MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        };

        Content = outer;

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
            SyncMicFailureBanner();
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
            if (_appState.ProviderChoice == LLMProviderChoice.OpenRouter)
                _openRouterPicker.EnsureLoaded();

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
        _customKeyCardRow.Box.Clear();
        foreach (var row in _helperKeyRows.Values) row.Box.Clear();
    }

    private void DockNearBottomRight()
    {
        var primary = WpfHelpers.GetPrimaryScreenInfo();
        var wa = primary.DipWorkArea;
        Left = Math.Max(wa.Left + 8, wa.Right - PopoverWidth - 12);
        Top = Math.Max(wa.Top + 8, wa.Bottom - PopoverHeight - 12);
    }

    private bool IsPositionOnAnyScreen()
    {
        var pt = new PointD(Left + PopoverWidth * 0.5, Top + 40);
        return WpfHelpers.GetAllScreensDipBounds().Any(b => b.Contains(pt));
    }

    private RectD CurrentDipFrame() => WpfHelpers.GetWindowPhysicalBounds(this);

    private string SafeDefaultBrowser()
    {
        try
        {
            var b = _tools.DefaultBrowserName();
            return string.IsNullOrWhiteSpace(b) ? "Default" : b;
        }
        catch { return "Default"; }
    }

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
        _isSyncing = true;
        try
        {
            // Header
            var dotColor = ResolveStatusColor();
            _statusDot.Fill = WpfHelpers.BrushOf(dotColor);
            _statusDot.Effect = WpfHelpers.MakeShadow(blurRadius: 8, shadowDepth: 0, opacity: 0.7, color: dotColor);

            var monthly = _appState.MonthlyUsageStats;
            bool hasMonthly = monthly.TotalInputTokens > 0 || monthly.TotalCachedReadTokens > 0 || monthly.TotalEstimatedUsd > 0;
            _usageCapsule.Visibility = hasMonthly ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            if (hasMonthly)
            {
                _usageCapsuleText.Text = $"{monthly.FormattedCost} / 30d \u00B7 {monthly.CacheHitPercent}% cached";
                _usageCapsule.ToolTip = $"Last 30 days: {monthly.FormattedCost} \u00B7 Session: {_appState.UsageStats.FormattedCost} \u00B7 {monthly.CacheHitPercent}% cached";
            }
            ShowSpending();

            _cmdBarButton.ToolTip = _appState.TalkKeys is { } barKeys ? $"Open Command Bar ({barKeys.Name} twice)" : "Open Command Bar";
            _wakeToggle.IsChecked = _appState.IsWakeListeningEnabled;
            SyncSubtitle();

            bool hasUpdate = !string.IsNullOrEmpty(_appState.AvailableUpdateTag);
            _updateBanner.Visibility = hasUpdate ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            if (hasUpdate)
            {
                _updateBannerText.Text = UpdateText.Available(_appState.AvailableUpdateTag);
                _updateBannerDetail.Text = UpdateText.AvailableDetail(_appState.CanUpdateNow);
                _updateBannerButton.Content = _appState.CanUpdateNow ? UpdateText.UpdateNow : $"{UpdateText.Download} \u2197";
            }

            // Session bar
            int turns = Math.Max(1, _appState.SessionTurnCount / 2);
            bool hasHistory = _appState.SessionTurnCount > 0;
            _sessionIcon.Text = hasHistory ? "\uD83D\uDCAC" : "\u25CF";
            _sessionIcon.FontSize = hasHistory ? 12 : 9;
            _sessionIcon.Foreground = hasHistory ? WpfHelpers.AccentBlueBrush : WpfHelpers.TextSecondaryBrush;
            _sessionLabel.Text = hasHistory ? $"Session active \u00B7 {turns} {(turns == 1 ? "turn" : "turns")}" : "Fresh session ready";
            _sessionLabel.Foreground = hasHistory ? WpfHelpers.TextPrimaryBrush : WpfHelpers.TextSecondaryBrush;
            _clearDrawingsBtn.Visibility = _appState.Drawings.Count > 0 ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _newSessionBtn.Background = hasHistory ? WpfHelpers.AccentBlueBrush : WpfHelpers.HexBrush("#1CFFFFFF");

            // Provider selector (4 main options: Anthropic | OpenAI | OpenRouter | DeepSeek; Custom lives in Advanced)
            var provider = _appState.ProviderChoice == LLMProviderChoice.Auto ? LLMProviderChoice.Anthropic : _appState.ProviderChoice;
            foreach (var (choice, btn) in _providerButtons)
                ApplySegmentStyle(btn, choice == provider.Listed());

            _chatGPTPanel.Sync();
            ((Wpf.UIElement)_modelBadge.Parent).Visibility = provider == LLMProviderChoice.ChatGPT ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
            _anthropicKeyRow.Row.Visibility = provider == LLMProviderChoice.Anthropic ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _openAIKeyRow.Row.Visibility = provider == LLMProviderChoice.OpenAI ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _openRouterPanel.Visibility = provider == LLMProviderChoice.OpenRouter ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _deepSeekPanel.Visibility = provider == LLMProviderChoice.DeepSeek ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _customKeyCardPanel.Visibility = provider == LLMProviderChoice.Custom ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;

            foreach (var (modelId, modelBtn) in _deepSeekModelButtons)
                ApplySegmentStyle(modelBtn, string.Equals(modelId, _appState.DeepSeekModelId, StringComparison.OrdinalIgnoreCase));

            if (provider == LLMProviderChoice.OpenRouter)
            {
                _openRouterPicker.SelectedModelId = _appState.OpenRouterModelId;
                _openRouterPicker.EnsureLoaded();
            }

            if (provider == LLMProviderChoice.Anthropic)
            {
                _modelBadgeText.Text = "Claude Haiku 5.5";
                _modelBadge.Background = WpfHelpers.HexBrush("#243A9BFF");
                _providerCompatNote.Visibility = Wpf.Visibility.Collapsed;
            }
            else if (provider.Listed() == LLMProviderChoice.OpenAI)
            {
                _modelBadgeText.Text = "GPT-6 Luna";
                _modelBadge.Background = WpfHelpers.HexBrush("#18FFFFFF");
                _providerCompatNote.Visibility = Wpf.Visibility.Collapsed;
            }
            else if (provider == LLMProviderChoice.OpenRouter)
            {
                string orModel = _appState.OpenRouterModelId;
                _modelBadgeText.Text = orModel;
                _modelBadge.Background = OpenRouterCatalog.UsesAnthropicMessagesApi(orModel)
                    ? WpfHelpers.HexBrush("#243A9BFF")
                    : WpfHelpers.HexBrush("#18FFFFFF");
                if (OpenRouterCatalog.UsesAnthropicMessagesApi(orModel))
                {
                    _providerCompatNote.Foreground = WpfHelpers.TextMutedBrush;
                    _providerCompatNote.Text = "Uses OpenRouter Anthropic Messages API for prompt caching & adaptive thinking.";
                    _providerCompatNote.Visibility = Wpf.Visibility.Visible;
                }
                else
                {
                    _providerCompatNote.Foreground = WpfHelpers.TextMutedBrush;
                    _providerCompatNote.Text = "Any vision + tool-calling model on OpenRouter works.";
                    _providerCompatNote.Visibility = Wpf.Visibility.Visible;
                }
            }
            else if (provider == LLMProviderChoice.DeepSeek)
            {
                string dsModel = _appState.DeepSeekModelId;
                _modelBadgeText.Text = DeepSeekCatalog.DisplayName(dsModel);
                _modelBadge.Background = WpfHelpers.HexBrush("#18FFFFFF");
                _providerCompatNote.Foreground = WpfHelpers.TextMutedBrush;
                _providerCompatNote.Text = DeepSeekCatalog.NoteFor(dsModel);
                _providerCompatNote.Visibility = Wpf.Visibility.Visible;
            }
            else
            {
                _providerCompatNote.Foreground = WpfHelpers.AccentAmberBrush;
                var customUrl = _appState.CustomBaseUrl ?? string.Empty;
                var customModel = _appState.CustomModelId ?? string.Empty;
                _modelBadgeText.Text = string.IsNullOrWhiteSpace(customModel) ? customUrl : customModel;
                _modelBadge.Background = WpfHelpers.HexBrush("#18FFFFFF");
                bool isGemini = customUrl.Contains("googleapis.com", StringComparison.OrdinalIgnoreCase)
                    || customUrl.Contains("gemini", StringComparison.OrdinalIgnoreCase)
                    || customModel.Contains("gemini", StringComparison.OrdinalIgnoreCase);
                if (isGemini)
                {
                    _providerCompatNote.Text = "Experimental \u00B7 Uses 0-1000 coordinates automatically on Auto.";
                    _providerCompatNote.Visibility = Wpf.Visibility.Visible;
                }
                else if (!customModel.Contains("haiku-5-5", StringComparison.OrdinalIgnoreCase))
                {
                    _providerCompatNote.Text = "Experimental";
                    _providerCompatNote.Visibility = Wpf.Visibility.Visible;
                }
                else
                {
                    _providerCompatNote.Visibility = Wpf.Visibility.Collapsed;
                }
            }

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
                _appState.DeepSeekModelId);
            if (!providerDiag.IsReady && !string.IsNullOrWhiteSpace(providerDiag.ProblemMessage))
            {
                _providerReadinessText.Text = providerDiag.ProblemMessage;
                _providerReadinessBanner.Visibility = Wpf.Visibility.Visible;
            }
            else
            {
                _providerReadinessBanner.Visibility = Wpf.Visibility.Collapsed;
            }

            UpdateKeyRow(_anthropicKeyRow, _appState.HasAnthropicKey, "sk-ant-...");
            UpdateKeyRow(_openAIKeyRow, _appState.HasOpenAIKey, "sk-...");
            UpdateKeyRow(_openRouterKeyRow, _appState.HasOpenRouterKey, "sk-or-v1-...");
            SyncSignIn();
            UpdateKeyRow(_deepSeekKeyRow, _appState.HasDeepSeekKey, "sk-...");
            UpdateKeyRow(_customKeyCardRow, _appState.HasCustomKey, "Optional for localhost Ollama");
            var helper = _appState.HelperModel;
            foreach (var (choice, row) in _helperKeyRows)
            {
                ApplySegmentStyle(_helperButtons[choice], choice == helper);
                row.Row.Visibility = choice == helper ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
                UpdateKeyRow(row, choice == HelperModelChoice.Jev ? _appState.HasJevKey : _appState.HasGeminiDecisionKey, choice.KeyName());
            }
            _helperDetailText.Text = HelperModels.Detail(provider);
            _helperNoteText.Text = helper.Note();

            // Effort: Fast, Balanced or Thorough.
            var effort = _appState.ReasoningEffort.Folded();
            foreach (var (level, btn) in _effortButtons)
                ApplySegmentStyle(btn, level == effort);
            _effortNoteText.Text = provider == LLMProviderChoice.DeepSeek ? DeepSeekCatalog.EffortNote : effort.ToSimpleEffort().Detail();

            // Listening
            if (!_wakeWordBox.IsKeyboardFocusWithin && _wakeWordBox.Text != _appState.WakeWord)
                _wakeWordBox.Text = _appState.WakeWord;
            SelectComboByTag(_micDeviceCombo, _appState.SelectedAudioInputDeviceId ?? string.Empty);
            SyncMicFailureBanner();
            SyncSpeechStatus();

            var voice = _appState.VoiceReplyChoice;
            if (_voiceCombo is { } voiceCombo) SelectComboByTag(voiceCombo, voice);
            if (_voiceSpeedCombo is { } speedCombo) SelectComboByTag(speedCombo, _appState.ReplyVoiceSpeed);
            if (_voiceSpeedRow is { } speedRow) speedRow.Visibility = voice != DarianVoiceChoice.Off ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _voicePreviewBtn.Visibility = voice != DarianVoiceChoice.Off ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            if (voice is not (DarianVoiceChoice.Off or DarianVoiceChoice.Pico) && !_tts.IsDarianBinaryAvailable(voice))
            {
                _voiceNoteText.Text = $"The {voice.DisplayName()} voice is missing from this copy of Benson, so it speaks with the Windows voice.";
                _voiceNoteText.Visibility = Wpf.Visibility.Visible;
            }
            else
            {
                _voiceNoteText.Visibility = Wpf.Visibility.Collapsed;
            }

            // Privacy & Safety (Privacy Shield is always on)
            var redNote = _appState.LastRedactionCount > 0 ? $" Masked {_appState.LastRedactionCount} item(s) in the last screenshot." : string.Empty;
            _privacySubtitleText.Text = $"{AssistantName.Current} never looks at or acts in these. Bank and password manager sites are always hidden, and keys, cards and passwords are masked.{redNote}";
            if (_lastBlockedAppsCsv != _appState.ExcludedPrivacyApps)
            {
                _lastBlockedAppsCsv = _appState.ExcludedPrivacyApps;
                RebuildBlockedAppsChips();
            }
            _confirmRiskyToggle.IsChecked = _appState.RequireVoiceConfirmation;
            if (_remembersConversationToggle is { } remembers) remembers.IsChecked = _appState.RemembersConversation;

            // Permissions
            var perms = _appState.Permissions;
            UpdatePermPill(_permMic, perms.Microphone, perms.Microphone ? "Microphone access ready" : "Click to open Windows Microphone Privacy");
            UpdatePermPill(_permSpeech, perms.SpeechRecognition, "Windows Speech ready");
            UpdatePermPill(_permAx, perms.Accessibility, "Windows UI Automation ready");
            UpdatePermPill(_permScreen, perms.ScreenRecording, "Windows Screen Capture ready");
            string stopHint = $"{KeyCombo.StopName(_appState.StopKeys)}: stop";
            _hotkeyHintText.Text = _appState.TalkKeys is { } talkKeys ? $"{talkKeys.Name}: talk, twice to type \u00B7 {stopHint}" : stopHint;

            // More settings
            _chimesToggle.IsChecked = _appState.EnableChimes;
            if (_keepListeningCombo is { } keepCombo) SelectComboByTag(keepCombo, _appState.OpenMicMinutes);
            foreach (var (combo, now) in _imageCombos) SelectComboByTag(combo, now());
            if (_personaCombo is { } personaCombo) SelectComboByTag(personaCombo, _appState.Persona);
            if (_callMeBox is { IsKeyboardFocusWithin: false } nameBox) nameBox.Text = _appState.CallMe;
            SelectComboByTag(_pttTriggerCombo, _appState.PushToTalkTrigger);
            _pttModeRow.Visibility = _appState.PushToTalkTrigger != PushToTalkTrigger.Off ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            SelectComboByTag(_pttModeCombo, _appState.PushToTalkMode);
            _stealthToggle.IsChecked = _appState.StealthOnScreenShare;
            _launchAtLoginToggle.IsChecked = LaunchAtLogin.IsEnabled;
            _updatesToggle.IsChecked = _appState.UpdatesAutomatically;
            _updatesSubtitle.Text = _appState.UpdatesAutomatically && _appState.UpdateStatus.State == UpdateState.Idle
                ? UpdateText.SwitchDetail(installsWhenIdle: true)
                : UpdateText.Describe(_appState.UpdateStatus, _appState.UpdatesAutomatically, installsWhenIdle: true);
            _updateProgress.Visibility = _appState.UpdateStatus.State is UpdateState.Downloading or UpdateState.Installing
                ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            if (_restartToUpdate is { } restart)
                restart.Visibility = _appState.UpdateStatus.State == UpdateState.Ready ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            SyncShortcuts();
            _alwaysShowCommandBarToggle.IsChecked = _appState.AlwaysShowCommandBar;
            if (_mascotToggle is { } mascot) mascot.IsChecked = _appState.ShowsMascot;
            if (_dailyLimitCombo is { } dailyCombo)
            {
                double limit = _appState.DailySpendLimitUsd;
                if (!dailyCombo.Items.OfType<WpfControls.ComboBoxItem>().Any(i => i.Tag is double t && t == limit))
                    dailyCombo.Items.Add(new WpfControls.ComboBoxItem { Content = SpendingGuard.FormatUsd(limit), Tag = limit });
                SelectComboByTag(dailyCombo, limit);
            }

            if (_memoryToggle.IsChecked != _appState.UsesMemory)
                _memoryToggle.IsChecked = _appState.UsesMemory;
            _memorySubtitleText.Text = JarvisMemoryStore.Detail(_appState.UsesMemory);
            if (_learnsToggle is { } learns) (learns.IsChecked, learns.IsEnabled) = (_appState.LearnsFacts, _appState.UsesMemory);

            // Show advanced
            _backgroundModeToggle.IsChecked = _appState.BackgroundModeEnabled;
            _systemAudioEarToggle.IsChecked = _appState.EnableSystemAudioEar;
            _shellScriptsToggle.IsChecked = _appState.AllowShellCommands;
            _browserCdpToggle.IsChecked = _appState.EnableBrowserCdp;
            _cdpPortContainer.Visibility = _appState.EnableBrowserCdp ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            if (!_cdpPortBox.IsKeyboardFocusWithin)
                _cdpPortBox.Text = _appState.CdpPort.ToString(CultureInfo.InvariantCulture);
            // Provider-specific switches show only for their provider.
            _openAITerraVisionRow.Visibility = provider == LLMProviderChoice.OpenAI ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _openAITerraVisionToggle.IsChecked = _appState.UseOpenAITerraForVision;
            _anthropicWebSearchRow.Visibility = provider == LLMProviderChoice.Anthropic ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _anthropicWebSearchToggle.IsChecked = _appState.EnableAnthropicWebSearch;

            bool isCustom = provider == LLMProviderChoice.Custom;
            _useCustomEndpointToggle.IsChecked = isCustom;
            _customEndpointPanel.Visibility = isCustom ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            foreach (var (preset, button) in _presetButtons)
                ApplyPresetStyle(button, preset.IsChosen(_appState));
            if (!_isDetectingModels)
                _detectModelsBtn.Content = EndpointModels.ButtonTitle(_appState.CustomBaseUrl);
            if (!_customBaseUrlBox.IsKeyboardFocusWithin && _customBaseUrlBox.Text != _appState.CustomBaseUrl)
                _customBaseUrlBox.Text = _appState.CustomBaseUrl;
            if (!_customModelIdBox.IsKeyboardFocusWithin && _customModelIdBox.Text != _appState.CustomModelId)
                _customModelIdBox.Text = _appState.CustomModelId;
            foreach (var (cs, btn) in _customCoordButtons)
                ApplySegmentStyle(btn, cs == _appState.CustomCoordinateSpace);
            if (_appState.CustomCoordinateSpace == ModelCoordinateSpace.Auto)
            {
                var resolvedSpace = _appState.CustomCoordinateSpace.Resolve(_appState.CustomModelId, _appState.CustomBaseUrl);
                _customCoordNoteText.Text = $"Auto currently using: {resolvedSpace.ShortLabel()}";
                _customCoordNoteText.Visibility = Wpf.Visibility.Visible;
            }
            else
            {
                _customCoordNoteText.Visibility = Wpf.Visibility.Collapsed;
            }

            _footerInfoText.Text = $"Browser: {_defaultBrowser} \u00B7 Msgs: {_appState.SessionTurnCount}";
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void SyncMetricsFromState()
    {
        if (_disposed) return;
        float lvl = Math.Clamp(_appState.PopoverMetrics.MicLevel, 0f, 1f);
        _micBar.Value = lvl;
        _micIcon.Foreground = lvl > 0.05f ? WpfHelpers.AccentGreenBrush : WpfHelpers.TextSecondaryBrush;

        var heard = _appState.PopoverMetrics.LastHeardPreview;
        _lastHeardText.Text = string.IsNullOrWhiteSpace(heard) ? "Listening for speech\u2026" : $"\"{heard}\"";
        SyncSubtitle();
    }

    private void SyncSubtitle()
    {
        var mode = _appState.IsSessionAwake ? "Active Session" : "Standby";
        var mb = _appState.PopoverMetrics.MemoryMb;
        _subtitleText.Text = mb > 0 ? $"{mode} \u00B7 {mb} MB RAM \u00B7 {_versionString}" : $"{mode} \u00B7 {_versionString}";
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
            _speechStatusText.Text = $"Earlybird hears \"{_appState.WakeWord}\"; Windows Speech writes {LanguageName(_appState.SpeechPlan.PrimaryLanguageTag)} commands ($0 offline)";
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

    private void SyncLogFromState()
    {
        if (_disposed) return;
        var lines = _appState.GetRecentLog();
        bool hasLog = lines.Count > 0;
        _clearLogBtn.Visibility = hasLog ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _logBoxBorder.Visibility = hasLog ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        if (hasLog)
        {
            int skip = Math.Max(0, lines.Count - 8);
            _logBoxText.Text = string.Join("\n", lines.Skip(skip));
        }
        else
        {
            _logBoxText.Text = string.Empty;
        }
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

    // MARK: - Section Builders

    private WpfControls.Grid BuildHeader(
        out WpfShapes.Ellipse statusDot,
        out WpfControls.Border usageCapsule,
        out WpfControls.TextBlock usageText,
        out WpfControls.TextBlock subtitle,
        out WpfControls.Button cmdBarBtn,
        out WpfControls.CheckBox wakeToggle)
    {
        var grid = new WpfControls.Grid();
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        statusDot = new WpfShapes.Ellipse
        {
            Width = 9,
            Height = 9,
            Fill = WpfHelpers.AccentGreenBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 9, 0)
        };
        WpfControls.Grid.SetColumn(statusDot, 0);

        var titleStack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical, VerticalAlignment = Wpf.VerticalAlignment.Center };
        var titleRow = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, VerticalAlignment = Wpf.VerticalAlignment.Center };
        titleRow.Children.Add(new WpfControls.TextBlock
        {
            Text = AssistantName.Current,
            FontFamily = WpfHelpers.DisplayFont,
            FontSize = 17,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.WhiteBrush
        });
        usageText = new WpfControls.TextBlock
        {
            FontFamily = WpfHelpers.MonoFont,
            FontSize = 10,
            Foreground = WpfHelpers.TextSecondaryBrush
        };
        usageCapsule = WpfHelpers.MakeRoundedBorder(
            child: usageText,
            cornerRadius: 8,
            background: WpfHelpers.HexBrush("#16FFFFFF"),
            padding: new Wpf.Thickness(6, 2, 6, 2));
        usageCapsule.Margin = new Wpf.Thickness(7, 1, 0, 0);
        usageCapsule.VerticalAlignment = Wpf.VerticalAlignment.Center;
        usageCapsule.Visibility = Wpf.Visibility.Collapsed;
        titleRow.Children.Add(usageCapsule);

        subtitle = new WpfControls.TextBlock
        {
            FontSize = 11,
            Foreground = WpfHelpers.TextSecondaryBrush,
            Margin = new Wpf.Thickness(0, 1, 0, 0)
        };
        titleStack.Children.Add(titleRow);
        titleStack.Children.Add(subtitle);
        WpfControls.Grid.SetColumn(titleStack, 1);

        cmdBarBtn = WpfHelpers.MakeModernButton(
            content: "\u2318",
            onClick: () => { HideWindow(); _onOpenCommandBar(); },
            cornerRadius: 7,
            padding: new Wpf.Thickness(7, 4, 7, 4),
            background: WpfHelpers.HexBrush("#12FFFFFF"),
            hoverBackground: WpfHelpers.HexBrush("#26FFFFFF"),
            foreground: WpfHelpers.TextSecondaryBrush,
            fontSize: 12,
            toolTip: "Open Command Bar");
        cmdBarBtn.Margin = new Wpf.Thickness(0, 0, 8, 0);
        WpfControls.Grid.SetColumn(cmdBarBtn, 2);

        wakeToggle = WpfHelpers.MakeDarkToggle(
            _appState.IsWakeListeningEnabled,
            on =>
            {
                if (_isSyncing) return;
                _appState.IsListeningPausedForLock = false;
                _appState.ListeningEnabled = on;
                _onToggleWakeListening(on);
            },
            toolTip: "Toggle wake word listening");
        wakeToggle.Margin = new Wpf.Thickness(0, 0, 8, 0);
        WpfControls.Grid.SetColumn(wakeToggle, 3);

        var quitBtn = WpfHelpers.MakeModernButton(
            content: "Quit",
            onClick: _onQuit,
            cornerRadius: 7,
            padding: new Wpf.Thickness(9, 4, 9, 4),
            fontSize: 11.5,
            toolTip: $"Quit {AssistantName.Current} completely");
        WpfControls.Grid.SetColumn(quitBtn, 4);

        grid.Children.Add(statusDot);
        grid.Children.Add(titleStack);
        grid.Children.Add(cmdBarBtn);
        grid.Children.Add(wakeToggle);
        grid.Children.Add(quitBtn);
        return grid;
    }

    private WpfControls.Border BuildSessionBar(
        out WpfControls.TextBlock icon,
        out WpfControls.TextBlock label,
        out WpfControls.Button clearDrawingsBtn,
        out WpfControls.Button newSessionBtn)
    {
        var grid = new WpfControls.Grid();
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        icon = new WpfControls.TextBlock
        {
            Text = "\u25CF",
            FontSize = 9,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 7, 0)
        };
        label = new WpfControls.TextBlock
        {
            Text = "Fresh session ready",
            FontSize = 12.5,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis
        };
        clearDrawingsBtn = WpfHelpers.MakeModernButton(
            content: "Clear Drawings",
            onClick: () => _appState.ClearDrawings(),
            cornerRadius: 7,
            padding: new Wpf.Thickness(8, 3.5, 8, 3.5),
            fontSize: 11,
            toolTip: "Clear on-screen drawings");
        clearDrawingsBtn.Margin = new Wpf.Thickness(6, 0, 6, 0);
        clearDrawingsBtn.Visibility = Wpf.Visibility.Collapsed;

        newSessionBtn = WpfHelpers.MakeModernButton(
            content: "\u21BA New Session",
            onClick: _onNewSession,
            cornerRadius: 7,
            padding: new Wpf.Thickness(9, 3.5, 9, 3.5),
            fontSize: 11,
            toolTip: "Clear conversation context and start fresh");

        WpfControls.Grid.SetColumn(icon, 0);
        WpfControls.Grid.SetColumn(label, 1);
        WpfControls.Grid.SetColumn(clearDrawingsBtn, 2);
        WpfControls.Grid.SetColumn(newSessionBtn, 3);
        grid.Children.Add(icon);
        grid.Children.Add(label);
        grid.Children.Add(clearDrawingsBtn);
        grid.Children.Add(newSessionBtn);

        return WpfHelpers.MakeRoundedBorder(
            child: grid,
            cornerRadius: 10,
            background: WpfHelpers.HexBrush("#0DFFFFFF"),
            borderBrush: WpfHelpers.HexBrush("#16FFFFFF"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(11, 7, 10, 7));
    }

    private WpfControls.Border BuildApiCard(
        out WpfControls.Border modelBadge,
        out WpfControls.TextBlock modelBadgeText,
        out KeyRowControls anthropicRow,
        out KeyRowControls openAIRow,
        out WpfControls.StackPanel openRouterPanel,
        out KeyRowControls openRouterRow,
        out OpenRouterModelPickerControl openRouterPicker,
        out WpfControls.StackPanel deepSeekPanel,
        out KeyRowControls deepSeekRow,
        out WpfControls.StackPanel customPanel,
        out KeyRowControls customRow,
        out WpfControls.Border providerReadinessBanner,
        out WpfControls.TextBlock providerReadinessText,
        out WpfControls.TextBlock providerCompatNote,
        out WpfControls.TextBlock keyNote,
        out WpfControls.TextBlock helperDetail,
        out WpfControls.TextBlock helperNote,
        out WpfControls.TextBlock effortNote)
    {
        var stack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        stack.Children.Add(new WpfControls.TextBlock
        {
            Text = OpenRouterCatalog.BestInOurTests,
            FontSize = 11,
            Foreground = WpfHelpers.WhiteBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 0, 0, 8)
        });

        // Provider segmented selector (4 main options, the recommended one first; Custom lives in Advanced)
        var segWrap = MakeSegmentedContainer();
        var segGrid = (WpfControls.Grid)segWrap.Child;
        var providers = new[]
        {
            (LLMProviderChoice.OpenRouter, "OpenRouter"),
            (LLMProviderChoice.Anthropic, "Anthropic"),
            (LLMProviderChoice.OpenAI, "OpenAI"),
            (LLMProviderChoice.DeepSeek, "DeepSeek")
        };
        for (int i = 0; i < providers.Length; i++)
        {
            segGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            var (choice, label) = providers[i];
            var btn = MakeSegmentButton(label, () =>
            {
                CancelKeyValidation(clearStatus: true);
                _signIn.Cancel();
                _appState.PickProvider(choice);
            });
            WpfControls.Grid.SetColumn(btn, i);
            segGrid.Children.Add(btn);
            _providerButtons[choice] = btn;
        }
        segWrap.Margin = new Wpf.Thickness(0, 0, 0, 8);
        stack.Children.Add(segWrap);
        stack.Children.Add(_chatGPTPanel);

        // Model pill
        var modelRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 7) };
        modelRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        modelRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        var modelLabel = new WpfControls.TextBlock
        {
            Text = "Model",
            FontSize = 11,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 7, 0)
        };
        WpfControls.Grid.SetColumn(modelLabel, 0);
        modelBadgeText = new WpfControls.TextBlock
        {
            Text = "Claude Haiku 5.5",
            FontSize = 11,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.TextPrimaryBrush,
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis,
            MaxWidth = 230
        };
        modelBadge = WpfHelpers.MakeRoundedBorder(
            child: modelBadgeText,
            cornerRadius: 8,
            background: WpfHelpers.HexBrush("#243A9BFF"),
            padding: new Wpf.Thickness(7, 2, 7, 2));
        modelBadge.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
        modelBadge.VerticalAlignment = Wpf.VerticalAlignment.Center;
        WpfControls.Grid.SetColumn(modelBadge, 1);

        modelRow.Children.Add(modelLabel);
        modelRow.Children.Add(modelBadge);
        stack.Children.Add(modelRow);

        anthropicRow = BuildKeyRow("Anthropic", SecretAccount.Anthropic, "Anthropic");
        openAIRow = BuildKeyRow("OpenAI", SecretAccount.OpenAI, "OpenAI");
        openRouterRow = BuildKeyRow("OpenRouter", SecretAccount.OpenRouter, "OpenRouter");
        deepSeekRow = BuildKeyRow("DeepSeek", SecretAccount.DeepSeek, "DeepSeek");
        customRow = BuildKeyRow("Custom", SecretAccount.Custom, "Custom");

        openRouterPanel = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        _signInPanel = MakeSignInPanel();
        openRouterPanel.Children.Add(_signInPanel);
        openRouterPanel.Children.Add(openRouterRow.Row);

        var openRouterLinkRow = new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Horizontal,
            Margin = new Wpf.Thickness(78, 3, 0, 7)
        };
        var openRouterLinkBtn = WpfHelpers.MakeModernButton(
            content: "Get an OpenRouter key \u2197",
            onClick: () => OpenExternalUrl("https://openrouter.ai/settings/keys"),
            cornerRadius: 5,
            padding: new Wpf.Thickness(4, 1, 4, 1),
            background: WpfHelpers.TransparentBrush,
            hoverBackground: WpfHelpers.HexBrush("#16FFFFFF"),
            pressedBackground: WpfHelpers.HexBrush("#24FFFFFF"),
            foreground: WpfHelpers.AccentBlueBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            borderThickness: 0,
            fontSize: 10.5,
            fontWeight: Wpf.FontWeights.Medium,
            toolTip: "Open OpenRouter API keys page in your browser");
        openRouterLinkRow.Children.Add(openRouterLinkBtn);
        openRouterPanel.Children.Add(openRouterLinkRow);

        openRouterPicker = new OpenRouterModelPickerControl
        {
            SelectedModelId = _appState.OpenRouterModelId,
            Margin = new Wpf.Thickness(0, 0, 0, 2)
        };
        openRouterPicker.SelectionChanged += modelId =>
        {
            if (!_isSyncing && !string.IsNullOrWhiteSpace(modelId))
                _appState.OpenRouterModelId = modelId;
        };
        openRouterPanel.Children.Add(openRouterPicker);

        deepSeekPanel = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        deepSeekPanel.Children.Add(deepSeekRow.Row);

        var deepSeekLinkRow = new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Horizontal,
            Margin = new Wpf.Thickness(78, 3, 0, 7)
        };
        deepSeekLinkRow.Children.Add(WpfHelpers.MakeModernButton(
            content: "Get a DeepSeek key \u2197",
            onClick: () => OpenExternalUrl(DeepSeekCatalog.KeyUrl),
            cornerRadius: 5,
            padding: new Wpf.Thickness(4, 1, 4, 1),
            background: WpfHelpers.TransparentBrush,
            hoverBackground: WpfHelpers.HexBrush("#16FFFFFF"),
            pressedBackground: WpfHelpers.HexBrush("#24FFFFFF"),
            foreground: WpfHelpers.AccentBlueBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            borderThickness: 0,
            fontSize: 10.5,
            fontWeight: Wpf.FontWeights.Medium,
            toolTip: "Open DeepSeek API keys page in your browser"));
        deepSeekPanel.Children.Add(deepSeekLinkRow);

        var deepSeekModelWrap = MakeSegmentedContainer();
        var deepSeekModelGrid = (WpfControls.Grid)deepSeekModelWrap.Child;
        for (int i = 0; i < DeepSeekCatalog.SuggestedModels.Count; i++)
        {
            string modelId = DeepSeekCatalog.SuggestedModels[i];
            deepSeekModelGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            var modelBtn = MakeSegmentButton(DeepSeekCatalog.DisplayName(modelId), () => _appState.DeepSeekModelId = modelId);
            WpfControls.Grid.SetColumn(modelBtn, i);
            deepSeekModelGrid.Children.Add(modelBtn);
            _deepSeekModelButtons[modelId] = modelBtn;
        }
        deepSeekModelWrap.Margin = new Wpf.Thickness(0, 0, 0, 2);
        deepSeekPanel.Children.Add(deepSeekModelWrap);

        customPanel = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        customPanel.Children.Add(customRow.Row);
        customPanel.Children.Add(new WpfControls.TextBlock
        {
            Text = "Set the base URL, model ID and local presets (Vercel, Ollama, LM Studio, vLLM) under More Settings > Show advanced.",
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 4, 0, 0)
        });

        stack.Children.Add(anthropicRow.Row);
        stack.Children.Add(openAIRow.Row);
        stack.Children.Add(openRouterPanel);
        stack.Children.Add(deepSeekPanel);
        stack.Children.Add(customPanel);

        providerReadinessText = new WpfControls.TextBlock
        {
            FontSize = 10.5,
            Foreground = WpfHelpers.AccentAmberBrush,
            TextWrapping = Wpf.TextWrapping.Wrap
        };
        providerReadinessBanner = WpfHelpers.MakeRoundedBorder(
            child: providerReadinessText,
            cornerRadius: 7,
            background: WpfHelpers.HexBrush("#24FFB340"),
            borderBrush: WpfHelpers.HexBrush("#59FFB340"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(8, 5, 8, 5));
        providerReadinessBanner.Margin = new Wpf.Thickness(0, 6, 0, 0);
        providerReadinessBanner.Visibility = Wpf.Visibility.Collapsed;
        stack.Children.Add(providerReadinessBanner);

        providerCompatNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.AccentAmberBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 5, 0, 0),
            Visibility = Wpf.Visibility.Collapsed
        };
        stack.Children.Add(providerCompatNote);

        keyNote = new WpfControls.TextBlock
        {
            FontSize = 10.5,
            Foreground = WpfHelpers.AccentGreenBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 5, 0, 0),
            Visibility = Wpf.Visibility.Collapsed
        };
        stack.Children.Add(keyNote);

        stack.Children.Add(WpfHelpers.MakeDivider(8));

        // Helper model: Google Decision 2 or Jev
        stack.Children.Add(new WpfControls.TextBlock
        {
            Text = HelperModels.Title,
            FontSize = 12,
            Foreground = WpfHelpers.TextPrimaryBrush
        });
        helperDetail = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 3, 0, 6)
        };
        stack.Children.Add(helperDetail);

        var helperWrap = MakeSegmentedContainer();
        var helperGrid = (WpfControls.Grid)helperWrap.Child;
        stack.Children.Add(helperWrap);
        for (int i = 0; i < HelperModels.All.Length; i++)
        {
            var choice = HelperModels.All[i];
            helperGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            var btn = MakeSegmentButton(choice.DisplayName(), () =>
            {
                CancelKeyValidation(clearStatus: true);
                _appState.HelperModel = choice;
            });
            WpfControls.Grid.SetColumn(btn, i);
            helperGrid.Children.Add(btn);
            _helperButtons[choice] = btn;

            var row = BuildKeyRow("Key", choice.Account(), choice.DisplayName());
            row.Row.Margin = new Wpf.Thickness(0, 6, 0, 0);
            stack.Children.Add(row.Row);
            _helperKeyRows[choice] = row;
        }
        helperNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 5, 0, 0)
        };
        stack.Children.Add(helperNote);

        stack.Children.Add(WpfHelpers.MakeDivider(8));

        // Reasoning effort: Fast, Balanced or Thorough
        var effortRow = new WpfControls.Grid();
        effortRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(68) });
        effortRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        effortRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Effort",
            FontSize = 12,
            Foreground = WpfHelpers.TextPrimaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        var effWrap = MakeSegmentedContainer();
        var effGrid = (WpfControls.Grid)effWrap.Child;
        var levels = CoreEnumExtensions.SettingLevels;
        for (int i = 0; i < levels.Length; i++)
        {
            effGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            var lv = levels[i];
            var btn = MakeSegmentButton(lv.DisplayName(), () => _appState.ReasoningEffort = lv, fontSize: 10.8);
            WpfControls.Grid.SetColumn(btn, i);
            effGrid.Children.Add(btn);
            _effortButtons[lv] = btn;
        }
        WpfControls.Grid.SetColumn(effWrap, 1);
        effortRow.Children.Add(effWrap);
        effortRow.ToolTip = "How hard the model thinks before acting. You can say \"effort thorough\" too.";
        stack.Children.Add(effortRow);

        effortNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 4, 0, 0)
        };
        stack.Children.Add(effortNote);

        return WpfHelpers.MakeSectionCard("Model & API Key (Credential Manager)", stack);
    }

    private WpfControls.Border BuildImagesCard()
    {
        var stack = new WpfControls.StackPanel();
        Add(ImageSettingsText.Model, ImageSettingsText.ModelDetail, ImageSettingsText.Models, () => _appState.ImageModel, v => _appState.ImageModel = v);
        Add(ImageSettingsText.Quality, ImageSettingsText.QualityDetail, ImageSettingsText.Qualities, () => ImageQuality.Of(_appState.ImageQuality).Id, v => _appState.ImageQuality = v);
        Add(ImageSettingsText.Keep, ImageSettingsText.KeepDetail, ImageKeeping.Choices, () => _appState.ImagesKeptMinutes, v => _appState.ImagesKeptMinutes = v);
        var card = WpfHelpers.MakeSectionCard(ImageSettingsText.Section, stack);
        card.Margin = new Wpf.Thickness(0, 0, 0, 10);
        return card;

        void Add<T>(string name, string detail, IReadOnlyList<(T Id, string Name)> choices, Func<T> now, Action<T> pick) where T : notnull
        {
            var row = new WpfControls.Grid { Margin = new Wpf.Thickness(0, stack.Children.Count == 0 ? 0 : 7, 0, 0) };
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
            var words = new WpfControls.StackPanel { VerticalAlignment = Wpf.VerticalAlignment.Center, Margin = new Wpf.Thickness(0, 0, 10, 0) };
            words.Children.Add(new WpfControls.TextBlock { Text = name, FontSize = 12, Foreground = WpfHelpers.TextPrimaryBrush });
            words.Children.Add(new WpfControls.TextBlock { Text = detail, FontSize = 10, Foreground = WpfHelpers.TextMutedBrush, TextWrapping = Wpf.TextWrapping.Wrap });
            row.Children.Add(words);
            var combo = WpfHelpers.MakeDarkComboBox();
            combo.Width = 150;
            System.Windows.Automation.AutomationProperties.SetName(combo, name);
            foreach (var (id, label) in choices) combo.Items.Add(new WpfControls.ComboBoxItem { Content = label, Tag = id });
            SelectComboByTag(combo, now());
            combo.SelectionChanged += (_, _) =>
            {
                if (!_isSyncing && combo.SelectedItem is WpfControls.ComboBoxItem { Tag: T picked }) pick(picked);
            };
            _imageCombos.Add((combo, () => now()));
            WpfControls.Grid.SetColumn(combo, 1);
            row.Children.Add(combo);
            stack.Children.Add(row);
        }
    }

    private WpfControls.Border BuildListeningCard(
        out WpfControls.TextBox wakeWordBox,
        out WpfControls.TextBlock micIcon,
        out WpfControls.ProgressBar micBar,
        out WpfControls.TextBlock lastHeard,
        out WpfControls.ComboBox micDeviceCombo,
        out WpfControls.Border micFailureBanner,
        out WpfControls.TextBlock micFailureText,
        out WpfControls.TextBlock speechStatus,
        out WpfControls.Button addVoicePackBtn,
        out WpfControls.Button removeParakeetBtn,
        out WpfControls.TextBlock parakeetNote,
        out WpfControls.Button voicePreviewBtn,
        out WpfControls.TextBlock voiceNote)
    {
        var stack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };

        // Wake word
        var wakeRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 7) };
        wakeRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        wakeRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        wakeRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Wake Word",
            FontSize = 12,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        var (wakeContainer, wakeTb, _) = WpfHelpers.MakeDarkTextBox("benson", _appState.WakeWord, width: 124);
        wakeWordBox = wakeTb;
        wakeTb.LostKeyboardFocus += (_, _) => CommitWakeWord();
        wakeTb.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { CommitWakeWord(); e.Handled = true; } };
        WpfControls.Grid.SetColumn(wakeContainer, 1);
        wakeRow.Children.Add(wakeContainer);
        stack.Children.Add(wakeRow);

        var keepRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 7) };
        keepRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        keepRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        keepRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Keep listening for",
            FontSize = 12,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        var keepCombo = WpfHelpers.MakeDarkComboBox();
        keepCombo.Width = 124;
        foreach (int minutes in OpenMicWindow.Choices)
            keepCombo.Items.Add(new WpfControls.ComboBoxItem { Content = OpenMicWindow.Label(minutes), Tag = minutes });
        SelectComboByTag(keepCombo, _appState.OpenMicMinutes);
        keepCombo.SelectionChanged += (_, _) =>
        {
            if (!_isSyncing && keepCombo.SelectedItem is WpfControls.ComboBoxItem { Tag: int minutes }) _appState.OpenMicMinutes = minutes;
        };
        _keepListeningCombo = keepCombo;
        WpfControls.Grid.SetColumn(keepCombo, 1);
        keepRow.Children.Add(keepCombo);
        keepRow.ToolTip = $"Counted from the last time you used {AssistantName.Current}. After that, say its name again. \"Sleep\" ends it at once.";
        stack.Children.Add(keepRow);

        var ownNames = new OwnWords(() => _appState.OwnWords, words => _appState.OwnWords = words);
        var ownRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 7), ToolTip = OwnWords.SettingDetail };
        ownRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        ownRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        ownRow.Children.Add(new WpfControls.TextBlock { Text = OwnWords.SettingTitle, FontSize = 12, VerticalAlignment = Wpf.VerticalAlignment.Center });
        var (ownContainer, ownBox, _) = WpfHelpers.MakeDarkTextBox("Kanvero, Xylo", ownNames.Text, width: 190);
        System.Windows.Automation.AutomationProperties.SetName(ownBox, OwnWords.SettingTitle);
        // One may have been learned since the window was opened.
        ownBox.GotKeyboardFocus += (_, _) => ownBox.Text = ownNames.Text;
        ownBox.LostKeyboardFocus += (_, _) => { ownNames.Keep(ownBox.Text); ownBox.Text = ownNames.Text; };
        ownBox.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { ownNames.Keep(ownBox.Text); e.Handled = true; } };
        WpfControls.Grid.SetColumn(ownContainer, 1);
        ownRow.Children.Add(ownContainer);
        stack.Children.Add(ownRow);

        // Live mic meter + last heard
        var micRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 8) };
        micRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        micRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(72) });
        micRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });

        micIcon = new WpfControls.TextBlock
        {
            Text = "\uD83C\uDF99",
            FontSize = 11,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            Margin = new Wpf.Thickness(0, 0, 7, 0)
        };
        micBar = new WpfControls.ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            Value = 0,
            Height = 6,
            Background = WpfHelpers.HexBrush("#18FFFFFF"),
            Foreground = WpfHelpers.AccentGreenBrush,
            BorderThickness = new Wpf.Thickness(0),
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        lastHeard = new WpfControls.TextBlock
        {
            Text = "Listening for speech\u2026",
            FontSize = 11,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            TextTrimming = Wpf.TextTrimming.CharacterEllipsis,
            Margin = new Wpf.Thickness(9, 0, 0, 0)
        };
        WpfControls.Grid.SetColumn(micIcon, 0);
        WpfControls.Grid.SetColumn(micBar, 1);
        WpfControls.Grid.SetColumn(lastHeard, 2);
        micRow.Children.Add(micIcon);
        micRow.Children.Add(micBar);
        micRow.Children.Add(lastHeard);
        stack.Children.Add(micRow);

        // Microphone input device picker + mic failure recovery banner (the built-in mic is always preferred over Bluetooth)
        var (micDevRow, micDevCb) = MakeLabeledCombo(
            "Microphone",
            new (object Value, string Display)[] { (string.Empty, "System Default") },
            v =>
            {
                if (_isSyncing) return;
                var id = v as string;
                _appState.SelectedAudioInputDeviceId = string.IsNullOrWhiteSpace(id) ? null : id;
            });
        micDevRow.Margin = new Wpf.Thickness(0, 0, 0, 5);
        micDeviceCombo = micDevCb;
        stack.Children.Add(micDevRow);

        var micFailGrid = new WpfControls.Grid();
        micFailGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        micFailGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        micFailureText = new WpfControls.TextBlock
        {
            FontSize = 10.2,
            Foreground = WpfHelpers.AccentAmberBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var retryMicBtn = WpfHelpers.MakeModernButton(
            content: "Retry Mic",
            onClick: () =>
            {
                _onRetryMicrophone?.Invoke();
                RefreshMicStatus();
            },
            cornerRadius: 6,
            padding: new Wpf.Thickness(8, 2.5, 8, 2.5),
            fontSize: 10.2);
        retryMicBtn.Margin = new Wpf.Thickness(8, 0, 0, 0);
        WpfControls.Grid.SetColumn(micFailureText, 0);
        WpfControls.Grid.SetColumn(retryMicBtn, 1);
        micFailGrid.Children.Add(micFailureText);
        micFailGrid.Children.Add(retryMicBtn);
        micFailureBanner = WpfHelpers.MakeRoundedBorder(
            child: micFailGrid,
            cornerRadius: 7,
            background: WpfHelpers.HexBrush("#24FFB340"),
            borderBrush: WpfHelpers.HexBrush("#59FFB340"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(8, 5, 8, 5));
        micFailureBanner.Margin = new Wpf.Thickness(0, 0, 0, 7);
        micFailureBanner.Visibility = Wpf.Visibility.Collapsed;
        stack.Children.Add(micFailureBanner);

        // Speech recognition picks itself; this row only says which engine is in use.
        var speechRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 2) };
        speechRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(88) });
        speechRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        speechRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        speechRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Speech",
            FontSize = 11.5,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        speechStatus = new WpfControls.TextBlock
        {
            FontSize = 10.8,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 0, 6, 0)
        };
        var packBtns = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, VerticalAlignment = Wpf.VerticalAlignment.Center };
        addVoicePackBtn = WpfHelpers.MakeModernButton("Get Voice Pack", DownloadVoicePack, cornerRadius: 6, padding: new Wpf.Thickness(7, 2.5, 7, 2.5), fontSize: 10.5,
            toolTip: "Parakeet (speech in your language) and Silero speech detection, a one-time offline download");
        removeParakeetBtn = WpfHelpers.MakeModernButton("Remove", _onRemoveParakeet, cornerRadius: 6, padding: new Wpf.Thickness(7, 2.5, 7, 2.5), fontSize: 10.5, isDestructive: true,
            toolTip: "Remove the Parakeet voice pack (Earlybird alone is less accurate)");
        packBtns.Children.Add(addVoicePackBtn);
        packBtns.Children.Add(removeParakeetBtn);
        WpfControls.Grid.SetColumn(speechStatus, 1);
        WpfControls.Grid.SetColumn(packBtns, 2);
        speechRow.Children.Add(speechStatus);
        speechRow.Children.Add(packBtns);
        stack.Children.Add(speechRow);

        parakeetNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            Margin = new Wpf.Thickness(88, 0, 0, 4),
            TextWrapping = Wpf.TextWrapping.Wrap,
            Visibility = Wpf.Visibility.Collapsed
        };
        stack.Children.Add(parakeetNote);

        // Voice reply picker
        var vrRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 6, 0, 2) };
        vrRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(68) });
        vrRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        vrRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        vrRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Voice Reply",
            FontSize = 11.5,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        var voiceCombo = WpfHelpers.MakeDarkComboBox();
        var offered = CoreEnumExtensions.OfferedVoices
            .Concat(new[] { DarianVoiceChoice.Nano, DarianVoiceChoice.Clear }.Where(v => v == _appState.VoiceReplyChoice || _tts.IsDarianBinaryAvailable(v)));
        foreach (var choice in offered)
            voiceCombo.Items.Add(new WpfControls.ComboBoxItem { Content = choice.DisplayName(), Tag = choice });
        SelectComboByTag(voiceCombo, _appState.VoiceReplyChoice);
        voiceCombo.SelectionChanged += (_, _) =>
        {
            if (!_isSyncing && voiceCombo.SelectedItem is WpfControls.ComboBoxItem { Tag: DarianVoiceChoice picked }) _appState.VoiceReplyChoice = picked;
        };
        _voiceCombo = voiceCombo;
        WpfControls.Grid.SetColumn(voiceCombo, 1);
        vrRow.Children.Add(voiceCombo);

        voicePreviewBtn = WpfHelpers.MakeModernButton(
            content: "\uD83D\uDD0A",
            onClick: () =>
            {
                if (_appState.VoiceReplyChoice != DarianVoiceChoice.Off)
                    _tts.Speak("Ready whenever you need me.", _appState.VoiceReplyChoice);
            },
            cornerRadius: 7,
            padding: new Wpf.Thickness(7, 3.5, 7, 3.5),
            fontSize: 11.5,
            toolTip: "Preview selected voice");
        voicePreviewBtn.Margin = new Wpf.Thickness(6, 0, 0, 0);
        WpfControls.Grid.SetColumn(voicePreviewBtn, 2);
        vrRow.Children.Add(voicePreviewBtn);
        stack.Children.Add(vrRow);

        var speedRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 6, 0, 0) };
        speedRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(68) });
        speedRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        speedRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Voice speed",
            FontSize = 11.5,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        var speedCombo = WpfHelpers.MakeDarkComboBox();
        foreach (var speed in Enum.GetValues<ReplyVoiceSpeed>())
            speedCombo.Items.Add(new WpfControls.ComboBoxItem { Content = speed.ToString(), Tag = speed });
        SelectComboByTag(speedCombo, _appState.ReplyVoiceSpeed);
        speedCombo.SelectionChanged += (_, _) =>
        {
            if (!_isSyncing && speedCombo.SelectedItem is WpfControls.ComboBoxItem { Tag: ReplyVoiceSpeed picked }) _appState.ReplyVoiceSpeed = picked;
        };
        _voiceSpeedCombo = speedCombo;
        _voiceSpeedRow = speedRow;
        WpfControls.Grid.SetColumn(speedCombo, 1);
        speedRow.Children.Add(speedCombo);
        stack.Children.Add(speedRow);

        voiceNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.AccentAmberBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(68, 2, 0, 2),
            Visibility = Wpf.Visibility.Collapsed
        };
        stack.Children.Add(voiceNote);

        return WpfHelpers.MakeSectionCard("Listening", stack);
    }

    private WpfControls.Border BuildPrivacyCard(
        out WpfControls.TextBlock privacySubtitle,
        out WpfControls.WrapPanel blockedWrap,
        out WpfControls.TextBox addBlockedBox,
        out WpfControls.TextBlock blockedNote,
        out WpfControls.CheckBox confirmToggle)
    {
        var stack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };

        // Privacy Shield is always on: the hidden list is the control people need.
        stack.Children.Add(new WpfControls.TextBlock { Text = "Hidden apps and sites", FontSize = 11.8 });
        privacySubtitle = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 1, 0, 6)
        };
        stack.Children.Add(privacySubtitle);

        blockedWrap = new WpfControls.WrapPanel { Orientation = WpfControls.Orientation.Horizontal };
        stack.Children.Add(blockedWrap);

        var addRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 6, 0, 0) };
        addRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        addRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var (addCont, addTb, _) = WpfHelpers.MakeDarkTextBox("Add an app or site (e.g. WhatsApp, mybank.com)", fontSize: 11, height: 25);
        addBlockedBox = addTb;
        addTb.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { AddBlockedApp(); e.Handled = true; } };
        var addBtn = WpfHelpers.MakeModernButton("+", AddBlockedApp, cornerRadius: 6, padding: new Wpf.Thickness(10, 2, 10, 2), fontSize: 13, fontWeight: Wpf.FontWeights.Bold, toolTip: $"Hide this app or site from {AssistantName.Current}");
        addBtn.Margin = new Wpf.Thickness(6, 0, 0, 0);
        WpfControls.Grid.SetColumn(addCont, 0);
        WpfControls.Grid.SetColumn(addBtn, 1);
        addRow.Children.Add(addCont);
        addRow.Children.Add(addBtn);
        stack.Children.Add(addRow);

        blockedNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 4, 0, 0),
            Visibility = Wpf.Visibility.Collapsed
        };
        stack.Children.Add(blockedNote);

        stack.Children.Add(WpfHelpers.MakeDivider(8));

        (var reRow, _remembersConversationToggle, _) = MakeToggleRow(
            ConversationMemory.Title,
            ConversationMemory.Detail,
            _appState.RemembersConversation,
            on => { if (!_isSyncing) _appState.RemembersConversation = on; });
        reRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        stack.Children.Add(reRow);
        stack.Children.Add(BuildOwnBrowserRow());

        var (cfRow, cfCb, _) = MakeToggleRow(
            "Confirm Before Risky Actions",
            "Ask before destructive or outbound actions, including sending messages. Anything after reading web or message content always asks.",
            _appState.RequireVoiceConfirmation,
            on => { if (!_isSyncing) _appState.RequireVoiceConfirmation = on; });
        confirmToggle = cfCb;
        stack.Children.Add(cfRow);

        return WpfHelpers.MakeSectionCard("Privacy & Safety", stack);
    }

    private WpfControls.Border BuildPermissionsCard(
        out PermPillControls mic,
        out PermPillControls speech,
        out PermPillControls ax,
        out PermPillControls screen,
        out WpfControls.TextBlock hotkeyHint)
    {
        var stack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };

        var pills = new WpfControls.WrapPanel { Orientation = WpfControls.Orientation.Horizontal, Margin = new Wpf.Thickness(0, 0, 0, 4) };
        mic = BuildPermPill("Mic", OpenMicrophonePrivacySettings);
        speech = BuildPermPill("Speech", _onRefreshPermissions);
        ax = BuildPermPill("Accessibility", _onRefreshPermissions);
        screen = BuildPermPill("Screen", _onRefreshPermissions);
        pills.Children.Add(mic.Button);
        pills.Children.Add(speech.Button);
        pills.Children.Add(ax.Button);
        pills.Children.Add(screen.Button);
        stack.Children.Add(pills);

        stack.Children.Add(new WpfControls.TextBlock
        {
            Text = "Windows enables UI Automation & Screen Capture automatically; click Mic for Windows Privacy.",
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 0, 0, 6)
        });

        hotkeyHint = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush
        };
        stack.Children.Add(hotkeyHint);

        return WpfHelpers.MakeSectionCard("Permissions", stack);
    }

    private WpfControls.Border BuildMoreExpander(
        out WpfControls.CheckBox chimesToggle,
        out WpfControls.ComboBox pttTriggerCombo,
        out WpfControls.Grid pttModeRow,
        out WpfControls.ComboBox pttModeCombo,
        out WpfControls.CheckBox stealthToggle,
        out WpfControls.CheckBox launchAtLoginToggle,
        out WpfControls.TextBlock launchAtLoginSubtitle,
        out WpfControls.CheckBox updatesToggle,
        out WpfControls.TextBlock updatesSubtitle,
        out WpfControls.CheckBox alwaysShowCommandBarToggle,
        out WpfControls.CheckBox memoryToggle,
        out WpfControls.TextBlock memorySubtitle,
        out WpfControls.Button copyDiagnosticsBtn,
        out WpfControls.CheckBox bgToggle,
        out WpfControls.CheckBox sysAudioToggle,
        out WpfControls.CheckBox shellToggle,
        out WpfControls.CheckBox cdpToggle,
        out Wpf.UIElement cdpPortContainer,
        out WpfControls.TextBox cdpPortBox,
        out Wpf.UIElement openAITerraVisionRow,
        out WpfControls.CheckBox openAITerraVisionToggle,
        out Wpf.UIElement anthropicWebSearchRow,
        out WpfControls.CheckBox anthropicWebSearchToggle,
        out WpfControls.CheckBox useCustomToggle,
        out WpfControls.StackPanel customPanel,
        out WpfControls.Button detectModelsBtn,
        out WpfControls.WrapPanel foundModelsWrap,
        out WpfControls.TextBlock endpointStatus,
        out WpfControls.TextBox baseUrlBox,
        out WpfControls.TextBox modelIdBox,
        out WpfControls.TextBlock customCoordNote,
        out WpfControls.Button copyMcpBtn,
        out WpfControls.TextBlock footerInfo,
        out WpfControls.Button clearLogBtn,
        out WpfControls.Border logBorder,
        out WpfControls.TextBlock logText)
    {
        var body = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical, Margin = new Wpf.Thickness(0, 8, 0, 0) };

        // 1. Voice & Audio
        var voiceBody = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        var (chRow, chCb, _) = MakeToggleRow("Sound chimes", $"Subtle sounds when {AssistantName.Current} wakes, finishes a task or needs you to confirm. Reminders always make one.", _appState.EnableChimes, on => { if (!_isSyncing) _appState.EnableChimes = on; });
        chimesToggle = chCb;
        chRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        voiceBody.Children.Add(chRow);

        var (pttRow, pttCb) = MakeLabeledCombo("Push-to-Talk", Enum.GetValues<PushToTalkTrigger>().Select(t => ((object)t, t.DisplayName())), v => { if (!_isSyncing) _appState.PushToTalkTrigger = (PushToTalkTrigger)v; });
        pttTriggerCombo = pttCb;
        pttRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        voiceBody.Children.Add(pttRow);

        var (ptmRow, ptmCb) = MakeLabeledCombo("PTT Mode", Enum.GetValues<PushToTalkMode>().Select(m => ((object)m, m.DisplayName())), v => { if (!_isSyncing) _appState.PushToTalkMode = (PushToTalkMode)v; });
        pttModeRow = ptmRow;
        pttModeCombo = ptmCb;
        voiceBody.Children.Add(ptmRow);
        body.Children.Add(MakeAdvSubGroup("Voice & Audio", voiceBody));

        // 2. Display
        var displayBody = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        var (stRow, stCb, _) = MakeToggleRow("Stealth on Screen Share", "Hide the status pill & HUD overlays during screen shares", _appState.StealthOnScreenShare, on => { if (!_isSyncing) _appState.StealthOnScreenShare = on; });
        stealthToggle = stCb;
        displayBody.Children.Add(stRow);
        body.Children.Add(MakeAdvSubGroup("Display", displayBody));

        // 3. System & Data
        var sysBody = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        var (llRow, llCb, llSub) = MakeToggleRow("Launch at Login", $"Start {AssistantName.Current} automatically when you sign in to Windows", LaunchAtLogin.IsEnabled, on =>
        {
            if (_isSyncing) return;
            ApplyLaunchAtLogin(on);
        });
        launchAtLoginToggle = llCb;
        launchAtLoginSubtitle = llSub!;
        llRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        sysBody.Children.Add(llRow);

        var (upRow, upCb, upSub) = MakeToggleRow(
            UpdateText.SwitchTitle,
            UpdateText.SwitchDetail(installsWhenIdle: true),
            _appState.UpdatesAutomatically,
            on => { if (!_isSyncing) _appState.UpdatesAutomatically = on; });
        updatesToggle = upCb;
        updatesSubtitle = upSub!;
        upRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        sysBody.Children.Add(upRow);
        sysBody.Children.Add(_updateProgress);
        _restartToUpdate = WpfHelpers.MakeModernButton(UpdateText.Restart, () => OnRestartToUpdate?.Invoke(), cornerRadius: 6, padding: new Wpf.Thickness(12, 5, 12, 5), fontSize: 11.5);
        ApplySegmentStyle(_restartToUpdate, selected: true);
        _restartToUpdate.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
        _restartToUpdate.Margin = new Wpf.Thickness(0, 0, 0, 8);
        _restartToUpdate.Visibility = Wpf.Visibility.Collapsed;
        sysBody.Children.Add(_restartToUpdate);

        sysBody.Children.Add(MakeShortcutRow(ShortcutUse.OnOff, $"Turn {AssistantName.Current} on or off", "On, it listens at once and until you turn it off. Off, everything stops and the microphone is off, for its name too."));
        sysBody.Children.Add(MakeShortcutRow(ShortcutUse.Mute, "Mute the microphone", $"While {AssistantName.Current} is on. What it is doing goes on, and you can type."));
        sysBody.Children.Add(MakeShortcutRow(ShortcutUse.Talk, $"Talk to {AssistantName.Current}", "Press to talk and again to stop. Press twice quickly to type instead."));

        var (ascRow, ascCb, _) = MakeToggleRow(
            "Always show command bar",
            $"Keeps the \"Ask {AssistantName.Current}...\" bar at the top of the screen while {AssistantName.Current} is idle, not while listening is off. Click it to type. Drag it to move it; right-click it to put it back.",
            _appState.AlwaysShowCommandBar,
            on => { if (!_isSyncing) _appState.AlwaysShowCommandBar = on; });
        alwaysShowCommandBarToggle = ascCb;
        ascRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        sysBody.Children.Add(ascRow);

        var (mascotRow, mascotToggle, _) = MakeToggleRow(
            MascotText.Title,
            MascotText.Detail,
            _appState.ShowsMascot,
            on => { if (!_isSyncing) _appState.ShowsMascot = on; });
        _mascotToggle = mascotToggle;
        mascotRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        sysBody.Children.Add(mascotRow);

        // Daily spending limit (paid models only; a single command that passes $0.25 also asks before it goes on)
        var spendRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 8, 0, 0) };
        spendRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        spendRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var spendText = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        spendText.Children.Add(new WpfControls.TextBlock { Text = "Daily spending limit", FontSize = 12 });
        spendText.Children.Add(new WpfControls.TextBlock
        {
            Text = $"{AssistantName.Current} asks before paid models cost more than this in a day. A command that passes {SpendingGuard.FormatUsd(SpendingGuard.FirstCommandCheckpointUsd)} asks first.",
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap
        });
        var spendCombo = WpfHelpers.MakeDarkComboBox();
        spendCombo.MinWidth = 90;
        spendCombo.Margin = new Wpf.Thickness(8, 0, 0, 0);
        foreach (var v in SpendingGuard.DailyLimitChoicesUsd)
            spendCombo.Items.Add(new WpfControls.ComboBoxItem { Content = SpendingGuard.FormatUsd(v), Tag = v });
        spendCombo.SelectionChanged += (_, _) =>
        {
            if (!_isSyncing && spendCombo.SelectedItem is WpfControls.ComboBoxItem { Tag: double v }) _appState.DailySpendLimitUsd = v;
        };
        WpfControls.Grid.SetColumn(spendText, 0);
        WpfControls.Grid.SetColumn(spendCombo, 1);
        spendRow.Children.Add(spendText);
        spendRow.Children.Add(spendCombo);
        _dailyLimitCombo = spendCombo;
        (_spentRow, _spentText) = SpentRow("Spent", "Estimated from token counts. Models on this computer are free. The 90 days fill up from now on.");
        (_providerRow, _providerText) = SpentRow("By provider", "Who the last 30 days were paid to.");
        ShowSpending();
        sysBody.Children.Add(_spentRow);
        sysBody.Children.Add(_providerRow);
        sysBody.Children.Add(spendRow);

        sysBody.Children.Add(WpfHelpers.MakeDivider(8));

        AddHowBensonTalks(sysBody);
        sysBody.Children.Add(WpfHelpers.MakeDivider(8));

        // Personal memory
        var (memRow, memCb, memSub) = MakeToggleRow("Personal memory", JarvisMemoryStore.Detail(_appState.UsesMemory), _appState.UsesMemory, on => { if (!_isSyncing) _appState.UsesMemory = on; });
        memoryToggle = memCb;
        memorySubtitle = memSub!;
        sysBody.Children.Add(memRow);
        var openMemBtn = WpfHelpers.MakeModernButton("Open memory.md", () => _memory.OpenInDefaultEditor(_tools), cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11);
        openMemBtn.Margin = new Wpf.Thickness(0, 0, 4, 0);
        var clearMemBtn = WpfHelpers.MakeModernButton("Clear", () =>
        {
            _memory.Clear();
            _memorySubtitleText.Text = JarvisMemoryStore.Cleared;
            FlashLater(2000, () => _memorySubtitleText.Text = JarvisMemoryStore.Detail(_appState.UsesMemory));
        }, cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11, isDestructive: true);
        var memButtons = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, Margin = new Wpf.Thickness(0, 5, 0, 8) };
        memButtons.Children.Add(openMemBtn);
        memButtons.Children.Add(clearMemBtn);
        sysBody.Children.Add(memButtons);
        var (learnRow, learnCb, _) = MakeToggleRow(JarvisMemoryStore.LearnsTitle, JarvisMemoryStore.LearnsDetail, _appState.LearnsFacts, on => { if (!_isSyncing) _appState.LearnsFacts = on; });
        _learnsToggle = learnCb;
        learnCb.IsEnabled = _appState.UsesMemory;
        sysBody.Children.Add(learnRow);
        AddVoiceShortcuts(sysBody);

        // Share-safe Diagnostics report
        var diagRow = new WpfControls.Grid();
        diagRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        diagRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var diagTextStack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        diagTextStack.Children.Add(new WpfControls.TextBlock { Text = "Diagnostics Report", FontSize = 12 });
        diagTextStack.Children.Add(new WpfControls.TextBlock { Text = "Share-safe snapshot with timings (no keys or speech text)", FontSize = 10, Foreground = WpfHelpers.TextMutedBrush });
        WpfControls.Button? localDiagBtn = null;
        copyDiagnosticsBtn = WpfHelpers.MakeModernButton("Copy Diagnostics", () =>
        {
            CopyDiagnosticsReport();
            if (localDiagBtn is not null)
            {
                localDiagBtn.Content = "Copied!";
                FlashLater(1800, () => localDiagBtn.Content = "Copy Diagnostics");
            }
        }, cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11);
        localDiagBtn = copyDiagnosticsBtn;
        copyDiagnosticsBtn.Margin = new Wpf.Thickness(6, 0, 0, 0);
        WpfControls.Grid.SetColumn(diagTextStack, 0);
        WpfControls.Grid.SetColumn(copyDiagnosticsBtn, 1);
        diagRow.Children.Add(diagTextStack);
        diagRow.Children.Add(copyDiagnosticsBtn);
        sysBody.Children.Add(diagRow);
        body.Children.Add(MakeAdvSubGroup("System & Data", sysBody));

        // 4. Show advanced (not saved: it only reveals these)
        var adv = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        var (bgRow, bgCb, _) = MakeToggleRow(
            "Background Mode",
            "Keeps your cursor in place and prefers background UIA clicks; typing and shortcuts still use the front window",
            _appState.BackgroundModeEnabled,
            on => { if (!_isSyncing) _appState.BackgroundModeEnabled = on; });
        bgToggle = bgCb;
        bgRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        adv.Children.Add(bgRow);

        adv.Children.Add(MakeShortcutRow(ShortcutUse.Stop, "Stop shortcut", $"Halts whatever {AssistantName.Current} is doing. Esc twice and the Stop button always work too."));

        var (saRow, saCb, _) = MakeToggleRow("System Audio Ear (RAM-only)", "Keeps the last 90 seconds of computer audio in memory (purged on sleep; transcribed only when asked)", _appState.EnableSystemAudioEar, on => { if (!_isSyncing) _appState.EnableSystemAudioEar = on; });
        sysAudioToggle = saCb;
        saRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        adv.Children.Add(saRow);

        var (shRow, shCb, _) = MakeToggleRow(
            "Terminal and script commands",
            $"Let {AssistantName.Current} run PowerShell commands and scripts (risky ones still ask). Its own app and tab shortcuts always work.",
            _appState.AllowShellCommands,
            on => { if (!_isSyncing) _appState.AllowShellCommands = on; });
        shellToggle = shCb;
        shRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        adv.Children.Add(shRow);

        // Browser CDP + port
        var cdpOuter = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 6) };
        cdpOuter.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        cdpOuter.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var (cdpRow, cdpCb, _) = MakeToggleRow("Background Browser Control (CDP)", "Optional Chrome / Edge / Brave DevTools bridge", _appState.EnableBrowserCdp, on => { if (!_isSyncing) _appState.EnableBrowserCdp = on; });
        cdpToggle = cdpCb;
        var (portCont, portTb, _) = WpfHelpers.MakeDarkTextBox("9222", _appState.CdpPort.ToString(CultureInfo.InvariantCulture), width: 62, fontSize: 11.5, height: 25);
        cdpPortContainer = portCont;
        cdpPortBox = portTb;
        portTb.LostKeyboardFocus += (_, _) => CommitCdpPort();
        portTb.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { CommitCdpPort(); e.Handled = true; } };
        portCont.Margin = new Wpf.Thickness(8, 0, 0, 0);
        portCont.Visibility = _appState.EnableBrowserCdp ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        WpfControls.Grid.SetColumn(cdpRow, 0);
        WpfControls.Grid.SetColumn(portCont, 1);
        cdpOuter.Children.Add(cdpRow);
        cdpOuter.Children.Add(portCont);
        adv.Children.Add(cdpOuter);

        // Provider-specific switches: each shows only for its provider.
        var (terraRow, terraCb, _) = MakeToggleRow("OpenAI Terra for screenshots", "Use GPT-6 Terra on screenshot turns for stronger visual grounding", _appState.UseOpenAITerraForVision, on => { if (!_isSyncing) _appState.UseOpenAITerraForVision = on; });
        openAITerraVisionRow = terraRow;
        openAITerraVisionToggle = terraCb;
        terraRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        adv.Children.Add(terraRow);

        var (wsRow, wsCb, _) = MakeToggleRow("Anthropic web search", "Let Claude use its built-in web search for live answers", _appState.EnableAnthropicWebSearch, on => { if (!_isSyncing) _appState.EnableAnthropicWebSearch = on; });
        anthropicWebSearchRow = wsRow;
        anthropicWebSearchToggle = wsCb;
        wsRow.Margin = new Wpf.Thickness(0, 0, 0, 6);
        adv.Children.Add(wsRow);

        adv.Children.Add(WpfHelpers.MakeDivider(6));

        // Local or custom endpoint
        var (ucRow, ucCb, _) = MakeToggleRow(
            "Use Local / Custom Endpoint (Experimental)",
            null,
            _appState.ProviderChoice == LLMProviderChoice.Custom,
            on =>
            {
                if (_isSyncing) return;
                CancelKeyValidation(clearStatus: true);
                _appState.ProviderChoice = on ? LLMProviderChoice.Custom : LLMProviderChoice.Anthropic;
            });
        useCustomToggle = ucCb;
        adv.Children.Add(ucRow);

        customPanel = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical, Margin = new Wpf.Thickness(0, 7, 0, 0) };
        var presetsWrap = new WpfControls.WrapPanel { Orientation = WpfControls.Orientation.Horizontal, Margin = new Wpf.Thickness(0, 0, 0, 6) };
        foreach (var preset in EndpointModels.Presets)
        {
            var chip = MakePresetChip(preset);
            presetsWrap.Children.Add(chip);
            _presetButtons.Add((preset, chip));
        }
        detectModelsBtn = WpfHelpers.MakeModernButton(EndpointModels.ButtonTitle(_appState.CustomBaseUrl), DetectModels, cornerRadius: 6, padding: new Wpf.Thickness(8, 2.5, 8, 2.5), fontSize: 10.5);
        detectModelsBtn.Margin = new Wpf.Thickness(0, 0, 4, 4);
        presetsWrap.Children.Add(detectModelsBtn);
        customPanel.Children.Add(presetsWrap);

        foundModelsWrap = new WpfControls.WrapPanel { Orientation = WpfControls.Orientation.Horizontal, Margin = new Wpf.Thickness(0, 0, 0, 4), Visibility = Wpf.Visibility.Collapsed };
        endpointStatus = new WpfControls.TextBlock { FontSize = 10, Foreground = WpfHelpers.TextSecondaryBrush, Margin = new Wpf.Thickness(0, 0, 0, 5), Visibility = Wpf.Visibility.Collapsed };
        customPanel.Children.Add(foundModelsWrap);
        customPanel.Children.Add(endpointStatus);

        var (urlRow, urlTb) = MakeLabeledTextField("Base URL", EndpointModels.OllamaBaseUrl, _appState.CustomBaseUrl, v => { if (!_isSyncing) _appState.CustomBaseUrl = v; });
        var (modRow, modTb) = MakeLabeledTextField("Model ID", "qwen3.5:9b", _appState.CustomModelId, v => { if (!_isSyncing) _appState.CustomModelId = v; });
        baseUrlBox = urlTb;
        modelIdBox = modTb;
        urlRow.Margin = new Wpf.Thickness(0, 0, 0, 5);
        modRow.Margin = new Wpf.Thickness(0, 0, 0, 5);
        customPanel.Children.Add(urlRow);
        customPanel.Children.Add(modRow);

        var coordRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 3) };
        coordRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(78) });
        coordRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        coordRow.Children.Add(new WpfControls.TextBlock
        {
            Text = "Coords",
            FontSize = 11.5,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        var coordWrap = MakeSegmentedContainer();
        var coordGrid = (WpfControls.Grid)coordWrap.Child;
        var coordSpaces = Enum.GetValues<ModelCoordinateSpace>();
        for (int i = 0; i < coordSpaces.Length; i++)
        {
            coordGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            var cs = coordSpaces[i];
            var btn = MakeSegmentButton(cs.ShortLabel(), () => _appState.CustomCoordinateSpace = cs, fontSize: 10.5);
            WpfControls.Grid.SetColumn(btn, i);
            coordGrid.Children.Add(btn);
            _customCoordButtons[cs] = btn;
        }
        WpfControls.Grid.SetColumn(coordWrap, 1);
        coordRow.Children.Add(coordWrap);
        coordRow.ToolTip = EndpointModels.CoordinatesNote;
        customPanel.Children.Add(coordRow);

        customCoordNote = new WpfControls.TextBlock
        {
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            Margin = new Wpf.Thickness(78, 0, 0, 5),
            Visibility = Wpf.Visibility.Collapsed
        };
        customPanel.Children.Add(customCoordNote);

        adv.Children.Add(customPanel);

        adv.Children.Add(WpfHelpers.MakeDivider(8));

        // MCP Server
        var mcpRow = new WpfControls.Grid();
        mcpRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        mcpRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var mcpTextStack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        mcpTextStack.Children.Add(new WpfControls.TextBlock { Text = "MCP Server", FontSize = 12 });
        mcpTextStack.Children.Add(new WpfControls.TextBlock { Text = "Lets Claude Code, Codex or Grok Build drive Benson safely (Benson.exe --mcp).", FontSize = 10, Foreground = WpfHelpers.TextMutedBrush });
        WpfControls.Button? localCopyBtn = null;
        copyMcpBtn = WpfHelpers.MakeModernButton("Copy Config", () =>
        {
            var snippet = JarvisMcpServer.McpConfigSnippet();
            try { Wpf.Clipboard.SetText(snippet); }
            catch { _tools.SetClipboard(snippet); }
            if (localCopyBtn is not null)
            {
                localCopyBtn.Content = "Copied!";
                FlashLater(1800, () => localCopyBtn.Content = "Copy Config");
            }
        }, cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11);
        localCopyBtn = copyMcpBtn;
        copyMcpBtn.Margin = new Wpf.Thickness(6, 0, 0, 0);
        WpfControls.Grid.SetColumn(mcpTextStack, 0);
        WpfControls.Grid.SetColumn(copyMcpBtn, 1);
        mcpRow.Children.Add(mcpTextStack);
        mcpRow.Children.Add(copyMcpBtn);
        adv.Children.Add(mcpRow);

        body.Children.Add(MakeAdvSubGroup("Show advanced", adv));
        body.Children.Add(MakeAdvSubGroup(ThingsToTry.Title, BuildThingsToTry()));
        body.Children.Add(MakeAdvSubGroup("About Benson", BuildAbout()));

        // Footer
        var footRow = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 2, 0, 6) };
        footRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        footRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        footRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        footRow.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        footerInfo = new WpfControls.TextBlock { FontSize = 10.5, Foreground = WpfHelpers.TextSecondaryBrush, VerticalAlignment = Wpf.VerticalAlignment.Center, TextTrimming = Wpf.TextTrimming.CharacterEllipsis };
        clearLogBtn = WpfHelpers.MakeModernButton("Clear Log", () =>
        {
            _logBoxText.Text = string.Empty;
            _appState.ClearLog();
        }, cornerRadius: 6, padding: new Wpf.Thickness(7, 2.5, 7, 2.5), fontSize: 10);
        clearLogBtn.Margin = new Wpf.Thickness(4, 0, 0, 0);
        WpfControls.Button? setupBtn = null;
        if (_onRerunSetup is not null)
        {
            setupBtn = WpfHelpers.MakeModernButton("Setup", _onRerunSetup, cornerRadius: 6, padding: new Wpf.Thickness(7, 2.5, 7, 2.5), fontSize: 10, toolTip: "Re-run the setup & voice pack window");
            setupBtn.Margin = new Wpf.Thickness(4, 0, 0, 0);
            WpfControls.Grid.SetColumn(setupBtn, 2);
        }
        var refreshBtn = WpfHelpers.MakeModernButton("Refresh", () =>
        {
            _onRefreshPermissions();
            RefreshMicStatus();
        }, cornerRadius: 6, padding: new Wpf.Thickness(7, 2.5, 7, 2.5), fontSize: 10);
        refreshBtn.Margin = new Wpf.Thickness(4, 0, 0, 0);

        WpfControls.Grid.SetColumn(footerInfo, 0);
        WpfControls.Grid.SetColumn(clearLogBtn, 1);
        WpfControls.Grid.SetColumn(refreshBtn, 3);
        footRow.Children.Add(footerInfo);
        footRow.Children.Add(clearLogBtn);
        if (setupBtn is not null) footRow.Children.Add(setupBtn);
        footRow.Children.Add(refreshBtn);
        body.Children.Add(footRow);

        // Recent log box (last 8 lines)
        logText = new WpfControls.TextBlock
        {
            FontFamily = WpfHelpers.MonoFont,
            FontSize = 10,
            Foreground = WpfHelpers.TextSecondaryBrush,
            TextWrapping = Wpf.TextWrapping.Wrap
        };
        logBorder = WpfHelpers.MakeRoundedBorder(
            child: logText,
            cornerRadius: 8,
            background: WpfHelpers.HexBrush("#4D000000"),
            borderBrush: WpfHelpers.HexBrush("#14FFFFFF"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(8, 6, 8, 6));
        logBorder.Visibility = Wpf.Visibility.Collapsed;
        body.Children.Add(logBorder);

        var expander = MakeDarkExpander("More Settings & Activity Log", body);
        return WpfHelpers.MakeRoundedBorder(
            child: expander,
            cornerRadius: 12,
            background: WpfHelpers.SurfaceCardBrush,
            borderBrush: WpfHelpers.HexBrush("#16FFFFFF"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(12, 9, 12, 9));
    }

    private static WpfControls.StackPanel BuildThingsToTry()
    {
        var stack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        foreach (var example in ThingsToTry.Examples)
            stack.Children.Add(MakeTextRow($"\u201C{example.Phrase}\u201D", example.Note));
        stack.Children.Add(MakeNote(ThingsToTry.HowToStop(seesInput: true)));
        return stack;
    }

    /// <summary>Version, links, and the work of others that is in Benson. The licence button opens its text.</summary>
    private WpfControls.StackPanel BuildAbout()
    {
        var stack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        stack.Children.Add(MakeTextRow($"Benson {_versionString} for Windows", AboutBenson.Tagline));
        stack.Children.Add(MakeTextRow(AboutBenson.WhatIsNew(_versionString), AboutBenson.WhatIsNewDetail, "Show", () => News?.ShowAgain(_versionString)));
        foreach (var link in AboutBenson.Links)
            stack.Children.Add(MakeTextRow(link.Title, link.Detail, "Open", () => WpfHelpers.OpenInBrowser(link, _appState), link.Url));
        stack.Children.Add(WpfHelpers.MakeDivider(8));
        stack.Children.Add(MakeNote("Credits and licences"));
        foreach (var credit in AboutBenson.Credits(isLinux: false))
        {
            string? text = AboutBenson.LicencePath(credit);
            stack.Children.Add(MakeTextRow(credit.Name, credit.Detail, credit.Licence, text is null ? null : () => _tools.OpenFileInDefaultEditor(text), text is null ? null : "Read the licence"));
        }
        return stack;
    }

    private static WpfControls.TextBlock MakeNote(string text) => new()
    {
        Text = text,
        FontSize = 10.5,
        Foreground = WpfHelpers.TextSecondaryBrush,
        TextWrapping = Wpf.TextWrapping.Wrap,
        Margin = new Wpf.Thickness(0, 2, 0, 6)
    };

    /// <summary>A line with a small one under it, and on the right a button, or plain text when there is nothing to press.</summary>
    private static WpfControls.Grid MakeTextRow(string title, string detail, string? side = null, Action? onPress = null, string? toolTip = null)
    {
        var row = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 6) };
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var texts = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical, Margin = new Wpf.Thickness(0, 0, 10, 0) };
        texts.Children.Add(new WpfControls.TextBlock { Text = title, FontSize = 11.8, TextWrapping = Wpf.TextWrapping.Wrap });
        texts.Children.Add(new WpfControls.TextBlock { Text = detail, FontSize = 10, Foreground = WpfHelpers.TextMutedBrush, TextWrapping = Wpf.TextWrapping.Wrap });
        row.Children.Add(texts);
        if (side is null) return row;
        Wpf.FrameworkElement end;
        if (onPress is null)
        {
            end = new WpfControls.TextBlock { Text = side, FontSize = 10.5, Foreground = WpfHelpers.TextSecondaryBrush, VerticalAlignment = Wpf.VerticalAlignment.Center };
        }
        else
        {
            var button = WpfHelpers.MakeModernButton(side, onPress, cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 10.5, toolTip: toolTip);
            button.VerticalAlignment = Wpf.VerticalAlignment.Center;
            WpfAutomation.AutomationProperties.SetName(button, $"{title}: {side}");
            end = button;
        }
        WpfControls.Grid.SetColumn(end, 1);
        row.Children.Add(end);
        return row;
    }

    // MARK: - Actions

    private void ApplyLaunchAtLogin(bool enable)
    {
        try
        {
            LaunchAtLogin.Set(enable);
            _launchAtLoginSubtitle.Text = $"Start {AssistantName.Current} automatically when you sign in to Windows";
            _launchAtLoginSubtitle.Foreground = WpfHelpers.TextMutedBrush;
        }
        catch (Exception ex)
        {
            _launchAtLoginSubtitle.Text = $"Could not update startup setting: {ex.Message}";
            _launchAtLoginSubtitle.Foreground = WpfHelpers.AccentAmberBrush;
            bool prev = _isSyncing;
            _isSyncing = true;
            try { _launchAtLoginToggle.IsChecked = LaunchAtLogin.IsEnabled; }
            finally { _isSyncing = prev; }
        }
    }

    /// <summary>The person's own phrases: they are made by saying them, and changed in their file.</summary>
    private void AddVoiceShortcuts(WpfControls.Panel body)
    {
        body.Children.Add(new WpfControls.TextBlock { Text = VoiceShortcutStore.Title, FontSize = 11.8 });
        var detail = new WpfControls.TextBlock
        {
            Text = VoiceShortcutStore.Detail,
            FontSize = 10,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 1, 0, 0)
        };
        body.Children.Add(detail);
        var open = WpfHelpers.MakeModernButton("Open shortcuts.md", () => _voiceShortcuts.OpenInDefaultEditor(_tools), cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11);
        open.Margin = new Wpf.Thickness(0, 0, 4, 0);
        var clear = WpfHelpers.MakeModernButton("Clear", () =>
        {
            _voiceShortcuts.Clear();
            detail.Text = VoiceShortcutStore.Cleared;
            FlashLater(2000, () => detail.Text = VoiceShortcutStore.Detail);
        }, cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11, isDestructive: true);
        WpfAutomation.AutomationProperties.SetName(clear, "Clear voice shortcuts");
        body.Children.Add(new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Horizontal,
            Margin = new Wpf.Thickness(0, 5, 0, 8),
            Children = { open, clear }
        });
    }

    /// <summary>What Benson calls the person, and its personality. Both empty unless chosen.</summary>
    private void AddHowBensonTalks(WpfControls.Panel body)
    {
        static WpfControls.Grid Row(string title, string detail)
        {
            var row = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
            row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
            var words = new WpfControls.StackPanel { Margin = new Wpf.Thickness(0, 0, 8, 0) };
            words.Children.Add(new WpfControls.TextBlock { Text = title, FontSize = 12 });
            words.Children.Add(new WpfControls.TextBlock { Text = detail, FontSize = 10, Foreground = WpfHelpers.TextMutedBrush, TextWrapping = Wpf.TextWrapping.Wrap });
            row.Children.Add(words);
            return row;
        }

        var nameRow = Row($"What {AssistantName.Current} calls you", "Your name, \"sir\", \"boss\", anything.");
        var (nameContainer, nameBox, _) = WpfHelpers.MakeDarkTextBox("Nothing", _appState.CallMe, width: 124);
        nameBox.MaxLength = Personas.LongestName;
        System.Windows.Automation.AutomationProperties.SetName(nameBox, $"What {AssistantName.Current} calls you");
        nameBox.LostKeyboardFocus += (_, _) => { _appState.CallMe = nameBox.Text; nameBox.Text = _appState.CallMe; };
        nameBox.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { _appState.CallMe = nameBox.Text; e.Handled = true; } };
        _callMeBox = nameBox;
        WpfControls.Grid.SetColumn(nameContainer, 2);
        nameRow.Children.Add(nameContainer);
        body.Children.Add(nameRow);

        var personaRow = Row("Personality", $"Changes only how replies are worded, never what {AssistantName.Current} does or asks. Sent to your AI model with each request.");
        var open = WpfHelpers.MakeModernButton("Open", () => new PersonaFile().OpenInDefaultEditor(_tools), cornerRadius: 6, padding: new Wpf.Thickness(8, 3, 8, 3), fontSize: 11);
        open.Margin = new Wpf.Thickness(6, 0, 4, 0);
        open.ToolTip = "Open persona.md";
        open.Visibility = _appState.Persona == Persona.Own ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        var combo = WpfHelpers.MakeDarkComboBox();
        combo.Width = 124;
        foreach (var persona in Personas.All)
            combo.Items.Add(new WpfControls.ComboBoxItem { Content = persona.DisplayName(), Tag = persona, ToolTip = persona.Style() });
        SelectComboByTag(combo, _appState.Persona);
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is not WpfControls.ComboBoxItem { Tag: Persona persona }) return;
            open.Visibility = persona == Persona.Own ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            if (!_isSyncing) _appState.Persona = persona;
        };
        _personaCombo = combo;
        WpfControls.Grid.SetColumn(open, 1);
        WpfControls.Grid.SetColumn(combo, 2);
        personaRow.Children.Add(open);
        personaRow.Children.Add(combo);
        body.Children.Add(personaRow);
    }

    private void CommitWakeWord()
    {
        var v = (_wakeWordBox.Text ?? string.Empty).Trim();
        _appState.WakeWord = string.IsNullOrEmpty(v) ? "benson" : v;
        if (_wakeWordBox.Text != _appState.WakeWord)
            _wakeWordBox.Text = _appState.WakeWord;
    }

    private void CommitCdpPort()
    {
        if (int.TryParse(_cdpPortBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
            _appState.CdpPort = Math.Clamp(port, 1024, 65535);
        _cdpPortBox.Text = _appState.CdpPort.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Adds an app or a site to the hidden list; a web address is kept as its host ("online.mybank.com").</summary>
    private void AddBlockedApp()
    {
        var raw = (_addBlockedAppBox.Text ?? string.Empty).Trim();
        if (raw.Length == 0) return;
        var stored = _appState.AddExcludedEntry(raw);
        if (stored is not null)
        {
            _vision.UpdateExcludedApps(_appState.ExcludedAppNameSet());
            bool isSite = SensitiveSites.SiteHostFromEntry(stored) is not null;
            _blockedAppsNote.Text = isSite
                ? $"Added the site {stored}. {AssistantName.Current} leaves any browser tab on it alone."
                : $"Added {stored}.";
            _blockedAppsNote.Visibility = Wpf.Visibility.Visible;
            FlashLater(4000, () => _blockedAppsNote.Visibility = Wpf.Visibility.Collapsed);
        }
        _addBlockedAppBox.Text = string.Empty;
    }

    private void RemoveBlockedApp(string name)
    {
        _appState.RemoveExcludedEntry(name);
        _vision.UpdateExcludedApps(_appState.ExcludedAppNameSet());
    }

    private void RebuildBlockedAppsChips()
    {
        _blockedAppsWrap.Children.Clear();
        foreach (var app in _appState.ExcludedEntries())
        {
            var captured = app;
            var row = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, VerticalAlignment = Wpf.VerticalAlignment.Center };
            row.Children.Add(new WpfControls.TextBlock
            {
                Text = captured,
                FontSize = 10.5,
                FontWeight = Wpf.FontWeights.Medium,
                Foreground = WpfHelpers.TextPrimaryBrush,
                VerticalAlignment = Wpf.VerticalAlignment.Center
            });
            var rmBtn = WpfHelpers.MakeModernButton(
                content: "\u00D7",
                onClick: () => RemoveBlockedApp(captured),
                cornerRadius: 6,
                padding: new Wpf.Thickness(4, 0, 2, 0),
                background: WpfHelpers.TransparentBrush,
                hoverBackground: WpfHelpers.HexBrush("#26FFFFFF"),
                foreground: WpfHelpers.TextSecondaryBrush,
                borderBrush: WpfHelpers.TransparentBrush,
                fontSize: 12);
            row.Children.Add(rmBtn);

            var chip = WpfHelpers.MakeRoundedBorder(
                child: row,
                cornerRadius: 9,
                background: WpfHelpers.HexBrush("#18FFFFFF"),
                padding: new Wpf.Thickness(7, 2, 4, 2));
            chip.Margin = new Wpf.Thickness(0, 0, 5, 5);
            _blockedAppsWrap.Children.Add(chip);
        }
    }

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
                    cornerRadius: 6, padding: new Wpf.Thickness(7, 2, 7, 2), fontSize: 10, toolTip: EndpointModels.PickAVisionModel);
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
                Content = "System Default",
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

    private void SyncMicFailureBanner()
    {
        string? detail = null;
        try { detail = _getMicFailureDetail?.Invoke(); } catch { }
        if (!string.IsNullOrWhiteSpace(detail))
        {
            _micFailureText.Text = detail.Trim();
            _micFailureBanner.Visibility = Wpf.Visibility.Visible;
        }
        else
        {
            _micFailureBanner.Visibility = Wpf.Visibility.Collapsed;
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
            _appState.DeepSeekModelId);

        var perms = _appState.Permissions;
        var build = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.5.8";
        var activeModel = provider switch
        {
            LLMProviderChoice.OpenAI => _appState.OpenAIFastModel,
            LLMProviderChoice.ChatGPT => _appState.ChatGPTModelId,
            LLMProviderChoice.OpenRouter => _appState.OpenRouterModelId,
            LLMProviderChoice.DeepSeek => _appState.DeepSeekModelId,
            LLMProviderChoice.Custom => string.IsNullOrWhiteSpace(_appState.CustomModelId) ? "(unset)" : _appState.CustomModelId,
            _ => _appState.AnthropicFastModel
        };

        var settingsRows = new List<(string Key, string Value)>
        {
            ("provider", $"{provider} ({readiness})"),
            ("effort", _appState.ReasoningEffort.DisplayName()),
            ("speech", _appState.UsesSystemSpeechForCommands
                ? $"earlybird + windows speech ({_appState.SpeechPlan.PrimaryLanguage})"
                : _appState.SttMode == STTProviderMode.WindowsLocal ? "windows speech" : $"earlybird + {_appState.ParakeetModelChoice.ShortName().ToLowerInvariant()}"),
            ("voice_reply", _appState.VoiceReplyChoice.ToString()),
            ("listening_enabled", _appState.ListeningEnabled ? "on" : "off"),
            ("paused_for_lock", _appState.IsListeningPausedForLock ? "yes" : "no"),
            ("mic_selection", string.IsNullOrWhiteSpace(_appState.SelectedAudioInputDeviceId) ? "system_default" : "custom_device"),
            ("background_mode", _appState.BackgroundModeEnabled ? "on" : "off"),
            ("confirm_risky_actions", _appState.RequireVoiceConfirmation ? "on" : "off"),
            ("hidden_sites", SensitiveSites.UserSites(_appState.ExcludedEntries()).Count.ToString(CultureInfo.InvariantCulture)),
            ("browser_hidden_for_site", SensitiveSiteGuard.Shared.HiddenBrowsers.Count > 0 ? "yes" : "no"),
            ("openai_terra_vision", _appState.UseOpenAITerraForVision ? "on" : "off"),
            ("anthropic_web_search", _appState.EnableAnthropicWebSearch ? "on" : "off"),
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
    private WpfControls.StackPanel MakeSignInPanel()
    {
        _signInBtn = WpfHelpers.MakeModernButton(OpenRouterSignIn.Title, () => _ = SignInAsync(), cornerRadius: 6, padding: new Wpf.Thickness(10, 4.5, 10, 4.5), fontSize: 11.5, isPrimary: true);
        _signInCancelBtn = WpfHelpers.MakeModernButton("Cancel", _signIn.Cancel, cornerRadius: 6, padding: new Wpf.Thickness(8, 4.5, 8, 4.5), fontSize: 11);
        _signInCancelBtn.Margin = new Wpf.Thickness(6, 0, 0, 0);
        _signInNote = new WpfControls.TextBlock { FontSize = 10.5, TextWrapping = Wpf.TextWrapping.Wrap, Margin = new Wpf.Thickness(0, 4, 0, 8) };
        var buttons = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, Children = { _signInBtn, _signInCancelBtn } };
        return new WpfControls.StackPanel { Children = { buttons, _signInNote } };
    }

    /// <summary>The button stands there until there is a key.</summary>
    private void SyncSignIn()
    {
        if (_signInPanel is null || _signInBtn is null || _signInCancelBtn is null || _signInNote is null) return;
        bool waiting = _signIn.IsWaiting;
        _signInPanel.Visibility = _appState.HasOpenRouterKey ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        _signInBtn.Content = waiting ? OpenRouterSignIn.Waiting : OpenRouterSignIn.Title;
        _signInBtn.IsEnabled = !waiting;
        _signInCancelBtn.Visibility = waiting ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        _signInNote.Text = _signIn.Note;
        _signInNote.Foreground = _signIn.Problem is null ? WpfHelpers.TextMutedBrush : WpfHelpers.AccentAmberBrush;
    }

    private async Task SignInAsync()
    {
        CancelKeyValidation(clearStatus: true);
        _openRouterKeyRow.Box.Clear();
        if (!await _signIn.StartAsync() || _disposed) return;
        // This window hides when the browser comes in front, so it comes back with the good news.
        ShowKeyStatus(OpenRouterSignIn.Done);
        ShowWindow();
    }

    // MARK: - Small Widget Builders

    private sealed record KeyRowControls(
        WpfControls.Grid Row,
        WpfControls.PasswordBox Box,
        WpfControls.TextBlock Placeholder,
        WpfControls.Button SaveBtn,
        WpfControls.Button ClearBtn);

    private KeyRowControls BuildKeyRow(string label, SecretAccount account, string friendlyName)
    {
        var grid = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(78) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        var lbl = new WpfControls.TextBlock
        {
            Text = label,
            FontSize = 11.5,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var (pbCont, pb, ph) = WpfHelpers.MakeDarkPasswordBox("Enter key\u2026", fontSize: 11.5);

        void DoSave()
        {
            var raw = (pb.Password ?? string.Empty).Trim();
            if (raw.Length == 0) return;
            if (_secrets.Save(raw, account))
            {
                pb.Clear();
                _appState.RefreshSecretStatus();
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
            string detail = !ok && _secrets is WindowsCredentialStore winStore && winStore.LastWin32Error != 0
                ? $" (Win32 error {winStore.LastWin32Error})"
                : string.Empty;
            ShowKeyStatus(
                ok ? $"{friendlyName} key removed." : $"Failed to remove {friendlyName} key from Windows Credential Manager{detail}.",
                isError: !ok);
        }

        var saveBtn = WpfHelpers.MakeModernButton("Save", DoSave, cornerRadius: 6, padding: new Wpf.Thickness(8, 3.5, 8, 3.5), fontSize: 11, isPrimary: true);
        saveBtn.Margin = new Wpf.Thickness(5, 0, 0, 0);
        saveBtn.IsEnabled = false;

        var clearBtn = WpfHelpers.MakeModernButton("Clear", DoClear, cornerRadius: 6, padding: new Wpf.Thickness(8, 3.5, 8, 3.5), fontSize: 11, isDestructive: true);
        clearBtn.Margin = new Wpf.Thickness(4, 0, 0, 0);

        pb.PasswordChanged += (_, _) => saveBtn.IsEnabled = !string.IsNullOrWhiteSpace(pb.Password);
        pb.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { DoSave(); e.Handled = true; } };

        WpfControls.Grid.SetColumn(lbl, 0);
        WpfControls.Grid.SetColumn(pbCont, 1);
        WpfControls.Grid.SetColumn(saveBtn, 2);
        WpfControls.Grid.SetColumn(clearBtn, 3);
        grid.Children.Add(lbl);
        grid.Children.Add(pbCont);
        grid.Children.Add(saveBtn);
        grid.Children.Add(clearBtn);

        return new KeyRowControls(grid, pb, ph, saveBtn, clearBtn);
    }

    private static void UpdateKeyRow(KeyRowControls row, bool isSaved, string unsavedPlaceholder)
    {
        row.Placeholder.Text = isSaved ? "Saved \u2022\u2022\u2022\u2022\u2022\u2022\u2022\u2022" : unsavedPlaceholder;
        row.Placeholder.Foreground = isSaved ? WpfHelpers.AccentGreenBrush : WpfHelpers.TextMutedBrush;
        row.ClearBtn.Visibility = isSaved ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
    }

    private sealed record PermPillControls(WpfControls.Button Button, WpfShapes.Ellipse Dot);

    private static PermPillControls BuildPermPill(string title, Action onClick)
    {
        var row = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal, VerticalAlignment = Wpf.VerticalAlignment.Center };
        var dot = new WpfShapes.Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = WpfHelpers.AccentGreenBrush,
            Margin = new Wpf.Thickness(0, 0, 5, 0),
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        row.Children.Add(dot);
        row.Children.Add(new WpfControls.TextBlock
        {
            Text = title,
            FontSize = 11,
            FontWeight = Wpf.FontWeights.Medium,
            Foreground = WpfHelpers.TextPrimaryBrush
        });
        var btn = WpfHelpers.MakeModernButton(row, onClick, cornerRadius: 11, padding: new Wpf.Thickness(9, 4, 9, 4), background: WpfHelpers.HexBrush("#16FFFFFF"), hoverBackground: WpfHelpers.HexBrush("#26FFFFFF"));
        btn.Margin = new Wpf.Thickness(0, 0, 6, 5);
        return new PermPillControls(btn, dot);
    }

    private static void UpdatePermPill(PermPillControls pill, bool ok, string tip)
    {
        pill.Dot.Fill = ok ? WpfHelpers.AccentGreenBrush : WpfHelpers.AccentAmberBrush;
        pill.Button.ToolTip = tip;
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

    internal static WpfControls.Button MakeSegmentButton(string text, Action onClick, double fontSize = 11.2)
    {
        return WpfHelpers.MakeModernButton(
            content: text,
            onClick: onClick,
            cornerRadius: 6,
            padding: new Wpf.Thickness(4, 3.5, 4, 3.5),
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
        }, cornerRadius: 6, padding: new Wpf.Thickness(8, 2.5, 8, 2.5), fontSize: 10.5, toolTip: preset.Tip);
        btn.Margin = new Wpf.Thickness(0, 0, 4, 4);
        return btn;
    }

    private static void ApplyPresetStyle(WpfControls.Button btn, bool selected)
    {
        btn.Background = selected ? WpfHelpers.AccentBlueTintBrush : WpfHelpers.HexBrush("#1CFFFFFF");
        btn.Foreground = selected ? WpfHelpers.HexBrush("#FF80CCFF") : WpfHelpers.TextPrimaryBrush;
    }

    private static (Wpf.FrameworkElement Row, WpfControls.TextBlock Value) SpentRow(string title, string detail)
    {
        var row = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 8, 0, 0) };
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var words = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical };
        words.Children.Add(new WpfControls.TextBlock { Text = title, FontSize = 12 });
        words.Children.Add(new WpfControls.TextBlock { Text = detail, FontSize = 10, Foreground = WpfHelpers.TextMutedBrush, TextWrapping = Wpf.TextWrapping.Wrap });
        var value = new WpfControls.TextBlock
        {
            FontSize = 12, Foreground = WpfHelpers.TextMutedBrush, TextAlignment = Wpf.TextAlignment.Right,
            VerticalAlignment = Wpf.VerticalAlignment.Center, Margin = new Wpf.Thickness(12, 0, 0, 0)
        };
        WpfControls.Grid.SetColumn(value, 1);
        row.Children.Add(words);
        row.Children.Add(value);
        return (row, value);
    }

    private void ShowSpending()
    {
        if (_spentText is null || _providerText is null || _providerRow is null) return;
        _spentText.Text = $"30 days {_appState.MonthlyUsageStats.FormattedCost}\n90 days {_appState.CostOf90Days}";
        _providerText.Text = _appState.CostByProvider;
        _providerRow.Visibility = _providerText.Text.Length > 0 ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
    }

    private static (WpfControls.Grid Row, WpfControls.CheckBox Toggle, WpfControls.TextBlock? Subtitle) MakeToggleRow(
        string title,
        string? subtitle,
        bool initial,
        Action<bool> onChanged)
    {
        var grid = new WpfControls.Grid();
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        WpfControls.TextBlock? subTb = null;
        if (!string.IsNullOrEmpty(subtitle))
        {
            var stack = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Vertical, VerticalAlignment = Wpf.VerticalAlignment.Center, Margin = new Wpf.Thickness(0, 0, 10, 0) };
            stack.Children.Add(new WpfControls.TextBlock { Text = title, FontSize = 11.8, TextWrapping = Wpf.TextWrapping.Wrap });
            subTb = new WpfControls.TextBlock { Text = subtitle, FontSize = 10, Foreground = WpfHelpers.TextMutedBrush, TextWrapping = Wpf.TextWrapping.Wrap, Margin = new Wpf.Thickness(0, 1, 0, 0) };
            stack.Children.Add(subTb);
            WpfControls.Grid.SetColumn(stack, 0);
            grid.Children.Add(stack);
        }
        else
        {
            var tb = new WpfControls.TextBlock { Text = title, FontSize = 11.8, VerticalAlignment = Wpf.VerticalAlignment.Center, TextWrapping = Wpf.TextWrapping.Wrap, Margin = new Wpf.Thickness(0, 0, 10, 0) };
            WpfControls.Grid.SetColumn(tb, 0);
            grid.Children.Add(tb);
        }

        var toggle = WpfHelpers.MakeDarkToggle(initial, onChanged);
        WpfControls.Grid.SetColumn(toggle, 1);
        grid.Children.Add(toggle);
        return (grid, toggle, subTb);
    }

    private static (WpfControls.Grid Row, WpfControls.TextBox Box) MakeLabeledTextField(
        string label,
        string placeholder,
        string initial,
        Action<string> onCommit)
    {
        var grid = new WpfControls.Grid();
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(78) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.Children.Add(new WpfControls.TextBlock { Text = label, FontSize = 11.5, VerticalAlignment = Wpf.VerticalAlignment.Center });
        var (cont, tb, _) = WpfHelpers.MakeDarkTextBox(placeholder, initial, fontSize: 11.5);
        tb.LostKeyboardFocus += (_, _) => onCommit((tb.Text ?? string.Empty).Trim());
        tb.KeyDown += (_, e) => { if (e.Key == WpfInput.Key.Enter) { onCommit((tb.Text ?? string.Empty).Trim()); e.Handled = true; } };
        WpfControls.Grid.SetColumn(cont, 1);
        grid.Children.Add(cont);
        return (grid, tb);
    }

    private static (WpfControls.Grid Row, WpfControls.ComboBox Combo) MakeLabeledCombo(
        string label,
        IEnumerable<(object Value, string Display)> items,
        Action<object> onSelected)
    {
        var grid = new WpfControls.Grid();
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(88) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.Children.Add(new WpfControls.TextBlock { Text = label, FontSize = 11.5, VerticalAlignment = Wpf.VerticalAlignment.Center });
        var combo = WpfHelpers.MakeDarkComboBox();
        foreach (var (val, display) in items)
            combo.Items.Add(new WpfControls.ComboBoxItem { Content = display, Tag = val });
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is WpfControls.ComboBoxItem { Tag: { } tag })
                onSelected(tag);
        };
        WpfControls.Grid.SetColumn(combo, 1);
        grid.Children.Add(combo);
        return (grid, combo);
    }

    private sealed record ShortcutControls(WpfControls.Button Keys, WpfControls.Button Remove, WpfControls.Button Usual, WpfControls.TextBlock Note);

    /// <summary>A shortcut the user can set: click the button, press the keys. The cross removes it, the arrow brings back the usual one.</summary>
    private WpfControls.StackPanel MakeShortcutRow(ShortcutUse use, string title, string detail)
    {
        var grid = new WpfControls.Grid { ToolTip = detail };
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(88) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        grid.Children.Add(new WpfControls.TextBlock { Text = title, FontSize = 11.5, TextWrapping = Wpf.TextWrapping.Wrap, Margin = new Wpf.Thickness(0, 0, 6, 0), VerticalAlignment = Wpf.VerticalAlignment.Center });

        var keys = WpfHelpers.MakeModernButton(string.Empty, () => _recorder.Toggle(use), cornerRadius: 6, padding: new Wpf.Thickness(8, 4, 8, 4), fontSize: 11.5);
        keys.HorizontalAlignment = Wpf.HorizontalAlignment.Stretch;
        WpfControls.Grid.SetColumn(keys, 1);
        var remove = WpfHelpers.MakeModernButton("\u00D7", () => _recorder.Set(use, null), cornerRadius: 6, padding: new Wpf.Thickness(7, 4, 7, 4), fontSize: 11.5, toolTip: "No key for this");
        remove.Margin = new Wpf.Thickness(4, 0, 0, 0);
        WpfControls.Grid.SetColumn(remove, 2);
        var usual = WpfHelpers.MakeModernButton("\u21BA", () =>
        {
            if (KeyCombo.Standard(use) is { } standard) _recorder.Choose(use, standard);
        }, cornerRadius: 6, padding: new Wpf.Thickness(7, 4, 7, 4), fontSize: 11.5, toolTip: $"Back to {KeyCombo.Standard(use)?.Name}");
        usual.Margin = new Wpf.Thickness(4, 0, 0, 0);
        WpfControls.Grid.SetColumn(usual, 3);
        System.Windows.Automation.AutomationProperties.SetName(remove, $"{title}: remove the shortcut");
        System.Windows.Automation.AutomationProperties.SetName(usual, $"{title}: back to the usual shortcut");
        grid.Children.Add(keys);
        grid.Children.Add(remove);
        grid.Children.Add(usual);

        var note = new WpfControls.TextBlock { FontSize = 10.5, TextWrapping = Wpf.TextWrapping.Wrap, Margin = new Wpf.Thickness(88, 4, 0, 0) };
        _shortcutRows[use] = new ShortcutControls(keys, remove, usual, note);
        return new WpfControls.StackPanel { Margin = new Wpf.Thickness(0, 0, 0, 6), Children = { grid, note } };
    }

    private void SyncShortcuts()
    {
        foreach (var (use, row) in _shortcutRows)
        {
            var combo = _appState.KeysFor(use);
            row.Keys.Content = _recorder.ButtonText(use);
            row.Keys.Foreground = _recorder.Recording == use || combo is null ? WpfHelpers.TextSecondaryBrush : WpfHelpers.TextPrimaryBrush;
            System.Windows.Automation.AutomationProperties.SetName(row.Keys, $"{KeyCombo.Label(use)}: {combo?.Name ?? "none"}. Click, then press the new keys");
            row.Remove.Visibility = combo is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
            row.Usual.Visibility = combo == KeyCombo.Standard(use) ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
            var (text, isProblem) = _recorder.NoteFor(use);
            row.Note.Text = text ?? string.Empty;
            row.Note.Foreground = isProblem ? WpfHelpers.AccentAmberBrush : WpfHelpers.TextMutedBrush;
            row.Note.Visibility = text is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
        }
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
        var title = new WpfControls.TextBlock
        {
            Text = headerText,
            FontSize = 12,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.TextSecondaryBrush,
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

    private static WpfControls.Border MakeAdvSubGroup(string title, WpfControls.StackPanel content)
    {
        content.Margin = new Wpf.Thickness(0, 7, 0, 1);
        var exp = MakeDarkExpander(title, content);
        var border = WpfHelpers.MakeRoundedBorder(
            child: exp,
            cornerRadius: 9,
            background: WpfHelpers.HexBrush("#0AFFFFFF"),
            borderBrush: WpfHelpers.HexBrush("#12FFFFFF"),
            borderThickness: 0.75,
            padding: new Wpf.Thickness(9, 6, 9, 6));
        border.Margin = new Wpf.Thickness(0, 0, 0, 6);
        return border;
    }

    private (WpfControls.Border Banner, WpfControls.TextBlock Title, WpfControls.TextBlock Detail, WpfControls.Button Button) BuildUpdateBanner()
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
        var title = new WpfControls.TextBlock { FontSize = 11.5, FontWeight = Wpf.FontWeights.Medium, Foreground = WpfHelpers.TextPrimaryBrush };
        var detail = new WpfControls.TextBlock { FontSize = 10, Foreground = WpfHelpers.TextSecondaryBrush, TextWrapping = Wpf.TextWrapping.Wrap };
        var label = new WpfControls.StackPanel { VerticalAlignment = Wpf.VerticalAlignment.Center, Children = { title, detail } };
        var btn = WpfHelpers.MakeModernButton(
            UpdateText.UpdateNow,
            () => { if (_appState.AvailableUpdateTag is { } tag) _ = News?.UpdateAsync(tag); },
            cornerRadius: 6,
            padding: new Wpf.Thickness(8, 2.5, 8, 2.5),
            fontSize: 10.5,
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
            padding: new Wpf.Thickness(10, 6, 10, 6));
        return (border, title, detail, btn);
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
