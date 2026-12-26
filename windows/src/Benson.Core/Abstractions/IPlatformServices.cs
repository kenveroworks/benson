using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Security;
using Benson.Core.Models;
using Benson.Core.Vision;

namespace Benson.Core.Abstractions;

public interface IAccessibilityEngine
{
    bool HasPermission { get; }
    bool IsSecureInputEnabled();
    RunningAppInfo GetFrontmostApp();
    string FocusedWindowHint(int pid);
    AccessibilitySnapshot CaptureFrontmostSnapshot(int maxElements = 90, int maxDepth = 9, IReadOnlySet<string>? excludedAppNames = null);
    AXNodeSnapshot? CachedNode(int id);
    HitTestResult? HitTestElement(PointD globalPoint);
    string? ReadSelectedTextIfSafe();
    bool IsFocusedElementTextInput();
    /// <summary>The commands in the menus of an app, in their order. Can take a moment the first time. Empty when it has none, or does not tell.</summary>
    IReadOnlyList<MenuCommand> MenuCommands(int pid) => [];
    /// <summary>Runs the menu command of that very name without opening the menus, see <see cref="MenuCommand.Find"/>.</summary>
    ToolExecResult InvokeMenuItem(string query, int pid);
    /// <summary>Presses the control at a point without the mouse. A click may follow only after <see cref="PressOutcome.NotPressed"/>.</summary>
    PressOutcome BackgroundPress(PointD globalPoint);
    ToolExecResult Press(int id, bool backgroundOnly = false);
    ToolExecResult SetValue(int id, string value, bool backgroundOnly = false);
    AXNodeSnapshot? FindBestMatch(string query, AccessibilitySnapshot? snapshot = null);
    AXNodeSnapshot? FindBestTextField(string query, AccessibilitySnapshot? snapshot = null);
    ToolExecResult ArrangeFrontmostWindow(WindowTileLayout layout);
    bool FillFrontmostWindowIfCompact(int pid);
    void ActivateWindow(IntPtr hwnd, string? processName = null);
    PointD? ResolveScrollFallbackPoint(PointD cursor) => null;
    RectD? GetFocusedElementBounds(IReadOnlySet<string>? excludedAppNames = null, bool privacyShieldEnabled = true) => null;
    /// <summary>What the dialog around the control at a point says; null when it is not in one.</summary>
    DialogFacts? DialogAt(PointD globalPoint) => null;
    /// <summary>
    /// What the dialog that takes the keys says, and the button Enter (or Space) presses in it. Null when there is
    /// none, or when the key would only be typed.
    /// </summary>
    DialogFacts? DialogWithKeyboard(bool bySpace = false) => null;
    /// <summary>
    /// What is in the text field with the keyboard, and what the field is called. Null when that is not a text field, a
    /// password field, or in a protected or hidden app. The text is compared, or shown to the user before a message
    /// goes, and never logged.
    /// </summary>
    FocusedField? ReadFocusedField() => null;

    /// <summary>
    /// Reads the front window again while waiting for it to change or settle. May leave out what is slow to read and
    /// does not matter for that, and gives that back as it was.
    /// </summary>
    AccessibilitySnapshot Reread(AccessibilitySnapshot last, int maxElements = 90, IReadOnlySet<string>? excludedAppNames = null) =>
        CaptureFrontmostSnapshot(maxElements, 9, excludedAppNames);

    /// <summary>Where a control is now and what it says.</summary>
    ControlNow Refresh(AXNodeSnapshot node) => ControlNow.Unknown;

    /// <summary>How many characters a text field holds. Null when the app does not say, or when that takes long to find out.</summary>
    int? TextLength(AXNodeSnapshot field) => null;

    /// <summary>Scrolls whatever holds the control until it is on screen. False when the app cannot.</summary>
    bool ScrollIntoView(AXNodeSnapshot node) => false;

    /// <summary>
    /// What one would have to scroll to: the other entries of the list or menu that is open, else the controls of the page
    /// in front that are below its visible part, from top to bottom.
    /// </summary>
    IReadOnlyList<AXNodeSnapshot> FurtherDown(int atMost = 60) => [];

    /// <summary>
    /// What can be chosen from a drop-down without opening it. Empty when the app does not tell, or takes no choice that way.
    /// </summary>
    IReadOnlyList<AXNodeSnapshot> OptionsOf(AXNodeSnapshot dropDown) => [];

    /// <summary>Whether the control that has the keyboard takes text. Null when the app does not say.</summary>
    bool? KeyboardTakesText() => null;

    /// <summary>
    /// Takes away what an app has left behind the text that was typed into an empty field, unless it marks it as a suggestion.
    /// </summary>
    void KeepOnlyTyped(AXNodeSnapshot field, string text) { }

    /// <summary>A spreadsheet cell by its address, such as "C7". Null when there is none on screen.</summary>
    AXNodeSnapshot? FindCell(string address) => null;

    /// <summary>
    /// Whether a cell of a sheet is chosen, so that typed text goes into it and replaces what it says. Null when a sheet is
    /// in front and that is not certain: the app does not tell, or something is being written there already.
    /// </summary>
    bool? IsCellChosen() => false;

    /// <summary>The app whose window is on top at a point. Null when unknown.</summary>
    RunningAppInfo? AppAt(PointD point) => WindowsFromTop().FirstOrDefault(w => w.Frame.Contains(point))?.App;

    /// <summary>The visible windows, the top one first. Empty when the system does not say.</summary>
    IReadOnlyList<WindowOnScreen> WindowsFromTop() => [];

    /// <summary>Presses a control from any list, also one that has been read again since.</summary>
    ToolExecResult Press(AXNodeSnapshot node, bool backgroundOnly = false) => Press(node.Id, backgroundOnly);
    ToolExecResult SetValue(AXNodeSnapshot node, string value, bool backgroundOnly = false) => SetValue(node.Id, value, backgroundOnly);
}

public sealed record WindowOnScreen(RunningAppInfo App, RectD Frame);

/// <summary>A control read again: the control as it is now, that it is gone, or that the app does not say.</summary>
public readonly record struct ControlNow(bool Known, AXNodeSnapshot? Node)
{
    public static readonly ControlNow Unknown = default;
    public static readonly ControlNow Gone = new(true, null);
    public bool IsGone => Known && Node is null;
}

public interface IInputInjector : IDisposable
{
    event Action? DoubleEscapeAbort;
    event Action? ManualWakeHotkey;
    event Action? HumanMouseOverride;
    event Action<PointD>? CursorGlideFrame;
    event Action? PushToTalkDown;
    event Action? PushToTalkUp;
    event Action<PointD>? UserClickObserved;

    /// <summary>When a person last pressed a key or a mouse button, in the time of <see cref="Environment.TickCount64"/>. 0 when that cannot be seen here.</summary>
    long LastHumanInputAt => 0;
    bool IsCurrentlyActing { get; }
    ulong BeginAgentActing();
    void EndAgentActing(ulong token);
    void SetAgentActing(bool acting);
    void UpdateHotkeys(CommandBarHotkey commandBar, AbortHotkey abort, PushToTalkTrigger pushToTalk);
    void StartHardwareMonitor();
    void StopHardwareMonitor();
    PointD CurrentMouseLocation();

    Task GlideMouseAsync(PointD target, CancellationToken ct = default);
    Task ClickAsync(PointD point, bool rightClick = false, bool doubleClick = false, CancellationToken ct = default);
    Task ClickPreservingCursorAsync(PointD point, bool rightClick = false, bool doubleClick = false, CancellationToken ct = default);
    Task HoverAsync(PointD point, bool preserveCursor = false, CancellationToken ct = default);
    Task DragAsync(PointD start, PointD end, bool preserveCursor = false, CancellationToken ct = default);
    void Scroll(int dx, int dy, PointD? at = null, bool preserveCursor = false);
    Task ScrollSmoothAsync(int dxPixels, int dyPixels, int steps, PointD? at = null, CancellationToken ct = default);
    Task ScrollSmoothAsync(int dxPixels, int dyPixels, int steps, PointD? at, bool preserveCursor, CancellationToken ct = default) =>
        ScrollSmoothAsync(dxPixels, dyPixels, steps, at, ct);
    Task TypeTextAsync(string text, CancellationToken ct = default);
    /// <summary>One line, with the keyboard and never by pasting it.</summary>
    Task TypeByKeysAsync(string text, CancellationToken ct = default) => TypeTextAsync(text, ct);
    Task PasteReplacingSelectionAsync(string text, CancellationToken ct = default);
    void PressKey(string key);
    void PressHotkey(IReadOnlyList<string> keys);
    void PostMediaKey(MediaKeyKind kind, int repeat = 1);
    void ReleaseAllModifiers();
}

public enum MediaKeyKind
{
    VolumeUp,
    VolumeDown,
    VolumeMute,
    BrightnessUp,
    BrightnessDown,
    PlayPause,
    NextTrack,
    PreviousTrack
}

public sealed record OcrTextTarget(
    string Text,
    RectD LogicalBounds,
    PointD Center,
    float Confidence = 1.0f);

public sealed record AudioInputDeviceInfo(
    string Id,
    string Name,
    bool IsDefault,
    bool IsBluetooth,
    bool IsBuiltIn = false);

public interface IWindowTextReader
{
    Task<string?> ReadFocusedWindowTextAsync(
        string? scope,
        int maxChars,
        bool privacyShieldEnabled,
        IReadOnlyCollection<string> excludedApps,
        CancellationToken ct = default);
}

public interface IAudioInputDeviceProvider
{
    IReadOnlyList<AudioInputDeviceInfo> GetInputDevices();
    AudioInputDeviceInfo? GetDefaultInputDevice() => GetInputDevices().FirstOrDefault(d => d.IsDefault);
    bool IsDefaultOutputBluetooth() => false;
}

public interface IScreenVisionEngine : IDisposable
{
    bool HasPermission { get; }
    void StartLiveBuffer(bool includeSystemAudio = false, int systemAudioSeconds = 90, IReadOnlySet<string>? excludedAppNames = null);
    void StopLiveBuffer();
    void SetActingHighFps(bool high);
    void InvalidateBuffer();
    void UpdateExcludedApps(IReadOnlySet<string> excludedAppNames);
    ulong CurrentRingHash();

    /// <summary>What the screen looks like at this moment, in a light copy for telling whether it moves. Null when it cannot be read.</summary>
    Vision.ScreenPrint? TakePrint() => null;
    double? RegionLuminance(RectD logicalRect);
    Task<CapturedFrame> CaptureActiveContextAsync(
        bool preferActiveWindow = false,
        int? frontmostPid = null,
        PointD? cursorGlobalPoint = null,
        bool privacyShieldEnabled = true,
        IReadOnlySet<string>? excludedAppNames = null,
        IReadOnlyList<RectD>? secureFieldGlobalRects = null,
        int maxWidth = 1280,
        int jpegQuality = 65,
        PointD? retinaCropCenter = null,
        SizeD? retinaCropSize = null,
        PointD? retryMarkerLogical = null,
        CancellationToken ct = default);
    Task<CapturedFrame> ApplyMasksAndReencodeAsync(
        CapturedFrame baseFrame,
        IReadOnlyList<RectD> extraBlockedLogicalRects,
        IReadOnlyList<SoMBadge>? badges = null,
        PointD? retryMarkerLogical = null,
        int jpegQuality = 65,
        CancellationToken ct = default);
    Task WaitForScrollSettleAsync(int maxWaitMs = 380, CancellationToken ct = default) =>
        Task.Delay(Math.Clamp(maxWaitMs, 0, 140), ct);
    IReadOnlyList<OcrLine>? CachedOcrLinesForFrame(ulong dHash, RectD logicalBounds) => null;
    Task<OcrHit?> FindTextOnScreenAsync(string query, bool privacyShieldEnabled = true, PointD? nearPoint = null, bool accurate = false, CancellationToken ct = default);
    Task<IReadOnlyList<OcrTextTarget>> ExtractOcrTargetsAsync(
        bool privacyShieldEnabled = true,
        bool accurate = false,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<OcrTextTarget>>(Array.Empty<OcrTextTarget>());
    short[] SnapshotSystemAudio16k(int? lastSeconds = null);
    void PurgeSystemAudio();
    void ClearScreenHistory() { }
    int ScreenHistoryCount => 0;
    Task<ScreenFilmstrip?> BuildRecentScreenFilmstripAsync(
        double windowSeconds = ScreenHistoryPolicy.MaxAgeSeconds,
        bool privacyShieldEnabled = true,
        IReadOnlySet<string>? excludedAppNames = null,
        CancellationToken ct = default) =>
        Task.FromResult<ScreenFilmstrip?>(null);
}

public interface IScreenRecorderEngine
{
    bool IsRecording { get; }
    int? CountdownSeconds { get; }
    Task<string?> StartRecordingAsync(int countdownSeconds = 0, IReadOnlySet<string>? excludedAppNames = null, Action<int?>? onCountdownTick = null, Action<bool>? onRecordingChanged = null, CancellationToken ct = default);
    Task<string?> StopRecordingAsync();
}

public interface ISystemToolsEngine
{
    string DefaultBrowserName();
    Task<ToolExecResult> OpenAppAsync(string nameOrPath, IReadOnlySet<string>? excludedAppNames = null, CancellationToken ct = default);
    Task<ToolExecResult> CloseAppAsync(string name, IReadOnlySet<string>? excludedAppNames = null, CancellationToken ct = default);
    Task<(bool Ok, string Detail, bool ReusedTab)> OpenUrlAsync(string url, bool activateBrowser = true, bool allowTabReuse = true, int? cdpPort = null, CancellationToken ct = default);
    Task<ToolExecResult> CloseBrowserTabAsync(string urlOrHost, bool allowScriptReuse = true, int? cdpPort = null, CancellationToken ct = default);
    string? GetClipboardIfSafe(bool redactSecrets = true);
    void SetClipboard(string? text);
    bool IsClipboardConcealed();
    IReadOnlyList<string> GetExplorerSelectedPaths(bool redactSecrets = true);
    Task<ToolExecResult> RunShellAsync(string command, int timeoutSeconds = 15, bool sanitizedEnvironment = true, CancellationToken ct = default);
    Task<ToolExecResult> RunScriptAsync(string script, int timeoutSeconds = 8, CancellationToken ct = default);
    Task<ToolExecResult> SetDarkModeAsync(bool? enable, CancellationToken ct = default);
    Task<IReadOnlyList<CdpTabInfo>> ListCdpTabsAsync(int port, CancellationToken ct = default);
    Task<string?> CdpSummaryAsync(int port, CancellationToken ct = default);
    Task<string?> CaptureCdpInteractiveDomAsync(int port, int maxElements = 40, CancellationToken ct = default);
    Task<ToolExecResult> BrowserEvalJsAsync(string script, int? cdpPort = null, CancellationToken ct = default);
    Task<byte[]?> CdpCaptureScreenshotAsync(int port, string? tabId = null, CancellationToken ct = default);
    Task<bool> CdpDispatchClickAsync(int port, string tabId, double x, double y, bool doubleClick = false, bool rightClick = false, CancellationToken ct = default);
    Task<bool> CdpInsertTextAsync(int port, string tabId, string text, CancellationToken ct = default);
    Task<bool> CdpDispatchKeyAsync(int port, string tabId, string key, CancellationToken ct = default);
    Task<bool> CdpFocusTabAsync(int port, string tabId, CancellationToken ct = default);
    void OpenFileInDefaultEditor(string path);
    void OpenUrlExternal(string url);
    PermissionStatus CheckPermissions();
    Task<string?> ReadFocusedWindowTextAsync(
        string? scope,
        int maxChars,
        bool privacyShieldEnabled,
        IReadOnlyCollection<string> excludedApps,
        CancellationToken ct = default) =>
        Task.FromResult<string?>(null);
}

public interface IAudioCaptureService : IDisposable
{
    event Action<float[], short[]>? AudioFrameCaptured16k;
    bool IsRunning { get; }
    string? SelectedDeviceId => null;
    bool PreferBuiltInMicOverBluetooth => true;
    void Start();
    void Stop();
    void ConfigureInputDevice(string? selectedDeviceId, bool preferBuiltInMicOverBluetooth) { }
}

public interface IParakeetStt : IDisposable
{
    bool IsModelDownloaded { get; }
    bool IsLoadedInRam { get; }
    ParakeetModelChoice ActiveModelChoice => ParakeetModelChoice.MultilingualV3;
    void SetActiveModelChoice(ParakeetModelChoice choice) { }
    bool IsModelChoiceDownloaded(ParakeetModelChoice choice) => IsModelDownloaded;
    Task<bool> WarmLoadIfInstalledAsync(CancellationToken ct = default);
    Task<bool> DownloadModelAsync(IProgress<string>? status = null, CancellationToken ct = default);
    Task UnloadFromMemoryAsync();
    void RemoveDownloadedModel();
    Task<string> TranscribePcm16Async(short[] pcm16k, string wakeWord = "benson", CancellationToken ct = default);

    /// <summary>The text as heard, wake word and all, and when each word was said.</summary>
    async Task<HeardSpeech> TranscribeWordsAsync(short[] pcm16k, CancellationToken ct = default) =>
        new(await TranscribePcm16Async(pcm16k, string.Empty, ct).ConfigureAwait(false), []);
}

public interface ISileroVad : IDisposable
{
    bool IsModelCachedOnDisk { get; }
    bool IsReadyForAudioTap { get; }
    VadSnapshot LatestSnapshot { get; }
    void SetEnabled(bool enabled);
    void WarmLoadIfCached();
    Task<bool> DownloadAndLoadAsync(IProgress<string>? status = null, CancellationToken ct = default);
    void PushAudioFloat16k(ReadOnlySpan<float> samples);
    void Reset();
}

public interface ITtsPlayer : IDisposable
{
    bool IsSpeaking { get; }
    bool IsDarianBinaryAvailable(DarianVoiceChoice voice);
    void Speak(string text, DarianVoiceChoice voice, Action<bool>? setMicMuted = null);
    void Stop();

    /// <summary>A reply is on its way: a voice that has to be loaded first gets ready.</summary>
    void WarmUp(DarianVoiceChoice voice) { }

    /// <summary>Follows what is said, so that Benson can be talked over. A voice that cannot tell what it plays leaves it alone.</summary>
    IReplyListener? Listener { get => null; set { } }

    /// <summary>Speaks much more softly, or as before again, without missing a word. Not every voice can.</summary>
    void SpeakSoftly(bool soft) { }

    /// <summary>
    /// Somebody speaks over the reply: silent at once. The microphone stays as it is until it is clear what they want,
    /// <see cref="ReopenMicrophone"/>.
    /// </summary>
    void GiveWay() => Stop();

    void ReopenMicrophone() { }
}

/// <summary>
/// Told of everything Benson says aloud, sample by sample: the only way to tell Benson's own voice in the microphone from
/// a person's.
/// </summary>
public interface IReplyListener
{
    /// <summary>A sentence is about to be spoken, with the microphone muted.</summary>
    void Speaking(string sentence);

    /// <summary>The sound output was opened anew, and may take another time from here to the speakers than before.</summary>
    void OutputOpened();

    /// <summary>16 kHz mono, at the volume it is played at. <paramref name="seconds"/>: when, by <see cref="Clock"/>, and never too late.</summary>
    void Played(ReadOnlySpan<float> samples, double seconds);

    /// <summary>
    /// By <paramref name="seconds"/> the reply has left the speakers. The microphone stays muted a moment longer, for the
    /// room's echo. A voice that opens it at once need not call.
    /// </summary>
    void Ended(double seconds) { }

    static double Clock => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
}

public interface ISoundCuePlayer : IDisposable
{
    void Play(SoundCue cue);
}

/// <summary>
/// The system speech engine (Windows Speech on Windows; none on Linux). It hears everything only when the Earlybird
/// weights are missing, and transcribes commands in a language the voice pack does not cover.
/// </summary>
public interface IWindowsSpeechEngine : IDisposable
{
    event Action<string, bool>? TranscriptReceived;
    bool IsActive { get; }
    void Start();
    void Stop();
    void FeedAudio16k(ReadOnlySpan<short> pcm16k);
    void ResetBuffer();
    void Flush();

    /// <summary>Two-letter codes of the languages the engine can transcribe on this computer.</summary>
    IReadOnlySet<string> InstalledLanguages => new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Transcribes a recorded 16 kHz mono command in <paramref name="languageTag"/> ("ja-JP"). Null when the engine
    /// has no recognizer for it or heard nothing.
    /// </summary>
    Task<string?> TranscribePcm16Async(short[] pcm16k, string languageTag, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);
}

public interface IOverlayHost
{
    void CloseSettingsPopover();
    void RecordCommandHistory(string command);
    Task<T> WithStatusPillDodgeAsync<T>(PointD globalPoint, Func<Task<T>> action);
    void SyncStatusPillNow();
    /// <summary>Gives the keyboard back to the app the user was in, when they were typing to Benson.</summary>
    Task LeaveTypingAsync() => Task.CompletedTask;
    void RunOnUiThread(Action action);
    void ShowSettingsWindow();
    void ToggleCommandBar();
    void RequestQuit();
}
