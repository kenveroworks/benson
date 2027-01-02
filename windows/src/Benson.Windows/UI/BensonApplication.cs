using System.ComponentModel;
using System.Diagnostics;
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
using Benson.Windows.Audio;
using Benson.Windows.Hands;
using Benson.Windows.Native;
using Benson.Windows.Security;
using Benson.Windows.Web;
using Microsoft.Win32;
using Wpf = System.Windows;
using WpfThreading = System.Windows.Threading;

namespace Benson.Windows.UI;

/// <summary>
/// Root application coordinator for Benson on Windows.
/// Owns lifecycle and wiring for all platform engines, Core controllers, overlays, settings window, and tray icon.
/// </summary>
public sealed partial class BensonApplication : IOverlayHost, IDisposable
{
    public const string SingleInstanceMutexName = @"Global\KenveroWorks.Benson.Windows";
    public const string FallbackSingleInstanceMutexName = @"Local\KenveroWorks.Benson.Windows";

    private readonly Wpf.Application _app;
    private readonly WpfThreading.Dispatcher _dispatcher;

    private readonly ISecretStore _secrets;
    private readonly AppState _state;
    private readonly ToDoList _toDos = new();
    private PhoneRemote? _phone;
    private readonly SafetyGate _safety;
    private readonly ActionJournal _journal;
    private readonly JarvisMemoryStore _memory;
    private readonly EarlybirdLocalStt _earlybird;

    private readonly IAccessibilityEngine _ax;
    private readonly IInputInjector _input;
    private readonly IScreenVisionEngine _vision;
    private readonly IScreenRecorderEngine _recorder;
    private readonly ISystemToolsEngine _tools;
    private readonly WindowsWindowTextReader _windowTextReader;

    private readonly WindowsAudioInputDevices _audioDevices;
    private readonly IAudioCaptureService _capture;
    private readonly ISoundCuePlayer _cues;
    private readonly ITtsPlayer _tts;
    private readonly IWindowsSpeechEngine _windowsSpeech;
    private readonly IParakeetStt _parakeet;
    private readonly ISileroVad _silero;
    private readonly SherpaVoiceModel _voiceModel;

    private readonly GuideModeController _guide;
    private readonly WakeAndSttController _wakeStt;
    private readonly OnOff _onOff;
    private readonly JarvisOrchestrator _orchestrator;

    private readonly StatusPillWindow _statusPill;
    private readonly HudOverlayManager _hud;
    private readonly ImageDesk _images;
    private readonly ImageWindow _image;
    private readonly NoteWindow _notes;
    private SettingsWindow _settings;
    private string _settingsName;
    private readonly TrayIconManager _tray;
    private OnboardingWindow? _onboarding;

    private readonly WpfThreading.DispatcherTimer _memoryPollTimer;
    private readonly WpfThreading.DispatcherTimer _drawingWatchTimer;
    private readonly WpfThreading.DispatcherTimer _updateCheckTimer;
    private readonly AutoUpdater _updater;
    private readonly UpdateNews _news;
    private UpdateQuestionWindow? _updateQuestion;
    private readonly WpfThreading.DispatcherTimer _siteGuardTimer;
    private WpfThreading.DispatcherTimer? _firstRunTimer;
    private int _siteGuardBusy;
    private int _lastGuardFrontPid;

    private readonly LiveScreenBuffer _liveScreen;
    private readonly VoicePackResidency _voicePackStay;
    private CancellationTokenSource? _parakeetDownloadCts;
    private CancellationTokenSource? _unlockRetryCts;
    private bool _wasListeningBeforeLock;
    private bool _isSessionLocked;
    private bool _hasStarted;
    private int _micPollTick;
    private int _shutdownStarted;
    private bool _disposed;

    public BensonApplication(Wpf.Application app)
    {
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _dispatcher = app.Dispatcher;

        _secrets = new WindowsCredentialStore();
        _earlybird = EarlybirdLocalStt.Shared;
        bool earlybirdOnDisk = EarlybirdLocalStt.IsAvailableOnDisk();
        _state = new AppState(_secrets, earlybirdAvailable: earlybirdOnDisk);
        AssistantName.Follow(_state);
        _safety = new SafetyGate { SaidYes = _state.ShowYes, SaidNo = _state.ShowNo, AgreedInWords = _state.ShowYesTo };
        _journal = new ActionJournal();
        _memory = new JarvisMemoryStore { IsOn = () => _state.UsesMemory, LearnsFacts = () => _state.LearnsFacts };

        _ax = new WindowsAccessibilityEngine(_state.PopoverMetrics);
        _input = new WindowsInputInjector();
        ((WindowsAccessibilityEngine)_ax).UpdateExcludedApps(_state.ExcludedAppNameSet());
        ((WindowsInputInjector)_input).SetSecureInputProvider(() => _ax.IsSecureInputEnabled());
        _vision = new WindowsScreenVisionEngine();
        _recorder = new WindowsScreenRecorderEngine();
        _tools = new WindowsSystemToolsEngine(_ax, _input);
        _windowTextReader = new WindowsWindowTextReader(_ax, _tools, () => _state.EnableBrowserCdp, () => _state.CdpPort);

        _audioDevices = new WindowsAudioInputDevices();
        _capture = new WasapiAudioCaptureService(_state.AppendLog, _audioDevices);
        _cues = new WindowsSoundCuePlayer(_state);
        _tts = new WindowsDarianTtsPlayer(_state.AppendLog) { Speed = () => _state.ReplyVoiceSpeed };
        _windowsSpeech = new WindowsSpeechFallbackEngine();
        // Commands in a language the voice pack does not cover go to Windows Speech when it has that language.
        try { _state.SystemSpeechLanguages = _windowsSpeech.InstalledLanguages; } catch { }
        _parakeet = new SherpaParakeetStt(_state.AppendLog);
        _parakeet.SetActiveModelChoice(_state.ParakeetModelChoice);
        _silero = new SherpaSileroVad(_state.AppendLog);
        _voiceModel = new SherpaVoiceModel(_state.AppendLog);

        _guide = new GuideModeController(_state, _vision, _cues, this);

        _wakeStt = new WakeAndSttController(
            _state,
            _capture,
            _earlybird,
            _parakeet,
            _silero,
            _windowsSpeech,
            _cues,
            hasRunningTask: () => _orchestrator is { HasRunningTask: true });
        _wakeStt.ConfigureInputDevice(_state.SelectedAudioInputDeviceId, _state.PreferBuiltInMicOverBluetooth);
        var calls = new CallWatch(WindowsAudioInputDevices.IsAnotherAppInCall);
        _wakeStt.IsOpenMicHeldForMedia = () => _orchestrator is { IsTakingNotes: true } || calls.IsInCall() || _audioDevices.IsLikelyPlayingThroughSpeakers();
        _wakeStt.IsInCall = () => _orchestrator is { IsTakingNotes: true } || calls.IsInCall();
        _wakeStt.VoiceModel = _voiceModel;
        var everyday = new WindowsEverydayWords();
        var ownWords = _wakeStt.OwnWords = new OwnWords(() => _state.OwnWords, words => _state.OwnWords = words, everyday, _state.AppendLog);

        OpenRouterPrivacyStore.Begin();
        if (_state.ProviderChoice == LLMProviderChoice.OpenRouter) _ = OpenRouterPrivacyStore.Shared.RefreshIfStale();
        _state.ChatGPT.StartKeepingFresh();
        _orchestrator = new JarvisOrchestrator(
            _state,
            _secrets,
            _safety,
            _journal,
            _memory,
            _guide,
            _ax,
            _input,
            _vision,
            _recorder,
            _tools,
            _parakeet,
            _earlybird,
            _tts,
            _cues,
            this,
            _wakeStt.ResetForConfirmation,
            _wakeStt.MarkEmergencyStop,
            _wakeStt.OpenMicStillInUse,
            _wakeStt.ForceSleep,
            _wakeStt.SetOutputSpeechMuted);
        _orchestrator.WindowTextReader = _windowTextReader;
        _orchestrator.OpenedSites = new OpenedSites(BensonPaths.OpenedSitesFilePath);
        _orchestrator.Conversation = new ConversationMemory(BensonPaths.ConversationFilePath, () => _state.RemembersConversation);
        _orchestrator.Shortcuts = new VoiceShortcutStore();
        _orchestrator.EverydayWords = everyday;
        _orchestrator.ToDos = _toDos;
        _orchestrator.Skills = new(new SkillStore(BensonPaths.SkillsFilePath, () => _state.UsesSkills), new SkillRecorder(() => _state.UsesSkills))
        {
            Habits = new SkillHabits(BensonPaths.SkillHabitsFilePath, () => _state.SuggestsSkills)
        };
        _orchestrator.CurrentAddress = _wakeStt.CurrentAddress;
        _orchestrator.ConsumeLatestAddress = _wakeStt.ConsumeLatestAddress;
        _orchestrator.SecondsSinceLastWord = _wakeStt.SecondsSinceLastWord;
        _orchestrator.DropTalkAfterMention = _wakeStt.DropTalkAfterMention;
        _orchestrator.TakeBackOpenMicUse = _wakeStt.TakeBackOpenMicUse;
        _orchestrator.IsScreenLocked = () => _isSessionLocked;
        _wakeStt.GetReadyWith(_orchestrator);
        _orchestrator.Live.HasEcho = () => !_audioDevices.IsDefaultOutputHeadphonesOrBluetooth();

        _voicePackStay = new VoicePackResidency(LoadVoicePack, UnloadVoicePack);
        _liveScreen = new LiveScreenBuffer(
            start: () => _vision.StartLiveBuffer(_state.EnableSystemAudioEar, _state.SystemAudioBufferSeconds, _state.ExcludedAppNameSet()),
            stop: _vision.StopLiveBuffer,
            log: _state.AppendLog);

        _statusPill = new StatusPillWindow(
            _state,
            _guide,
            hasRunningTask: () => _orchestrator.HasRunningTask,
            onEmergencyStop: () => _orchestrator.EmergencyStop(),
            onStopRecording: () => _ = StopScreenRecordingAsync(),
            onUndoLastTask: () => _ = _orchestrator.UndoLastTaskAsync(),
            onFocusPipTab: tabId =>
            {
                if (!string.IsNullOrEmpty(tabId))
                    _ = _tools.CdpFocusTabAsync(_state.CdpPort, tabId);
            },
            onResolveConfirmation: approved =>
            {
                if (!approved && _state.PendingConfirmation is not null) _state.AppendLog(SafetyGate.TurnedDownWithClick);
                _safety.Answer(approved, p => _state.PendingConfirmation = p, _tts.Stop);
            },
            onResumeFromPause: () => _orchestrator.ResumeFromUserPause(),
            // Typing happens inside the top bar itself, as on the Mac.
            onSubmitCommand: cmd =>
            {
                _wakeStt.CancelPendingCaptureForExternalCommand();
                ownWords.Typed(cmd);
                _orchestrator.HandleUserCommand(cmd, fromOpenSession: false);
            },
            onSteerCommand: note => _orchestrator.InjectSteeringNote(note, fromOpenSession: false),
            onVoiceTap: () => _onOff!.VoiceTapped(),
            onEndOpenSession: () => _wakeStt.EndOpenSessionNow(),
            onTypingShownCue: () =>
            {
                _cues.Play(SoundCue.Wake);
                _orchestrator.PrewarmActiveProvider(forSpeech: false);
            },
            onStopWatching: () => _orchestrator.StopWatching());
        _statusPill.ShowToDos(_toDos);
        _state.Languages.Resume();
        _ = _state.Languages.OfferOnceAsync();
        _phone = new PhoneRemote(_state, _secrets, _orchestrator.HandsForPhone(words =>
        {
            _wakeStt.CancelPendingCaptureForExternalCommand();
            ownWords.Typed(words);
        }), BensonPaths.PhonesFilePath);
        _phone.Start();
        _state.PhoneSetting = (() => _phone.IsOn, () => CurrentSettings().ShowPhone());

        _onOff = new OnOff(_state, _wakeStt, _orchestrator, new OnOff.Surroundings
        {
            HasMicrophone = () => _capture.IsRunning || _audioDevices.GetInputDevices().Count > 0,
            IsSpeaking = () => _tts.IsSpeaking,
            IsTyping = () => _statusPill.IsTypingMode,
            ShowTyping = show =>
            {
                if (show) _statusPill.EnterTypingMode();
                else _statusPill.ExitTypingMode(restoreFocus: true);
            },
            IsSomethingPlaying = WindowsAudioInputDevices.IsAnotherAppPlaying,
            SetMuteKeyActive = _input.SetMuteKeyActive
        });

        _hud = new HudOverlayManager(_state, _guide, _dispatcher, () => _input.IsCurrentlyActing);
        _orchestrator.Images = _images = new ImageDesk(_state, _secrets, DownloadsFolder.Find(), new WindowsWallpaper());
        _image = new ImageWindow(_state, _images, file => _ = _tools.ShowInFolderAsync(file)) { Moved = _hud.KeepOffImage };
        _hud.ImageRect = _image.ScreenRect;
        _orchestrator.Microphone = _capture;
        _orchestrator.HearsTheComputer = ComputerSound.Hear;
        _orchestrator.Voices = _voiceModel;
        _orchestrator.WatchCalls(calls.IsInCall);
        _orchestrator.PrintsNotes = (card, path) => OwnWebView.PrintAsync(BensonPaths.WebFiltersDirectory, _dispatcher, NoteFile.Html(card), path);
        _notes = new NoteWindow(_state, text => _tools.SetClipboard(text), _orchestrator.SaveNotes, file => _ = _tools.ShowInFolderAsync(file), _orchestrator.AnswerOffer) { IsImageThere = () => _images.IsShowing };
        _images.Changed += () => _dispatcher.BeginInvoke(_notes.Sync);
        _hud.ImageUnderBar = _image.SmallRect;

        _settings = BuildSettings();
        _settingsName = AssistantName.Current;

        _orchestrator.Away.Send = note =>
        {
            _tray?.Notify(note.Title, note.Body);
            _state.AppendLog($"Notification, as nobody is at the computer: {note.Title}");
        };
        _tray = new TrayIconManager(
            _state,
            onToggleSettings: () => CurrentSettings().ToggleWindow(),
            onShowSettings: ShowSettingsWindow,
            onShowCommandBar: () =>
            {
                _settings.HideWindow();
                _statusPill.EnterTypingMode();
            },
            onToggleLive: _orchestrator.Live.Toggle,
            onEmergencyStop: () => _orchestrator.EmergencyStop(),
            onNewSession: () =>
            {
                _orchestrator.ClearSession();
                _state.ShowBarNote(JarvisOrchestrator.NewSessionReply, 2);
            },
            onStopWatching: () => _orchestrator.StopWatching(),
            onVoiceId: () =>
            {
                if (_state.VoiceId.IsReady) _state.ToggleVoiceId();
                else CurrentSettings().ShowVoiceIdSetup();
            },
            onShowUpdate: ShowUpdate,
            onRestartToUpdate: RestartToUpdate,
            onCopy: _tools.SetClipboard,
            onQuit: RequestQuit,
            dispatcher: _dispatcher);
        _tray.NotificationClicked += () => _dispatcher.BeginInvoke(_orchestrator.ShowLastReplyAgain);

        _memoryPollTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(3)
        };
        _memoryPollTimer.Tick += (_, _) =>
        {
            if (_disposed) return;
            if (_settings.IsVisible)
            {
                SampleWorkingSetMb();
                _state.IsEarlybirdLoadedInRam = _earlybird.IsLoadedInRam;
                _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam;
                _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;
            }
            if (_hasStarted && _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock && !_capture.IsRunning && !_state.Permissions.Microphone)
            {
                _micPollTick++;
                if (_micPollTick % 3 == 0)
                {
                    try
                    {
                        var perms = _tools.CheckPermissions();
                        if (perms.Microphone)
                        {
                            _state.Permissions = perms with
                            {
                                Accessibility = _ax.HasPermission && perms.Accessibility,
                                ScreenRecording = _vision.HasPermission && perms.ScreenRecording
                            };
                            StartWakeListenerSafe();
                        }
                    }
                    catch { }
                }
            }
            else
            {
                _micPollTick = 0;
            }
        };

        _drawingWatchTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _drawingWatchTimer.Tick += (_, _) =>
        {
            if (_disposed || _state.Drawings.Count == 0)
            {
                _drawingWatchTimer.Stop();
                return;
            }
            try
            {
                _state.HandleForegroundAppChanged(_ax.GetFrontmostApp().Pid);
            }
            catch { }
        };

        _updater = new AutoUpdater(
            _state,
            new AutoUpdaterOptions { CurrentVersion = Program.Version, Windows = true },
            CurrentActivity,
            RequestQuit,
            AskAboutUpdates,
            _state.AppendLog);
        _news = UpdateNews.For(_state, _updater, new UpdateNews.Shell
        {
            Activity = CurrentActivity,
            IsAskingAboutUpdates = () => _updateQuestion is not null,
            SecondsSinceInput = () => (Environment.TickCount64 - _input.LastInputAt) / 1000.0,
            IsFilmOrTalk = () => Win32.SHQueryUserNotificationState(out int now) == 0 && now is 2 or 3 or 4,
            IsPointerOnCard = () => _statusPill.IsPointerOnUpdateCard,
            Open = WpfHelpers.OpenInBrowser,
            Secrets = _secrets,
            OpenSettings = ShowSettingsWindow,
            OnAppThread = RunOnUiThread
        });
        _statusPill.News = _settings.News = _news;
        _statusPill.OnShowing = _orchestrator.TellBar;
        _updateCheckTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _updateCheckTimer.Tick += (_, _) =>
        {
            if (!_disposed)
                _updater.Tick();
        };

        // Bank, payment and password manager sites (and sites the user hides): the browsers that show are checked
        // when another app comes to the front and about once a second while Benson is awake or working. While one
        // shows such a site, Privacy Shield hides that browser like a hidden app.
        SensitiveSiteGuard.Shared.Configure(
            frontmost: () => _ax.GetFrontmostApp(),
            readAddress: WindowsBrowserAddressReader.Read,
            isRunning: pid =>
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    return !p.HasExited;
                }
                catch
                {
                    return false;
                }
            },
            readWindow: WindowsBrowserAddressReader.Read,
            windowsFromTop: _ax.WindowsFromTop);
        _siteGuardTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _siteGuardTimer.Tick += (_, _) =>
        {
            if (_disposed) return;
            RefreshSensitiveSites(force: false);
            if (_updater.IsUpdatingNow) _updater.Tick();
            _news.Tick();
        };

        WireEvents();
    }

    public void Start()
    {
        if (_disposed) return;

        _orchestrator.RecallEarlierConversation();
        _state.IsEarlybirdAvailable = EarlybirdLocalStt.IsAvailableOnDisk();
        _state.IsEarlybirdLoadedInRam = _earlybird.IsLoadedInRam;
        _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
        _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam;
        _state.IsSileroVadInstalled = _silero.IsModelCachedOnDisk;
        _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;

        _input.UpdateHotkeys(_state.Shortcuts, _state.PushToTalkTrigger);
        try { _input.StartHardwareMonitor(); }
        catch (Exception ex) { _state.AppendLog($"Hardware monitor error: {ex.Message}"); }

        // Smart speech detection (Silero) is always on.
        _silero.SetEnabled(true);
        try { _silero.WarmLoadIfCached(); } catch { }
        _voiceModel.WarmLoadIfCached();
        _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;

        RefreshPermissionsAndMemory();
        _hasStarted = true;

        if (ListeningPersistencePolicy.ShouldRunWakeListener(
                _state.ListeningEnabled,
                _state.IsListeningPausedForLock,
                _state.Permissions.Microphone)
            && !_capture.IsRunning)
        {
            StartWakeListenerSafe();
        }

        _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
        _tray.RefreshMenuLabels();
        SyncLiveVisionBuffer();
        _memoryPollTimer.Start();
        _updateCheckTimer.Start();
        _siteGuardTimer.Start();
        RefreshSensitiveSites(force: true);
        LocalScheduler.Shared.Begin(LocalScheduler.DefaultStoragePath, item => _orchestrator.MustWait(item, _isSessionLocked), _orchestrator.ScheduledItemIsDue);

        bool needsProvider = !_state.HasUsablePrimaryProvider;
        bool needsVoicePack = AppState.NeedsVoicePack(
            _state.NeedsParakeet,
            _state.IsParakeetInstalled,
            _state.IsSileroVadInstalled);
        int? onboardingStep = AppState.AutoPresentOnboardingStep(_state.HasCompletedOnboarding, needsProvider, needsVoicePack);
        if (!_state.HasCompletedOnboarding && !needsProvider && !needsVoicePack)
        {
            _state.HasCompletedOnboarding = true;
        }
        if (onboardingStep is { } stepToOpen || needsProvider)
        {
            int? capturedStep = onboardingStep;
            _firstRunTimer = new WpfThreading.DispatcherTimer(WpfThreading.DispatcherPriority.Normal, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _firstRunTimer.Tick += (_, _) =>
            {
                _firstRunTimer.Stop();
                _firstRunTimer = null;
                if (_disposed) return;
                if (capturedStep is { } step) ShowOnboardingWindow(step);
                else if (!_state.HasUsablePrimaryProvider) ShowSettingsWindow();
            };
            _firstRunTimer.Start();
        }

        // Setup does not wait for the voice pack; a download it started finishes in the background.
        ResumeBackgroundVoicePackIfNeeded();
        _news.AfterStart(_state, Program.Version);
        _ = GiveWebViewsAsync();
    }

    private bool IsVoicePackMissing() => AppState.NeedsVoicePack(
        _state.NeedsParakeet,
        _state.IsParakeetInstalled,
        _state.IsSileroVadInstalled);

    /// <summary>After a relaunch, resumes a voice-pack download that setup started but did not see finish.</summary>
    private void ResumeBackgroundVoicePackIfNeeded()
    {
        if (!_state.HasCompletedOnboarding || !_state.VoicePackPendingFromSetup) return;
        if (!IsVoicePackMissing())
        {
            _state.VoicePackPendingFromSetup = false;
            return;
        }
        _state.AppendLog("Voice pack: resuming the download started during setup");
        if (!_state.IsSileroVadInstalled) _ = DownloadSileroVadAsync();
        if (_state.NeedsParakeet && !_state.IsParakeetInstalled) _ = DownloadParakeetAsync();
    }

    /// <summary>
    /// Follows a download that setup handed to the background: clears the pending flag once the pack is ready,
    /// and says so (with a retry) if it stops while setup is closed.
    /// </summary>
    private void NoteBackgroundVoicePackResult(bool stoppedWithoutFinishing)
    {
        if (!_state.VoicePackPendingFromSetup || !_state.HasCompletedOnboarding) return;
        if (!IsVoicePackMissing())
        {
            _state.VoicePackPendingFromSetup = false;
            _state.AppendLog("Voice pack ready: voice now uses the more accurate engine");
            return;
        }
        if (!stoppedWithoutFinishing) return;
        RunOnUiThread(() =>
        {
            if (_onboarding is not null) return;
            _state.ShowReply(VoicePackSetup.DownloadStoppedReply, autoHideAfter: 12, speak: false, actionLabel: "Retry",
                action: () => _ = DownloadParakeetAsync());
        });
    }

    private void WireEvents()
    {
        _state.RegionLuminanceSampler = rect => _vision.RegionLuminance(rect);
        _state.GetDisplays = () =>
            [.. WpfHelpers.GetAllScreensInfo().Select(s => new RectD(s.DipWorkArea.X * s.DpiScale, s.DipWorkArea.Y * s.DpiScale, s.DipWorkArea.Width * s.DpiScale, s.DipWorkArea.Height * s.DpiScale))];
        _state.MeasureInk = InkView.TextSize;
        _state.GetFrontmostPid = () => { try { return _ax.GetFrontmostApp().Pid; } catch { return 0; } };
        _state.IsSpeaking = () => _tts.IsSpeaking;
        _state.IsComputerSilent = WindowsSystemToolsEngine.IsSoundOff;
        _state.Announce = _statusPill.Announce;
        _state.DrawingsChanged += OnDrawingsChanged;
        _ = new Benson.Core.Ink.MarkFollower(_state, _ax, RunOnUiThread);
        _state.ReplySpeakRequested += OnReplySpeakRequested;
        _state.ReplyGoesSilent += _tts.EndStreamingReplySilently;
        _state.VoiceReplyDisabled += OnVoiceReplyDisabled;
        _state.PropertyChanged += OnAppStatePropertyChanged;

        // WakeAndSttController hooks & events
        _wakeStt.IsTtsSpeaking = () => _tts.IsSpeaking;
        _wakeStt.FollowReplies(_tts);
        _wakeStt.StopTtsRequested = _tts.Stop;
        _wakeStt.LiveDictationAcceptCheck = _ =>
        {
            if (_ax.IsSecureInputEnabled()) return false;
            var front = _ax.GetFrontmostApp();
            if (PrivacyAppPolicy.IsSystemSecurityOrSelf(front.ProcessName, front.Pid) ||
                PrivacyAppPolicy.IsSystemSecurityOrSelf(front.AppName, front.Pid) ||
                PrivacyAppPolicy.IsPrivacyBlocked(front.AppName, front.ProcessName, _state.ExcludedAppNameSet()))
            {
                return false;
            }
            return !SafetyGate.TerminalAndScriptingApps.Contains(PrivacyAppPolicy.NormalizeProcessName(front.AppName))
                   && !SafetyGate.TerminalAndScriptingApps.Contains(PrivacyAppPolicy.NormalizeProcessName(front.ProcessName));
        };

        _wakeStt.Joining = _orchestrator.CommandJoining;
        _wakeStt.CommandCommitted += OnCommandCommitted;
        _wakeStt.SteeringNoteReceived += OnSteeringNoteReceived;
        _wakeStt.EmergencyStopRequested += OnVoiceEmergencyStop;
        _wakeStt.SleepRequested += OnVoiceSleepRequested;
        _wakeStt.ConfirmationResolved += OnVoiceConfirmationResolved;
        _wakeStt.MessageAnswered += OnMessageAnswered;
        _wakeStt.CardWordsHeard += _orchestrator.TakeCardWords;
        _wakeStt.WakeDetected += OnWakeDetected;
        _wakeStt.SpeculativeTargetDetected += OnSpeculativeTargetDetected;
        _wakeStt.PerceptionWarmupRequested += OnPerceptionWarmupRequested;
        _wakeStt.SpeculativeDraftRequested += OnSpeculativeDraftRequested;
        _wakeStt.SpeculativeDraftCancelled += OnSpeculativeDraftCancelled;
        _wakeStt.LiveScrollDetected += OnLiveScrollDetected;
        _wakeStt.LiveDictationStarted += OnLiveDictationStarted;
        _wakeStt.LiveDictationDelta += OnLiveDictationDelta;
        _wakeStt.LiveDictationFinished += OnLiveDictationFinished;
        _wakeStt.SmartDictationCommitted += OnSmartDictationCommitted;
        _wakeStt.SessionSlept += OnSessionSlept;
        _wakeStt.SpeechOnsetPrewarm += OnSpeechOnsetPrewarm;
        _wakeStt.MicFailureReported += OnMicFailureReported;
        _wakeStt.MicFailureCleared += OnMicFailureCleared;

        if (_capture is WasapiAudioCaptureService wasapi)
        {
            wasapi.CaptureFailed += OnCaptureFailed;
            wasapi.CaptureRecovered += OnCaptureRecovered;
        }

        // IInputInjector events
        _input.DoubleEscapeAbort += OnDoubleEscapeAbort;
        _input.ShortcutPressed += OnShortcutPressed;
        _input.HumanMouseOverride += OnHumanMouseOverride;
        _input.CursorGlideFrame += OnCursorGlideFrame;
        _state.KeepsStill = !System.Windows.SystemParameters.ClientAreaAnimation;
        _input.PushToTalkDown += OnPushToTalkDown;
        _input.PushToTalkUp += OnPushToTalkUp;
        _input.UserClickObserved += OnUserClickObserved;

        SensitiveSiteGuard.Shared.HiddenChanged += OnSensitiveSiteHiddenChanged;
        SensitiveSiteGuard.Shared.MorePaintedOver += OnMorePaintedOver;

        // Scheduler & OS lifecycle events
        LocalScheduler.Shared.ItemFired += OnScheduledItemFired;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    private void UnwireEvents()
    {
        _state.RegionLuminanceSampler = null;
        _state.GetDisplays = null;
        _state.MeasureInk = null;
        _state.GetFrontmostPid = null;
        _state.IsSpeaking = null;
        _state.IsComputerSilent = null;
        _state.Announce = null;
        _state.DrawingsChanged -= OnDrawingsChanged;
        _state.ReplySpeakRequested -= OnReplySpeakRequested;
        _state.ReplyGoesSilent -= _tts.EndStreamingReplySilently;
        _state.VoiceReplyDisabled -= OnVoiceReplyDisabled;
        _state.PropertyChanged -= OnAppStatePropertyChanged;

        _wakeStt.IsTtsSpeaking = null;
        _wakeStt.StopTtsRequested = null;
        _wakeStt.LiveDictationAcceptCheck = null;
        _wakeStt.IsOpenMicHeldForMedia = null;
        _wakeStt.IsInCall = null;

        _wakeStt.CommandCommitted -= OnCommandCommitted;
        _wakeStt.SteeringNoteReceived -= OnSteeringNoteReceived;
        _wakeStt.EmergencyStopRequested -= OnVoiceEmergencyStop;
        _wakeStt.SleepRequested -= OnVoiceSleepRequested;
        _wakeStt.ConfirmationResolved -= OnVoiceConfirmationResolved;
        _wakeStt.MessageAnswered -= OnMessageAnswered;
        _wakeStt.CardWordsHeard -= _orchestrator.TakeCardWords;
        _wakeStt.WakeDetected -= OnWakeDetected;
        _wakeStt.SpeculativeTargetDetected -= OnSpeculativeTargetDetected;
        _wakeStt.PerceptionWarmupRequested -= OnPerceptionWarmupRequested;
        _wakeStt.SpeculativeDraftRequested -= OnSpeculativeDraftRequested;
        _wakeStt.SpeculativeDraftCancelled -= OnSpeculativeDraftCancelled;
        _wakeStt.LiveScrollDetected -= OnLiveScrollDetected;
        _wakeStt.LiveDictationStarted -= OnLiveDictationStarted;
        _wakeStt.LiveDictationDelta -= OnLiveDictationDelta;
        _wakeStt.LiveDictationFinished -= OnLiveDictationFinished;
        _wakeStt.SmartDictationCommitted -= OnSmartDictationCommitted;
        _wakeStt.SessionSlept -= OnSessionSlept;
        _wakeStt.SpeechOnsetPrewarm -= OnSpeechOnsetPrewarm;
        _wakeStt.MicFailureReported -= OnMicFailureReported;
        _wakeStt.MicFailureCleared -= OnMicFailureCleared;

        if (_capture is WasapiAudioCaptureService wasapi)
        {
            wasapi.CaptureFailed -= OnCaptureFailed;
            wasapi.CaptureRecovered -= OnCaptureRecovered;
        }

        _input.DoubleEscapeAbort -= OnDoubleEscapeAbort;
        _input.ShortcutPressed -= OnShortcutPressed;
        _input.HumanMouseOverride -= OnHumanMouseOverride;
        _input.CursorGlideFrame -= OnCursorGlideFrame;
        _input.PushToTalkDown -= OnPushToTalkDown;
        _input.PushToTalkUp -= OnPushToTalkUp;
        _input.UserClickObserved -= OnUserClickObserved;

        LocalScheduler.Shared.ItemFired -= OnScheduledItemFired;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }

    // WakeAndSttController handlers
    private void OnCommandCommitted(string command, bool fromOpenSession) => _orchestrator.HandleUserCommand(command, fromOpenSession);
    private void OnSteeringNoteReceived(string note, bool fromOpenSession) => _orchestrator.InjectSteeringNote(note, fromOpenSession);
    private void OnVoiceEmergencyStop() => _orchestrator.EmergencyStop();
    private void OnVoiceSleepRequested() => _orchestrator.SleepListening();
    private void OnVoiceConfirmationResolved(bool approved) => _safety.Answer(approved, p => _state.PendingConfirmation = p, _tts.Stop);
    private void OnMessageAnswered(string answer, bool mayMeanYes) => _orchestrator.TakeMessageAnswer(answer, mayMeanYes);
    private void OnWakeDetected() => SyncStatusPillNow();
    private void OnSpeculativeTargetDetected(SpeculativeTarget target) => _orchestrator.HandleSpeculativeTarget(target);
    private void OnPerceptionWarmupRequested(string partial) => _orchestrator.WarmTurn1Perception(partial);
    private void OnSpeculativeDraftRequested(string draft, bool fromOpenSession) => _orchestrator.StartSpeculativeDraft(draft, fromOpenSession);
    private void OnSpeculativeDraftCancelled() => _orchestrator.CancelSpeculativeDraft();
    private void OnLiveScrollDetected(LiveScrollCommand cmd) => _orchestrator.PerformLiveScroll(cmd);
    private void OnLiveDictationStarted(string? targetBox) => _orchestrator.StartLiveDictation(targetBox);
    private void OnLiveDictationDelta(string delta) => _orchestrator.AppendLiveDictationDelta(delta);
    private void OnLiveDictationFinished() => _orchestrator.FinishLiveDictation();
    private void OnSmartDictationCommitted(string cleaned) => _orchestrator.HandleSmartDictation(cleaned);
    private void OnSpeechOnsetPrewarm() => _orchestrator.PrewarmActiveProvider();

    private void OnSessionSlept()
    {
        _vision.PurgeSystemAudio();
        _liveScreen.Stop();
        _orchestrator.ForgetOnSleep();
        SyncParakeetResidency();
        SyncStatusPillNow();
    }

    // IInputInjector handlers
    private void OnDoubleEscapeAbort()
    {
        RunOnUiThread(() =>
        {
            if (_disposed) return;
            if (!KeyboardAbortPolicy.ShouldAct(CurrentWork()))
                return;

            _statusPill.ExitTypingMode(restoreFocus: false);
            _orchestrator.EmergencyStop();
        });
    }

    private void OnShortcutPressed(ShortcutUse use)
    {
        if (use == ShortcutUse.Talk) OnTalkShortcut();
        else if (use == ShortcutUse.Notes) _ = _orchestrator.NotesKeyPressedAsync();
        else if (use == ShortcutUse.VoiceId) RunOnUiThread(_state.ToggleVoiceId);
        else if (use is ShortcutUse.OnOff or ShortcutUse.Mute)
            RunOnUiThread(() =>
            {
                if (_disposed) return;
                if (use == ShortcutUse.OnOff) _onOff.OnOffPressed();
                else _onOff.MutePressed();
            });
    }

    /// <summary>The shortcut talks first: again to stop, twice quickly to type (<see cref="TalkShortcut"/>).</summary>
    private void OnTalkShortcut()
    {
        if (_wakeStt.ShortcutPressed(_statusPill.IsTypingMode) is TalkShortcut.Act.OpenTyping or TalkShortcut.Act.CloseTyping)
            _statusPill.ToggleTypingMode();
    }

    private void OnHumanMouseOverride() => _orchestrator.PauseForUserTakeover();
    private void OnCursorGlideFrame(PointD pt) => _state.FollowPointer(pt);
    private void OnPushToTalkDown() => _wakeStt.BeginPushToTalkCapture();
    private void OnPushToTalkUp() => _wakeStt.EndPushToTalkCapture();
    private void OnUserClickObserved(PointD pt) => _guide.HandleUserClick(pt);

    private void OnCaptureFailed(string detail) => _wakeStt.ReportMicFailure(detail);
    private void OnCaptureRecovered() => _wakeStt.ClearMicFailure();

    private void OnMicFailureReported(string message)
    {
        _settings.RefreshMicStatus();
        _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
        SyncStatusPillNow();
    }

    private void OnMicFailureCleared()
    {
        _settings.RefreshMicStatus();
        _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
        SyncStatusPillNow();
    }

    private void OnScheduledItemFired(ScheduledItem item)
    {
        // JarvisOrchestrator executes/announces the scheduled item; keep overlay UI synchronized here.
        SyncStatusPillNow();
    }

    // AppState / System handlers
    private void OnReplySpeakRequested(string text, bool isFinal)
    {
        var voice = _state.SpokenVoice;
        if (voice == DarianVoiceChoice.Off) return;
        if (isFinal) _tts.FinishStreamingReply(text, voice, _wakeStt.SetOutputSpeechMuted);
        else _tts.SpeakStreamingSnapshot(text, voice, _wakeStt.SetOutputSpeechMuted);
    }

    private void OnVoiceReplyDisabled() => _tts.Stop();

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        _hud.RebuildOverlays();
        _statusPill.SyncNow();
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        switch (e.Reason)
        {
            case SessionSwitchReason.SessionLock:
            case SessionSwitchReason.ConsoleDisconnect:
            case SessionSwitchReason.RemoteDisconnect:
                _isSessionLocked = true;
                PauseListeningForLockOrSleep("screen locked");
                break;

            case SessionSwitchReason.SessionUnlock:
            case SessionSwitchReason.ConsoleConnect:
            case SessionSwitchReason.RemoteConnect:
                _isSessionLocked = false;
                try { LocalScheduler.Shared.CheckDueItemsNow(); } catch { }
                ResumeListeningAfterLockOrSleep(retryIndex: 0);
                break;
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        switch (e.Mode)
        {
            case PowerModes.Suspend:
                PauseListeningForLockOrSleep("system sleep");
                break;

            case PowerModes.Resume:
                try { LocalScheduler.Shared.CheckDueItemsNow(); } catch { }
                ResumeListeningAfterLockOrSleep(retryIndex: 0);
                break;
        }
    }

    private void PauseListeningForLockOrSleep(string reason)
    {
        RunOnUiThread(() =>
        {
            if (_disposed) return;
            CancelUnlockRetry();
            var decision = LockScreenListeningPolicy.EvaluatePause(
                pauseListeningWhenLocked: _state.PauseListeningWhenLocked,
                isAlreadyPausedForLock: _state.IsListeningPausedForLock,
                isWakeCaptureRunning: _capture.IsRunning,
                isSessionAwake: _state.IsSessionAwake,
                reason: reason);
            if (!decision.ShouldPause) return;

            _wasListeningBeforeLock = decision.RememberWasListening;
            _state.IsListeningPausedForLock = true;
            if (decision.ShouldClearSessionAwake)
                _state.IsSessionAwake = false;
            if (decision.ShouldStopListening)
            {
                try { _wakeStt.Stop(); } catch { }
            }
            if (!string.IsNullOrEmpty(decision.LogMessage))
                _state.AppendLog(decision.LogMessage);
            _tray.UpdatePhase(_state.Phase, false, _state.IsSessionAwake);
            SyncStatusPillNow();
        });
    }

    private void ResumeListeningAfterLockOrSleep(int retryIndex)
    {
        RunOnUiThread(() =>
        {
            if (_disposed) return;
            var delays = LockScreenListeningPolicy.UnlockRetryDelaysMs;
            var decision = LockScreenListeningPolicy.EvaluateResume(
                isPausedForLock: _state.IsListeningPausedForLock,
                isScreenStillLocked: _isSessionLocked,
                retryIfStillLocked: retryIndex < delays.Length,
                wasListeningBeforeLock: _wasListeningBeforeLock,
                isWakeListeningEnabled: _state.IsWakeListeningEnabled,
                isWakeCaptureRunning: _capture.IsRunning);

            if (decision.ShouldScheduleRetry)
            {
                ScheduleUnlockRetry(delays[retryIndex], retryIndex + 1);
                return;
            }

            if (!decision.ShouldResumeNow) return;

            CancelUnlockRetry();
            if (decision.ShouldClearPausedFlag)
                _state.IsListeningPausedForLock = false;

            bool shouldRetryAudioStart = false;
            if (decision.ShouldRestartListening)
            {
                StartWakeListenerSafe();
                if (!_capture.IsRunning && retryIndex < delays.Length)
                    shouldRetryAudioStart = true;
            }

            _wasListeningBeforeLock = false;
            if (!string.IsNullOrEmpty(decision.LogMessage))
                _state.AppendLog(decision.LogMessage);
            _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
            SyncStatusPillNow();

            if (shouldRetryAudioStart)
                ScheduleAudioStartRetryAfterUnlock(delays[retryIndex], retryIndex + 1);
        });
    }

    private void ScheduleUnlockRetry(int delayMs, int nextRetryIndex)
    {
        CancelUnlockRetry();
        var cts = new CancellationTokenSource();
        _unlockRetryCts = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && !_disposed)
                    ResumeListeningAfterLockOrSleep(nextRetryIndex);
            }
            catch (OperationCanceledException) { }
            catch { }
        });
    }

    private void ScheduleAudioStartRetryAfterUnlock(int delayMs, int nextRetryIndex)
    {
        CancelUnlockRetry();
        var cts = new CancellationTokenSource();
        _unlockRetryCts = cts;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _disposed) return;
                RunOnUiThread(() =>
                {
                    if (_disposed || _isSessionLocked || _state.IsListeningPausedForLock || !_state.IsWakeListeningEnabled || _capture.IsRunning)
                        return;
                    StartWakeListenerSafe();
                    var delays = LockScreenListeningPolicy.UnlockRetryDelaysMs;
                    if (!_capture.IsRunning && nextRetryIndex < delays.Length)
                        ScheduleAudioStartRetryAfterUnlock(delays[nextRetryIndex], nextRetryIndex + 1);
                });
            }
            catch (OperationCanceledException) { }
            catch { }
        });
    }

    private void CancelUnlockRetry()
    {
        var old = Interlocked.Exchange(ref _unlockRetryCts, null);
        if (old is not null)
        {
            try { old.Cancel(); } catch { }
            try { old.Dispose(); } catch { }
        }
    }

    private void AskAboutUpdates()
    {
        _updateQuestion = new UpdateQuestionWindow(_state);
        _updateQuestion.Closed += (_, _) => _updateQuestion = null;
        _updateQuestion.Show();
    }

    /// <summary>What Benson is doing, for the update that waits until it is doing nothing.</summary>
    private UpdateActivity CurrentActivity() => new(
        CurrentWork(),
        IsSessionAwake: _state.IsSessionAwake,
        IsWatching: _state.ActiveWatcherSummary is not null,
        IsDownloading: _state.IsParakeetDownloading || _state.IsSileroVadDownloading,
        IsWindowInUse: _settings.IsInUse || _onboarding is not null || _updateQuestion is not null,
        IsSettingsLeftOpen: _settings.IsVisible,
        HasConversation: _state.SessionTurnCount > 0,
        IsLocked: _state.IsListeningPausedForLock,
        HasScheduledItems: LocalScheduler.Shared.IsDue(withinSeconds: 900));

    private KeyboardAbortActivity CurrentWork() => new(
        Phase: _state.Phase,
        HasRunningTask: _orchestrator.HasRunningTask,
        HasPendingConfirmation: _state.PendingConfirmation is not null,
        IsSpeaking: _tts.IsSpeaking,
        IsCommandBarVisible: _statusPill.IsTypingMode,
        IsGuideActive: _guide.IsActive,
        IsRecording: _recorder.IsRecording || (_recorder.CountdownSeconds ?? 0) > 0,
        IsReplyStreaming: _state.IsReplyStreaming,
        IsPausedByUserTakeover: _orchestrator.IsPausedByUser || _state.PausedByUserTakeover);

    private void OnAppStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppState.Phase):
                _vision.SetActingHighFps(_state.Phase == JarvisPhase.Acting);
                FullSpeed.Ask(_state.Phase != JarvisPhase.Sleeping);
                if (_state.Phase == JarvisPhase.Thinking) _tts.WarmUp(_state.SpokenVoice);
                SyncLiveVisionBuffer();
                _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
                break;

            case nameof(AppState.IsWakeListeningEnabled):
            case nameof(AppState.ListeningEnabled):
            case nameof(AppState.IsListeningPausedForLock):
            case nameof(AppState.IsMuted):
            case nameof(AppState.WakeWord):
                _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
                break;

            case nameof(AppState.SelectedAudioInputDeviceId):
                _wakeStt.ConfigureInputDevice(_state.SelectedAudioInputDeviceId, _state.PreferBuiltInMicOverBluetooth);
                _wakeStt.ApplyInputDevicePreferenceChange();
                break;

            case nameof(AppState.PausedByUserTakeover):
            case nameof(AppState.ErrorPillLabel):
                SyncStatusPillNow();
                break;

            case nameof(AppState.IsSessionAwake):
                _tray.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock, _state.IsSessionAwake);
                SyncLiveVisionBuffer();
                SyncParakeetResidency();
                if (_state.IsSessionAwake) RefreshSensitiveSites(force: true);
                break;

            case nameof(AppState.ExcludedPrivacyApps):
            {
                var excluded = _state.ExcludedAppNameSet();
                _vision.UpdateExcludedApps(excluded);
                ((WindowsAccessibilityEngine)_ax).UpdateExcludedApps(excluded);
                SyncLiveVisionBuffer();
                break;
            }

            case nameof(AppState.TalkKeys):
            case nameof(AppState.StopKeys):
            case nameof(AppState.OnOffKeys):
            case nameof(AppState.MuteKeys):
            case nameof(AppState.NotesKeys):
            case nameof(AppState.VoiceIdKeys):
            case nameof(AppState.PushToTalkTrigger):
                _input.UpdateHotkeys(_state.Shortcuts, _state.PushToTalkTrigger);
                _tray.RefreshMenuLabels();
                break;

            case nameof(AppState.SttMode):
                if (!_state.SttMode.UsesEarlybirdTriggerWhenAvailable())
                {
                    _ = _earlybird.UnloadFromMemoryAsync().ContinueWith(_ =>
                        _state.IsEarlybirdLoadedInRam = _earlybird.IsLoadedInRam);
                }
                _wakeStt.SyncSttMode();
                SyncParakeetResidency();
                break;

            case nameof(AppState.ParakeetModelChoice):
            {
                var oldCts = Interlocked.Exchange(ref _parakeetDownloadCts, null);
                if (oldCts is not null)
                {
                    try { oldCts.Cancel(); } catch { }
                    oldCts.Dispose();
                }
                var choice = _state.ParakeetModelChoice;
                _parakeet.SetActiveModelChoice(choice);
                _state.IsParakeetDownloading = false;
                _state.ParakeetStatusNote = string.Empty;
                _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
                _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam;
                _voicePackStay.Forget();
                _state.AppendLog($"Voice pack follows the language: {choice.ShortName()} ({(_state.IsParakeetInstalled ? "cached" : "not downloaded")})");
                SyncParakeetResidency();
                break;
            }
        }
    }

    private void SyncLiveVisionBuffer()
    {
        string settings = $"{(_state.EnableSystemAudioEar ? 1 : 0)}|{_state.SystemAudioBufferSeconds}|{_state.ExcludedPrivacyApps}";
        _liveScreen.Sync(_state.IsSessionAwake, _state.Phase, settings, staysOn: _state.EnableSystemAudioEar);
    }

    private void SyncParakeetResidency() =>
        _voicePackStay.Sync(_state.IsSessionAwake, _state.NeedsParakeet && _parakeet.IsModelDownloaded);

    private void LoadVoicePack() => _ = _parakeet.WarmLoadIfInstalledAsync().ContinueWith(_ =>
    {
        _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam;
        if (!_parakeet.IsLoadedInRam && SherpaLibrary.Note is { } note) _state.ParakeetStatusNote = note;
    });

    private void UnloadVoicePack() => _ = _parakeet.UnloadFromMemoryAsync().ContinueWith(_ =>
        _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam);

    private void StartWakeListenerSafe()
    {
        try
        {
            _wakeStt.Start();
            _state.IsEarlybirdLoadedInRam = _earlybird.IsLoadedInRam;
            _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;
        }
        catch (Exception ex)
        {
            _state.AppendLog($"Audio capture start failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Checks the front browser tab for a sensitive site, off the UI thread: when another app comes to the front,
    /// and about once a second while Benson is awake or working or a browser is hidden.
    /// </summary>
    private void RefreshSensitiveSites(bool force)
    {
        if (_disposed) return;
        int frontPid = 0;
        try { frontPid = _ax.GetFrontmostApp().Pid; } catch { }
        bool frontChanged = frontPid != _lastGuardFrontPid;
        _lastGuardFrontPid = frontPid;
        bool active = _state.IsSessionAwake || _state.Phase != JarvisPhase.Sleeping || SensitiveSiteGuard.Shared.HiddenBrowsers.Count > 0;
        if (!force && !frontChanged && !active) return;
        if (Interlocked.Exchange(ref _siteGuardBusy, 1) != 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                if (force || frontChanged) SensitiveSiteGuard.Shared.Refresh();
                else SensitiveSiteGuard.Shared.Tick();
            }
            catch { }
            finally { Interlocked.Exchange(ref _siteGuardBusy, 0); }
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

    private void RefreshPermissionsAndMemory()
    {
        bool micConfirmedAvailable = false;
        try
        {
            var perms = _tools.CheckPermissions();
            micConfirmedAvailable = perms.Microphone;
            _state.Permissions = perms with
            {
                Accessibility = _ax.HasPermission && perms.Accessibility,
                ScreenRecording = _vision.HasPermission && perms.ScreenRecording
            };
        }
        catch
        {
            _state.Permissions = new PermissionStatus(
                Microphone: true,
                SpeechRecognition: true,
                Accessibility: _ax.HasPermission,
                ScreenRecording: _vision.HasPermission);
        }

        if (_hasStarted && micConfirmedAvailable && _state.IsWakeListeningEnabled && !_state.IsListeningPausedForLock && !_capture.IsRunning)
            StartWakeListenerSafe();

        _state.IsEarlybirdAvailable = EarlybirdLocalStt.IsAvailableOnDisk();
        _state.IsEarlybirdLoadedInRam = _earlybird.IsLoadedInRam;
        _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
        _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam;
        _state.IsSileroVadInstalled = _silero.IsModelCachedOnDisk;
        _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;
        SampleWorkingSetMb();
    }

    private void SampleWorkingSetMb()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            _state.PopoverMetrics.MemoryMb = (int)(proc.WorkingSet64 / (1024L * 1024L));
        }
        catch { }
    }

    private async Task StopScreenRecordingAsync()
    {
        try
        {
            var path = await _recorder.StopRecordingAsync().ConfigureAwait(false);
            _state.IsScreenRecording = false;
            _state.ScreenRecordingCountdown = null;
            if (!string.IsNullOrEmpty(path))
                _state.ShowReply($"Saved recording: {System.IO.Path.GetFileName(path)}", autoHideAfter: 3.5);
            SyncStatusPillNow();
        }
        catch (Exception ex)
        {
            _state.AppendLog($"Stop recording error: {ex.Message}");
        }
    }

    private async Task DownloadParakeetAsync()
    {
        if (_state.IsParakeetDownloading) return;
        var choice = _state.ParakeetModelChoice;
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        var prev = Interlocked.Exchange(ref _parakeetDownloadCts, cts);
        if (prev is not null)
        {
            try { prev.Cancel(); } catch { }
            prev.Dispose();
        }
        _parakeet.SetActiveModelChoice(choice);
        _state.IsParakeetDownloading = true;
        _state.ParakeetStatusNote = $"Downloading {choice.ShortName()} ({choice.ApproxDownloadLabel()})\u2026";
        if (_state.UseSileroVad && !_silero.IsModelCachedOnDisk)
        {
            _ = DownloadSileroVadAsync();
        }
        _ = _voiceModel.DownloadAndLoadAsync(new Progress<string>(_state.AppendLog));
        try
        {
            var progress = new Progress<string>(msg =>
            {
                if (!token.IsCancellationRequested && _state.ParakeetModelChoice == choice)
                    _state.ParakeetStatusNote = msg;
            });
            bool ok = await _parakeet.DownloadModelAsync(progress, token).ConfigureAwait(false);
            if (!token.IsCancellationRequested && _state.ParakeetModelChoice == choice)
            {
                _state.IsParakeetInstalled = _parakeet.IsModelDownloaded;
                _state.IsParakeetLoadedInRam = _parakeet.IsLoadedInRam;
                _state.ParakeetStatusNote = ok ? $"{choice.ShortName()} installed ($0 offline)." : $"{choice.ShortName()} download failed.";
                if (ok) SyncParakeetResidency();
                NoteBackgroundVoicePackResult(stoppedWithoutFinishing: !ok);
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && _state.ParakeetModelChoice == choice)
            {
                _state.ParakeetStatusNote = $"Download failed: {ex.Message}";
                NoteBackgroundVoicePackResult(stoppedWithoutFinishing: true);
            }
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _parakeetDownloadCts, null, cts), cts))
            {
                if (_state.ParakeetModelChoice == choice)
                    _state.IsParakeetDownloading = false;
                cts.Dispose();
            }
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
            _state.IsParakeetLoadedInRam = false;
            _state.ParakeetStatusNote = "Parakeet model removed.";
        }
        catch (Exception ex)
        {
            _state.ParakeetStatusNote = $"Remove failed: {ex.Message}";
        }
    }

    private async Task DownloadSileroVadAsync()
    {
        if (_state.IsSileroVadDownloading) return;
        _state.IsSileroVadDownloading = true;
        try
        {
            var progress = new Progress<string>(msg => _state.AppendLog($"Silero VAD: {msg}"));
            bool ok = await _silero.DownloadAndLoadAsync(progress).ConfigureAwait(false);
            _state.IsSileroVadInstalled = _silero.IsModelCachedOnDisk;
            _state.IsSileroVadLoaded = _silero.IsReadyForAudioTap;
            _state.AppendLog(ok ? "Silero VAD ready." : "Silero VAD download failed.");
            NoteBackgroundVoicePackResult(stoppedWithoutFinishing: false);
        }
        catch (Exception ex)
        {
            _state.AppendLog($"Silero VAD download failed: {ex.Message}");
        }
        finally
        {
            _state.IsSileroVadDownloading = false;
        }
    }

    // MARK: - IOverlayHost

    /// <summary>The settings go as soon as a command begins, so "close your settings" has been done by then.</summary>
    private bool _settingsWentWithCommand;

    public void CloseSettingsPopover() => RunOnUiThread(() =>
    {
        _settingsWentWithCommand = _settings.IsVisible;
        _settings.HideWindow();
    });

    public Task<(int Closed, IReadOnlyList<string> StillOpen)> CloseOwnWindowsAsync() => _dispatcher.InvokeAsync(() =>
    {
        int closed = _settingsWentWithCommand ? 1 : 0;
        _settingsWentWithCommand = false;
        List<string> stillOpen = [];
        foreach (var window in new Wpf.Window?[] { _settings, _onboarding, _pageWindow })
        {
            if (window is not { IsVisible: true }) continue;
            // With a question or a file dialog in front of it, a window takes no clicks and would not close either.
            if (Win32.IsWindowEnabled(new System.Windows.Interop.WindowInteropHelper(window).Handle)) window.Close();
            if (window.IsVisible) stillOpen.Add(window.Title);
            else closed++;
        }
        return (closed, (IReadOnlyList<string>)stillOpen);
    }).Task;

    public void RecordCommandHistory(string command) => _statusPill.RecordCommandHistory(command);

    public Task<T> WithStatusPillDodgeAsync<T>(PointD globalPoint, Func<Task<T>> action) =>
        _statusPill.WithTemporaryDodgeAsync(globalPoint, () => _image.WithDodgeAsync(globalPoint, _errandCards is { } cards ? () => cards.WithDodgeAsync(globalPoint, action) : action));

    public void SyncStatusPillNow() => _statusPill.SyncNow();

    public Task LeaveTypingAsync() => _statusPill.LeaveTypingAsync();

    public bool IsTyping => _statusPill.IsTypingMode;

    public void RunOnUiThread(Action action)
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.BeginInvoke(action);
    }

    public void ShowSettingsWindow() => CurrentSettings().Open(_state.HasUsablePrimaryProvider ? SettingsTab.General : SettingsTab.Model);

    /// <summary>The window is made once and its words with it, so it is made again when Benson got another name.</summary>
    private SettingsWindow CurrentSettings()
    {
        if (_settingsName == AssistantName.Current || _settings.IsVisible || !_dispatcher.CheckAccess()) return _settings;
        var old = _settings;
        _settings = BuildSettings();
        _settingsName = AssistantName.Current;
        old.Dispose();
        return _settings;
    }

    private SettingsWindow BuildSettings() => new(
        _state,
        _secrets,
        _memory,
        _orchestrator.Shortcuts!,
        _tools,
        _tts,
        _vision,
        isEarlybirdAvailable: () => EarlybirdLocalStt.IsAvailableOnDisk(),
        onToggleWakeListening: enabled =>
        {
            CancelUnlockRetry();
            _wasListeningBeforeLock = false;
            _state.IsListeningPausedForLock = false;
            if (enabled) StartWakeListenerSafe();
            else _wakeStt.Stop();
            _tray?.UpdatePhase(_state.Phase, _state.IsWakeListeningEnabled, _state.IsSessionAwake);
        },
        onNewSession: () =>
        {
            _orchestrator.ClearSession();
            _state.ShowBarNote(JarvisOrchestrator.NewSessionReply, 2);
        },
        onDownloadParakeet: () => _ = DownloadParakeetAsync(),
        onRemoveParakeet: () => _ = RemoveParakeetAsync(),
        onDownloadSileroVad: () => _ = DownloadSileroVadAsync(),
        onRefreshPermissions: RefreshPermissionsAndMemory,
        onQuit: RequestQuit,
        onRerunSetup: () => ShowOnboardingWindow(startStep: 0),
        onRunScheduled: item => _orchestrator.ScheduledItemIsDue(item, secondsLate: 0),
        skills: _orchestrator.SkillEditing,
        audioInputDevices: _audioDevices,
        getMicFailureDetail: () => _wakeStt.LastMicFailureDetail,
        onRetryMicrophone: () => _wakeStt.RetryMicrophone(),
        input: _input,
        toDos: _toDos,
        phone: _phone,
        voiceId: VoiceIdSetup.Tools.For(_state, _wakeStt))
    {
        News = _news,
        MiniApps = () => _orchestrator.MiniApps,
        BackgroundTasks = () => _orchestrator.Errands,
        NoOwnBrowser = () => _noOwnBrowser,
        OnRestartToUpdate = RestartToUpdate
    };

    private void ShowUpdate(string tag) => _ = _news.ShowWhatIsOutAsync(tag);

    private void RestartToUpdate() => _updater.InstallNow();

    public void ShowOnboardingWindow(int startStep = 0)
    {
        RunOnUiThread(() =>
        {
            if (_disposed) return;
            _settings.HideWindow();
            try { _onboarding?.Close(); } catch { }
            var win = new OnboardingWindow(
                _state,
                _secrets,
                onDownloadParakeet: DownloadParakeetAsync,
                onDownloadSileroVad: DownloadSileroVadAsync,
                onRefreshPermissions: RefreshPermissionsAndMemory,
                startStep: startStep);
            win.Closed += (_, _) =>
            {
                if (ReferenceEquals(_onboarding, win)) _onboarding = null;
            };
            _onboarding = win;
            win.Show();
            win.Activate();
        });
    }

    public void ToggleCommandBar() => _statusPill.ToggleTypingMode();

    public void RequestQuit() => RunOnUiThread(() => _ = ShutdownAsync());

    // MARK: - Shutdown & Disposal

    /// <summary>The user quits Benson (or an update does). A computer that shuts down does not come through here.</summary>
    public async Task ShutdownAsync()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0) return;

        _updater.OnQuit();
        try { _wakeStt.Stop(); } catch { }
        if (_silero is IAsyncDisposable asyncSilero)
        {
            try
            {
                await asyncSilero.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(true);
            }
            catch { }
        }

        if (_dispatcher.CheckAccess() || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
            CleanupResources();
        else
            try { _dispatcher.Invoke(CleanupResources); } catch { CleanupResources(); }

        ShutdownDispatcher();
    }

    public void Shutdown()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0) return;

        CleanupResources();
        ShutdownDispatcher();
    }

    private void ShutdownDispatcher()
    {
        try
        {
            if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
            {
                if (_dispatcher.CheckAccess()) _app.Shutdown(0);
                else _dispatcher.BeginInvoke(new Action(() => _app.Shutdown(0)));
            }
        }
        catch { }
    }

    private void CleanupResources()
    {
        if (_disposed) return;
        _disposed = true;

        try { _memoryPollTimer.Stop(); } catch { }
        try { _drawingWatchTimer.Stop(); } catch { }
        try { _updateCheckTimer.Stop(); _updater.Dispose(); } catch { }
        _phone?.Dispose();
        try { _siteGuardTimer.Stop(); } catch { }
        SensitiveSiteGuard.Shared.HiddenChanged -= OnSensitiveSiteHiddenChanged;
        SensitiveSiteGuard.Shared.MorePaintedOver -= OnMorePaintedOver;
        try { _firstRunTimer?.Stop(); _firstRunTimer = null; } catch { }
        CancelUnlockRetry();
        UnwireEvents();

        try { _tts.Stop(); } catch { }
        try { _guide.Stop(completed: false); } catch { }
        if (_recorder.IsRecording || _recorder.CountdownSeconds is > 0)
        {
            try { _recorder.StopRecordingAsync().Wait(TimeSpan.FromSeconds(2)); } catch { }
        }
        try { _wakeStt.Stop(); } catch { }
        try { _input.StopHardwareMonitor(); } catch { }
        try { _vision.PurgeSystemAudio(); _liveScreen.Dispose(); _voicePackStay.Dispose(); _vision.StopLiveBuffer(); } catch { }
        var dlCts = Interlocked.Exchange(ref _parakeetDownloadCts, null);
        if (dlCts is not null)
        {
            try { dlCts.Cancel(); } catch { }
            dlCts.Dispose();
        }
        try { _earlybird.StopAndSuppress(); _ = _earlybird.UnloadFromMemoryAsync(); } catch { }
        try { _ = _parakeet.UnloadFromMemoryAsync(); } catch { }

        try { CloseWebViews(); } catch { }
        try { _image.End(); } catch { }
        try { _notes.End(); } catch { }
        try { _images.Dispose(); } catch { }
        try { _tray.Dispose(); } catch { }
        try { _statusPill.HideImmediately(); _statusPill.Dispose(); } catch { }
        try { _hud.Dispose(); } catch { }
        try { _onboarding?.Close(); _onboarding = null; } catch { }
        try { _updateQuestion?.Close(); } catch { }
        try { _settings.Dispose(); } catch { }

        try { _orchestrator.Dispose(); } catch { }
        try { _wakeStt.Dispose(); } catch { }
        try { _voiceModel.Dispose(); } catch { }
        try { _guide.Dispose(); } catch { }
        try
        {
            if (_silero is IAsyncDisposable asyncSilero)
                Task.Run(() => asyncSilero.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(2));
            else
                _silero.Dispose();
        }
        catch { }
        try { _parakeet.Dispose(); } catch { }
        try { _windowsSpeech.Dispose(); } catch { }
        try { _tts.Dispose(); } catch { }
        try { _cues.Dispose(); } catch { }
        try { _capture.Dispose(); } catch { }
        try { (_recorder as IDisposable)?.Dispose(); } catch { }
        try { (_tools as IDisposable)?.Dispose(); } catch { }
        try { _vision.Dispose(); } catch { }
        try { _input.Dispose(); } catch { }

        try { _state.FlushLogNow(); } catch { }
    }

    public void Dispose()
    {
        CleanupResources();
    }

    private void OnDrawingsChanged()
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        void Sync()
        {
            if (_disposed) return;
            if (_state.Drawings.Count > 0)
            {
                if (!_drawingWatchTimer.IsEnabled) _drawingWatchTimer.Start();
            }
            else if (_drawingWatchTimer.IsEnabled)
            {
                _drawingWatchTimer.Stop();
            }
        }
        if (_dispatcher.CheckAccess()) Sync();
        else _dispatcher.BeginInvoke(Sync);
    }
}
