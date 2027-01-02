using Benson.Core.Accessibility;
using Benson.Core.Audio;
using Benson.Core.Brain;
using Benson.Core.Security;
using Benson.Core.Models;
using Benson.Core.Vision;
using Benson.Core.Watching;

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
    /// <summary>The control or piece of a page at a point, to see where it goes. Null when it is not one of that app, or the app does not tell.</summary>
    Ink.IMarkedThing? MarkedThingAt(PointD globalPoint, int pid) => null;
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
    /// What the app asks in a dialog of its own before it goes on, such as "Leave site?". Null when it asks nothing, is hidden,
    /// or does not tell. A dialog that a web page has drawn is the page's own business.
    /// </summary>
    AppQuestion? QuestionOf(int pid) => null;
    /// <summary>Whether that app has to be answered before it takes keys. Takes no time that anyone could notice.</summary>
    bool IsAsking(int pid) => false;
    /// <summary>Presses that button of the app's question. False when it no longer asks this, or goes on asking.</summary>
    bool Answer(AppQuestion question, string button, int pid) => false;
    /// <summary>
    /// What is in the text field with the keyboard, and what the field is called. Null when that is not a text field, a
    /// password field, or in a protected or hidden app. The text is compared, or shown to the user before a message
    /// goes, and never logged.
    /// </summary>
    FocusedField? ReadFocusedField() => null;
    /// <summary>
    /// What the button right beside the field with the keyboard is called, when it sends what stands there. Read live, as it
    /// often comes only once something is typed. Null when there is none, when the app is slow to tell, or when Enter alone
    /// only begins a new line.
    /// </summary>
    string? SendButtonBesideField(string text, bool isEnterAlone) => null;

    /// <summary>
    /// The text field of the browser in front that has the keyboard, when it belongs to the browser itself and not to a
    /// page. Null for anything else, and when the app does not tell.
    /// </summary>
    AddressField? ReadAddressBar() => null;

    /// <summary>
    /// The last <see cref="Brain.TerminalLine.ReadsBack"/> characters before the cursor of the terminal in front. Null when
    /// that does not tell where its cursor is, or its text and its cursor by different counts. Never logged.
    /// </summary>
    string? TextBeforeCursor() => null;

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
    /// in front that are below its visible part, from top to bottom, and then a few of those above it, the nearest first
    /// (<see cref="AXNodeSnapshot.IsAbove"/>).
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

    /// <summary>A field for a date or a time, asked at this moment. Null when it is gone.</summary>
    DateReading? ReadDate(AXNodeSnapshot field) => null;

    /// <summary>Asks for the keyboard for one box of a date field. Whether it went there, <see cref="ReadDate"/> tells.</summary>
    void FocusDate(AXNodeSnapshot field, int box) { }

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

    /// <summary>
    /// The windows the user could switch to, the one used last first and the minimized ones last. Empty when the system
    /// does not say, or not of all of them.
    /// </summary>
    IReadOnlyList<OpenWindow> SwitchableWindows() => [];

    /// <summary>A window of an app with the title it has by now. Null when it is closed, or is no window of an app.</summary>
    OpenWindow? WindowNow(OpenWindow window) =>
        SwitchableWindows().FirstOrDefault(w => w.App.MainWindowHandle == window.App.MainWindowHandle && w.App.Pid == window.App.Pid);

    /// <summary>How much of a part of the screen the windows of apps cover, 0 to 1: all of the screen with the pointer when <paramref name="part"/> is null. Null when the system does not say.</summary>
    double? ScreenCovered(RectD? part = null) => null;

    /// <summary>Uncovers the desktop the way the system itself does it. It may be a switch: only for a desktop that is covered. False when that cannot be asked for.</summary>
    bool ShowDesktop() => false;

    /// <summary>Shows every open window at once, the way the system itself does it. It may be a switch. False when that cannot be asked for.</summary>
    bool ShowAllWindows() => false;

    /// <summary>The shortcut for that view, where there is no other way to ask for it.</summary>
    IReadOnlyList<string>? KeysForAllWindows => null;

    /// <summary>Whether that view is on screen. Null when the system does not say.</summary>
    bool? IsShowingAllWindows() => null;

    /// <summary>Closes that view. False when it cannot be asked for: Escape does it then.</summary>
    bool LeaveAllWindows() => false;

    /// <summary>Minimizes every window the user could switch to. False when there was none.</summary>
    bool MinimizeWindows() => false;

    /// <summary>Minimizes every window the user could switch to, except those of one app.</summary>
    void MinimizeOtherApps(int pid) { }

    /// <summary>Where a window is. Null when it is gone, or the system does not say.</summary>
    WindowPlacement? PlacementOf(IntPtr window) => null;

    /// <summary>Moves a window and gives it another size, so that what the user sees of it fills <paramref name="frame"/>. The whole of its area makes it as large as it gets.</summary>
    void PlaceWindow(IntPtr window, RectD frame) { }

    /// <summary>Asks a window to leave full screen. False when the system has no way to do that.</summary>
    bool LeaveFullScreen(IntPtr window) => false;

    /// <summary>Asks a window to go into full screen. False when the system has no way to do that.</summary>
    bool EnterFullScreen(IntPtr window) => false;

    /// <summary>Why the window in front cannot be moved here, in words for the model. Null when nothing speaks against it.</summary>
    string? WhyWindowsStay => null;

    /// <summary>Presses a control from any list, also one that has been read again since.</summary>
    ToolExecResult Press(AXNodeSnapshot node, bool backgroundOnly = false) => Press(node.Id, backgroundOnly);
    ToolExecResult SetValue(AXNodeSnapshot node, string value, bool backgroundOnly = false) => SetValue(node.Id, value, backgroundOnly);
}

/// <param name="Frame">Empty when the system does not say where the window is.</param>
/// <param name="Covers">Whether nothing of what is behind it shows through. False when that is not certain.</param>
public sealed record WindowOnScreen(RunningAppInfo App, RectD Frame, string Title = "", bool Covers = true);

/// <param name="Area">The screen the window is on, without the taskbar and panels.</param>
public readonly record struct WindowPlacement(RectD Frame, RectD Area, bool IsFullScreen = false, bool IsMinimized = false);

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
    /// <summary>One of the keys the user chose. Stop comes as <see cref="DoubleEscapeAbort"/>, like Esc twice.</summary>
    event Action<ShortcutUse>? ShortcutPressed;
    event Action? HumanMouseOverride;
    event Action<PointD>? CursorGlideFrame;
    event Action? PushToTalkDown;
    event Action? PushToTalkUp;
    event Action<PointD>? UserClickObserved;

    /// <summary>Whether <see cref="WatchHands"/> tells anything on this desktop.</summary>
    bool SeesHands => false;
    /// <summary>
    /// While the user shows Benson a task: everything a person does with the mouse and the keyboard, in order. Which letter was typed
    /// is never told, and Benson's own keys are left out. Null ends it. It must return at once.
    /// </summary>
    void WatchHands(Action<Brain.HandMove>? tell) { }

    /// <summary>When a person last pressed a key or a mouse button, in the time of <see cref="Environment.TickCount64"/>. 0 when that cannot be seen here.</summary>
    long LastHumanInputAt => 0;
    /// <summary>When a person last turned the wheel, in the same time. 0 when that cannot be seen here.</summary>
    long LastHumanScrollAt => 0;
    /// <summary>When the keyboard, the mouse or the wheel was last used, by a person or a program, in the same time. 0 when that cannot be seen here.</summary>
    long LastInputAt => Math.Max(LastHumanInputAt, LastHumanScrollAt);
    /// <summary>The least that <see cref="ScrollSmoothAsync(int, int, int, PointD?, CancellationToken)"/> can move a page by, and what it moves in steps of.</summary>
    int SmallestScrollPixels => 1;
    bool IsCurrentlyActing { get; }
    ulong BeginAgentActing();
    void EndAgentActing(ulong token);
    void SetAgentActing(bool acting);
    /// <summary>The shortcuts that have a key.</summary>
    void UpdateHotkeys(IReadOnlyDictionary<ShortcutUse, KeyCombo> shortcuts, PushToTalkTrigger pushToTalk);
    /// <summary>The mute key is only taken from other apps while Benson is on.</summary>
    void SetMuteKeyActive(bool active) { }
    /// <summary>
    /// While the user chooses keys no shortcut does anything. Where Benson sees every key first, what is pressed comes to
    /// <paramref name="pressed"/> and to nobody else, and this is true. Otherwise the window gets it as usual. Null ends it.
    /// </summary>
    bool ChooseKeys(Action<KeyCombo>? pressed) => false;
    /// <summary>Whether the system would give Benson these keys now.</summary>
    bool IsFree(KeyCombo keys) => true;
    void StartHardwareMonitor();
    void StopHardwareMonitor();
    PointD CurrentMouseLocation();

    Task GlideMouseAsync(PointD target, CancellationToken ct = default);
    Task ClickAsync(PointD point, bool rightClick = false, bool doubleClick = false, CancellationToken ct = default);
    Task ClickPreservingCursorAsync(PointD point, bool rightClick = false, bool doubleClick = false, CancellationToken ct = default);
    Task HoverAsync(PointD point, bool preserveCursor = false, CancellationToken ct = default);
    /// <summary>The app has dealt with the last click, so the pointer can go back to where the user had it.</summary>
    /// <param name="broughtMore">The click brought up controls that may only be there while the pointer is over them.</param>
    void ScreenIsAtRest(bool broughtMore = false) { }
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

    /// <summary>All the text of the window in front in the order it is read, also what is off screen. Null when it shows none, or must not be read.</summary>
    Task<IReadOnlyList<Brain.TextPassage.Piece>?> ReadPassagesAsync(bool privacyShieldEnabled, IReadOnlyCollection<string> excludedApps, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Brain.TextPassage.Piece>?>(null);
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

    /// <summary>The screen as it is, in full size, as a PNG file for the user. Nothing in it is covered, so it never goes to a model.</summary>
    Task<byte[]?> TakePictureAsync(CancellationToken ct = default) => Task.FromResult<byte[]?>(null);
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

    /// <summary>
    /// The app that must not be in a picture, has a window open, and cannot be painted over, because nobody knows where the window
    /// is. No picture of the screen is taken then. Null when nothing speaks against one.
    /// </summary>
    string? InTheWayOfPictures(IReadOnlySet<string> excludedAppNames) => null;

    /// <summary>Why there is no picture of one window by itself here, in words for the model. Null when there is.</summary>
    string? WhyNoWindowPictures => "this system gives no picture of one window by itself";

    /// <summary>A browser stops drawing a page once other windows lie all over it, so what a picture of it shows may be old.</summary>
    bool CoveredPagesStandStill => false;

    /// <summary>What one window shows, whatever lies over it or beside it. The window is not touched for that.</summary>
    Task<WindowLook> LookAtAsync(IntPtr window, CancellationToken ct = default) => Task.FromResult(WindowLook.Hidden("there are no pictures of one window here"));

    /// <summary>The picture as it goes to the AI: small enough for it, and with <paramref name="hidesSecrets"/> without keys, card numbers and the like.</summary>
    Task<byte[]> ForAIAsync(WindowPicture picture, bool hidesSecrets, CancellationToken ct = default) => throw new NotSupportedException();

    /// <summary>A part of a JPEG picture, as one of its own. Null when it cannot be read.</summary>
    byte[]? Cut(byte[] jpeg, RectI part) => null;

    /// <summary>A JPEG picture in grey and made so small, one byte for each dot. Null when it cannot be read.</summary>
    byte[]? InGrey(byte[] jpeg, int width, int height) => null;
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

public enum AppPresence
{
    NotOpen,
    Open,
    InFront
}

public interface ISystemToolsEngine
{
    string DefaultBrowserName();
    Task<ToolExecResult> OpenAppAsync(string nameOrPath, IReadOnlySet<string>? excludedAppNames = null, CancellationToken ct = default);
    /// <summary>What the installed apps are called, as the menu of apps shows them. Kept for a while, so it is quick.</summary>
    IReadOnlyList<string> InstalledAppNames() => [];
    /// <summary>What an installed app is called that the user names like this ("vs code"). Null when <see cref="OpenAppAsync"/> would find none.</summary>
    string? InstalledApp(string name) => InstalledAppNames().FirstOrDefault(n => n.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
    /// <summary>Whether an app has a window open, by its name.</summary>
    AppPresence PresenceOf(string name) => AppPresence.NotOpen;
    /// <summary>Starts an app and leaves what is in front where it is. It takes the apps that <see cref="OpenAppAsync"/> takes, and no others.</summary>
    Task<ToolExecResult> StartInBackgroundAsync(string name, IReadOnlySet<string> excludedAppNames, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(false, "This cannot be done here"));
    Task<ToolExecResult> CloseAppAsync(string name, IReadOnlySet<string>? excludedAppNames = null, CancellationToken ct = default);
    Task<(bool Ok, string Detail, bool ReusedTab)> OpenUrlAsync(string url, bool activateBrowser = true, bool allowTabReuse = true, int? cdpPort = null, CancellationToken ct = default);
    Task<ToolExecResult> CloseBrowserTabAsync(string urlOrHost, bool allowScriptReuse = true, int? cdpPort = null, CancellationToken ct = default);
    string? GetClipboardIfSafe(bool redactSecrets = true);
    /// <summary>All the text on the clipboard as it is. Null for anything else, and for what a password manager put there.</summary>
    string? ClipboardText() => GetClipboardIfSafe(redactSecrets: false);
    /// <summary>Another one each time something is copied, also when it is the same again. Null when the system does not tell.</summary>
    string? ClipboardMark() => null;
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
    /// <summary>Opens the system's own settings on one of their pages.</summary>
    Task<ToolExecResult> OpenSettingsAsync(SettingsPage page, CancellationToken ct = default) => Task.FromResult(new ToolExecResult(false, "The settings cannot be opened here"));
    /// <summary>Shows a file or folder in the file manager, without opening it.</summary>
    Task<bool> ShowInFolderAsync(string path, CancellationToken ct = default) => Task.FromResult(false);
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
    /// <summary>The microphone that is open, which is another one when none was picked or the picked one is gone.</summary>
    string? ActiveDeviceId => SelectedDeviceId;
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

/// <summary>Tells voices apart: a list of numbers for each, alike for the same person.</summary>
public interface IVoiceModel : IDisposable
{
    bool IsReady { get; }
    /// <summary>It is on this computer, in memory or not.</summary>
    bool IsInstalled => IsReady;
    void WarmLoadIfCached();
    Task<bool> DownloadAndLoadAsync(IProgress<string>? status = null, CancellationToken ct = default);
    float[]? VoiceOf(ReadOnlySpan<short> pcm16k);
}

public interface ITtsPlayer : IDisposable
{
    bool IsSpeaking { get; }
    bool IsDarianBinaryAvailable(DarianVoiceChoice voice);
    void Speak(string text, DarianVoiceChoice voice, Action<bool>? setMicMuted = null);
    void Stop();

    /// <summary>The reply so far, while it is still being written: each sentence is said as soon as it is complete.</summary>
    void SpeakStreamingSnapshot(string snapshot, DarianVoiceChoice voice, Action<bool>? setMicMuted = null) { }

    /// <summary>The reply is final: says the rest of it, or all of it when nothing was said yet.</summary>
    void FinishStreamingReply(string finalText, DarianVoiceChoice voice, Action<bool>? setMicMuted = null) => Speak(finalText, voice, setMicMuted);

    /// <summary>The rest of the reply is only shown.</summary>
    void EndStreamingReplySilently() { }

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

    /// <summary>Says it for the voices that speak through OpenRouter. Null: the system's voice does.</summary>
    VoxtralVoice? Voxtral { get => null; set { } }

    /// <summary>A way to the speakers for the voice of a live talk. Null: there is none here.</summary>
    Live.IPiecePlayer? MakePiecePlayer(IReplyListener listener) => null;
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
    /// <param name="isAwaited">
    /// The user asked to be told later (a reminder, something to watch for) and may not be looking. It sounds with the chimes
    /// off too.
    /// </param>
    void Play(SoundCue cue, bool isAwaited = false);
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
    /// <summary>
    /// Closes Benson's own windows that have a close button, and says how many. One that the current command has closed by
    /// itself counts. The titles are of those that something in front of them keeps open.
    /// </summary>
    Task<(int Closed, IReadOnlyList<string> StillOpen)> CloseOwnWindowsAsync() => Task.FromResult<(int, IReadOnlyList<string>)>((0, []));
    void RecordCommandHistory(string command);
    Task<T> WithStatusPillDodgeAsync<T>(PointD globalPoint, Func<Task<T>> action);
    void SyncStatusPillNow();
    /// <summary>Gives the keyboard back to the app the user was in, when they were typing to Benson.</summary>
    Task LeaveTypingAsync() => Task.CompletedTask;
    void RunOnUiThread(Action action);
    void ShowSettingsWindow();
    void ToggleCommandBar();
    /// <summary>The user has the bar open to type to Benson.</summary>
    bool IsTyping => false;
    void RequestQuit();
}
