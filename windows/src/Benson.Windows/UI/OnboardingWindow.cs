using System.ComponentModel;
using System.Diagnostics;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;
using WpfInput = System.Windows.Input;
using WpfMedia = System.Windows.Media;
using WpfShapes = System.Windows.Shapes;

namespace Benson.Windows.UI;

/// <summary>
/// Compact first-run and required voice-pack setup window for Benson on Windows.
/// Matches the neutral dark aesthetic and installs Silero VAD + Parakeet before first use. Speech recognition
/// picks itself: the voice pack follows the person's languages, and Windows Speech takes commands in a language
/// the voice pack does not cover.
/// </summary>
internal sealed class OnboardingWindow : Wpf.Window
{
    internal static readonly WpfMedia.SolidColorBrush BgBrush = WpfHelpers.HexBrush("#FF0E0E0E");
    private static readonly WpfMedia.SolidColorBrush CardBrush = WpfHelpers.HexBrush("#FF181818");
    internal static readonly WpfMedia.SolidColorBrush CardBorderBrush = WpfHelpers.HexBrush("#1AFFFFFF");
    private static readonly WpfMedia.SolidColorBrush SegmentTrackBrush = WpfHelpers.HexBrush("#14FFFFFF");
    private static readonly WpfMedia.SolidColorBrush SegmentActiveBrush = WpfHelpers.HexBrush("#FF2E2E2E");
    private static readonly WpfMedia.SolidColorBrush PrimaryBgBrush = WpfHelpers.HexBrush("#FFFFFFFF");
    private static readonly WpfMedia.SolidColorBrush PrimaryHoverBrush = WpfHelpers.HexBrush("#FFE6E6E6");
    private static readonly WpfMedia.SolidColorBrush PrimaryFgBrush = WpfHelpers.HexBrush("#FF0E0E0E");
    private static readonly WpfMedia.SolidColorBrush MutedBgBrush = WpfHelpers.HexBrush("#22FFFFFF");
    private static readonly WpfMedia.SolidColorBrush MutedFgBrush = WpfHelpers.HexBrush("#D6FFFFFF");
    private static readonly WpfMedia.SolidColorBrush DotActiveBrush = WpfHelpers.HexBrush("#E6FFFFFF");
    private static readonly WpfMedia.SolidColorBrush DotInactiveBrush = WpfHelpers.HexBrush("#2EFFFFFF");

    private readonly AppState _state;
    private readonly ISecretStore _secrets;
    private readonly Func<Task> _onDownloadParakeet;
    private readonly Func<Task> _onDownloadSileroVad;
    private readonly Action _onRefreshPermissions;
    private readonly OpenRouterSignIn _signIn;
    private readonly BensonProAccount _pro;
    private readonly ChatGPTSignIn _chatGPT;
    private readonly int _initialStep;
    /// <summary>What the "Launch at login" switch shows. Finish Setup applies it.</summary>
    private bool _launchAtLogin;

    private readonly WpfControls.StackPanel _dotsPanel;
    private readonly WpfShapes.Ellipse[] _dots;
    private readonly WpfControls.ContentControl _bodyHost;

    // Step state (0=welcome, 1=provider, 2=updates, 3=voice pack, 4=done)
    private const int UpdatesStep = 2;
    private const int VoiceStep = 3;
    private const int DoneStep = 4;
    /// <summary>The steps with a dot. The question about updates is asked once, and only where Benson can update itself.</summary>
    private readonly int[] _dottedSteps;
    private int AfterProviderStep => _dottedSteps.Contains(UpdatesStep) && _state.ShouldAskAboutUpdates ? UpdatesStep : VoiceStep;
    private int _step;
    private LLMProviderChoice _provider;
    private string _pendingApiKey = string.Empty;
    private string _localUrl;
    private string _localModel;
    private string? _keyError;
    private bool _allowContinueDespiteKeyProblem;
    private bool _isValidatingKey;
    private int _validationGeneration;
    private CancellationTokenSource? _validationCts;

    private bool _isDownloading;
    private bool _downloadFailed;
    private string? _downloadError;
    private bool _closed;
    private WpfControls.TextBlock? _donePendingText;

    // Live-updated controls on step 1
    private readonly List<WpfControls.Button> _providerTabBtns = [];
    private WpfControls.PasswordBox? _providerKeyBox;
    private WpfControls.TextBlock? _providerErrorText;
    private WpfControls.Button? _providerPrimaryBtn;
    private WpfControls.Button? _providerBackBtn;
    private WpfControls.Button? _signInBtn;
    private WpfControls.Button? _signInCancelBtn;
    private WpfControls.TextBlock? _signInNote;
    private WpfControls.Button? _anotherAccountBtn;
    private WpfControls.TextBlock? _chatGPTConnected;

    // Live-updated controls on step 2 (avoid rebuilding TextBox/PasswordBox on every PropertyChanged)
    private WpfControls.TextBlock? _sileroBadge;
    private WpfControls.TextBlock? _parakeetBadge;
    private WpfControls.TextBlock? _parakeetDetail;
    private WpfControls.ProgressBar? _voiceProgressBar;
    private WpfControls.TextBlock? _downloadErrorText;
    private WpfControls.Button? _voicePrimaryBtn;
    private WpfControls.Button? _voiceBackBtn;
    private WpfControls.Button? _voiceFallbackBtn;
    private WpfControls.TextBlock? _micStatusText;

    public OnboardingWindow(
        AppState state,
        ISecretStore secrets,
        Func<Task> onDownloadParakeet,
        Func<Task> onDownloadSileroVad,
        Action onRefreshPermissions,
        int startStep = 0)
    {
        _state = state;
        _secrets = secrets;
        _onDownloadParakeet = onDownloadParakeet;
        _onDownloadSileroVad = onDownloadSileroVad;
        _onRefreshPermissions = onRefreshPermissions;
        _initialStep = Math.Clamp(startStep, 0, VoiceStep);
        _launchAtLogin = LaunchAtLoginSetup.StartsOn(LaunchAtLogin.IsEnabled, _state.HasCompletedOnboarding);
        _dottedSteps = _state.ShouldAskAboutUpdates ? [1, UpdatesStep, VoiceStep] : [1, VoiceStep];
        _dots = new WpfShapes.Ellipse[_dottedSteps.Length];
        _step = _initialStep;

        _signIn = new OpenRouterSignIn(_state, _secrets, WpfHelpers.OpenInBrowser);
        _signIn.Changed += () =>
        {
            if (!_closed && _step == 1) RefreshProviderStepVisuals();
        };
        _pro = new BensonProAccount(_state, _secrets, WpfHelpers.OpenInBrowser);
        _pro.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            if (!_closed && _step == 1) RefreshProviderStepVisuals();
        });
        _chatGPT = new ChatGPTSignIn(_state, WpfHelpers.OpenInBrowser);
        _chatGPT.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            if (!_closed && _step == 1) RefreshProviderStepVisuals();
        });
        _provider = OpenRouterSignIn.FirstShown(_state).Listed();
        bool isLocal = CustomOpenAIClient.ResolvedEndpointUrl(_state.CustomBaseUrl) is { } uri &&
                       CustomOpenAIClient.IsLocalEndpoint(uri);
        _localUrl = isLocal ? _state.CustomBaseUrl : "http://127.0.0.1:11434/v1";
        _localModel = isLocal && !string.IsNullOrWhiteSpace(_state.CustomModelId)
            ? _state.CustomModelId
            : "qwen2.5vl:7b";

        Title = "Benson Setup";
        Width = 460;
        Height = 552;
        WindowStartupLocation = Wpf.WindowStartupLocation.CenterScreen;
        AllowsTransparency = true;
        WindowStyle = Wpf.WindowStyle.None;
        Background = WpfHelpers.TransparentBrush;
        ResizeMode = Wpf.ResizeMode.NoResize;
        ShowInTaskbar = true;
        FontFamily = WpfHelpers.UiFont;
        Foreground = WpfHelpers.TextPrimaryBrush;

        WpfHelpers.SetStealthExcludeFromCapture(this, true);

        var rootGrid = new WpfControls.Grid();
        rootGrid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = Wpf.GridLength.Auto });
        rootGrid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });

        // Top bar (progress dots + close button)
        var topBar = new WpfControls.Grid { Height = 26, Margin = new Wpf.Thickness(0, 0, 0, 4) };
        topBar.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(28) });
        topBar.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(28) });

        _dotsPanel = new WpfControls.StackPanel
        {
            Orientation = WpfControls.Orientation.Horizontal,
            HorizontalAlignment = Wpf.HorizontalAlignment.Center,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        for (int i = 0; i < _dots.Length; i++)
        {
            var dot = new WpfShapes.Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = DotInactiveBrush,
                Margin = new Wpf.Thickness(3.5, 0, 3.5, 0)
            };
            _dots[i] = dot;
            _dotsPanel.Children.Add(dot);
        }
        WpfControls.Grid.SetColumn(_dotsPanel, 1);
        topBar.Children.Add(_dotsPanel);

        var closeBtn = WpfHelpers.MakeModernButton(
            content: "\u00D7",
            onClick: Close,
            cornerRadius: 12,
            padding: new Wpf.Thickness(0),
            background: WpfHelpers.TransparentBrush,
            hoverBackground: WpfHelpers.HexBrush("#1EFFFFFF"),
            foreground: WpfHelpers.TextSecondaryBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            fontSize: 15,
            focusable: false);
        closeBtn.Width = 24;
        closeBtn.Height = 24;
        closeBtn.HorizontalAlignment = Wpf.HorizontalAlignment.Right;
        WpfControls.Grid.SetColumn(closeBtn, 2);
        topBar.Children.Add(closeBtn);

        WpfControls.Grid.SetRow(topBar, 0);
        rootGrid.Children.Add(topBar);

        _bodyHost = new WpfControls.ContentControl
        {
            HorizontalContentAlignment = Wpf.HorizontalAlignment.Stretch,
            VerticalContentAlignment = Wpf.VerticalAlignment.Stretch
        };
        WpfControls.Grid.SetRow(_bodyHost, 1);
        rootGrid.Children.Add(_bodyHost);

        var shell = WpfHelpers.MakeRoundedBorder(
            child: rootGrid,
            cornerRadius: 18,
            background: BgBrush,
            borderBrush: CardBorderBrush,
            borderThickness: 1.0,
            padding: new Wpf.Thickness(28, 14, 28, 26),
            effect: WpfHelpers.MakeShadow(blurRadius: 24, shadowDepth: 8, opacity: 0.48));
        shell.Margin = new Wpf.Thickness(12);
        shell.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton == WpfInput.MouseButton.Left &&
                e.OriginalSource is not WpfControls.TextBox &&
                e.OriginalSource is not WpfControls.PasswordBox)
            {
                try { DragMove(); } catch { }
            }
        };

        Content = shell;
        _state.PropertyChanged += OnStatePropertyChanged;
        Closed += (_, _) =>
        {
            _closed = true;
            CancelKeyValidation();
            _signIn.Cancel();
            _pro.Cancel();
            _chatGPT.Cancel();
            _state.PropertyChanged -= OnStatePropertyChanged;
        };

        RenderStep();
    }

    private void OnStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closed) return;
        if (e.PropertyName is not (nameof(AppState.IsParakeetInstalled)
            or nameof(AppState.IsParakeetDownloading)
            or nameof(AppState.ParakeetStatusNote)
            or nameof(AppState.ParakeetModelChoice)
            or nameof(AppState.IsSileroVadInstalled)
            or nameof(AppState.IsSileroVadDownloading)
            or nameof(AppState.HasOpenAIKey)
            or nameof(AppState.HasOpenRouterKey)
            or nameof(AppState.HasDeepSeekKey)
            or nameof(AppState.HasGeminiKey)
            or nameof(AppState.HasPro)
            or nameof(AppState.HasAnthropicKey)
            or nameof(AppState.HasChatGPTSignIn)
            or nameof(AppState.Permissions)))
        {
            return;
        }

        void Update()
        {
            if (_closed) return;
            if (_step == VoiceStep) RefreshVoiceStepVisuals();
            else if (_step == DoneStep) RefreshDonePendingNote();
        }

        if (Dispatcher.CheckAccess()) Update();
        else Dispatcher.BeginInvoke(Update);
    }

    private void ClearVoiceStepRefs()
    {
        _providerTabBtns.Clear();
        _providerKeyBox = null;
        _providerErrorText = null;
        _providerPrimaryBtn = null;
        _providerBackBtn = null;
        _signInBtn = null;
        _signInCancelBtn = null;
        _signInNote = null;
        _anotherAccountBtn = null;
        _chatGPTConnected = null;
        _sileroBadge = null;
        _parakeetBadge = null;
        _parakeetDetail = null;
        _donePendingText = null;
        _voiceProgressBar = null;
        _downloadErrorText = null;
        _voicePrimaryBtn = null;
        _voiceBackBtn = null;
        _voiceFallbackBtn = null;
        _micStatusText = null;
    }

    private void CancelKeyValidation()
    {
        _validationGeneration++;
        _isValidatingKey = false;
        var cts = _validationCts;
        _validationCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
    }

    private void GoTo(int next)
    {
        _step = next;
        RenderStep();
    }

    private void RenderStep()
    {
        ClearVoiceStepRefs();
        _dotsPanel.Visibility = _initialStep == 0 && _dottedSteps.Contains(_step)
            ? Wpf.Visibility.Visible
            : Wpf.Visibility.Collapsed;
        for (int i = 0; i < _dots.Length; i++)
            _dots[i].Fill = _step >= _dottedSteps[i] ? DotActiveBrush : DotInactiveBrush;

        _bodyHost.Content = _step switch
        {
            0 => BuildWelcomeStep(),
            1 => BuildProviderStep(),
            UpdatesStep => BuildUpdatesStep(),
            VoiceStep => BuildVoicePackStep(),
            _ => BuildDoneStep()
        };
    }

    private Wpf.UIElement BuildUpdatesStep()
    {
        // Shown counts as asked: closing setup here is a no.
        _state.UpdateQuestionAsked = true;
        return BuildUpdateQuestion(yes =>
        {
            _state.UpdatesAutomatically = yes;
            GoTo(VoiceStep);
        }, markMargin: 22);
    }

    /// <summary>The switch for automatic updates, for this window and for <see cref="UpdateQuestionWindow"/>. It starts on, and counts with "Continue".</summary>
    internal static WpfControls.Grid BuildUpdateQuestion(Action<bool> onAnswer, double markMargin)
    {
        var grid = new WpfControls.Grid();
        grid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = Wpf.GridLength.Auto });

        var center = new WpfControls.StackPanel { VerticalAlignment = Wpf.VerticalAlignment.Center };
        var mark = new WpfControls.Grid { HorizontalAlignment = Wpf.HorizontalAlignment.Center, Margin = new Wpf.Thickness(0, 0, 0, markMargin) };
        mark.Children.Add(new BensonMarkView(72, BensonMark.Figure.None));
        mark.Children.Add(new WpfControls.TextBlock
        {
            Text = "\u2191",
            FontSize = 28,
            FontWeight = Wpf.FontWeights.Bold,
            Foreground = WpfHelpers.WhiteBrush,
            HorizontalAlignment = Wpf.HorizontalAlignment.Center,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        center.Children.Add(mark);
        center.Children.Add(new WpfControls.TextBlock
        {
            Text = UpdateText.Question,
            FontFamily = WpfHelpers.DisplayFont,
            FontSize = 22,
            FontWeight = Wpf.FontWeights.SemiBold,
            Foreground = WpfHelpers.TextPrimaryBrush,
            TextAlignment = Wpf.TextAlignment.Center,
            TextWrapping = Wpf.TextWrapping.Wrap
        });
        center.Children.Add(new WpfControls.TextBlock
        {
            Text = UpdateText.QuestionDetail(installsWhenIdle: true),
            FontSize = 13.5,
            Foreground = WpfHelpers.TextSecondaryBrush,
            TextAlignment = Wpf.TextAlignment.Center,
            TextWrapping = Wpf.TextWrapping.Wrap,
            LineHeight = 20,
            Margin = new Wpf.Thickness(0, 9, 0, 0)
        });
        grid.Children.Add(center);

        bool isOn = true;
        var toggle = WpfHelpers.MakeDarkToggle(isOn, on => isOn = on);
        System.Windows.Automation.AutomationProperties.SetName(toggle, UpdateText.SwitchTitle);
        WpfControls.Grid.SetColumn(toggle, 1);
        var row = new WpfControls.Grid();
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        row.Children.Add(new WpfControls.TextBlock
        {
            Text = UpdateText.SwitchTitle,
            FontSize = 13.5,
            FontWeight = Wpf.FontWeights.Medium,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        row.Children.Add(toggle);

        var answer = new WpfControls.StackPanel { Margin = new Wpf.Thickness(0, 22, 0, 0) };
        answer.Children.Add(WpfHelpers.MakeRoundedBorder(row, cornerRadius: 12, background: CardBrush, borderBrush: CardBorderBrush, borderThickness: 0.8, padding: new Wpf.Thickness(14, 13, 12, 13)));
        var goOn = MakePrimaryPill(UpdateText.GoOn, () => onAnswer(isOn), highlighted: true);
        goOn.Margin = new Wpf.Thickness(0, 14, 0, 0);
        answer.Children.Add(goOn);
        WpfControls.Grid.SetRow(answer, 1);
        grid.Children.Add(answer);
        return grid;
    }

    private Wpf.UIElement BuildWelcomeStep()
    {
        var grid = new WpfControls.Grid();
        grid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = Wpf.GridLength.Auto });

        var center = new WpfControls.StackPanel
        {
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            HorizontalAlignment = Wpf.HorizontalAlignment.Center
        };
        var mark = new BensonMarkView(72) { Margin = new Wpf.Thickness(0, 0, 0, 22) };
        mark.Show(BensonMark.Palette.Blue, BensonMark.Motion.Happy);
        center.Children.Add(mark);
        center.Children.Add(new WpfControls.TextBlock
        {
            Text = "Meet Benson",
            FontFamily = WpfHelpers.DisplayFont,
            FontSize = 27,
            FontWeight = Wpf.FontWeights.SemiBold,
            HorizontalAlignment = Wpf.HorizontalAlignment.Center
        });
        center.Children.Add(new WpfControls.TextBlock
        {
            Text = "Hands-free voice control for Windows.\nLocal speech, your own API key.",
            FontSize = 13.5,
            Foreground = WpfHelpers.TextSecondaryBrush,
            TextAlignment = Wpf.TextAlignment.Center,
            LineHeight = 20,
            Margin = new Wpf.Thickness(0, 9, 0, 0)
        });
        WpfControls.Grid.SetRow(center, 0);
        grid.Children.Add(center);

        var startBtn = MakePrimaryPill("Get Started", () => GoTo(1), highlighted: true);
        WpfControls.Grid.SetRow(startBtn, 1);
        grid.Children.Add(startBtn);
        return grid;
    }

    private Wpf.UIElement BuildProviderStep()
    {
        var grid = new WpfControls.Grid();
        grid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = Wpf.GridLength.Auto });

        var stack = new WpfControls.StackPanel { Margin = new Wpf.Thickness(0, 18, 0, 0) };
        stack.Children.Add(MakeStepHeader(
            "Connect a model",
            BensonPro.IsOffered(_state) ? "With Benson Pro the AI is included. Or use your own key: we recommend OpenRouter with DeepSeek V4.1 Flash."
                : "Recommended: OpenRouter with DeepSeek V4.1 Flash. Local models are experimental."));

        // Segmented control (OpenRouter | Anthropic | OpenAI | Gemini | Local)
        var segGrid = new WpfControls.Grid();
        var options = new List<(LLMProviderChoice Choice, string Label)>
        {
            (LLMProviderChoice.OpenRouter, "OpenRouter"),
            (LLMProviderChoice.Anthropic, "Anthropic"),
            (LLMProviderChoice.OpenAI, "OpenAI"),
            (LLMProviderChoice.Gemini, "Gemini"),
            (LLMProviderChoice.Custom, "Local")
        };
        // A key from DeepSeek itself is for Settings. Next to the recommended DeepSeek on OpenRouter it would be mistaken for it.
        if (_state.ProviderChoice == LLMProviderChoice.DeepSeek) options.Insert(4, (LLMProviderChoice.DeepSeek, "DeepSeek"));
        if (BensonPro.IsOffered(_state)) options.Insert(0, (LLMProviderChoice.Pro, "Pro"));
        for (int col = 0; col < options.Count; col++)
            // All equally wide as long as every name fits. With more of them each gets the room its name needs.
            segGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(options.Count > 5 ? options[col].Label.Length + 3 : 1, Wpf.GridUnitType.Star) });
        for (int i = 0; i < options.Count; i++)
        {
            var opt = options[i];
            bool active = _provider == opt.Choice;
            var btn = WpfHelpers.MakeModernButton(
                content: opt.Label,
                onClick: () =>
                {
                    if (_isValidatingKey) return;
                    CancelKeyValidation();
                    _signIn.Cancel();
                    _pro.Cancel();
                    _chatGPT.Cancel();
                    _provider = opt.Choice;
                    _pendingApiKey = string.Empty;
                    _keyError = null;
                    _allowContinueDespiteKeyProblem = false;
                    RenderStep();
                },
                cornerRadius: 15,
                padding: new Wpf.Thickness(0, 5, 0, 5),
                background: active ? SegmentActiveBrush : WpfHelpers.TransparentBrush,
                hoverBackground: active ? SegmentActiveBrush : WpfHelpers.HexBrush("#18FFFFFF"),
                foreground: active ? WpfHelpers.WhiteBrush : WpfHelpers.TextSecondaryBrush,
                borderBrush: WpfHelpers.TransparentBrush,
                fontSize: 11.5,
                fontWeight: active ? Wpf.FontWeights.SemiBold : Wpf.FontWeights.Medium);
            btn.Height = 30;
            WpfControls.Grid.SetColumn(btn, i);
            segGrid.Children.Add(btn);
            _providerTabBtns.Add(btn);
        }
        var segWrap = WpfHelpers.MakeRoundedBorder(segGrid, cornerRadius: 18, background: SegmentTrackBrush, padding: new Wpf.Thickness(3));
        segWrap.Margin = new Wpf.Thickness(0, 22, 0, 0);
        stack.Children.Add(segWrap);

        bool alreadySaved = IsSelectedProviderSaved();

        if (_provider == LLMProviderChoice.Custom)
        {
            var urlLabel = new WpfControls.TextBlock { Text = "Endpoint URL", FontSize = 11.5, Foreground = WpfHelpers.TextSecondaryBrush, Margin = new Wpf.Thickness(0, 18, 0, 5) };
            var (urlCont, urlBox, _) = WpfHelpers.MakeDarkTextBox("http://127.0.0.1:11434/v1", _localUrl, fontSize: 12.5, height: 36);
            urlBox.TextChanged += (_, _) => { _localUrl = urlBox.Text; RefreshProviderStepVisuals(); };

            var modelLabel = new WpfControls.TextBlock { Text = "Model ID", FontSize = 11.5, Foreground = WpfHelpers.TextSecondaryBrush, Margin = new Wpf.Thickness(0, 12, 0, 5) };
            var (modelCont, modelBox, _) = WpfHelpers.MakeDarkTextBox("qwen2.5vl:7b", _localModel, fontSize: 12.5, height: 36);
            modelBox.TextChanged += (_, _) => { _localModel = modelBox.Text; RefreshProviderStepVisuals(); };

            stack.Children.Add(urlLabel);
            stack.Children.Add(urlCont);
            stack.Children.Add(modelLabel);
            stack.Children.Add(modelCont);
            stack.Children.Add(new WpfControls.TextBlock
            {
                Text = "Experimental. Ollama and LM Studio need no key. Smaller local models miss clicks more often.",
                FontSize = 11.2,
                Foreground = WpfHelpers.AccentAmberBrush,
                TextWrapping = Wpf.TextWrapping.Wrap,
                Margin = new Wpf.Thickness(0, 8, 0, 0)
            });
        }
        else if (_provider == LLMProviderChoice.Pro)
        {
            foreach (var part in MakePro()) stack.Children.Add(part);
        }
        else if (UsesChatGPTPlan)
        {
            foreach (var part in MakeChatGPTConnected()) stack.Children.Add(part);
        }
        else
        {
            string name = _provider switch
            {
                LLMProviderChoice.Anthropic => "Anthropic",
                LLMProviderChoice.OpenAI => "OpenAI",
                LLMProviderChoice.OpenRouter => "OpenRouter",
                LLMProviderChoice.DeepSeek => "DeepSeek",
                LLMProviderChoice.Gemini => "Gemini",
                _ => "Provider"
            };
            string ph = _provider switch
            {
                LLMProviderChoice.Anthropic => "sk-ant-api03-...",
                LLMProviderChoice.OpenAI => "sk-proj-...",
                LLMProviderChoice.OpenRouter => "sk-or-v1-...",
                LLMProviderChoice.DeepSeek => "sk-...",
                _ => "API key"
            };
            string hint = _provider switch
            {
                LLMProviderChoice.Anthropic => "Uses Claude Haiku 5.5.",
                LLMProviderChoice.OpenAI => "Uses GPT-6 Luna.",
                LLMProviderChoice.Gemini => $"Uses {GeminiCatalog.DisplayName(_state.GeminiModelId)}. {GeminiCatalog.WhereKeys} {GeminiCatalog.Note}",
                LLMProviderChoice.DeepSeek => $"Uses {DeepSeekCatalog.DisplayName(_state.DeepSeekModelId)}. {DeepSeekCatalog.Note}",
                LLMProviderChoice.OpenRouter => $"Uses {OpenRouterCatalog.DisplayName(_state.OpenRouterModelId)}. Change models anytime in Settings.",
                _ => string.Empty
            };

            bool offersSignIn = _provider is LLMProviderChoice.OpenRouter or LLMProviderChoice.OpenAI && !alreadySaved;
            if (offersSignIn) stack.Children.Add(MakeSignInBlock());
            stack.Children.Add(new WpfControls.TextBlock
            {
                Text = offersSignIn ? "Or paste a key" : $"{name} API key",
                FontSize = 11.5,
                Foreground = WpfHelpers.TextSecondaryBrush,
                Margin = new Wpf.Thickness(0, 20, 0, 6)
            });

            if (alreadySaved)
            {
                var savedRow = new WpfControls.TextBlock
                {
                    Text = "\u2713 Saved in Windows Credential Manager",
                    FontSize = 12.5,
                    Foreground = WpfHelpers.AccentGreenBrush,
                    VerticalAlignment = Wpf.VerticalAlignment.Center
                };
                var savedCard = WpfHelpers.MakeRoundedBorder(savedRow, cornerRadius: 9, background: CardBrush, borderBrush: CardBorderBrush, borderThickness: 0.85, padding: new Wpf.Thickness(12, 9, 12, 9));
                stack.Children.Add(savedCard);
            }
            else
            {
                var (pbCont, pb, _) = WpfHelpers.MakeDarkPasswordBox(ph, fontSize: 12.5, height: 38);
                pb.FontFamily = WpfHelpers.MonoFont;
                _providerKeyBox = pb;
                pb.PasswordChanged += (_, _) =>
                {
                    _pendingApiKey = pb.Password ?? string.Empty;
                    if (_allowContinueDespiteKeyProblem || _keyError is not null || _isValidatingKey)
                    {
                        CancelKeyValidation();
                        _allowContinueDespiteKeyProblem = false;
                        _keyError = null;
                    }
                    RefreshProviderStepVisuals();
                };
                stack.Children.Add(pbCont);
            }

            stack.Children.Add(new WpfControls.TextBlock
            {
                Text = hint,
                FontSize = 11.5,
                Foreground = WpfHelpers.TextMutedBrush,
                TextWrapping = Wpf.TextWrapping.Wrap,
                Margin = new Wpf.Thickness(0, 7, 0, 0)
            });
        }

        _providerErrorText = new WpfControls.TextBlock
        {
            Text = _keyError ?? string.Empty,
            FontSize = 11.5,
            Foreground = WpfHelpers.AccentAmberBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 10, 0, 0),
            Visibility = string.IsNullOrEmpty(_keyError) ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible
        };
        stack.Children.Add(_providerErrorText);

        WpfControls.Grid.SetRow(stack, 0);
        grid.Children.Add(stack);

        var footerStack = new WpfControls.StackPanel();
        footerStack.Children.Add(new WpfControls.TextBlock
        {
            Text = "Stored in Windows Credential Manager. Sent only to your provider.",
            FontSize = 11,
            Foreground = WpfHelpers.TextMutedBrush,
            Margin = new Wpf.Thickness(0, 0, 0, 14)
        });
        _providerPrimaryBtn = MakePrimaryPill(alreadySaved ? "Continue" : "Skip for now", CommitProviderAndContinue, highlighted: true);
        footerStack.Children.Add(MakeFooterRow(() =>
        {
            if (_isValidatingKey || IsWaitingForBrowser) return;
            CancelKeyValidation();
            GoTo(0);
        }, _providerPrimaryBtn, out _providerBackBtn));
        WpfControls.Grid.SetRow(footerStack, 1);
        grid.Children.Add(footerStack);

        RefreshProviderStepVisuals();
        return grid;
    }

    private void RefreshProviderStepVisuals()
    {
        if (_providerErrorText is not null)
        {
            _providerErrorText.Text = _keyError ?? string.Empty;
            _providerErrorText.Visibility = string.IsNullOrWhiteSpace(_keyError)
                ? Wpf.Visibility.Collapsed
                : Wpf.Visibility.Visible;
        }

        foreach (var b in _providerTabBtns)
            b.IsEnabled = !_isValidatingKey;

        if (_providerKeyBox is not null)
            _providerKeyBox.IsEnabled = !_isValidatingKey;

        if (_providerBackBtn is not null)
            _providerBackBtn.IsEnabled = !_isValidatingKey && !IsWaitingForBrowser;

        if (_signInBtn is not null && _signInCancelBtn is not null && _signInNote is not null)
        {
            bool isChatGPT = _provider == LLMProviderChoice.OpenAI, isPro = _provider == LLMProviderChoice.Pro, waiting = IsWaitingForBrowser;
            string? problem = isPro ? _pro.Trouble : isChatGPT ? _chatGPT.Problem : _signIn.Problem;
            _signInBtn.Content = waiting ? OpenRouterSignIn.Waiting : isPro ? BensonPro.Get : isChatGPT ? ChatGPTSignIn.Title : OpenRouterSignIn.Title;
            _signInBtn.IsEnabled = !waiting && !_isValidatingKey;
            _signInBtn.Opacity = _signInBtn.IsEnabled ? 1.0 : 0.72;
            _signInCancelBtn.Visibility = waiting ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
            _signInNote.Text = isPro ? _pro.Note : isChatGPT ? _chatGPT.SetupNote : _signIn.Note;
            _signInNote.Foreground = problem is null ? WpfHelpers.TextMutedBrush : WpfHelpers.AccentAmberBrush;
            if (_anotherAccountBtn is not null)
            {
                // Benson is registered with one account, so another one is a sign-in of its own.
                _anotherAccountBtn.Visibility = isChatGPT && (waiting || problem is not null) && _chatGPT.OffersAnotherAccount
                    ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
                _anotherAccountBtn.ToolTip = _chatGPT.AnotherAccountHelp;
            }
        }
        if (_chatGPTConnected is not null) _chatGPTConnected.Text = $"\u2713 {_chatGPT.Connected}";
        if (_proConnected is not null) _proConnected.Text = _pro.Trouble ?? $"\u2713 {_pro.Note}";

        if (_providerPrimaryBtn is not null)
        {
            bool ready = IsSelectedProviderSaved() ||
                         (_provider != LLMProviderChoice.Custom && _pendingApiKey.Trim().Length >= 6);
            if (_isValidatingKey)
            {
                _providerPrimaryBtn.Content = "Checking key...";
                _providerPrimaryBtn.IsEnabled = false;
                _providerPrimaryBtn.Opacity = 0.72;
            }
            else if (_allowContinueDespiteKeyProblem)
            {
                _providerPrimaryBtn.Content = "Continue anyway";
                _providerPrimaryBtn.IsEnabled = true;
                _providerPrimaryBtn.Opacity = 1.0;
            }
            else
            {
                _providerPrimaryBtn.Content = ready ? "Continue" : "Skip for now";
                _providerPrimaryBtn.IsEnabled = !IsWaitingForBrowser;
                _providerPrimaryBtn.Opacity = ready ? 1.0 : 0.78;
            }
        }
    }

    private bool IsWaitingForBrowser => _signIn.IsWaiting || _pro.IsWaiting || _chatGPT.IsWaiting;
    private bool UsesChatGPTPlan => _provider == LLMProviderChoice.OpenAI && ChatGPTSignIn.IsUsed(_state);

    /// <summary>What stands where the key would be, once the ChatGPT plan is connected.</summary>
    private Wpf.UIElement[] MakeChatGPTConnected()
    {
        _chatGPTConnected = new WpfControls.TextBlock
        {
            FontSize = 12.5, Foreground = WpfHelpers.AccentGreenBrush, VerticalAlignment = Wpf.VerticalAlignment.Center, TextTrimming = Wpf.TextTrimming.CharacterEllipsis
        };
        var card = WpfHelpers.MakeRoundedBorder(_chatGPTConnected, cornerRadius: 9, background: CardBrush, borderBrush: CardBorderBrush, borderThickness: 0.85, padding: new Wpf.Thickness(12, 9, 12, 9));
        card.Margin = new Wpf.Thickness(0, 22, 0, 0);
        var note = new WpfControls.TextBlock
        {
            Text = ChatGPTSignIn.SetupDone, FontSize = 11.5, Foreground = WpfHelpers.TextMutedBrush, TextWrapping = Wpf.TextWrapping.Wrap, Margin = new Wpf.Thickness(0, 7, 0, 0)
        };
        _ = _chatGPT.RefreshAccountAsync();
        var usage = MakeQuietButton(ChatGPTSignIn.ManageUsage, () => _ = WpfHelpers.OpenInBrowser(new Uri(ChatGPTOAuth.UsageUrl)));
        usage.ToolTip = ChatGPTSignIn.ManageUsageHelp;
        return [card, note, usage];
    }

    private WpfControls.TextBlock? _proConnected;

    /// <summary>Benson Pro: one button, and once that is done what the plan holds. There is no key to paste.</summary>
    private Wpf.UIElement[] MakePro()
    {
        if (!_state.HasPro)
        {
            _proConnected = null;
            return [MakeSignInBlock()];
        }
        _proConnected = new WpfControls.TextBlock
        {
            FontSize = 12.5, Foreground = WpfHelpers.AccentGreenBrush, VerticalAlignment = Wpf.VerticalAlignment.Center, TextWrapping = Wpf.TextWrapping.Wrap
        };
        var card = WpfHelpers.MakeRoundedBorder(_proConnected, cornerRadius: 9, background: CardBrush, borderBrush: CardBorderBrush, borderThickness: 0.85, padding: new Wpf.Thickness(12, 9, 12, 9));
        card.Margin = new Wpf.Thickness(0, 22, 0, 0);
        _ = _pro.RefreshAsync();
        return [card, MakeQuietButton(BensonPro.Account, _pro.OpenAccount)];
    }

    private static WpfControls.Button MakeQuietButton(string title, Action onClick)
    {
        var button = WpfHelpers.MakeModernButton(
            content: title,
            onClick: onClick,
            cornerRadius: 6,
            padding: new Wpf.Thickness(0, 3, 8, 3),
            background: WpfHelpers.TransparentBrush,
            hoverBackground: WpfHelpers.TransparentBrush,
            foreground: WpfHelpers.TextSecondaryBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            fontSize: 11.5);
        button.HorizontalAlignment = Wpf.HorizontalAlignment.Left;
        return button;
    }

    /// <summary>
    /// The main way to connect: one approval in the browser. OpenRouter then sends a key, and OpenAI lets Benson use the ChatGPT plan.
    /// </summary>
    private WpfControls.StackPanel MakeSignInBlock()
    {
        bool isChatGPT = _provider == LLMProviderChoice.OpenAI, isPro = _provider == LLMProviderChoice.Pro;
        _signInBtn = MakePrimaryPill(isPro ? BensonPro.Get : isChatGPT ? ChatGPTSignIn.Title : OpenRouterSignIn.Title, () => _ = SignInAsync(), highlighted: true);
        _signInBtn.ToolTip = isPro ? BensonPro.GetHelp : isChatGPT ? "Opens ChatGPT in your browser" : "Opens OpenRouter in your browser";
        _anotherAccountBtn = isChatGPT ? MakeQuietButton(ChatGPTSignIn.AnotherAccount, () => _ = SignInAsync(asNewAccount: true)) : null;
        _signInNote = new WpfControls.TextBlock
        {
            FontSize = 11.5,
            TextWrapping = Wpf.TextWrapping.Wrap,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        _signInCancelBtn = WpfHelpers.MakeModernButton(
            content: "Cancel",
            onClick: () => { _signIn.Cancel(); _pro.Cancel(); _chatGPT.Cancel(); },
            cornerRadius: 6,
            padding: new Wpf.Thickness(8, 1, 0, 1),
            background: WpfHelpers.TransparentBrush,
            hoverBackground: WpfHelpers.TransparentBrush,
            foreground: WpfHelpers.TextSecondaryBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            fontSize: 11.5);
        var line = new WpfControls.Grid { Margin = new Wpf.Thickness(0, 7, 0, 0) };
        line.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        line.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        WpfControls.Grid.SetColumn(_signInCancelBtn, 1);
        line.Children.Add(_signInNote);
        line.Children.Add(_signInCancelBtn);
        var block = new WpfControls.StackPanel { Margin = new Wpf.Thickness(0, 20, 0, 0), Children = { _signInBtn, line } };
        if (_anotherAccountBtn is not null) block.Children.Add(_anotherAccountBtn);
        return block;
    }

    private async Task SignInAsync(bool asNewAccount = false)
    {
        if (_isValidatingKey) return;
        CancelKeyValidation();
        _keyError = null;
        _allowContinueDespiteKeyProblem = false;
        _providerKeyBox?.Clear();
        if (_provider == LLMProviderChoice.OpenAI)
        {
            if (!await _chatGPT.StartAsync(asNewAccount)) return;
            _state.ProviderChoice = LLMProviderChoice.ChatGPT;
        }
        else if (_provider == LLMProviderChoice.Pro)
        {
            if (!await _pro.SignInAsync()) return;
        }
        else if (!await _signIn.StartAsync()) return;
        if (_closed || _step != 1) return;
        // The page shows what is connected, and Benson comes back in front of the browser.
        _onRefreshPermissions();
        RenderStep();
        Activate();
    }

    private bool IsSelectedProviderSaved()
    {
        return _provider switch
        {
            LLMProviderChoice.Anthropic => _state.HasAnthropicKey,
            LLMProviderChoice.OpenAI => _state.HasOpenAIKey || UsesChatGPTPlan,
            LLMProviderChoice.OpenRouter => _state.HasOpenRouterKey,
            LLMProviderChoice.DeepSeek => _state.HasDeepSeekKey,
            LLMProviderChoice.Gemini => _state.HasGeminiKey,
            LLMProviderChoice.Pro => _state.HasPro,
            LLMProviderChoice.Custom =>
                !string.IsNullOrWhiteSpace(_localModel) &&
                CustomOpenAIClient.ResolvedEndpointUrl(_localUrl) is { } uri &&
                CustomOpenAIClient.IsLocalEndpoint(uri),
            _ => false
        };
    }

    private void CommitProviderAndContinue()
    {
        if (_isValidatingKey) return;

        if (_provider == LLMProviderChoice.Pro)
        {
            if (_state.HasPro) _state.ProviderChoice = LLMProviderChoice.Pro;
            _onRefreshPermissions();
            GoTo(AfterProviderStep);
            return;
        }

        if (_provider is LLMProviderChoice.Anthropic or LLMProviderChoice.OpenAI or LLMProviderChoice.OpenRouter or LLMProviderChoice.DeepSeek or LLMProviderChoice.Gemini)
        {
            string trimmed = (_providerKeyBox?.Password ?? _pendingApiKey).Trim();
            if (trimmed.Length == 0)
            {
                if (IsSelectedProviderSaved())
                {
                    _state.ProviderChoice = UsesChatGPTPlan ? LLMProviderChoice.ChatGPT : _provider;
                }
                _onRefreshPermissions();
                GoTo(AfterProviderStep);
                return;
            }

            if (_allowContinueDespiteKeyProblem)
            {
                if (!SaveProviderKeyAndAdvance(_provider, trimmed))
                    RefreshProviderStepVisuals();
                return;
            }

            StartLiveKeyValidation(_provider, trimmed);
            return;
        }

        _keyError = null;
        if (!string.IsNullOrWhiteSpace(_localUrl)) _state.CustomBaseUrl = _localUrl.Trim();
        if (!string.IsNullOrWhiteSpace(_localModel)) _state.CustomModelId = _localModel.Trim();
        if (IsSelectedProviderSaved()) _state.ProviderChoice = LLMProviderChoice.Custom;
        _onRefreshPermissions();
        GoTo(AfterProviderStep);
    }

    private void StartLiveKeyValidation(LLMProviderChoice provider, string trimmedKey)
    {
        CancelKeyValidation();
        int gen = ++_validationGeneration;
        var cts = new CancellationTokenSource();
        _validationCts = cts;
        _isValidatingKey = true;
        _keyError = null;
        _allowContinueDespiteKeyProblem = false;
        RefreshProviderStepVisuals();

        var target = provider switch
        {
            LLMProviderChoice.Anthropic => ApiKeyValidationTarget.Anthropic,
            LLMProviderChoice.OpenAI => ApiKeyValidationTarget.OpenAI,
            LLMProviderChoice.OpenRouter => ApiKeyValidationTarget.OpenRouter,
            LLMProviderChoice.DeepSeek => ApiKeyValidationTarget.DeepSeek,
            LLMProviderChoice.Gemini => ApiKeyValidationTarget.Gemini,
            _ => ApiKeyValidationTarget.Anthropic
        };

        _ = Task.Run(async () =>
        {
            ApiKeyCheckResult result;
            try
            {
                result = await ApiKeyValidator.ValidateAsync(target, trimmedKey, ct: cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                result = ApiKeyCheckResult.Inconclusive("network error");
            }

            Dispatcher.BeginInvoke(() =>
            {
                if (_closed || gen != _validationGeneration) return;
                _isValidatingKey = false;

                // Never discard a key the user edited while a check was finishing.
                string latestKey = (_providerKeyBox?.Password ?? _pendingApiKey).Trim();
                if (!string.Equals(latestKey, trimmedKey, StringComparison.Ordinal))
                {
                    _allowContinueDespiteKeyProblem = false;
                    _keyError = null;
                    RefreshProviderStepVisuals();
                    return;
                }

                if (result.IsProblem)
                {
                    _allowContinueDespiteKeyProblem = true;
                    _keyError = result.Status == ApiKeyCheckStatus.NoCredits
                        ? "Key accepted, but this account has no credits. Add credits, or click Continue anyway."
                        : "The provider rejected this API key. Check for a typo, or click Continue anyway.";
                    RefreshProviderStepVisuals();
                    return;
                }

                if (!SaveProviderKeyAndAdvance(provider, latestKey))
                {
                    RefreshProviderStepVisuals();
                }
            });
        });
    }

    private bool SaveProviderKeyAndAdvance(LLMProviderChoice provider, string trimmedKey)
    {
        var acct = provider switch
        {
            LLMProviderChoice.Anthropic => SecretAccount.Anthropic,
            LLMProviderChoice.OpenAI => SecretAccount.OpenAI,
            LLMProviderChoice.OpenRouter => SecretAccount.OpenRouter,
            LLMProviderChoice.DeepSeek => SecretAccount.DeepSeek,
            LLMProviderChoice.Gemini => SecretAccount.Gemini,
            _ => SecretAccount.Anthropic
        };

        if (!_secrets.Save(trimmedKey, acct))
        {
            _keyError = "Could not save API key to Windows Credential Manager.";
            return false;
        }

        _pendingApiKey = string.Empty;
        _allowContinueDespiteKeyProblem = false;
        _keyError = null;
        _state.RefreshSecretStatus();
        _state.ProviderChoice = provider;
        _onRefreshPermissions();
        GoTo(AfterProviderStep);
        return true;
    }

    private Wpf.UIElement BuildVoicePackStep()
    {
        var grid = new WpfControls.Grid();
        grid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = Wpf.GridLength.Auto });

        var stack = new WpfControls.StackPanel { Margin = new Wpf.Thickness(0, 12, 0, 0) };
        stack.Children.Add(MakeStepHeader(
            "Voice & microphone",
            "Benson uses a one-time offline voice pack (Silero VAD + Parakeet, $0) for fast, accurate speech recognition."));

        var sileroRow = MakeModelRow(
            "Smart Speech Detection (Silero VAD)",
            "Ignores keyboard clicks and background noise (~2 MB)",
            out _sileroBadge,
            out _);
        sileroRow.Margin = new Wpf.Thickness(0, 14, 0, 0);
        stack.Children.Add(sileroRow);

        if (RequiresParakeet())
        {
            // The voice pack follows the person's languages: English (v2) or Multilingual (v3).
            var pkChoice = _state.ParakeetModelChoice;
            var pkRow = MakeModelRow(
                "Parakeet Voice Model",
                $"{pkChoice.ShortName()} ({pkChoice.ApproxDownloadLabel()}, $0, one-time download)",
                out _parakeetBadge,
                out _parakeetDetail);
            pkRow.Margin = new Wpf.Thickness(0, 8, 0, 0);
            stack.Children.Add(pkRow);
        }
        else
        {
            var winSpeechRow = MakeModelRow(
                "Windows Speech",
                _state.UsesSystemSpeechForCommands
                    ? "Transcribes commands in your language (built in, no download)"
                    : "Built-in speech recognition (no download needed)",
                out var winBadge,
                out _);
            winBadge.Text = "\u2713 Ready";
            winBadge.Foreground = WpfHelpers.AccentGreenBrush;
            winSpeechRow.Margin = new Wpf.Thickness(0, 8, 0, 0);
            stack.Children.Add(winSpeechRow);
        }

        // Compact mic check row
        var micGrid = new WpfControls.Grid();
        micGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        micGrid.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        _micStatusText = new WpfControls.TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };
        var micBtn = WpfHelpers.MakeModernButton(
            content: "Mic settings",
            onClick: () =>
            {
                try { using var _ = Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true }); } catch { }
                _onRefreshPermissions();
            },
            cornerRadius: 12,
            padding: new Wpf.Thickness(9, 4, 9, 4),
            fontSize: 11);
        WpfControls.Grid.SetColumn(_micStatusText, 0);
        WpfControls.Grid.SetColumn(micBtn, 1);
        micGrid.Children.Add(_micStatusText);
        micGrid.Children.Add(micBtn);
        var micRow = WpfHelpers.MakeRoundedBorder(micGrid, cornerRadius: 11, background: CardBrush, borderBrush: CardBorderBrush, borderThickness: 0.8, padding: new Wpf.Thickness(12, 8, 10, 8));
        micRow.Margin = new Wpf.Thickness(0, 8, 0, 0);
        stack.Children.Add(micRow);

        var wakeRow = MakeWakePhraseRow();
        wakeRow.Margin = new Wpf.Thickness(0, 8, 0, 0);
        stack.Children.Add(wakeRow);

        var callMeRow = MakeCallMeRow();
        callMeRow.Margin = new Wpf.Thickness(0, 8, 0, 0);
        stack.Children.Add(callMeRow);

        if (_initialStep == 0)
        {
            var launchRow = MakeLaunchAtLoginRow();
            launchRow.Margin = new Wpf.Thickness(0, 8, 0, 0);
            stack.Children.Add(launchRow);
        }

        _voiceProgressBar = new WpfControls.ProgressBar
        {
            Height = 5,
            IsIndeterminate = true,
            Foreground = WpfHelpers.AccentBlueBrush,
            Background = WpfHelpers.HexBrush("#22FFFFFF"),
            BorderThickness = new Wpf.Thickness(0),
            Margin = new Wpf.Thickness(0, 10, 0, 0),
            Visibility = Wpf.Visibility.Collapsed
        };
        stack.Children.Add(_voiceProgressBar);

        _downloadErrorText = new WpfControls.TextBlock
        {
            FontSize = 11.5,
            Foreground = WpfHelpers.AccentAmberBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 8, 0, 0),
            Visibility = Wpf.Visibility.Collapsed
        };
        stack.Children.Add(_downloadErrorText);

        // With larger text on the screen the rows can be taller than the window.
        var scroll = new WpfControls.ScrollViewer { VerticalScrollBarVisibility = WpfControls.ScrollBarVisibility.Auto, Content = stack };
        WpfControls.Grid.SetRow(scroll, 0);
        grid.Children.Add(scroll);

        var footerStack = new WpfControls.StackPanel();
        _voicePrimaryBtn = MakePrimaryPill(VoicePackSetup.PrimaryButtonTitle, OnVoicePrimaryClicked, highlighted: true);
        Action? backAction = _initialStep == 0 ? () => GoTo(1) : null;
        footerStack.Children.Add(MakeFooterRow(backAction, _voicePrimaryBtn, out _voiceBackBtn));

        _voiceFallbackBtn = WpfHelpers.MakeModernButton(
            content: "Download now while keeping this window open",
            onClick: () => _ = DownloadVoicePackAsync(),
            cornerRadius: 6,
            padding: new Wpf.Thickness(6, 4, 6, 4),
            background: WpfHelpers.TransparentBrush,
            hoverBackground: WpfHelpers.TransparentBrush,
            foreground: WpfHelpers.TextMutedBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            fontSize: 11.5,
            fontWeight: Wpf.FontWeights.Medium);
        _voiceFallbackBtn.HorizontalAlignment = Wpf.HorizontalAlignment.Center;
        _voiceFallbackBtn.Margin = new Wpf.Thickness(0, 6, 0, 0);
        _voiceFallbackBtn.Visibility = Wpf.Visibility.Collapsed;
        footerStack.Children.Add(_voiceFallbackBtn);

        WpfControls.Grid.SetRow(footerStack, 1);
        grid.Children.Add(footerStack);

        RefreshVoiceStepVisuals();
        return grid;
    }

    /// <summary>"Hey Benson" is harder to trigger by accident than the name alone. Any other phrase is in Settings.</summary>
    private WpfControls.Border MakeWakePhraseRow()
    {
        var row = new WpfControls.Grid();
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var words = new WpfControls.StackPanel { Margin = new Wpf.Thickness(0, 0, 10, 0) };
        words.Children.Add(new WpfControls.TextBlock { Text = "Wake phrase", FontSize = 12, FontWeight = Wpf.FontWeights.Medium });
        words.Children.Add(new WpfControls.TextBlock
        {
            Text = "\"Hey Benson\" is harder to trigger by accident",
            FontSize = 11,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap
        });

        var track = WpfHelpers.MakeRoundedBorder(new WpfControls.StackPanel(), cornerRadius: 14, background: SegmentTrackBrush, padding: new Wpf.Thickness(2));
        track.VerticalAlignment = Wpf.VerticalAlignment.Center;
        ShowPhrases();
        WpfControls.Grid.SetColumn(track, 1);
        row.Children.Add(words);
        row.Children.Add(track);
        return WpfHelpers.MakeRoundedBorder(row, cornerRadius: 11, background: CardBrush, borderBrush: CardBorderBrush, borderThickness: 0.8, padding: new Wpf.Thickness(12, 8, 10, 8));

        void ShowPhrases()
        {
            var phrases = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal };
            var current = WakePhraseChoice.From(_state.WakeWord);
            foreach (string preset in WakePhraseChoice.DefaultPresets)
            {
                bool active = current == WakePhraseChoice.FromPreset(preset);
                var button = WpfHelpers.MakeModernButton(
                    content: WakePhraseChoice.DisplayNameForPreset(preset),
                    onClick: () =>
                    {
                        _state.WakeWord = preset;
                        ShowPhrases();
                    },
                    cornerRadius: 12,
                    padding: new Wpf.Thickness(10, 4, 10, 4),
                    background: active ? SegmentActiveBrush : WpfHelpers.TransparentBrush,
                    hoverBackground: active ? SegmentActiveBrush : WpfHelpers.HexBrush("#18FFFFFF"),
                    foreground: active ? WpfHelpers.WhiteBrush : WpfHelpers.TextSecondaryBrush,
                    borderBrush: WpfHelpers.TransparentBrush,
                    fontSize: 11.5,
                    fontWeight: active ? Wpf.FontWeights.SemiBold : Wpf.FontWeights.Medium);
                phrases.Children.Add(button);
            }
            track.Child = phrases;
        }
    }

    /// <summary>Left empty, Benson uses no name. Also in Settings.</summary>
    private WpfControls.Border MakeCallMeRow()
    {
        var row = new WpfControls.Grid();
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var words = new WpfControls.StackPanel { Margin = new Wpf.Thickness(0, 0, 10, 0) };
        words.Children.Add(new WpfControls.TextBlock { Text = "What should I call you?", FontSize = 12, FontWeight = Wpf.FontWeights.Medium });
        words.Children.Add(new WpfControls.TextBlock
        {
            Text = "Your name, \"sir\", \"boss\", or leave it empty",
            FontSize = 11,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap
        });
        var (container, box, _) = WpfHelpers.MakeDarkTextBox("Optional", _state.CallMe, width: 128);
        box.MaxLength = Personas.LongestName;
        box.TextChanged += (_, _) => _state.CallMe = box.Text;
        System.Windows.Automation.AutomationProperties.SetName(box, "What should I call you? Optional");
        WpfControls.Grid.SetColumn(container, 1);
        row.Children.Add(words);
        row.Children.Add(container);
        return WpfHelpers.MakeRoundedBorder(row, cornerRadius: 11, background: CardBrush, borderBrush: CardBorderBrush, borderThickness: 0.8, padding: new Wpf.Thickness(12, 8, 10, 8));
    }

    private WpfControls.Border MakeLaunchAtLoginRow()
    {
        var row = new WpfControls.Grid();
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        row.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });
        var words = new WpfControls.StackPanel { Margin = new Wpf.Thickness(0, 0, 10, 0) };
        words.Children.Add(new WpfControls.TextBlock { Text = "Launch at login", FontSize = 12, FontWeight = Wpf.FontWeights.Medium });
        words.Children.Add(new WpfControls.TextBlock
        {
            Text = "Opens Benson when your PC starts, so it is always ready.",
            FontSize = 11,
            Foreground = WpfHelpers.TextMutedBrush,
            TextWrapping = Wpf.TextWrapping.Wrap
        });
        var toggle = WpfHelpers.MakeDarkToggle(_launchAtLogin, on => _launchAtLogin = on);
        System.Windows.Automation.AutomationProperties.SetName(toggle, "Launch at login");
        WpfControls.Grid.SetColumn(toggle, 1);
        row.Children.Add(words);
        row.Children.Add(toggle);
        return WpfHelpers.MakeRoundedBorder(row, cornerRadius: 11, background: CardBrush, borderBrush: CardBorderBrush, borderThickness: 0.8, padding: new Wpf.Thickness(12, 8, 10, 8));
    }

    private void ApplyLaunchAtLogin()
    {
        if (_initialStep != 0 || _launchAtLogin == LaunchAtLogin.IsEnabled) return;
        try { LaunchAtLogin.Set(_launchAtLogin); }
        catch (Exception ex) { _state.AppendLog($"Launch at login could not be changed: {ex.Message}"); }
    }

    private bool RequiresParakeet() => _state.NeedsParakeet;

    // Smart speech detection (Silero) is always on.
    private static bool RequiresSilero() => true;

    private bool AreRequiredModelsInstalled() =>
        !AppState.NeedsVoicePack(
            _state.NeedsParakeet,
            _state.IsParakeetInstalled,
            _state.IsSileroVadInstalled);

    private void RefreshVoiceStepVisuals()
    {
        bool needsSilero = RequiresSilero();
        bool needsParakeet = RequiresParakeet();
        bool busy = _isDownloading
            || (needsSilero && _state.IsSileroVadDownloading)
            || (needsParakeet && _state.IsParakeetDownloading);
        bool ready = AreRequiredModelsInstalled();

        if (_sileroBadge is not null)
        {
            (_sileroBadge.Text, _sileroBadge.Foreground) = _state.IsSileroVadInstalled
                    ? ("\u2713 Ready", WpfHelpers.AccentGreenBrush)
                    : (busy ? "Downloading\u2026" : (_downloadFailed ? "Failed" : "~2 MB"),
                       _downloadFailed && !busy ? WpfHelpers.AccentAmberBrush : WpfHelpers.TextSecondaryBrush);
        }

        if (_parakeetBadge is not null)
        {
            (_parakeetBadge.Text, _parakeetBadge.Foreground) = _state.IsParakeetInstalled
                ? ("\u2713 Ready", WpfHelpers.AccentGreenBrush)
                : (busy ? "Downloading\u2026" : (_downloadFailed ? "Failed" : _state.ParakeetModelChoice.ApproxDownloadLabel()),
                   _downloadFailed && !busy ? WpfHelpers.AccentAmberBrush : WpfHelpers.TextSecondaryBrush);
        }

        if (_parakeetDetail is not null)
        {
            var pkChoice = _state.ParakeetModelChoice;
            _parakeetDetail.Text = VoicePackSetup.ModelDetail(
                _state.IsParakeetInstalled,
                busy,
                _state.ParakeetStatusNote,
                pkChoice.ShortName(),
                pkChoice.ApproxDownloadLabel());
        }

        if (_micStatusText is not null)
        {
            _micStatusText.Text = _state.Permissions.Microphone
                ? "\u2713 Microphone ready (using default Windows input)"
                : "Microphone access needed in Windows Privacy";
            _micStatusText.Foreground = _state.Permissions.Microphone
                ? WpfHelpers.TextSecondaryBrush
                : WpfHelpers.AccentAmberBrush;
        }

        if (_downloadErrorText is not null)
        {
            _downloadErrorText.Text = _downloadError ?? string.Empty;
            _downloadErrorText.Visibility = string.IsNullOrWhiteSpace(_downloadError)
                ? Wpf.Visibility.Collapsed
                : Wpf.Visibility.Visible;
        }

        if (_voiceProgressBar is not null)
        {
            _voiceProgressBar.Visibility = busy ? Wpf.Visibility.Visible : Wpf.Visibility.Collapsed;
        }

        if (_voicePrimaryBtn is not null)
        {
            // Setup never waits for the voice pack: a missing pack keeps downloading in the background.
            _voicePrimaryBtn.Content = VoicePackSetup.PrimaryButtonTitle;
            _voicePrimaryBtn.IsEnabled = true;
            _voicePrimaryBtn.Background = PrimaryBgBrush;
            _voicePrimaryBtn.Foreground = PrimaryFgBrush;
        }

        if (_voiceBackBtn is not null) _voiceBackBtn.IsEnabled = true;
        if (_voiceFallbackBtn is not null)
        {
            _voiceFallbackBtn.Visibility = Wpf.Visibility.Collapsed;
        }
    }

    /// <summary>
    /// Finishes setup at once. Missing voice-pack models start (or keep) downloading in the background;
    /// voice uses the built-in engine until they are ready, and typed commands never wait.
    /// </summary>
    private void OnVoicePrimaryClicked()
    {
        if (!AreRequiredModelsInstalled())
        {
            _state.VoicePackPendingFromSetup = true;
            if (RequiresSilero() && !_state.IsSileroVadInstalled && !_state.IsSileroVadDownloading) _ = _onDownloadSileroVad();
            if (RequiresParakeet() && !_state.IsParakeetInstalled && !_state.IsParakeetDownloading) _ = _onDownloadParakeet();
        }
        CompleteVoiceSetup(fallbackOffline: false);
    }

    private async Task DownloadVoicePackAsync()
    {
        if (_isDownloading) return;

        _isDownloading = true;
        _downloadFailed = false;
        _downloadError = null;
        RefreshVoiceStepVisuals();

        try
        {
            var tasks = new List<Task>(2);
            if (RequiresSilero() && !_state.IsSileroVadInstalled) tasks.Add(_onDownloadSileroVad());
            if (RequiresParakeet() && !_state.IsParakeetInstalled) tasks.Add(_onDownloadParakeet());
            if (tasks.Count > 0) await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            _downloadError = ex.Message;
        }
        finally
        {
            _isDownloading = false;
        }

        if (_closed) return;
        if (AreRequiredModelsInstalled())
        {
            _downloadFailed = false;
            _downloadError = null;
            CompleteVoiceSetup(fallbackOffline: false);
        }
        else
        {
            _downloadFailed = true;
            if (string.IsNullOrWhiteSpace(_downloadError))
            {
                _downloadError = !string.IsNullOrWhiteSpace(_state.ParakeetStatusNote) && RequiresParakeet()
                    ? _state.ParakeetStatusNote
                    : "Download did not finish. Check your connection and try again.";
            }
            RefreshVoiceStepVisuals();
        }
    }

    private void CompleteVoiceSetup(bool fallbackOffline)
    {
        ApplyLaunchAtLogin();
        _state.HasCompletedOnboarding = true;
        if (fallbackOffline) Close();
        else GoTo(DoneStep);
    }

    private Wpf.UIElement BuildDoneStep()
    {
        var grid = new WpfControls.Grid();
        grid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        grid.RowDefinitions.Add(new WpfControls.RowDefinition { Height = Wpf.GridLength.Auto });

        var center = new WpfControls.StackPanel
        {
            VerticalAlignment = Wpf.VerticalAlignment.Center,
            HorizontalAlignment = Wpf.HorizontalAlignment.Stretch
        };
        var done = new WpfControls.Grid { HorizontalAlignment = Wpf.HorizontalAlignment.Center, Margin = new Wpf.Thickness(0, 0, 0, 20) };
        done.Children.Add(new BensonMarkView(72, BensonMark.Figure.None));
        done.Children.Add(new WpfControls.TextBlock
        {
            Text = "\u2713",
            FontSize = 28,
            FontWeight = Wpf.FontWeights.Bold,
            Foreground = WpfHelpers.WhiteBrush,
            HorizontalAlignment = Wpf.HorizontalAlignment.Center,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        });
        center.Children.Add(done);
        center.Children.Add(new WpfControls.TextBlock
        {
            Text = "You're all set",
            FontFamily = WpfHelpers.DisplayFont,
            FontSize = 25,
            FontWeight = Wpf.FontWeights.SemiBold,
            HorizontalAlignment = Wpf.HorizontalAlignment.Center
        });
        center.Children.Add(new WpfControls.TextBlock
        {
            Text = $"{AssistantName.Current} lives in your system tray.\nTry either of these anytime:",
            FontSize = 13,
            Foreground = WpfHelpers.TextSecondaryBrush,
            TextAlignment = Wpf.TextAlignment.Center,
            LineHeight = 19,
            Margin = new Wpf.Thickness(0, 8, 0, 20)
        });
        _donePendingText = new WpfControls.TextBlock
        {
            FontSize = 11.5,
            Foreground = WpfHelpers.TextSecondaryBrush,
            TextAlignment = Wpf.TextAlignment.Center,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(6, 0, 6, 14)
        };
        center.Children.Add(_donePendingText);
        RefreshDonePendingNote();
        var tip1 = MakeTipCard($"\"{AssistantName.Current}, open YouTube\"", "Say it once, then keep talking naturally");
        center.Children.Add(tip1);
        if (_state.TalkKeys is { } talkKeys)
        {
            var tip2 = MakeTipCard(talkKeys.Name, "Press to talk without its name, twice to type");
            tip2.Margin = new Wpf.Thickness(0, 10, 0, 0);
            center.Children.Add(tip2);
        }
        WpfControls.Grid.SetRow(center, 0);
        grid.Children.Add(center);

        var doneBtn = MakePrimaryPill($"Start Using {AssistantName.Current}", Close, highlighted: true);
        WpfControls.Grid.SetRow(doneBtn, 1);
        grid.Children.Add(doneBtn);
        return grid;
    }

    private void RefreshDonePendingNote()
    {
        if (_donePendingText is null) return;
        string? note = RequiresParakeet() || RequiresSilero()
            ? VoicePackSetup.PendingNote(AreRequiredModelsInstalled(), _state.IsParakeetDownloading || _state.IsSileroVadDownloading)
            : null;
        _donePendingText.Text = note ?? string.Empty;
        _donePendingText.Visibility = note is null ? Wpf.Visibility.Collapsed : Wpf.Visibility.Visible;
    }

    private static WpfControls.StackPanel MakeStepHeader(string title, string subtitle)
    {
        var sp = new WpfControls.StackPanel();
        sp.Children.Add(new WpfControls.TextBlock
        {
            Text = title,
            FontFamily = WpfHelpers.DisplayFont,
            FontSize = 22,
            FontWeight = Wpf.FontWeights.SemiBold
        });
        sp.Children.Add(new WpfControls.TextBlock
        {
            Text = subtitle,
            FontSize = 13,
            Foreground = WpfHelpers.TextSecondaryBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 5, 0, 0)
        });
        return sp;
    }

    private static WpfControls.Border MakeModelRow(string title, string detail, out WpfControls.TextBlock badge, out WpfControls.TextBlock detailBlock)
    {
        var g = new WpfControls.Grid();
        g.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });
        g.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = Wpf.GridLength.Auto });

        var left = new WpfControls.StackPanel();
        left.Children.Add(new WpfControls.TextBlock { Text = title, FontSize = 13, FontWeight = Wpf.FontWeights.SemiBold });
        detailBlock = new WpfControls.TextBlock
        {
            Text = detail,
            FontSize = 11.5,
            Foreground = WpfHelpers.TextSecondaryBrush,
            TextWrapping = Wpf.TextWrapping.Wrap,
            Margin = new Wpf.Thickness(0, 2, 10, 0)
        };
        left.Children.Add(detailBlock);

        badge = new WpfControls.TextBlock
        {
            Text = "Required",
            FontSize = 11,
            FontWeight = Wpf.FontWeights.Medium,
            Foreground = WpfHelpers.TextSecondaryBrush,
            VerticalAlignment = Wpf.VerticalAlignment.Center
        };

        WpfControls.Grid.SetColumn(left, 0);
        WpfControls.Grid.SetColumn(badge, 1);
        g.Children.Add(left);
        g.Children.Add(badge);

        return WpfHelpers.MakeRoundedBorder(g, cornerRadius: 12, background: CardBrush, borderBrush: CardBorderBrush, borderThickness: 0.85, padding: new Wpf.Thickness(14, 11, 14, 11));
    }

    private static WpfControls.Border MakeTipCard(string headline, string detail)
    {
        var sp = new WpfControls.StackPanel();
        sp.Children.Add(new WpfControls.TextBlock { Text = headline, FontSize = 13, FontWeight = Wpf.FontWeights.SemiBold });
        sp.Children.Add(new WpfControls.TextBlock { Text = detail, FontSize = 11.5, Foreground = WpfHelpers.TextSecondaryBrush, Margin = new Wpf.Thickness(0, 2, 0, 0) });
        return WpfHelpers.MakeRoundedBorder(sp, cornerRadius: 12, background: CardBrush, borderBrush: CardBorderBrush, borderThickness: 0.85, padding: new Wpf.Thickness(14, 10, 14, 10));
    }

    private static WpfControls.Button MakePrimaryPill(string text, Action onClick, bool highlighted)
    {
        var btn = WpfHelpers.MakeModernButton(
            content: text,
            onClick: onClick,
            cornerRadius: 20,
            padding: new Wpf.Thickness(16, 8, 16, 8),
            background: highlighted ? PrimaryBgBrush : MutedBgBrush,
            hoverBackground: highlighted ? PrimaryHoverBrush : WpfHelpers.HexBrush("#30FFFFFF"),
            foreground: highlighted ? PrimaryFgBrush : MutedFgBrush,
            borderBrush: WpfHelpers.TransparentBrush,
            fontSize: 13,
            fontWeight: Wpf.FontWeights.SemiBold);
        btn.Height = 40;
        btn.HorizontalAlignment = Wpf.HorizontalAlignment.Stretch;
        return btn;
    }

    private static WpfControls.Grid MakeFooterRow(Action? onBack, WpfControls.Button primaryBtn, out WpfControls.Button? backBtn)
    {
        var g = new WpfControls.Grid();
        backBtn = null;
        if (onBack is not null)
        {
            g.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(86) });
            g.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(10) });
            g.ColumnDefinitions.Add(new WpfControls.ColumnDefinition { Width = new Wpf.GridLength(1, Wpf.GridUnitType.Star) });

            backBtn = WpfHelpers.MakeModernButton(
                content: "Back",
                onClick: onBack,
                cornerRadius: 20,
                padding: new Wpf.Thickness(0),
                background: WpfHelpers.HexBrush("#14FFFFFF"),
                hoverBackground: WpfHelpers.HexBrush("#22FFFFFF"),
                foreground: WpfHelpers.TextSecondaryBrush,
                borderBrush: CardBorderBrush,
                fontSize: 12.5,
                fontWeight: Wpf.FontWeights.Medium);
            backBtn.Height = 40;
            WpfControls.Grid.SetColumn(backBtn, 0);
            WpfControls.Grid.SetColumn(primaryBtn, 2);
            g.Children.Add(backBtn);
            g.Children.Add(primaryBtn);
        }
        else
        {
            g.Children.Add(primaryBtn);
        }
        return g;
    }
}
