using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Platform;
using Avalonia.Threading;
using Benson.Core;
using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Images;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Phone;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using Benson.Linux.Platform;
using Benson.Linux.Platform.Audio;
using Benson.Linux.Platform.Input;
using Benson.Linux.Platform.Portal;
using Benson.Linux.Platform.Security;
using Benson.Linux.Platform.Tools;
using Benson.Linux.Platform.Vision;
using Benson.Linux.Platform.Web;
using Benson.Linux.UI;
using Benson.Windows.Audio;

namespace Benson.Linux.App;

/// <summary>Avalonia's clipboard for tool calls from worker threads (the command-line tools when called on the UI thread).</summary>
internal sealed class AvaloniaClipboardBridge : IClipboardBridge
{
    private readonly Func<IClipboard?> _clipboard;
    private readonly IClipboardBridge _fallback;

    public AvaloniaClipboardBridge(Func<IClipboard?> clipboard, IClipboardBridge fallback)
    {
        _clipboard = clipboard;
        _fallback = fallback;
    }

    public string? GetText()
    {
        if (Dispatcher.UIThread.CheckAccess()) return _fallback.GetText();
        try
        {
            return Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var c = _clipboard();
                return c is null ? null : await c.GetTextAsync();
            }).WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        }
        catch
        {
            return null;
        }
    }

    public void SetText(string? text)
    {
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var c = _clipboard();
                if (c is null) return;
                if (string.IsNullOrEmpty(text)) await c.ClearAsync();
                else await c.SetTextAsync(text);
            }
            catch
            {
            }
        });
    }

    public bool IsConcealed() => Formats().Contains("x-kde-passwordManagerHint");

    public IReadOnlyList<string> Formats()
    {
        if (Dispatcher.UIThread.CheckAccess()) return [];
        try
        {
            return Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var c = _clipboard();
                return c is null ? Array.Empty<string>() : await c.GetFormatsAsync();
            }).WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        }
        catch
        {
            return [];
        }
    }
}

/// <summary>
/// Benson on Linux: owns the platform engines, the shared core (state, wake and speech, orchestrator,
/// safety) and the windows, and wires them together the same way the Windows app does.
/// </summary>
internal sealed partial class LinuxBensonApplication : IOverlayHost, IOwnWindowsProvider, IDisposable
{
    private readonly IClassicDesktopStyleApplicationLifetime _lifetime;
    private readonly LinuxPlatform _platform;
    private readonly LinuxSecretStore _secrets;
    private readonly AppState _state;
    private readonly ToDoList _toDos = new();
    private PhoneRemote? _phone;
    private readonly SafetyGate _safety = new();
    private readonly ActionJournal _journal = new();
    private readonly JarvisMemoryStore _memory;
    private readonly EarlybirdLocalStt _earlybird = EarlybirdLocalStt.Shared;
    private readonly PulseAudioDevices _audioDevices = new();
    private readonly PulseAudioCaptureService _capture;
    private readonly LinuxSoundCuePlayer _cues;
    private readonly LinuxTtsPlayer _tts;
    private readonly NoSystemSpeechEngine _systemSpeech = new();
    private readonly SherpaParakeetStt _parakeet;
    private readonly SherpaSileroVad _silero;
    private readonly SherpaVoiceModel _voiceModel;
    private readonly GuideModeController _guide;
    private readonly WakeAndSttController _wakeStt;
    private readonly OnOff _onOff;
    private readonly JarvisOrchestrator _orchestrator;
    private readonly SessionEvents _sessionEvents = new();
    private DesktopNotifications? _notifications;
    private readonly InstanceChannel? _channel;
    private readonly PrivacyMaskingStatus _masking;

    private TopBarWindow _topBar = null!;
    private ReplyCardWindow _reply = null!;
    private NoteWindow _notes = null!;

    /// <summary>In a call, and while Benson takes notes, only its name counts.</summary>
    private readonly CallWatch _calls = new(PulseAudioDevices.IsAnotherAppInCall);

    private Func<bool> Held(CallWatch calls) => () => _orchestrator is { IsTakingNotes: true } || calls.IsInCall();
    private OverlayManager _overlays = null!;
    private ImageDesk _images = null!;
    private ImageWindow _image = null!;
    private SettingsWindow _settings = null!;
    private TrayController? _tray;

    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _updateTimer;
    private readonly AutoUpdater _updater;
    private readonly UpdateNews _news;
    private UpdateQuestionWindow? _updateQuestion;
    private readonly DispatcherTimer _siteTimer;
    private readonly DispatcherTimer _drawingTimer;
    private int _drawingCheckBusy;
    private int _siteCheckBusy;
    private int _lastSiteFrontPid;
    private readonly LiveScreenBuffer _liveScreen;
    private readonly VoicePackResidency _voicePackStay;
    private CancellationTokenSource? _parakeetDownloadCts;
    private bool _wasListeningBeforeLock;
    private bool _isLocked;
    private int _shutdown;
    private bool _disposed;

    public LinuxBensonApplication(IClassicDesktopStyleApplicationLifetime lifetime, LinuxPlatform platform, LinuxSecretStore secrets, AppState state, InstanceChannel? channel)
    {
        _lifetime = lifetime;
        _platform = platform;
        _secrets = secrets;
        _state = state;
        AssistantName.Follow(_state);
        _memory = new JarvisMemoryStore { IsOn = () => state.UsesMemory, LearnsFacts = () => state.LearnsFacts };
        _channel = channel;

        _platform.Accessibility.UpdateExcludedApps(_state.ExcludedAppNameSet());
        _platform.Vision.UpdateExcludedApps(_state.ExcludedAppNameSet());
        _platform.Vision.SetOwnWindowsProvider(this);
        _masking = new PrivacyMaskingStatus(() => TesseractOcr.IsAvailable, _platform.Session.IsWayland);

        _capture = new PulseAudioCaptureService(_audioDevices, _state.AppendLog);
        _cues = new LinuxSoundCuePlayer(_state);
        _tts = new LinuxTtsPlayer(_state.AppendLog) { Speed = () => _state.ReplyVoiceSpeed };
        _parakeet = new SherpaParakeetStt(_state.AppendLog);
        _parakeet.SetActiveModelChoice(_state.ParakeetModelChoice);
        _silero = new SherpaSileroVad(_state.AppendLog);
        _voiceModel = new SherpaVoiceModel(_state.AppendLog);
        _guide = new GuideModeController(_state, _platform.Vision, _cues, this);

        _wakeStt = new WakeAndSttController(_state, _capture, _earlybird, _parakeet, _silero, _systemSpeech, _cues,
            hasRunningTask: () => _orchestrator is { HasRunningTask: true });
        _wakeStt.ConfigureInputDevice(_state.SelectedAudioInputDeviceId, _state.PreferBuiltInMicOverBluetooth);
        _wakeStt.IsOpenMicHeldForMedia = Held(_calls);
        _wakeStt.PlainYesNeedsName = true;
        _wakeStt.VoiceModel = _voiceModel;
        var everyday = new LinuxEverydayWords();
        _wakeStt.OwnWords = new OwnWords(() => _state.OwnWords, words => _state.OwnWords = words, everyday, _state.AppendLog);

        OpenRouterPrivacyStore.Begin();
        if (_state.ProviderChoice == LLMProviderChoice.OpenRouter) _ = OpenRouterPrivacyStore.Shared.RefreshIfStale();
        _state.ChatGPT.StartKeepingFresh();
        _orchestrator = new JarvisOrchestrator(
            _state, _secrets, _safety, _journal, _memory, _guide,
            _platform.Accessibility, _platform.Input, _platform.Vision, _platform.Recorder, _platform.Tools,
            _parakeet, _earlybird, _tts, _cues, this,
            _wakeStt.ResetForConfirmation, _wakeStt.MarkEmergencyStop,
            _wakeStt.OpenMicStillInUse, _wakeStt.ForceSleep, _wakeStt.SetOutputSpeechMuted)
        {
            WindowTextReader = _platform.TextReader,
            OpenedSites = new OpenedSites(BensonPaths.OpenedSitesFilePath),
            Conversation = new ConversationMemory(BensonPaths.ConversationFilePath, () => _state.RemembersConversation),
            Shortcuts = new VoiceShortcutStore(),
            EverydayWords = everyday,
            ToDos = _toDos,
            Skills = new(new SkillStore(BensonPaths.SkillsFilePath, () => _state.UsesSkills), new SkillRecorder(() => _state.UsesSkills)) { Habits = new SkillHabits(BensonPaths.SkillHabitsFilePath, () => _state.SuggestsSkills) },
            CurrentAddress = _wakeStt.CurrentAddress,
            ConsumeLatestAddress = _wakeStt.ConsumeLatestAddress,
            SecondsSinceLastWord = _wakeStt.SecondsSinceLastWord,
            DropTalkAfterMention = _wakeStt.DropTalkAfterMention,
            TakeBackOpenMicUse = _wakeStt.TakeBackOpenMicUse,
            IsScreenLocked = () => _isLocked
        };
        _wakeStt.GetReadyWith(_orchestrator);
        _onOff = new OnOff(_state, _wakeStt, _orchestrator, new OnOff.Surroundings
        {
            HasMicrophone = () => _capture.IsRunning || _audioDevices.GetInputDevices().Count > 0,
            IsSpeaking = () => _tts.IsSpeaking,
            IsTyping = () => _topBar is { IsTypingMode: true },
            ShowTyping = show =>
            {
                if (show) _topBar.EnterTypingMode();
                else _topBar.ExitTypingMode(restoreFocus: true);
            },
            IsSomethingPlaying = PulseAudioDevices.IsAnotherAppPlaying,
            SetMuteKeyActive = _platform.Input.SetMuteKeyActive
        });

        _voicePackStay = new VoicePackResidency(LoadVoicePack, () => _ = _parakeet.UnloadFromMemoryAsync());
        _liveScreen = new LiveScreenBuffer(
            start: () => _platform.Vision.StartLiveBuffer(false, 0, _state.ExcludedAppNameSet()),
            stop: _platform.Vision.StopLiveBuffer,
            log: _state.AppendLog);

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _pollTimer.Tick += (_, _) => Poll();
        // Wayland may ask for screen access again after a relaunch, with nobody there to answer: install on quit only.
        _updater = new AutoUpdater(
            _state,
            new AutoUpdaterOptions
            {
                CurrentVersion = Program.Version,
                Windows = false,
                InstallsWhenIdle = !_platform.Session.IsWayland
            },
            CurrentActivity, RequestQuit, AskAboutUpdates, _state.AppendLog);
        _news = UpdateNews.For(_state, _updater, new UpdateNews.Shell
        {
            Activity = CurrentActivity,
            IsAskingAboutUpdates = () => _updateQuestion is not null,
            // Where nobody can tell, somebody is taken to be there.
            SecondsSinceInput = () => _platform.Input.HasGlobalMonitor ? (Environment.TickCount64 - _platform.Input.LastInputAt) / 1000.0 : 0,
            IsFilmOrTalk = () => _platform.Accessibility.HasFullScreenAppInFront,
            IsPointerOnCard = () => _topBar.IsPointerOnUpdateCard,
            Open = OpenInBrowser,
            Secrets = _secrets,
            OpenSettings = ShowSettingsWindow,
            OnAppThread = action => Dispatcher.UIThread.Post(action)
        });
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _updateTimer.Tick += (_, _) => _updater.Tick();

        // Bank, payment and password manager sites (and sites the user hides): the browsers that show are read over
        // AT-SPI when another app comes to the front and about once a second while Benson is awake or working. While
        // one shows such a site, Privacy Shield hides that browser like a hidden app.
        SensitiveSiteGuard.Shared.Configure(
            frontmost: () => _platform.Accessibility.GetFrontmostApp(),
            readAddress: _platform.Accessibility.ReadFrontTabAddress,
            isRunning: pid => Directory.Exists($"/proc/{pid}"),
            readWindow: _platform.Accessibility.ReadTabAddress,
            windowsFromTop: _platform.Accessibility.WindowsForPages);
        _siteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _siteTimer.Tick += (_, _) =>
        {
            RefreshSensitiveSites(force: false);
            if (_updater.IsUpdatingNow) _updater.Tick();
            _news.Tick();
        };
        _drawingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _drawingTimer.Tick += (_, _) => WatchDrawings();
    }

    // ---------------- startup ----------------

    /// <summary>"Reduce animation" in GNOME's accessibility settings keeps Benson's mark and pointer still.</summary>
    private async Task FollowMotionSettingAsync()
    {
        if (ProcessRunner.FindOnPath("gsettings") is not { } gsettings) return;
        var read = await ProcessRunner.RunAsync(gsettings, ["get", "org.gnome.desktop.interface", "enable-animations"], TimeSpan.FromSeconds(3));
        _state.KeepsStill = read.Stdout.Contains("false", StringComparison.Ordinal);
        BensonMarkView.AnimationsAllowed = !_state.KeepsStill;
    }

    public void Start()
    {
        _ = FollowMotionSettingAsync();
        _orchestrator.RecallEarlierConversation();
        _topBar = new TopBarWindow(
            _state,
            _guide,
            hasRunningTask: () => _orchestrator.HasRunningTask,
            onStop: () =>
            {
                if (_platform.Recorder.IsRecording) _ = StopRecordingAsync();
                else _orchestrator.EmergencyStop();
            },
            onUndo: () => _ = _orchestrator.UndoLastTaskAsync(),
            onResolveConfirmation: approved =>
            {
                if (!approved && _state.PendingConfirmation is not null) _state.AppendLog(SafetyGate.TurnedDownWithClick);
                _safety.Answer(approved, p => _state.PendingConfirmation = p, _tts.Stop);
            },
            onResume: () => _orchestrator.ResumeFromUserPause(),
            onSubmit: cmd =>
            {
                _wakeStt.CancelPendingCaptureForExternalCommand();
                _wakeStt.OwnWords?.Typed(cmd);
                _orchestrator.HandleUserCommand(cmd, fromOpenSession: false);
            },
            onSteer: note => _orchestrator.InjectSteeringNote(note, fromOpenSession: false),
            onVoiceTap: () => _onOff.VoiceTapped(),
            onEndOpenSession: () => _wakeStt.EndOpenSessionNow(),
            onTypingShown: () =>
            {
                _cues.Play(SoundCue.Wake);
                _orchestrator.PrewarmActiveProvider(forSpeech: false);
                // In GNOME's overview the bar cannot be seen, and what is typed goes to the search there.
                _ = Task.Run(() =>
                {
                    if (_orchestrator.LeaveAllWindows()) _topBar.EnterTypingMode();
                });
            },
            onStopWatching: () => _orchestrator.StopWatching(),
            isPointerKnown: !_platform.Session.IsWayland) { News = _news, OnShowing = _orchestrator.TellBar };
        _topBar.ShowToDos(_toDos);
        _state.Languages.Resume();
        _ = _state.Languages.OfferOnceAsync();
        _phone = new PhoneRemote(_state, _secrets, _orchestrator.HandsForPhone(words =>
        {
            _wakeStt.CancelPendingCaptureForExternalCommand();
            _wakeStt.OwnWords?.Typed(words);
        }), BensonPaths.PhonesFilePath);
        _phone.Start();
        _state.PhoneSetting = (() => _phone.IsOn, () => _settings.ShowPhone());
        _reply = new ReplyCardWindow(_state, () => _topBar.ScreenRect(), text => _platform.Tools.SetClipboard(text));
        _orchestrator.Microphone = _capture;
        _orchestrator.HearsTheComputer = ComputerSound.Hear;
        _orchestrator.Voices = _voiceModel;
        _orchestrator.WatchCalls(_calls.IsInCall);
        _orchestrator.PrintsNotes = static (card, path) => Dispatcher.UIThread.InvokeAsync(() => NotePaper.PrintAsync(card, path));
        _notes = new NoteWindow(_state, text => _platform.Tools.SetClipboard(text), _orchestrator.SaveNotes, file => _ = _platform.Tools.ShowInFolderAsync(file), _orchestrator.AnswerOffer);
        _overlays = new OverlayManager(_state, _guide, () => _topBar);
        _orchestrator.Images = _images = new ImageDesk(_state, _secrets, DownloadsFolder.Find(), new LinuxWallpaper(LinuxSession.Current().Desktop));
        _image = new ImageWindow(_state, _images, file => _ = _platform.Tools.ShowInFolderAsync(file)) { Moved = _reply.KeepOffInk, Before = () => [_errandCards, _reply, _topBar] };
        _notes.IsImageThere = () => _images.IsShowing;
        _images.Changed += () => Dispatcher.UIThread.Post(_notes.Sync);
        // The reply card keeps clear of drawings, and of an image under the bar.
        _reply.InkAreas = () => _image.SmallRect() is { } image ? [.. _overlays.InkAreas, image] : _overlays.InkAreas;
        _overlays.IsActing = () => _platform.Input.IsCurrentlyActing;
        _overlays.IsCovered = p => _topBar.ScreenRect()?.Contains(p) == true || _reply.ScreenRect()?.InsetBy(12, 12).Contains(p) == true || _image.ScreenRect()?.Contains(p) == true || _notes.ScreenRect()?.Contains(p) == true;
        _overlays.Click = _platform.Input.PassOnClick;
        _overlays.Scroll = _platform.Input.PassOnScroll;
        _overlays.InkChanged += _reply.KeepOffInk;
        _settings = new SettingsWindow(BuildSettingsHost());

        var avaloniaClipboard = new AvaloniaClipboardBridge(() => TopLevel.GetTopLevel(_topBar)?.Clipboard, _platform.Tools.Clipboard);
        _platform.Tools.Clipboard = avaloniaClipboard;

        _tray = TrayController.TryCreate(this, _state, text => _platform.Tools.SetClipboard(text));

        _notifications = new DesktopNotifications(_state.AppendLog);
        _notifications.Clicked += () => Dispatcher.UIThread.Post(_orchestrator.ShowLastReplyAgain);
        _orchestrator.CanTellWhoIsThere = _platform.Input.HasGlobalMonitor;
        (_orchestrator.Away.Send, _orchestrator.Away.Withdraw) = (_notifications.Send, _notifications.Withdraw);

        _state.RegionLuminanceSampler = rect => _platform.Vision.RegionLuminance(rect);
        _state.GetDisplays = () => Dispatcher.UIThread.Invoke(() => _topBar.Screens.All
            .Select(s => new RectD(s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height)).ToList());
        _state.MeasureInk = InkView.TextSize;
        _state.GetFrontmostPid = () => { try { return _platform.Accessibility.GetFrontmostApp().Pid; } catch { return 0; } };
        _state.IsSpeaking = () => _tts.IsSpeaking;
        _state.IsComputerSilent = () => !(LinuxTtsPlayer.HasSystemVoice || _tts.IsDarianBinaryAvailable(_state.VoiceReplyChoice)) || PulseAudioDevices.IsSoundOff();
        _state.Announce = (words, isUrgent) => _ = ScreenReader.AnnounceAsync(words);
        (_safety.SaidYes, _safety.SaidNo, _safety.AgreedInWords) = (_state.ShowYes, _state.ShowNo, _state.ShowYesTo);
        _state.ReplySpeakRequested += OnReplySpeak;
        _state.ReplyGoesSilent += _tts.EndStreamingReplySilently;
        _state.VoiceReplyDisabled += _tts.Stop;
        _state.PropertyChanged += OnStateChanged;
        _state.DrawingsChanged += OnDrawingsChanged;
        _ = new Benson.Core.Ink.MarkFollower(_state, _platform.Accessibility, RunOnUiThread);

        _wakeStt.IsTtsSpeaking = () => _tts.IsSpeaking;
        _wakeStt.FollowReplies(_tts);
        _wakeStt.StopTtsRequested = _tts.Stop;
        _wakeStt.LiveDictationAcceptCheck = _ =>
        {
            if (_platform.Accessibility.IsSecureInputEnabled()) return false;
            var f = _platform.Accessibility.GetFrontmostApp();
            if (PrivacyAppPolicy.IsSystemSecurityOrSelf(f.ProcessName, f.Pid) || PrivacyAppPolicy.IsPrivacyBlocked(f.AppName, f.ProcessName, _state.ExcludedAppNameSet()))
                return false;
            return !SafetyGate.TerminalAndScriptingApps.Contains(PrivacyAppPolicy.NormalizeProcessName(f.AppName)) &&
                   !SafetyGate.TerminalAndScriptingApps.Contains(PrivacyAppPolicy.NormalizeProcessName(f.ProcessName));
        };
        _wakeStt.Joining = _orchestrator.CommandJoining;
        _wakeStt.CommandCommitted += (c, open) => _orchestrator.HandleUserCommand(c, open);
        _wakeStt.SteeringNoteReceived += (n, open) => _orchestrator.InjectSteeringNote(n, open);
        _wakeStt.EmergencyStopRequested += () => _orchestrator.EmergencyStop();
        _wakeStt.SleepRequested += () => _orchestrator.SleepListening();
        _wakeStt.ConfirmationResolved += approved => _safety.Answer(approved, p => _state.PendingConfirmation = p, _tts.Stop);
        _wakeStt.MessageAnswered += (answer, mayMeanYes) => _orchestrator.TakeMessageAnswer(answer, mayMeanYes);
        _wakeStt.CardWordsHeard += _orchestrator.TakeCardWords;
        _wakeStt.WakeDetected += SyncStatusPillNow;
        _wakeStt.SpeculativeTargetDetected += t => _orchestrator.HandleSpeculativeTarget(t);
        _wakeStt.PerceptionWarmupRequested += p => _orchestrator.WarmTurn1Perception(p);
        _wakeStt.SpeculativeDraftRequested += (d, open) => _orchestrator.StartSpeculativeDraft(d, open);
        _wakeStt.SpeculativeDraftCancelled += () => _orchestrator.CancelSpeculativeDraft();
        _wakeStt.LiveScrollDetected += c => _orchestrator.PerformLiveScroll(c);
        _wakeStt.LiveDictationStarted += t => _orchestrator.StartLiveDictation(t);
        _wakeStt.LiveDictationDelta += d => _orchestrator.AppendLiveDictationDelta(d);
        _wakeStt.LiveDictationFinished += () => _orchestrator.FinishLiveDictation();
        _wakeStt.SmartDictationCommitted += c => _orchestrator.HandleSmartDictation(c);
        _wakeStt.SessionSlept += OnSessionSlept;
        _wakeStt.SpeechOnsetPrewarm += () => _orchestrator.PrewarmActiveProvider();
        _wakeStt.MicFailureReported += _ => { _settings.RefreshMicStatus(); _tray?.Refresh(); SyncStatusPillNow(); };
        _wakeStt.MicFailureCleared += () => { _settings.RefreshMicStatus(); _tray?.Refresh(); SyncStatusPillNow(); };
        _capture.CaptureFailed += d => _wakeStt.ReportMicFailure(d);
        _capture.CaptureRecovered += () => _wakeStt.ClearMicFailure();
        SensitiveSiteGuard.Shared.HiddenChanged += OnSensitiveSiteHiddenChanged;
        SensitiveSiteGuard.Shared.MorePaintedOver += OnMorePaintedOver;

        _platform.Input.DoubleEscapeAbort += OnKeyboardAbort;
        _platform.Input.ShortcutPressed += OnShortcut;
        _platform.Input.RefusedHotkeysChanged += () => _settings.RefreshShortcutStatus();
        _platform.Input.HumanMouseOverride += () => _orchestrator.PauseForUserTakeover();
        _platform.Input.CursorGlideFrame += _state.FollowPointer;
        _platform.Input.PushToTalkDown += () => _wakeStt.BeginPushToTalkCapture();
        _platform.Input.PushToTalkUp += () => _wakeStt.EndPushToTalkCapture();
        _platform.Input.UserClickObserved += pt => _guide.HandleUserClick(pt);

        _sessionEvents.LockChanged += locked =>
        {
            _isLocked = locked;
            if (locked) PauseForLock("screen locked");
            else ResumeAfterLock();
        };
        _sessionEvents.SleepChanged += sleeping =>
        {
            if (sleeping) PauseForLock("system sleep");
            else ResumeAfterLock();
        };
        _ = _sessionEvents.StartAsync();

        if (_channel is not null) _channel.CommandReceived += OnChannelCommand;

        _state.IsEarlybirdAvailable = EarlybirdLocalStt.IsAvailableOnDisk();
        _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
        _state.IsSileroVadInstalled = _silero.IsModelCachedOnDisk;
        _platform.Input.UpdateHotkeys(_state.Shortcuts, _state.PushToTalkTrigger);
        try { _platform.Input.StartHardwareMonitor(); } catch (Exception ex) { _state.AppendLog($"Input monitor error: {ex.Message}"); }
        // Smart speech detection (Silero) is always on.
        _silero.SetEnabled(true);
        try { _silero.WarmLoadIfCached(); } catch { }
        _voiceModel.WarmLoadIfCached();

        RefreshPermissions();
        if (ListeningPersistencePolicy.ShouldRunWakeListener(_state.ListeningEnabled, _state.IsListeningPausedForLock, _state.Permissions.Microphone) && !_capture.IsRunning)
            StartWakeListener();

        SyncLiveVisionBuffer();
        _topBar.SyncNow();
        _pollTimer.Start();
        _updateTimer.Start();
        _siteTimer.Start();
        RefreshSensitiveSites(force: true);
        LocalScheduler.Shared.Begin(LocalScheduler.DefaultStoragePath, item => _orchestrator.MustWait(item, _isLocked), _orchestrator.ScheduledItemIsDue);
        if (_platform.Problem is { } problem) _state.AppendLog($"Platform: {problem}");
        _state.AppendLog($"Benson for Linux started: {_platform.Session.Describe()}, input {_platform.Input.BackendName}, capture {_platform.Vision.SourceName}.");
        _masking.LogOnce(true, _state.AppendLog);

        if (!_state.HasUsablePrimaryProvider || !_state.HasCompletedOnboarding)
            DispatcherTimer.RunOnce(() => _settings.Open(), TimeSpan.FromMilliseconds(300));
        _news.AfterStart(_state, Program.Version);
        _ = GiveWebViewsAsync();
    }

    private SettingsHost BuildSettingsHost() => new(
        State: _state,
        ToDos: _toDos,
        Phone: _phone,
        VoiceId: VoiceIdSetup.Tools.For(_state, _wakeStt),
        Secrets: _secrets,
        Memory: _memory,
        Devices: _audioDevices,
        PlatformSummary: PlatformSummary,
        Capabilities: Capabilities,
        CanDo: () => (_platform.Vision.HasPermission, _platform.Input.IsAvailable),
        DiagnosticsText: DiagnosticsText,
        CopyToClipboard: text => _platform.Tools.SetClipboard(text),
        OpenCommandBar: () => _topBar.EnterTypingMode(),
        SetListening: SetListening,
        NewSession: () =>
        {
            _orchestrator.ClearSession();
            _state.ShowBarNote(JarvisOrchestrator.NewSessionReply, 2);
        },
        DownloadParakeet: () => _ = DownloadParakeetAsync(),
        RemoveParakeet: () => _ = RemoveParakeetAsync(),
        RetryMicrophone: () => _wakeStt.RetryMicrophone(),
        MicFailure: () => _wakeStt.LastMicFailureDetail,
        LaunchAtLogin: () => Autostart.IsEnabled,
        SetLaunchAtLogin: Autostart.SetEnabled,
        UpdatesInstallWhenIdle: _updater.InstallsWhenIdle,
        RestartToUpdate: RestartToUpdate,
        InstallGnomeShortcuts: async () => (await GnomeShortcuts.InstallAsync(Environment.ProcessPath ?? "benson", _state.Shortcuts).ConfigureAwait(false)).Detail,
        RefusedShortcuts: RefusedShortcutsText,
        DesktopHoldsShortcuts: _platform.Session.IsWayland,
        OpenPersonaFile: () => new PersonaFile().OpenInDefaultEditor(_platform.Tools),
        OpenMemoryFile: () => _memory.OpenInDefaultEditor(_platform.Tools),
        VoiceShortcuts: _orchestrator.Shortcuts,
        OpenShortcutsFile: () => _orchestrator.Shortcuts?.OpenInDefaultEditor(_platform.Tools),
        OpenFile: _platform.Tools.OpenFileInDefaultEditor,
        Skills: _orchestrator.SkillEditing,
        RunScheduled: item => _orchestrator.ScheduledItemIsDue(item, secondsLate: 0),
        SeesInput: _platform.Input.HasGlobalMonitor,
        Input: _platform.Input,
        OpenBrowser: OpenInBrowser,
        OpenLink: OpenLink,
        News: _news,
        MiniApps: () => _orchestrator.MiniApps,
        BackgroundTasks: () => _orchestrator.Errands,
        NoOwnBrowser: () => _noOwnBrowser,
        PrivacyMaskingWarning: () => _masking.Warning(true),
        LoadModels: () => OpenRouterCatalog.FetchCatalogAsync(),
        PreviewVoice: () => _tts.Speak($"Hi, I'm {AssistantName.Current}. This is how replies will sound.", _state.VoiceReplyChoice, _wakeStt.SetOutputSpeechMuted),
        Quit: RequestQuit);

    private static Task<bool> OpenInBrowser(Uri url) =>
        Task.Run(() => ProcessRunner.FindOnPath("xdg-open") is { } xdg && ProcessRunner.LaunchDetached([xdg, url.AbsoluteUri]));

    /// <summary>Opens a page about Benson. A form there already names the version, the system and the model.</summary>
    public void OpenLink(AboutBenson.Link link) => _ = OpenInBrowser(link.Address(AboutBenson.Computer(
        Program.Version, $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription}, {_platform.Session.Describe()}", _state.ProviderChoice, _state.OpenRouterModelId)));

    public string PlatformSummary()
    {
        var s = _platform.Session;
        string text = $"Session: {s.Describe()}. Input: {_platform.Input.BackendName}. Screen: {_platform.Vision.SourceName}.";
        if (_platform.Problem is { } p) text += $" Problem: {p}";
        return text;
    }

    public IReadOnlyList<(string Key, string Value)> Capabilities()
    {
        var s = _platform.Session;
        return
        [
            ("Clicking and typing", _platform.Input.IsAvailable ? _platform.Input.BackendName : "Unavailable"),
            ("Screen capture", _platform.Vision.HasPermission ? _platform.Vision.SourceName : "Unavailable"),
            ("App controls", _platform.Accessibility.HasPermission ? "AT-SPI" : "Unavailable (AT-SPI bus not running)"),
            ("Global shortcuts", _platform.Input.MonitorName ?? (s.IsWayland ? "Desktop shortcuts (see Shortcuts)" : "Unavailable")),
            ("Stop on mouse move, Esc twice", _platform.Input.HasGlobalMonitor ? "On" : "Not available on Wayland"),
            ("Key storage", _secrets.Keyring.IsAvailable() ? "Secret Service keyring" : "No keyring found"),
            ("Text recognition (OCR)", TesseractOcr.IsAvailable ? "tesseract" : "Not installed (sudo apt install tesseract-ocr)"),
            ("Spoken replies", _tts.Describe(_state.VoiceReplyChoice)),
            ("Screen recording", _platform.Recorder.IsAvailable ? "ffmpeg" : "Needs ffmpeg on X11"),
            ("Overlay drawings", _overlays?.IsEnabled == true ? "On" : "Needs a compositor")
        ];
    }

    private string RefusedShortcutsText()
    {
        var refused = _platform.Input.RefusedHotkeys;
        if (refused.Count == 0)
            return _platform.Input.MonitorName is null ? "Global shortcuts are not available in this session; use desktop shortcuts below." : string.Empty;
        var names = refused.Select(r => $"{_state.KeysFor(r)?.Name} ({KeyCombo.Label(r)})");
        if (_platform.Session.IsWayland)
            return $"Your desktop did not give {AssistantName.Current} {string.Join(" and ", names)}. Choose other keys, or set them in the desktop's keyboard settings.";
        return $"Another app already uses {string.Join(" and ", names)}. {AssistantName.Current} still sees it, but so does that app. Pick another shortcut.";
    }

    private string DiagnosticsText()
    {
        var perms = _state.Permissions;
        var snapshot = new DiagnosticsSnapshot(
            AppVersion: typeof(LinuxBensonApplication).Assembly.GetName().Version?.ToString(3) ?? BensonInfo.Version,
            Build: "linux",
            OsVersion: $"{Environment.OSVersion.VersionString}; {_platform.Session.Describe()}",
            Settings:
            [
                ("Provider", _state.ProviderChoice.DisplayName()),
                ("Effort", _state.ReasoningEffort.DisplayName()),
                ("Speech", SpeechSummary()),
                ("Wake word", _state.WakeWord),
                ("Hidden sites", SensitiveSites.UserSites(_state.ExcludedEntries()).Count.ToString()),
                ("Browser hidden for a site", SensitiveSiteGuard.Shared.HiddenBrowsers.Count > 0 ? "yes" : "no"),
                ("Listening", _state.IsWakeListeningEnabled ? "on" : "off")
            ],
            Models: [("Anthropic", _state.AnthropicFastModel), ("OpenAI", _state.OpenAIFastModel), ("ChatGPT", _state.ChatGPTModelId), ("OpenRouter", _state.OpenRouterModelId), ("DeepSeek", _state.DeepSeekModelId), ("Gemini", _state.GeminiModelId)],
            Permissions: Capabilities().Concat([("Microphone", perms.Microphone ? "ok" : "unavailable")]).ToList(),
            Timings: [],
            LastError: _state.LastErrorMessage,
            RecentLog: _state.GetRecentLog().TakeLast(40).ToList(),
            Memory: ProcessMemoryDiagnostics.CaptureRows());
        return DiagnosticsReport.Render(snapshot);
    }

    // ---------------- events ----------------

    /// <summary>The shortcut talks first: again to stop, twice quickly to type (<see cref="TalkShortcut"/>).</summary>
    private void OnTalkShortcut()
    {
        if (_wakeStt.ShortcutPressed(_topBar.IsTypingMode) is TalkShortcut.Act.OpenTyping or TalkShortcut.Act.CloseTyping)
            _topBar.ToggleTypingMode();
    }

    private void OnShortcut(ShortcutUse use)
    {
        if (use == ShortcutUse.Talk) OnTalkShortcut();
        else if (use == ShortcutUse.Notes) _ = _orchestrator.NotesKeyPressedAsync();
        else if (use == ShortcutUse.VoiceId) Dispatcher.UIThread.Post(_state.ToggleVoiceId);
        else if (use == ShortcutUse.OnOff) Dispatcher.UIThread.Post(_onOff.OnOffPressed);
        else if (use == ShortcutUse.Mute) Dispatcher.UIThread.Post(_onOff.MutePressed);
    }

    private void OnChannelCommand(string command)
    {
        Dispatcher.UIThread.Post(() =>
        {
            switch (command)
            {
                case "talk": OnTalkShortcut(); break;
                case "command-bar": _topBar.ToggleTypingMode(); break;
                case "stop": _orchestrator.EmergencyStop(); break;
                case "on-off": _onOff.OnOffPressed(); break;
                case "mute": _onOff.MutePressed(); break;
                case "notes": _ = _orchestrator.NotesKeyPressedAsync(); break;
                case "voice-id": _state.ToggleVoiceId(); break;
                case "settings": _settings.Open(); break;
                case "toggle-listening": SetListening(!_state.IsWakeListeningEnabled); break;
                case "quit": RequestQuit(); break;
                case "show": _topBar.EnterTypingMode(); break;
            }
        });
    }

    private void OnKeyboardAbort()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!KeyboardAbortPolicy.ShouldAct(CurrentWork())) return;
            _topBar.ExitTypingMode(restoreFocus: false);
            _orchestrator.EmergencyStop();
        });
    }

    private void OnReplySpeak(string text, bool isFinal)
    {
        var voice = _state.SpokenVoice;
        if (voice == DarianVoiceChoice.Off) return;
        if (isFinal) _tts.FinishStreamingReply(text, voice, _wakeStt.SetOutputSpeechMuted);
        else _tts.SpeakStreamingSnapshot(text, voice, _wakeStt.SetOutputSpeechMuted);
    }

    private void OnSessionSlept()
    {
        _liveScreen.Stop();
        _orchestrator.ForgetOnSleep();
        SyncParakeetResidency();
        SyncStatusPillNow();
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppState.Phase):
                _platform.Vision.SetActingHighFps(_state.Phase == JarvisPhase.Acting);
                if (_state.Phase == JarvisPhase.Thinking) _tts.WarmUp(_state.SpokenVoice);
                SyncLiveVisionBuffer();
                _tray?.Refresh();
                break;
            case nameof(AppState.IsWakeListeningEnabled):
            case nameof(AppState.ListeningEnabled):
            case nameof(AppState.IsListeningPausedForLock):
            case nameof(AppState.IsMuted):
            case nameof(AppState.WakeWord):
            case nameof(AppState.LastReplyText):
            case nameof(AppState.ActiveWatcherSummary):
            case nameof(AppState.AvailableUpdateTag):
            case nameof(AppState.UpdateStatus):
            case nameof(AppState.UsesLive):
            case nameof(AppState.HasOpenRouterKey):
            case nameof(AppState.HasPro):
            case nameof(AppState.ProviderChoice):
            case nameof(AppState.Live):
                _tray?.Refresh();
                break;
            case nameof(AppState.SelectedAudioInputDeviceId):
                _wakeStt.ConfigureInputDevice(_state.SelectedAudioInputDeviceId, _state.PreferBuiltInMicOverBluetooth);
                _wakeStt.ApplyInputDevicePreferenceChange();
                break;
            case nameof(AppState.IsSessionAwake):
                _tray?.Refresh();
                SyncLiveVisionBuffer();
                SyncParakeetResidency();
                if (_state.IsSessionAwake) RefreshSensitiveSites(force: true);
                break;
            case nameof(AppState.ExcludedPrivacyApps):
            {
                var excluded = _state.ExcludedAppNameSet();
                _platform.Vision.UpdateExcludedApps(excluded);
                _platform.Accessibility.UpdateExcludedApps(excluded);
                SyncLiveVisionBuffer();
                break;
            }
            case nameof(AppState.UseVoiceId):
            case nameof(AppState.VoiceId):
                _tray?.Refresh();
                break;
            case nameof(AppState.TalkKeys):
            case nameof(AppState.StopKeys):
            case nameof(AppState.OnOffKeys):
            case nameof(AppState.MuteKeys):
            case nameof(AppState.NotesKeys):
            case nameof(AppState.VoiceIdKeys):
            case nameof(AppState.PushToTalkTrigger):
                _platform.Input.UpdateHotkeys(_state.Shortcuts, _state.PushToTalkTrigger);
                _settings.RefreshShortcutStatus();
                break;
            case nameof(AppState.SttMode):
                if (!_state.SttMode.UsesEarlybirdTriggerWhenAvailable())
                    _ = _earlybird.UnloadFromMemoryAsync();
                _wakeStt.SyncSttMode();
                SyncParakeetResidency();
                break;
            case nameof(AppState.ParakeetModelChoice):
                _parakeetDownloadCts?.Cancel();
                _parakeet.SetActiveModelChoice(_state.ParakeetModelChoice);
                _state.IsParakeetDownloading = false;
                _state.ParakeetStatusNote = string.Empty;
                _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
                _voicePackStay.Forget();
                SyncParakeetResidency();
                _settings.RefreshVoicePack();
                break;
            case nameof(AppState.ParakeetStatusNote):
            case nameof(AppState.IsParakeetInstalled):
            case nameof(AppState.IsParakeetDownloading):
            case nameof(AppState.IsSileroVadInstalled):
            case nameof(AppState.IsEarlybirdAvailable):
                _settings.RefreshVoicePack();
                break;
        }
    }

    private void Poll()
    {
        if (_disposed) return;
        if (_state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock && !_capture.IsRunning && _state.Permissions.Microphone)
            StartWakeListener();
        try { _state.PopoverMetrics.MemoryMb = (int)(Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024)); } catch { }
    }

    private void SetListening(bool enabled)
    {
        _wasListeningBeforeLock = false;
        _state.IsListeningPausedForLock = false;
        _state.ListeningEnabled = enabled;
        if (enabled) StartWakeListener();
        else _wakeStt.Stop();
        _tray?.Refresh();
        SyncStatusPillNow();
    }

    private void StartWakeListener()
    {
        try
        {
            _wakeStt.Start();
            _state.IsEarlybirdLoadedInRam = _earlybird.IsLoadedInRam;
        }
        catch (Exception ex)
        {
            _state.AppendLog($"Audio capture start failed: {ex.Message}");
        }
    }

    private void RefreshPermissions()
    {
        try
        {
            var perms = _platform.Tools.CheckPermissions();
            _state.Permissions = perms with
            {
                Accessibility = _platform.Accessibility.HasPermission,
                ScreenRecording = _platform.Vision.HasPermission && _platform.Input.IsAvailable
            };
        }
        catch
        {
            _state.Permissions = new PermissionStatus(Microphone: true, Accessibility: _platform.Accessibility.HasPermission, ScreenRecording: _platform.Vision.HasPermission);
        }
    }

    private void PauseForLock(string reason)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var decision = LockScreenListeningPolicy.EvaluatePause(_state.PauseListeningWhenLocked, _state.IsListeningPausedForLock, _capture.IsRunning, _state.IsSessionAwake, reason);
            if (!decision.ShouldPause) return;
            _wasListeningBeforeLock = decision.RememberWasListening;
            _state.IsListeningPausedForLock = true;
            if (decision.ShouldClearSessionAwake) _state.IsSessionAwake = false;
            if (decision.ShouldStopListening) { try { _wakeStt.Stop(); } catch { } }
            if (!string.IsNullOrEmpty(decision.LogMessage)) _state.AppendLog(decision.LogMessage);
            SyncStatusPillNow();
        });
    }

    private void ResumeAfterLock()
    {
        Dispatcher.UIThread.Post(() =>
        {
            try { LocalScheduler.Shared.CheckDueItemsNow(); } catch { }
            var decision = LockScreenListeningPolicy.EvaluateResume(_state.IsListeningPausedForLock, _isLocked, false, _wasListeningBeforeLock, _state.IsWakeListeningEnabled, _capture.IsRunning);
            if (!decision.ShouldResumeNow) return;
            if (decision.ShouldClearPausedFlag) _state.IsListeningPausedForLock = false;
            if (decision.ShouldRestartListening) StartWakeListener();
            _wasListeningBeforeLock = false;
            if (!string.IsNullOrEmpty(decision.LogMessage)) _state.AppendLog(decision.LogMessage);
            SyncStatusPillNow();
        });
    }

    private void SyncLiveVisionBuffer()
    {
        _liveScreen.Sync(_state.IsSessionAwake, _state.Phase, settings: _state.ExcludedPrivacyApps);
    }

    private void SyncParakeetResidency()
    {
        _voicePackStay.Sync(_state.IsSessionAwake, _state.NeedsParakeet && _parakeet.IsModelDownloaded);
    }

    private void LoadVoicePack() => _ = _parakeet.WarmLoadIfInstalledAsync().ContinueWith(loaded =>
    {
        if (!loaded.Result && SherpaLibrary.Note is { } note) _state.ParakeetStatusNote = note;
    }, TaskContinuationOptions.OnlyOnRanToCompletion);

    /// <summary>What recognizes speech, for diagnostics (it picks itself; Linux has no system speech engine).</summary>
    private string SpeechSummary() =>
        _state.SttMode == STTProviderMode.WindowsLocal
            ? "none (Earlybird files missing)"
            : _state.IsParakeetInstalled ? $"Earlybird + {_state.ParakeetModelChoice.ShortName()}" : "Earlybird";

    private void OnDrawingsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_disposed && _state.Drawings.Count > 0) _drawingTimer.Start();
        else _drawingTimer.Stop();
    });

    /// <summary>What marks something in an app goes when the user leaves that.</summary>
    private void WatchDrawings()
    {
        if (_disposed || Interlocked.Exchange(ref _drawingCheckBusy, 1) != 0) return;
        _ = Task.Run(() =>
        {
            try { _state.HandleForegroundAppChanged(_platform.Accessibility.GetFrontmostApp().Pid); }
            catch { }
            finally { Interlocked.Exchange(ref _drawingCheckBusy, 0); }
        });
    }

    /// <summary>
    /// Checks the front browser tab for a sensitive site, off the UI thread: when another app comes to the front,
    /// and about once a second while Benson is awake or working or a browser is hidden.
    /// </summary>
    private void RefreshSensitiveSites(bool force)
    {
        if (_disposed) return;
        bool active = _state.IsSessionAwake || _state.Phase != JarvisPhase.Sleeping || SensitiveSiteGuard.Shared.HiddenBrowsers.Count > 0;
        if (Interlocked.Exchange(ref _siteCheckBusy, 1) != 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                int frontPid = 0;
                try { frontPid = _platform.Accessibility.GetFrontmostApp().Pid; } catch { }
                bool frontChanged = frontPid != Interlocked.Exchange(ref _lastSiteFrontPid, frontPid);
                if (force || frontChanged) SensitiveSiteGuard.Shared.Refresh();
                else if (active) SensitiveSiteGuard.Shared.Tick();
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _siteCheckBusy, 0);
            }
        });
    }

    private void OnSensitiveSiteHiddenChanged(SensitiveSiteGuard.HiddenBrowser browser, bool hidden)
    {
        if (_disposed) return;
        string kind = browser.Match == SensitiveSiteMatch.BuiltIn ? "a bank or password manager site" : "a site you hide";
        _state.AppendLog(hidden
            ? $"Privacy: {browser.AppName} shows {kind}, so Benson leaves that browser alone"
            : $"Privacy: {browser.AppName} left the hidden site");
    }

    private void OnMorePaintedOver() => _state.AppendLog("Privacy: another browser window shows a site that Benson leaves alone, so it is painted over");

    private async Task DownloadParakeetAsync()
    {
        if (_state.IsParakeetDownloading) return;
        var choice = _state.ParakeetModelChoice;
        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _parakeetDownloadCts, cts)?.Cancel();
        _parakeet.SetActiveModelChoice(choice);
        _state.IsParakeetDownloading = true;
        _state.ParakeetStatusNote = $"Downloading {choice.ShortName()} ({choice.ApproxDownloadLabel()})\u2026";
        if (_state.UseSileroVad && !_silero.IsModelCachedOnDisk)
            _ = _silero.DownloadAndLoadAsync(new Progress<string>(m => _state.AppendLog($"Silero VAD: {m}")));
        _ = _voiceModel.DownloadAndLoadAsync(new Progress<string>(_state.AppendLog));
        try
        {
            var progress = new Progress<string>(m => { if (!cts.IsCancellationRequested) _state.ParakeetStatusNote = m; });
            bool ok = await _parakeet.DownloadModelAsync(progress, cts.Token).ConfigureAwait(false);
            if (!cts.IsCancellationRequested)
            {
                _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
                _state.ParakeetStatusNote = ok ? $"{choice.ShortName()} installed." : $"{choice.ShortName()} download failed.";
                if (ok) SyncParakeetResidency();
            }
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) _state.ParakeetStatusNote = $"Download failed: {ex.Message}";
        }
        finally
        {
            _state.IsParakeetDownloading = false;
        }
    }

    private async Task RemoveParakeetAsync()
    {
        try
        {
            await _parakeet.UnloadFromMemoryAsync().ConfigureAwait(false);
            _parakeet.RemoveDownloadedModel();
            _voicePackStay.Forget();
            _state.IsParakeetInstalled = false;
            _state.ParakeetStatusNote = "Voice pack removed.";
        }
        catch (Exception ex)
        {
            _state.ParakeetStatusNote = $"Remove failed: {ex.Message}";
        }
    }

    private async Task StopRecordingAsync()
    {
        var path = await _platform.Recorder.StopRecordingAsync().ConfigureAwait(false);
        _state.IsScreenRecording = false;
        _state.ScreenRecordingCountdown = null;
        if (!string.IsNullOrEmpty(path)) _state.ShowReply($"Saved recording: {System.IO.Path.GetFileName(path)}", autoHideAfter: 3.5);
        SyncStatusPillNow();
    }

    private void AskAboutUpdates()
    {
        _updateQuestion = new UpdateQuestionWindow(_state, _updater.InstallsWhenIdle);
        _updateQuestion.Closed += (_, _) => _updateQuestion = null;
        _updateQuestion.Show();
    }

    /// <summary>What Benson is doing, for the update that waits until it is doing nothing.</summary>
    private UpdateActivity CurrentActivity() => new(
        CurrentWork(),
        IsSessionAwake: _state.IsSessionAwake,
        IsWatching: _state.ActiveWatcherSummary is not null,
        IsDownloading: _state.IsParakeetDownloading,
        IsWindowInUse: _settings.IsInUse || _updateQuestion is not null,
        IsSettingsLeftOpen: _settings.IsVisible,
        HasConversation: _state.SessionTurnCount > 0,
        IsLocked: _isLocked,
        HasScheduledItems: LocalScheduler.Shared.IsDue(withinSeconds: 900));

    private KeyboardAbortActivity CurrentWork() => new(
        Phase: _state.Phase,
        HasRunningTask: _orchestrator.HasRunningTask,
        HasPendingConfirmation: _state.PendingConfirmation is not null,
        IsSpeaking: _tts.IsSpeaking,
        IsCommandBarVisible: _topBar.IsTypingMode,
        IsGuideActive: _guide.IsActive,
        IsRecording: _platform.Recorder.IsRecording,
        IsReplyStreaming: _state.IsReplyStreaming,
        IsPausedByUserTakeover: _orchestrator.IsPausedByUser || _state.PausedByUserTakeover);

    // ---------------- IOverlayHost ----------------

    /// <summary>Settings that nobody is in go as soon as a command begins, so "close your settings" has been done by then.</summary>
    private bool _settingsWentWithCommand;

    public void CloseSettingsPopover() => Dispatcher.UIThread.Post(() =>
    {
        _settingsWentWithCommand = _settings.IsVisible && !_settings.IsActive;
        if (_settingsWentWithCommand) _settings.Hide();
    });

    public async Task<(int Closed, IReadOnlyList<string> StillOpen)> CloseOwnWindowsAsync() => await Dispatcher.UIThread.InvokeAsync<(int, IReadOnlyList<string>)>(() =>
    {
        int closed = (_settingsWentWithCommand ? 1 : 0) + (_settings.IsVisible ? 1 : 0) + (_pageWindow is null ? 0 : 1);
        ClosePageWindow();
        _settingsWentWithCommand = false;
        _settings.Hide();
        return (closed, []);
    });
    public void RecordCommandHistory(string command) => _topBar.RecordCommandHistory(command);
    public Task<T> WithStatusPillDodgeAsync<T>(PointD globalPoint, Func<Task<T>> action) =>
        _topBar.WithTemporaryDodgeAsync(globalPoint, () => _image.WithDodgeAsync(globalPoint, _errandCards is { } cards ? () => cards.WithDodgeAsync(globalPoint, action) : action));
    public void SyncStatusPillNow() => _topBar?.SyncNow();
    public Task LeaveTypingAsync() => _topBar.LeaveTypingAsync();
    public bool IsTyping => _topBar is { IsTypedIn: true };

    public void RunOnUiThread(Action action)
    {
        if (_disposed) return;
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    public void ShowSettingsWindow() => _settings.Open();
    public void ToggleCommandBar() => _topBar.ToggleTypingMode();
    /// <summary>In the menu of the icon: on and off, or the setup while there is no voice to tell apart.</summary>
    public void TurnVoiceId()
    {
        if (_state.VoiceId.IsReady) _state.ToggleVoiceId();
        else _settings.ShowVoiceIdSetup();
    }

    public void ToggleSettings() => _settings.ToggleWindow();
    public void Stop() => _orchestrator.EmergencyStop();
    public void ToggleLive() => _orchestrator.Live.Toggle();
    public void StopWatching() => _orchestrator.StopWatching();

    public void ShowUpdate()
    {
        if (_state.AvailableUpdateTag is { } tag) _ = _news.ShowWhatIsOutAsync(tag);
    }

    public void RestartToUpdate() => _updater.InstallNow();
    public void NewSession()
    {
        _orchestrator.ClearSession();
        _state.ShowBarNote(JarvisOrchestrator.NewSessionReply, 2);
    }
    public void ToggleListening() => SetListening(!_state.IsWakeListeningEnabled);
    public string? MicFailure => _wakeStt.LastMicFailureDetail;

    public void RequestQuit() => Dispatcher.UIThread.Post(() =>
    {
        if (Interlocked.Exchange(ref _shutdown, 1) != 0) return;
        _updater.OnQuit();
        Dispose();
        Program.IsQuitting = true;
        _lifetime.Shutdown(0);
    });

    // ---------------- IOwnWindowsProvider ----------------

    public IReadOnlyList<RectD> OwnWindowRects()
    {
        try
        {
            return Dispatcher.UIThread.InvokeAsync(() =>
            {
                var list = new List<RectD>();
                if (_topBar.ScreenRect() is { } t) list.Add(t);
                if (_reply.ScreenRect() is { } r) list.Add(r);
                if (_notes.ScreenRect() is { } n) list.Add(n);
                if (_errandCards?.ScreenRect() is { } c) list.Add(c);
                if (_image.ScreenRect() is { } i) list.Add(i);
                list.AddRange(GtkFrame.Frames);
                if (_settings.IsVisible)
                {
                    double s = _settings.Screens.Primary?.Scaling ?? 1.0;
                    list.Add(new RectD(_settings.Position.X, _settings.Position.Y, _settings.Bounds.Width * s, _settings.Bounds.Height * s));
                }
                return (IReadOnlyList<RectD>)list;
            }).GetTask().WaitAsync(TimeSpan.FromMilliseconds(500)).GetAwaiter().GetResult();
        }
        catch
        {
            return Array.Empty<RectD>();
        }
    }

    public async Task<IAsyncDisposable?> HideForCaptureAsync(CancellationToken ct)
    {
        if (!_overlays.IsEnabled)
        {
            // No compositor: the screenshot masks Benson's windows instead, so none may lie over everything.
            await Dispatcher.UIThread.InvokeAsync(_image.MakeRoom);
            return null;
        }
        var hidden = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var list = new Window?[] { _topBar, _reply, _notes, _errandCards, _image }.Concat(_overlays.Windows).Where(static w => w is { IsVisible: true })
                .Select(static w => WindowHints.Xid(w!)).Concat(GtkFrame.Numbers).ToList();
            foreach (nuint window in list) WindowHints.SetOpacity(window, 0);
            return list;
        });
        if (hidden.Count == 0) return null;
        var restore = new RestoreOpacity(hidden);
        // A capture that is called off here must not leave the windows see-through until the next one.
        try { await Task.Delay(45, ct).ConfigureAwait(false); }
        catch { await restore.DisposeAsync().ConfigureAwait(false); throw; }
        return restore;
    }

    private sealed class RestoreOpacity(List<nuint> windows) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (nuint w in windows) WindowHints.SetOpacity(w, 1);
            });
        }
    }

    // ---------------- shutdown ----------------

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _pollTimer.Stop(); _updateTimer.Stop(); _siteTimer.Stop(); _drawingTimer.Stop(); } catch { }
        try { _updater.Dispose(); } catch { }
        _phone?.Dispose();
        try { _updateQuestion?.Close(); } catch { }
        SensitiveSiteGuard.Shared.HiddenChanged -= OnSensitiveSiteHiddenChanged;
        SensitiveSiteGuard.Shared.MorePaintedOver -= OnMorePaintedOver;
        try { _wakeStt.Stop(); } catch { }
        try { _tts.Stop(); } catch { }
        try { _guide.Stop(completed: false); } catch { }
        try { _platform.Input.StopHardwareMonitor(); } catch { }
        _liveScreen.Dispose();
        _voicePackStay.Dispose();
        try { _platform.Vision.StopLiveBuffer(); } catch { }
        try { _earlybird.StopAndSuppress(); } catch { }
        try { CloseWebViews(); } catch { }
        try { _tray?.Dispose(); } catch { }
        try { _topBar.DisposeBar(); } catch { }
        try { _reply.DisposeCard(); } catch { }
        try { _notes.DisposeWindow(); } catch { }
        try { _image.DisposeWindow(); } catch { }
        try { _images.Dispose(); } catch { }
        try { _overlays.Dispose(); } catch { }
        try { _settings.DisposeWindow(); } catch { }
        try { _orchestrator.Dispose(); } catch { }
        try { _wakeStt.Dispose(); } catch { }
        try { _guide.Dispose(); } catch { }
        try { _silero.Dispose(); } catch { }
        try { _voiceModel.Dispose(); } catch { }
        try { _parakeet.Dispose(); } catch { }
        try { _cues.Dispose(); } catch { }
        try { _capture.Dispose(); } catch { }
        try { _sessionEvents.Dispose(); } catch { }
        try { _notifications?.Dispose(); } catch { }
        try { _channel?.Dispose(); } catch { }
        try { _platform.Dispose(); } catch { }
        try { _state.FlushLogNow(); } catch { }
    }
}
