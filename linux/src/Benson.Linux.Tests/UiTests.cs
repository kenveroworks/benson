using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using Benson.Core.Brain;
using Benson.Core.MiniApps;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.Security;
using Benson.Core.State;
using Benson.Core.Updates;
using Benson.Linux.Platform.Audio;
using Benson.Linux.Platform.Security;
using Benson.Linux.Platform.Vision;
using Benson.Linux.UI;
using NUnit.Framework;

namespace Benson.Linux.Tests;

public sealed class HeadlessTestApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessTestApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Builds and drives Benson's windows on Avalonia's headless platform, so UI mistakes fail on any OS.</summary>
[TestFixture]
public sealed partial class UiTests
{
    private HeadlessUnitTestSession? _session;
    private string _dir = string.Empty;

    [OneTimeSetUp]
    public void Start()
    {
        _session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));
        _dir = Path.Combine(Path.GetTempPath(), $"benson-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    [OneTimeTearDown]
    public void Stop()
    {
        _session?.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private async Task Ui(Action action)
    {
        // When the session is cleaned up after a check that failed, that can fail too, and would hide the check.
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failed = null;
        try
        {
            await _session!.Dispatch(() =>
            {
                try { action(); }
                catch (Exception ex) { failed = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
            }, CancellationToken.None);
        }
        finally { failed?.Throw(); }
    }

    private (AppState State, GuideModeController Guide) NewState() => NewState(_dir);

    internal static (AppState State, GuideModeController Guide) NewState(string dir)
    {
        string sub = Path.Combine(dir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sub);
        var state = new AppState(new InMemorySecretStore(), false, Path.Combine(sub, "settings.json"), Path.Combine(sub, "events.log"));
        var vision = new LinuxScreenVisionEngine(new FakeFrameSource(), _ => []);
        var guide = new GuideModeController(state, vision, new LinuxSoundCuePlayer(null), new Benson.Core.Headless.HeadlessOverlayHost());
        return (state, guide);
    }

    /// <summary>Everything in a window, each once: what is on the tab in front is listed under the tab and under the page.</summary>
    private static IEnumerable<Avalonia.LogicalTree.ILogical> PartsOf(Window window) => window.GetLogicalDescendants().Distinct();

    internal static TopBarWindow NewBar(AppState state, GuideModeController guide, Func<bool>? running = null, List<string>? submitted = null, Action? stopWatching = null) =>
        new(state, guide,
            hasRunningTask: running ?? (() => false),
            onStop: () => { },
            onUndo: () => { },
            onResolveConfirmation: _ => { },
            onResume: () => { },
            onSubmit: cmd => submitted?.Add(cmd),
            onSteer: _ => { },
            onVoiceTap: () => { },
            onEndOpenSession: () => { },
            onTypingShown: () => { },
            onStopWatching: stopWatching ?? (() => { }));

    // Every window is exercised inside one dispatch. Between dispatches the headless test harness resets
    // services, which leaves Avalonia's font cache stale once a window has rendered text; the real app runs
    // one application instance with no such reset.
    [Test]
    public async Task Windows_BuildShowAndFollowTheState()
    {
        var (state, guide) = NewState();
        var (quietState, quietGuide) = NewState();
        await Ui(() =>
        {
            // Top bar: resting bar, typing, a confirmation, an error.
            int stoppedWatching = 0;
            AssistantName.Follow(state);
            var bar = NewBar(state, guide, stopWatching: () => stoppedWatching++);
            Assert.That(bar.IsVisible, Is.True, "the resting bar shows when idle");
            Assert.That(bar.Title, Is.EqualTo("Benson"));
            List<string?> Texts() => bar.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.That(Texts(), Does.Contain("Ask Benson\u2026"));
            state.WakeWord = "hey athena";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Texts(), Does.Contain("Ask Athena\u2026"), "it has the name the person chose");
            state.AlwaysShowCommandBar = false;
            state.IsMuted = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.IsVisible, Is.True, "muted, the bar stays");
            Assert.That(Texts(), Does.Contain("Muted. Click to type\u2026"));
            state.BarNote = "Off. Press F6 to turn on";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Texts(), Does.Contain("Off. Press F6 to turn on"));
            state.BarNote = null;
            state.IsMuted = false;

            // What it keeps an eye on, and the x that ends it.
            state.ActiveWatcherSummary = "Watching Files: until the copy is done";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.IsVisible, Is.True);
            Assert.That(Texts(), Does.Contain("Watching Files: until the copy is done"));
            bar.GetLogicalDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.That(stoppedWatching, Is.EqualTo(1));
            state.AlwaysShowCommandBar = true;
            state.ActiveWatcherSummary = null;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.GetLogicalDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible), Is.False);

            // Awake, the first word brings the wave. While Benson listens for a command it is there from the start.
            VoiceWave Wave() => bar.GetLogicalDescendants().OfType<VoiceWave>().Single(w => w.IsEffectivelyVisible);
            bool IsWaving() => bar.GetLogicalDescendants().OfType<VoiceWave>().Any(w => w.IsEffectivelyVisible);
            state.LiveCaption.Update("Open my calendar and", "find");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(IsWaving(), Is.False, "only its name wakes it");
            (state.IsWakeListeningEnabled, state.IsSessionAwake) = (true, true);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(IsWaving(), Is.True);
            Assert.That(Texts().Where(t => !string.IsNullOrEmpty(t)), Is.Empty, "no words, and the key makes room too");
            double Tallest() => Wave().Children.Max(b => b.Height);
            double still = Tallest();
            state.VoiceMeter.Update(0.5f);
            // The bars take a moment to rise, and without a screen nothing draws the frames of it.
            for (int i = 0; i < 100 && Tallest() <= still; i++)
            {
                System.Threading.Thread.Sleep(20);
                Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            Assert.That(Tallest(), Is.GreaterThan(still).And.LessThanOrEqualTo(VoiceWaveShape.Height), "it follows the voice");
            state.VoiceMeter.Reset();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            state.Phase = JarvisPhase.Listening;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(IsWaving(), Is.True);
            Assert.That(Texts(), Does.Not.Contain("Listening"));
            string? Read() => Avalonia.Automation.AutomationProperties.GetName(Wave());
            Assert.That(Read(), Is.EqualTo("Hearing: Open my calendar and find"));
            state.LiveCaption.Clear();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(IsWaving(), Is.True, "nothing was said yet");
            Assert.That(Texts(), Does.Not.Contain("Listening"));
            Assert.That(Read(), Is.EqualTo("Listening"), "a screen reader still says it");
            state.Phase = JarvisPhase.Thinking;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(IsWaving(), Is.False);
            Assert.That(Texts(), Does.Contain("Thinking"));
            state.Phase = JarvisPhase.Sleeping;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(IsWaving(), Is.False, "the open bar says its own line until somebody speaks");
            state.IsSessionAwake = false;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            bar.EnterTypingMode();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.IsTypingMode, Is.True);
            var typed = bar.GetLogicalDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible);
            Assert.That(Avalonia.Automation.AutomationProperties.GetName(typed), Is.EqualTo("Command for Athena"));
            state.WakeWord = "benson";
            bar.ExitTypingMode(restoreFocus: false);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.IsTypingMode, Is.False);

            // Muted, the mascot sleeps. Without it the crossed-out microphone says it.
            var mark = bar.GetLogicalDescendants().OfType<BensonMarkView>().First(m => m.IsEffectivelyVisible);
            state.IsMuted = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That((mark.Figure, mark.Opacity), Is.EqualTo((BensonMark.Figure.Mascot, 1.0)));
            state.ShowsMascot = false;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That((mark.Figure, mark.Opacity), Is.EqualTo((BensonMark.Figure.Pointer, 0.0)));
            state.IsMuted = false;
            state.ShowsMascot = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That((mark.Figure, mark.Opacity), Is.EqualTo((BensonMark.Figure.Mascot, 1.0)));
            state.Phase = JarvisPhase.Acting;
            state.LiveStatusText = "Typing";
            bool ShowsMuted() => bar.GetLogicalDescendants().OfType<Border>().Any(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == "Microphone muted");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(ShowsMuted(), Is.False);
            state.IsMuted = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(ShowsMuted(), Is.True, "it works on, and shows that it hears nothing");
            Assert.That(Texts(), Does.Contain("Typing"));
            // Black at work, red when something went wrong, amber while it waits for an answer.
            var workingBar = bar.GetLogicalDescendants().OfType<Border>().Single(b => b.Name == "WorkingBar");
            Assert.That(workingBar.Background, Is.SameAs(UiKit.Black));
            var phaseBefore = state.Phase;
            state.Phase = JarvisPhase.Error;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(workingBar.Background, Is.SameAs(UiKit.ErrorFill));
            state.Phase = phaseBefore;
            state.IsMuted = false;
            state.PendingConfirmation = new PendingConfirmation("Run shell: rm a b c", "Potentially destructive, privileged, or data-exfiltrating shell", "rm a b c");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var shown = Texts();
            Assert.That(shown, Does.Contain("Waiting for you"));
            Assert.That(workingBar.Background, Is.SameAs(UiKit.AskingFill));
            Assert.That(shown, Does.Contain("Run this command?"));
            Assert.That(shown.Any(t => t?.Contains("rm a b c") == true), Is.False, "nobody should have to read a command");
            Assert.That(shown.Any(t => t?.EndsWith("Benson can\u2019t tell everything this does.") == true), Is.True);
            Assert.That(shown, Does.Contain("Say \u201Callow\u201D or \u201Cgo ahead\u201D, or ask me about it."));
            Assert.That(bar.GetLogicalDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content),
                Is.EquivalentTo(new[] { "Stop", "Deny", "Allow" }));
            bar.EnterTypingMode();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.IsTypingMode, Is.False, "a command is not answered by typing");

            // What is said shows on the card, which does not move under it. Muted, it does not say that it listens.
            double height = bar.Bounds.Height;
            state.LiveCaption.Update("show me what is in it before you do", "anything with it please");
            state.VoiceMeter.Update(0.8f);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Texts().Any(t => t?.EndsWith("anything with it please") == true), Is.True, "the newest words show");
            Assert.That(bar.Bounds.Height, Is.EqualTo(height));
            state.LiveCaption.Clear();
            state.VoiceMeter.Reset();
            state.IsMuted = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.GetLogicalDescendants().OfType<ListeningLine>().Any(l => l.IsEffectivelyVisible), Is.False);
            state.IsMuted = false;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.GetLogicalDescendants().OfType<ListeningLine>().Any(l => l.IsEffectivelyVisible), Is.True);

            // A question about the card is answered below it, and the next card starts without that.
            state.CardTalk = state.CardTalk with { IsThinking = true };
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Texts(), Is.SupersetOf(new[] { "Run this command?", "Thinking\u2026" }));
            state.CardTalk = state.CardTalk.With("what is in them?", "Three lists of names.");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Texts(), Is.SupersetOf(new[] { "Run this command?", "Three lists of names." }).And.Not.Contain("Thinking\u2026"));

            // With words for what it does, those are the question.
            state.PendingConfirmation = new PendingConfirmation("Run shell: rm a b c", "Potentially destructive, privileged, or data-exfiltrating shell", "rm a b c", Purpose: "Delete three old files");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Texts(), Does.Contain("Delete three old files?"));
            Assert.That(Texts(), Does.Not.Contain("Three lists of names."));
            Assert.That(Texts().Any(t => t?.Contains("rm a b c") == true), Is.False);
            Assert.That(bar.GetLogicalDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content),
                Is.EquivalentTo(new[] { "Stop", "Deny", "Allow" }), "nothing offers to show the command");

            // After reading a page the model's words are only quoted, and the command is there to see.
            state.PendingConfirmation = new PendingConfirmation("Run shell: rm a b c", "Command requested in web-tainted session (prompt-injection guard)", "rm a b c", Purpose: "Delete three old files");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Texts(), Is.SupersetOf(new[] { "Run this command?", "rm a b c" }));

            // A message has its own buttons, and what to change can be typed while it stays in view.
            state.PendingConfirmation = new PendingConfirmation("Send in Slack: Anna", "Sends this message. Confirm before sending.", "Lunch on Friday?", IsMessage: true);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Texts(), Is.SupersetOf(new[]
            {
                "How does that look?", "Slack: Anna", "Lunch on Friday?", "Say \u201CBenson, yes\u201D, or tell me what to change."
            }));
            Assert.That(bar.GetLogicalDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content),
                Is.EquivalentTo(new[] { "Stop", "Not now", "Send" }));
            bar.EnterTypingMode();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.IsTypingMode, Is.True);
            Assert.That(Texts(), Does.Contain("Lunch on Friday?"));
            // A sensitive one gets the full card, and says why.
            state.PendingConfirmation = new PendingConfirmation("Post in Firefox: Home", "Everyone can read it once it is posted.", "Hello all", IsMessage: true, IsSensitive: true);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Texts(), Is.SupersetOf(new[] { "Post this?", "Firefox: Home\nEveryone can read it once it is posted.", "Hello all" }));
            Assert.That(bar.GetLogicalDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content), Is.SupersetOf(new[] { "Deny", "Allow" }));
            state.PendingConfirmation = new PendingConfirmation("Run shell: rm a", "Potentially destructive, privileged, or data-exfiltrating shell", "rm a");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.IsTypingMode, Is.False, "another question closes the text bar");

            // After an answer its card stays for the tick or the cross. No click counts any more.
            TickView? Tick() => bar.GetLogicalDescendants().OfType<TickView>().SingleOrDefault(t => t.IsEffectivelyVisible);
            Assert.That(Tick(), Is.Null);
            state.ShowNo();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Tick()?.IsCross, Is.True);
            state.ShowYes();
            state.PendingConfirmation = null;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Tick()?.IsCross, Is.False);
            Assert.That(Texts(), Does.Contain("Run this command?").And.Not.Contain("rm a"));
            state.PendingConfirmation = null;
            state.Phase = JarvisPhase.Error;
            state.ErrorPillLabel = "Key rejected";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.IsVisible, Is.True);

            // With the idle bar turned off, nothing shows until there is something to show.
            quietState.AlwaysShowCommandBar = false;
            var quiet = NewBar(quietState, quietGuide);
            Assert.That(quiet.IsVisible, Is.False);

            // Off is off: the idle bar goes too.
            var (offState, offGuide) = NewState();
            offState.IsWakeListeningEnabled = false;
            Assert.That(NewBar(offState, offGuide).IsVisible, Is.False);

            // A reply waits until the card with the tick is gone. Then its own card follows it.
            Assert.That(SpinWait.SpinUntil(() => state.QuestionOnScreen is null, 5000), Is.True);
            var card = new ReplyCardWindow(state, () => new RectD(500, 0, 300, 44), _ => { });
            state.ShowReply("The build finished with 2 warnings.", autoHideAfter: 30, speak: false);
            card.Sync();
            Assert.That(card.IsVisible, Is.True);
            TheReplyCardCanBeReadOnBothSurfaces(state, card);
            state.HideReply();
            card.Sync();
            Assert.That(card.IsVisible, Is.False);

            // Overlay draws every kind of drawing, a guide step, a confirmation spotlight and the cursor.
            var screen = bar.Screens.Primary ?? bar.Screens.All.First();
            var overlay = new OverlayWindow(screen, state);
            var drawings = Enum.GetValues<HUDDrawingKind>()
                .Select((k, i) => new HUDDrawing(Guid.NewGuid(), k, 100 + i * 40, 100, 300, 200, 60, 40, "label", "blue"))
                .ToList();
            Assert.That(overlay.Render(drawings, new PointD(50, 50), new GuideStepItem(Guid.NewGuid(), new RectD(10, 10, 80, 30), "Click here"), "1/3",
                new PendingConfirmation("Send", "Sends an email", "", new RectD(200, 200, 90, 30))), Is.True);
            Assert.That(overlay.Render([], null, null, string.Empty, null), Is.False);
            overlay.Show();

            TimedCommandsCanBeMadeAndChanged();
            TheCardAboutAnUpdateIsUnderTheBar();
            TheSkillsPageMakesShowsAndDeletesASkill();
            OpenAIRunsOnAKeyOrAPlan();

            // Settings opens, rebuilds and switches tabs repeatedly; windows created afterwards still work.
            bool startsWithDesktop = false;
            int restarts = 0;
            string? maskingWarning = PrivacyMaskingStatus.Describe(true, tesseractInstalled: false, isWayland: false, "sudo apt install tesseract-ocr");
            var shortcuts = new VoiceShortcutStore(Path.Combine(_dir, "shortcuts.md"));
            var opened = new List<AboutBenson.Link>();
            int updates = 0;
            var news = new UpdateNews(NewsMeans(state, onUpdate: () => updates++));
            var host = new SettingsHost(
                State: state,
                Secrets: new InMemorySecretStore(),
                Memory: new JarvisMemoryStore(Path.Combine(_dir, "memory.md")),
                Devices: new PulseAudioDevices(),
                PlatformSummary: () => "Session: test",
                Capabilities: () => [("Clicking and typing", "test")],
                DiagnosticsText: () => "diag",
                CopyToClipboard: _ => { },
                OpenCommandBar: () => { },
                SetListening: _ => { },
                NewSession: () => { },
                DownloadParakeet: () => { },
                RemoveParakeet: () => { },
                RetryMicrophone: () => { },
                MicFailure: () => null,
                LaunchAtLogin: () => startsWithDesktop,
                SetLaunchAtLogin: on => { startsWithDesktop = on; return true; },
                UpdatesInstallWhenIdle: true,
                RestartToUpdate: () => restarts++,
                InstallGnomeShortcuts: () => Task.FromResult("ok"),
                RefusedShortcuts: () => string.Empty,
                DesktopHoldsShortcuts: true,
                PreviewVoice: () => { },
                Quit: () => { },
                PrivacyMaskingWarning: () => maskingWarning,
                VoiceShortcuts: shortcuts,
                OpenLink: opened.Add,
                NoOwnBrowser: () => OwnBrowserText.Missing(OwnBrowserText.WebKitGtk),
                News: news);
            var settings = new SettingsWindow(host);
            settings.Show();
            settings.Rebuild();
            settings.Rebuild();
            for (int tab = 0; tab < 6; tab++) settings.ShowTab(tab);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            state.ProviderChoice = LLMProviderChoice.Custom;
            settings.Rebuild();
            settings.RefreshMicStatus();
            settings.RefreshVoicePack();
            settings.RefreshShortcutStatus();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(settings.IsVisible, Is.True);

            // The masking line shows in Setup and Privacy while it applies, and hides when it no longer does.
            settings.Rebuild();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var maskingLines = PartsOf(settings).OfType<TextBlock>().Where(t => t.Text == maskingWarning).ToList();
            Assert.That(maskingLines, Has.Count.EqualTo(2), "one line in Setup and one in Privacy");
            Assert.That(PartsOf(settings).OfType<TextBlock>().Count(static t => t.Text == OwnBrowserText.Missing(OwnBrowserText.WebKitGtk)), Is.EqualTo(1), "Privacy says why there are no background tasks");
            maskingWarning = null;
            settings.RefreshPrivacyMasking();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(maskingLines.All(t => !t.IsEffectivelyVisible || string.IsNullOrEmpty(t.Text)), Is.True);

            // An update says that it is downloading, then offers the restart, then says that it restarts.
            var restart = PartsOf(settings).OfType<Button>().Distinct().Single(b => b.Content as string == UpdateText.Restart);
            var progress = restart.GetLogicalParent()!.GetLogicalChildren().OfType<ProgressBar>().Single();
            state.UpdatesAutomatically = true;
            foreach (var (update, downloading, ready) in new[]
                     {
                         (UpdateState.Idle, false, false), (UpdateState.Downloading, true, false), (UpdateState.Ready, false, true),
                         (UpdateState.Installing, true, false)
                     })
            {
                state.UpdateStatus = new UpdateStatus(update, "9.9.9");
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.That((progress.IsVisible, restart.IsVisible), Is.EqualTo((downloading, ready)), update.ToString());
            }
            restart.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.That(restarts, Is.EqualTo(1));
            state.UpdateStatus = new UpdateStatus(UpdateState.Idle);

            // A newer version that does not come by itself has a button of its own.
            void Press(string label) => PartsOf(settings).OfType<Button>().Single(b => b.Content as string == label)
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.That(PartsOf(settings).OfType<Button>().Any(b => b.Content as string == UpdateText.UpdateNow), Is.False);
            state.CanUpdateItself = true;
            state.AvailableUpdateTag = "v9.9.9";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(PartsOf(settings).OfType<TextBlock>().Any(t => t.Text == UpdateText.Available("v9.9.9")), Is.True);
            Press(UpdateText.UpdateNow);
            Assert.That((updates, state.UpdateCard?.Kind), Is.EqualTo((1, UpdateCardKind.Updating)));
            state.CanUpdateItself = false;
            state.AvailableUpdateTag = null;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(PartsOf(settings).OfType<Button>().Any(b => b.Content as string == UpdateText.UpdateNow), Is.False);

            // A first setup shows "Launch at login" on, registers nothing by itself, and keeps a no when the page is rebuilt.
            ToggleSwitch LaunchSwitch() => PartsOf(settings).OfType<ToggleSwitch>().Single(t => t.Name == "LaunchAtLogin");
            void PressFinishSetup() => PartsOf(settings).OfType<Button>().Single(b => b.Content as string == "Finish setup")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            bool setupWasDone = state.HasCompletedOnboarding;
            state.HasCompletedOnboarding = false;
            settings.Rebuild();
            Assert.That(LaunchSwitch().IsChecked, Is.True);
            Assert.That(startsWithDesktop, Is.False, "nothing is registered before Finish setup");
            LaunchSwitch().IsChecked = false;
            settings.Rebuild();
            Assert.That(LaunchSwitch().IsChecked, Is.False, "a rebuilt page keeps the choice");
            PressFinishSetup();
            Assert.That(startsWithDesktop, Is.False);
            state.HasCompletedOnboarding = false;
            settings.Rebuild();
            LaunchSwitch().IsChecked = true;
            startsWithDesktop = false;
            PressFinishSetup();
            Assert.That(startsWithDesktop, Is.True, "Finish setup applies the switch");

            // So does the switch for updates: on from the start, and nothing counts before Finish setup.
            ToggleSwitch? UpdatesSwitch() => PartsOf(settings).OfType<ToggleSwitch>().SingleOrDefault(t => t.Name == "UpdatesSwitch");
            state.CanUpdateItself = true;
            foreach (bool wanted in new[] { false, true })
            {
                (state.UpdateQuestionAsked, state.UpdatesAutomatically, state.HasCompletedOnboarding) = (false, false, false);
                settings.Rebuild();
                if (!wanted)
                {
                    Assert.That(UpdatesSwitch()?.IsChecked, Is.True);
                    UpdatesSwitch()!.IsChecked = false;
                    settings.Rebuild();
                }
                Assert.That(UpdatesSwitch()?.IsChecked, Is.False, "a rebuilt page keeps the choice");
                UpdatesSwitch()!.IsChecked = wanted;
                Assert.That((state.UpdatesAutomatically, state.UpdateQuestionAsked), Is.EqualTo((false, false)), "not before Finish setup");
                PressFinishSetup();
                Assert.That((state.UpdatesAutomatically, state.UpdateQuestionAsked), Is.EqualTo((wanted, true)));
            }
            // People who already did setup get the same switch in a window, and closing it is a no.
            foreach (bool presses in new[] { false, true })
            {
                state.UpdatesAutomatically = false;
                var question = new UpdateQuestionWindow(state, installsWhenIdle: presses);
                Assert.That(question.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text), Does.Contain(UpdateText.QuestionDetail(presses)));
                question.Show();
                Assert.That(question.GetLogicalDescendants().OfType<ToggleSwitch>().Single().IsChecked, Is.True);
                if (presses)
                    question.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "UpdatesContinue")
                        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                else
                    question.Close();
                Assert.That(state.UpdatesAutomatically, Is.EqualTo(presses));
            }
            (state.CanUpdateItself, state.UpdatesAutomatically) = (false, false);
            state.HasCompletedOnboarding = setupWasDone;
            settings.Show();

            // On Wayland a window comes before the desktop's own question, and closing it is a no.
            foreach (bool presses in new[] { false, true })
            {
                bool? answer = null;
                var before = new DesktopQuestionWindow(goesOn => answer = goesOn);
                before.Show();
                if (presses)
                    before.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "DesktopQuestionContinue")
                        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                else
                    before.Close();
                Assert.That(answer, Is.EqualTo(presses));
            }

            // A first setup has what talking needs on its page: the wake phrase, the microphone and the voice pack.
            Border? VoiceSetup() => PartsOf(settings).OfType<Border>().SingleOrDefault(b => b.Name == "VoiceSetup");
            state.HasCompletedOnboarding = false;
            settings.Rebuild();
            var voiceTexts = VoiceSetup()!.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.That(voiceTexts, Does.Contain("Wake phrase").And.Contain("Microphone ready."));
            VoiceSetup()!.GetLogicalDescendants().OfType<ComboBox>().Single().SelectedIndex = 1;
            Assert.That(state.WakeWord, Is.EqualTo("hey benson"));
            state.WakeWord = "benson";
            state.HasCompletedOnboarding = true;
            settings.Rebuild();
            Assert.That(VoiceSetup(), Is.Null);

            // A name of one's own: the phrase stays until one is typed.
            ComboBox Phrases() => PartsOf(settings).OfType<ComboBox>().Single(c => c.Name == "WakePhrase");
            var ownName = PartsOf(settings).OfType<TextBox>().Single(b => b.Name == "OwnWakePhrase");
            var ownRow = (Control)ownName.GetLogicalParent()!;
            Assert.That(Phrases().Items.OfType<ComboBoxItem>().Select(i => i.Content), Is.EqualTo(new[] { "Benson", "Hey Benson", "Custom\u2026" }));
            Assert.That(ownRow.IsVisible, Is.False);
            Phrases().SelectedIndex = 2;
            Assert.That(ownRow.IsVisible, Is.True);
            Assert.That(state.WakeWord, Is.EqualTo("benson"));
            ownName.Text = " Athena ";
            ownName.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
            Assert.That(state.WakeWord, Is.EqualTo("Athena"));
            settings.Rebuild();
            Assert.That(Phrases().SelectedIndex, Is.EqualTo(2));
            Phrases().SelectedIndex = 0;
            Assert.That(state.WakeWord, Is.EqualTo("benson"));

            // Without a key a first setup starts on OpenRouter, where signing in takes one approval in the browser.
            StackPanel? SignIn() => PartsOf(settings).OfType<StackPanel>().SingleOrDefault(p => p.Name == "OpenRouterSignIn");
            ComboBox Provider() => PartsOf(settings).OfType<ComboBox>().Single(c => c.Name == "ProviderCombo");
            var providerBefore = state.ProviderChoice;
            state.ProviderChoice = LLMProviderChoice.Anthropic;
            settings.Rebuild();
            Assert.That(SignIn(), Is.Null, "after setup the page shows the provider in use");
            state.HasCompletedOnboarding = false;
            settings.Rebuild();
            Assert.That(((ComboBoxItem)Provider().SelectedItem!).Content, Is.EqualTo("OpenRouter (recommended)"));
            var signInButtons = SignIn()!.GetLogicalDescendants().OfType<Button>().ToList();
            Assert.That(signInButtons.Where(b => b.IsVisible).Select(b => b.Content), Is.EqualTo(new[] { "Sign in with OpenRouter" }));
            signInButtons[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(SignIn()!.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text), Does.Contain("Benson could not open your browser. Paste a key instead."));
            Provider().SelectedIndex = 1;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(SignIn(), Is.Null);
            Assert.That(((ComboBoxItem)Provider().SelectedItem!).Content, Is.EqualTo("Anthropic"));
            // What does best stands above the choice, whatever is chosen.
            Assert.That(PartsOf(settings).OfType<TextBlock>().Select(t => t.Text), Does.Contain(OpenRouterCatalog.BestInOurTests));
            state.ProviderChoice = providerBefore;
            state.HasCompletedOnboarding = setupWasDone;

            // The helper model sits under the provider once setup is done, with the words and the key of the one picked.
            List<string> HelperTexts() => PartsOf(settings).OfType<Border>().Where(b => b.Name == "HelperModelSection")
                .SelectMany(b => b.GetLogicalDescendants().OfType<TextBlock>()).Select(t => t.Text ?? string.Empty).ToList();
            state.HasCompletedOnboarding = false;
            settings.Rebuild();
            Assert.That(HelperTexts(), Is.Empty);
            state.HasCompletedOnboarding = true;
            foreach (var (provider, start) in new[] { (LLMProviderChoice.OpenRouter, "Optional."), (LLMProviderChoice.OpenAI, "Recommended.") })
            {
                state.ProviderChoice = provider;
                settings.Rebuild();
                Assert.That(HelperTexts(), Has.Some.StartsWith(start));
                Assert.That(HelperTexts(), Does.Contain((provider == LLMProviderChoice.OpenAI ? HelperModelChoice.Jev : HelperModelChoice.Google).Note()));
            }
            // With OpenAI and Claude the field for the Jev key is there at once.
            Assert.That(PartsOf(settings).OfType<TextBox>().Select(t => t.Watermark), Does.Contain($"Paste your {HelperModelChoice.Jev.KeyName()}"));
            foreach (var picked in new[] { HelperModelChoice.Google, HelperModelChoice.Jev })
            {
                PartsOf(settings).OfType<ComboBox>().Single(c => c.Name == "HelperModelCombo").SelectedIndex = Array.IndexOf(HelperModels.All, picked);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.That(state.HelperModel, Is.EqualTo(picked));
                Assert.That(HelperTexts(), Does.Contain(picked.Note()));
            }
            state.HasCompletedOnboarding = setupWasDone;

            // Removed and automatic settings have no control; the one collapsed Advanced section holds the rest.
            state.ProviderChoice = LLMProviderChoice.Anthropic;
            settings.Rebuild();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var labels = PartsOf(settings).OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList();
            foreach (var gone in new[]
                     {
                         "Reasoning effort", "Check the screen after each task", "Pause while locked or asleep", "Engine", "Voice pack",
                         "Silero speech detection", "Prefer the built-in mic over Bluetooth", "Confirm before sending",
                         "Guard unrequested links", "Allow shell commands", "Port", "Stop", "Hidden apps (comma separated)"
                     })
            {
                Assert.That(labels, Does.Not.Contain(gone), $"\"{gone}\" must be gone");
            }
            Assert.That(labels, Does.Contain("Hidden apps and sites (comma separated)"));
            Assert.That(labels, Does.Contain("Claude Haiku 5.5"), "Anthropic uses the tuned model, not a free-text field");
            Assert.That(PartsOf(settings).OfType<TabItem>().Select(t => (t.Header as TextBlock)?.Text),
                Is.EqualTo(new[] { "Setup", "Voice", "Shortcuts", "Schedule", "Privacy & Safety", "About" }));

            var effortCombo = PartsOf(settings).OfType<ComboBox>().Single(c => c.Name == "EffortCombo");
            Assert.That(effortCombo.Items.OfType<ComboBoxItem>().Select(i => i.Content as string), Is.EqualTo(new[] { "Fast", "Balanced", "Thorough" }));

            var advanced = PartsOf(settings).OfType<Expander>().Single(x => x.Name == "AdvancedSection");
            Assert.That(advanced.IsExpanded, Is.False, "Advanced starts collapsed");
            var advancedLabels = advanced.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList();
            Assert.That(advancedLabels, Does.Contain("Stop shortcut"));
            Assert.That(advancedLabels, Does.Contain("Terminal and script commands"));
            Assert.That(advancedLabels, Does.Contain("Use the browser's debugging port"));
            Assert.That(advancedLabels, Does.Contain("Background mode"));
            Assert.That(advanced.GetLogicalDescendants().OfType<ToggleSwitch>().Count(), Is.EqualTo(3));

            // The one option that only matters for the provider in use is shown only for it, and never in a first setup.
            List<string> Labels() => PartsOf(settings).OfType<TextBlock>().Select(t => t.Text ?? string.Empty).ToList();
            foreach (var (provider, option) in new[] { (LLMProviderChoice.Anthropic, "Server-side web search"), (LLMProviderChoice.OpenAI, "GPT-6.1 Terra for screenshots") })
            {
                state.ProviderChoice = provider;
                state.HasCompletedOnboarding = true;
                settings.Rebuild();
                Assert.That(Labels().Where(l => l is "Server-side web search" or "GPT-6.1 Terra for screenshots"), Is.EqualTo(new[] { option }));
                state.HasCompletedOnboarding = false;
                settings.Rebuild();
                Assert.That(Labels(), Does.Not.Contain(option));
            }
            state.ProviderChoice = LLMProviderChoice.Anthropic;

            // "Run setup again" shows what a first setup shows, until the window is closed.
            state.HasCompletedOnboarding = true;
            settings.Rebuild();
            PartsOf(settings).OfType<Button>().Single(b => b.Content as string == "Open setup\u2026")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(VoiceSetup(), Is.Not.Null);
            Assert.That(state.HasCompletedOnboarding, Is.True);
            settings.Hide();
            settings.Show();
            settings.Rebuild();
            Assert.That(VoiceSetup(), Is.Null);
            Assert.That(Labels(), Does.Contain("Personal memory").And.Contain("Avalonia").And.Contain(ThingsToTry.HowToStop(seesInput: true)));
            foreach (var link in AboutBenson.Links)
                PartsOf(settings).OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == $"{link.Title}: open")
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.That(opened, Is.EqualTo(AboutBenson.Links).And.Contains(AboutBenson.Bug).And.Contains(AboutBenson.Feedback));

            // What this version brought can be read again.
            PartsOf(settings).OfType<TextBlock>().Single(t => t.Text == AboutBenson.WhatIsNew(SettingsWindow.Version)).GetLogicalParent()!.GetLogicalParent()!
                .GetLogicalChildren().OfType<Button>().Single().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.That((state.UpdateCard?.Kind, state.UpdateCard?.Notes.Version), Is.EqualTo((UpdateCardKind.IsHere, SettingsWindow.Version)));
            news.Answer(yes: true);
            Assert.That(state.UpdateCard, Is.Null);
            shortcuts.Save("good morning", "open Mail");
            Assert.That(Labels(), Does.Contain(VoiceShortcutStore.Title).And.Contain(VoiceShortcutStore.Detail));
            PartsOf(settings).OfType<Button>().Single(b => b.Name == "ClearVoiceShortcuts")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.That(shortcuts.All(), Is.Empty);
            Assert.That(Labels(), Does.Contain(VoiceShortcutStore.Cleared));
            state.HasCompletedOnboarding = setupWasDone;
            settings.Rebuild();

            // The activity log fills while the window is open.
            state.AppendLog("The kettle is on");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Labels(), Has.Some.Contains("The kettle is on"));

            // What Benson has cost is kept up to date while the window is open.
            state.HasCompletedOnboarding = true;
            settings.Rebuild();
            Assert.That(PartsOf(settings).OfType<TextBlock>().Single(t => t.Text == "By provider").IsEffectivelyVisible, Is.False, "nobody was paid yet");
            state.RecordUsage(1_000, 0, 100, 1.234, "OpenRouter");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Labels(), Does.Contain("This session").And.Contain("Last 30 days").And.Contain(state.MonthlyUsageStats.FormattedCost));
            Assert.That(state.MonthlyUsageStats.FormattedCost, Does.StartWith("$1.2"));
            Assert.That(Labels(), Does.Contain("Last 90 days").And.Contain("By provider").And.Contain("OpenRouter $1.234"));
            state.HasCompletedOnboarding = setupWasDone;
            settings.Rebuild();

            var privacyTab = PartsOf(settings).OfType<TabItem>().Single(t => (t.Header as TextBlock)?.Text == "Privacy & Safety");
            Assert.That(privacyTab.GetLogicalDescendants().OfType<ToggleSwitch>().Count(), Is.EqualTo(2), "Remember conversations and Confirm risky actions: Privacy Shield is always on");
            Assert.That(privacyTab.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text), Does.Contain(ConversationMemory.Title));
            var voiceTab = PartsOf(settings).OfType<TabItem>().Single(t => (t.Header as TextBlock)?.Text == "Voice");
            Assert.That(voiceTab.GetLogicalDescendants().OfType<ToggleSwitch>().Count(), Is.EqualTo(2), "Listen for the wake word and Chimes");

            // OpenRouter and Custom keep a free-text model field.
            state.ProviderChoice = LLMProviderChoice.OpenRouter;
            settings.Rebuild();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(PartsOf(settings).OfType<TextBox>().Any(b => b.Text == state.OpenRouterModelId), Is.True);
            foreach (var pick in OpenRouterCatalog.QuickPicks.Reverse())
            {
                PartsOf(settings).OfType<Button>().Single(b => b.Content as string == pick.Title)
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.That(state.OpenRouterModelId, Is.EqualTo(pick.Id));
                Assert.That(PartsOf(settings).OfType<TextBox>().Any(b => b.Text == pick.Id), Is.True);
            }
            state.ProviderChoice = LLMProviderChoice.Custom;
            settings.Rebuild();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(PartsOf(settings).OfType<TextBox>().Any(b => b.Text == state.CustomModelId), Is.True);
            Assert.That(PartsOf(settings).OfType<TextBox>().Any(b => b.Text == state.CustomBaseUrl), Is.True);

            // The hidden list shows sites too, stored as hosts.
            state.ExcludedPrivacyApps = "1Password, online.mybank.com";
            settings.Rebuild();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var hiddenBox = PartsOf(settings).OfType<TextBox>().Single(b => b.Name == "HiddenAppsAndSites");
            Assert.That(hiddenBox.Text, Is.EqualTo("1Password, online.mybank.com"));

            var lateOverlay = new OverlayWindow(screen, state);
            lateOverlay.Show();
            var lateCard = new ReplyCardWindow(state, () => null, _ => { });
            lateCard.Show();
        });
    }

    private static UpdateNews.Means NewsMeans(AppState state, Action? onUpdate = null, Action? onPage = null) => new()
    {
        IsRightMoment = () => true,
        IsPointerOnCard = () => false,
        Show = card => state.UpdateCard = card,
        Notes = () => Task.FromResult<UpdateNotes?>(new UpdateNotes("9.9.9", lines: ["It watches a window", "It is quicker"])),
        CanUpdate = () => state.CanUpdateNow,
        Update = () => { onUpdate?.Invoke(); return true; },
        OpenPage = onPage ?? (() => { }),
        OtherModel = () => null,
        UseOtherModel = () => { },
        OpenEmailList = () => { },
        Log = _ => { },
        Recall = () => state.UpdateCards,
        Remember = kept => state.UpdateCards = kept
    };

    /// <summary>The card is light over a dark desktop and dark over a light one. Its words and buttons stand out on both.</summary>
    private static void TheReplyCardCanBeReadOnBothSurfaces(AppState state, ReplyCardWindow card)
    {
        static double Light(Color c)
        {
            static double Part(byte v) => v / 255.0 <= 0.04045 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
            return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        }
        static Color Of(IBrush? brush) => ((ISolidColorBrush)brush!).Color;
        static double Contrast(Color a, Color b) => (Math.Max(Light(a), Light(b)) + 0.05) / (Math.Min(Light(a), Light(b)) + 0.05);

        foreach (bool light in new[] { true, false })
        {
            state.ReplyUseLightSurface = light;
            card.Sync();
            var surface = Of(((Border)card.Content!).Background);
            Assert.That(Light(surface) > 0.5, Is.EqualTo(light));
            Assert.That(Contrast(Of(card.GetLogicalDescendants().OfType<TextBlock>().First().Foreground), surface), Is.GreaterThan(4.5));
            foreach (string label in new[] { "Copy", "Close" })
                Assert.That(Contrast(Of(card.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == label).Foreground), surface), Is.GreaterThan(4.5), $"{label}, light: {light}");
            Assert.That(card.ActualThemeVariant, Is.EqualTo(light ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark), "for the button under the pointer");
        }
    }

    /// <summary>The card about an update: what is new, its buttons, and it makes room for typing and for a question.</summary>
    private void TheCardAboutAnUpdateIsUnderTheBar()
    {
        var (state, guide) = NewState();
        int updates = 0, pages = 0;
        var bar = NewBar(state, guide);
        var news = bar.News = new UpdateNews(NewsMeans(state, () => updates++, () => pages++));
        void Settle() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        List<string?> Texts() => PartsOf(bar).OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        List<Button> Buttons() => PartsOf(bar).OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Content is string).ToList();
        void Press(string label) => Buttons().Single(b => b.Content as string == label).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        state.CanUpdateItself = true;
        news.ShowWhatIsOutAsync("v9.9.9").GetAwaiter().GetResult();
        Settle();
        Assert.That(Texts(), Is.SupersetOf(new[] { "Benson 9.9.9 is out", "It watches a window", "It is quicker" }));
        Assert.That(Buttons().Select(b => b.Content), Is.EqualTo(new[] { "Later", "Update now", "Everything new in 9.9.9" }));

        bar.EnterTypingMode();
        Settle();
        Assert.That(Texts(), Does.Not.Contain("Benson 9.9.9 is out"), "typing needs the room");
        bar.ExitTypingMode(restoreFocus: false);
        state.PendingConfirmation = new PendingConfirmation("Delete the file", "It goes for good", string.Empty);
        Settle();
        Assert.That(Texts(), Does.Not.Contain("Benson 9.9.9 is out"), "one question at a time");
        state.PendingConfirmation = null;
        Settle();
        Assert.That(Texts(), Does.Contain("Benson 9.9.9 is out"));

        Press("Everything new in 9.9.9");
        Assert.That((pages, state.UpdateCard is not null), Is.EqualTo((1, true)), "reading more is not an answer");
        Press("Update now");
        Settle();
        Assert.That(updates, Is.EqualTo(1));
        Assert.That((Texts().Contains("Getting Benson 9.9.9\u2026"), Buttons().Count), Is.EqualTo((true, 0)));
        news.UpdateFailed(wasRefused: true);
        Settle();
        Assert.That(Texts(), Does.Contain("Update refused"));
        Assert.That(Buttons().Select(b => b.Content), Is.EqualTo(new[] { "OK" }), "nothing may point to it then");
        Press("OK");
        Settle();
        Assert.That(state.UpdateCard, Is.Null);
        Assert.That(Texts(), Does.Not.Contain("Update refused"));
        bar.Close();
    }

    /// <summary>The Schedule page: make one, see what is missing, change it, pause it, run it now and delete it.</summary>
    private static void TimedCommandsCanBeMadeAndChanged()
    {
        using var scheduler = new LocalScheduler();
        var ran = new List<string>();
        var window = new Window { Width = 600, Height = 700, Content = new SchedulePage(scheduler, item => ran.Add(item.Label)) };
        window.Show();
        void Settle() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        List<string?> Texts() => PartsOf(window).OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        TextBox Field(string name) => PartsOf(window).OfType<TextBox>().Single(t => Avalonia.Automation.AutomationProperties.GetName(t) == name);
        void Press(string label)
        {
            PartsOf(window).OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Content as string == label).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Settle();
        }
        void Choose(string label)
        {
            var more = PartsOf(window).OfType<Button>().Single(b => b.Flyout is MenuFlyout);
            ((MenuFlyout)more.Flyout!).Items.OfType<MenuItem>().Single(i => i.Header as string == label).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Settle();
        }
        Settle();
        Assert.That(Texts(), Is.SupersetOf(new[] { ScheduleText.Title, ScheduleText.EmptyTitle, ScheduleText.Footer }));

        Press("New\u2026");
        Press("Save");
        Assert.That(Texts(), Does.Contain(ScheduleText.Of(ScheduleProblem.NothingToDo)));
        Field("What Benson does or reminds you of").Text = "open my calendar";
        PartsOf(window).OfType<ComboBox>().Single(c => c.Items.OfType<ComboBoxItem>().Any(i => i.Content as string == "Weekdays")).SelectedIndex = 2;
        Settle();
        Assert.That(Field("What Benson does or reminds you of").Text, Is.EqualTo("open my calendar"), "what was written stays");
        Field("Time").Text = "9:15";
        Press("Save");
        var made = scheduler.Items.Single();
        Assert.That((made.Command, made.Repeats), Is.EqualTo(("open my calendar", new ScheduleRepeat(ScheduleRepeat.Weekdays, 9, 15))));
        Assert.That(Texts(), Does.Contain("open my calendar").And.Contain(ScheduleText.Detail(made)).And.Not.Contain(ScheduleText.EmptyTitle));

        PartsOf(window).OfType<ToggleSwitch>().Single().IsChecked = false;
        Settle();
        Assert.That(scheduler.Items.Single().IsPaused, Is.True);
        Assert.That(Texts().Any(t => t?.StartsWith("Off. ", StringComparison.Ordinal) == true), Is.True);
        Choose("Run Now");
        Assert.That(ran, Is.EqualTo(new[] { "open my calendar" }));
        Choose("Edit\u2026");
        Assert.That((Field("What Benson does or reminds you of").Text, Field("Time").Text), Is.EqualTo(("open my calendar", "09:15")));
        Press("Cancel");
        Choose("Delete");
        Assert.That(scheduler.Items, Is.Empty);
        Assert.That(Texts(), Does.Contain(ScheduleText.EmptyTitle));
        window.Close();
    }

    [Test]
    public void HiddenList_KeepsSitesAsHosts()
    {
        Assert.That(SettingsWindow.NormalizedHiddenList("1Password, https://online.mybank.com/x, mybank.com, MyBank.com, , Keychain Access"),
            Is.EqualTo("1Password, online.mybank.com, mybank.com, Keychain Access"));
        Assert.That(SettingsWindow.NormalizedHiddenList(""), Is.Empty);
    }
}

/// <summary>
/// Saves a picture of the real bar in each state. Opt-in:
///
///     BENSON_BAR_SNAPSHOT_DIR=/path/to/folder dotnet test linux/src/Benson.Linux.Tests --filter BarSnapshotTests
/// </summary>
[TestFixture]
public sealed class BarSnapshotTests
{
    [Test]
    public async Task SaveTheBarInEveryState()
    {
        string? folder = Environment.GetEnvironmentVariable("BENSON_BAR_SNAPSHOT_DIR");
        if (string.IsNullOrEmpty(folder)) Assert.Ignore("Set BENSON_BAR_SNAPSHOT_DIR to save pictures of the bar.");
        Directory.CreateDirectory(folder!);
        string dir = Path.Combine(Path.GetTempPath(), $"benson-bar-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            using var session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));
            await session.Dispatch(() =>
            {
                Save("ready", _ => { });
                Save("mic-paused", s => s.IsListeningPausedForLock = true);
                Save("muted", s => s.IsMuted = true);
                Save("done", s => s.Smile(60));
                Save("pointer", s => s.ShowsMascot = false);
                Save("pointer-muted", s => { s.ShowsMascot = false; s.IsMuted = true; });
                Save("pointer-working", s => { s.ShowsMascot = false; s.Phase = JarvisPhase.Acting; s.LiveStatusText = "Clicking"; });
                SaveMarks();
                Save("open-mic", s => { s.IsWakeListeningEnabled = true; s.IsSessionAwake = true; });
                Save("listening", s => { s.Phase = JarvisPhase.Listening; s.VoiceMeter.Update(0.6f); });
                Save("open-mic-speaking", s => { s.IsWakeListeningEnabled = true; s.IsSessionAwake = true; Speak(s); });
                Save("listening-speaking", s => { s.Phase = JarvisPhase.Listening; Speak(s); });
                Save("update-ready", s => s.UpdateCard = new UpdateCard(UpdateCardKind.IsReady, new UpdateNotes("1.2.2", lines: ["It watches a window for you", "It is quicker"])));
                Save("other-model", s => s.UpdateCard = new UpdateCard(UpdateCardKind.OtherModel, new UpdateNotes("")));
                foreach (var kind in Enum.GetValues<OtherModelKind>().Except([OtherModelKind.Haiku]))
                    Save($"other-model-{kind}", s => s.UpdateCard = new UpdateCard(UpdateCardKind.OtherModel, new UpdateNotes("")) { Model = new(kind, NeedsSignIn: kind != OtherModelKind.OnOpenRouter) });
                Save("thinking", s => s.Phase = JarvisPhase.Thinking);
                Save("working", s => { s.Phase = JarvisPhase.Acting; s.LiveStatusText = "Clicking"; });
                Save("paused", s => { s.Phase = JarvisPhase.Acting; s.PausedByUserTakeover = true; });
                Save("undo", s => s.ShowUndoChip("Typed text in Notes"));
                Save("error", s => { s.Phase = JarvisPhase.Error; s.ErrorPillLabel = "Offline"; });
                Save("confirm", s => { s.Phase = JarvisPhase.Confirming; s.PendingConfirmation = new PendingConfirmation("Send in Slack: design team", "Sends this message. Confirm before sending.", "See you all at six", IsMessage: true); });
                void Speak(AppState s)
                {
                    s.LiveCaption.Update("what is in that file", "before you");
                    foreach (float level in new[] { 0.35f, 0.12f, 0.28f }) s.VoiceMeter.Update(level);
                }
                Save("confirm-hearing", s => { s.Phase = JarvisPhase.Confirming; s.PendingConfirmation = new PendingConfirmation("Send in Slack: design team", "Sends this message. Confirm before sending.", "See you all at six", IsMessage: true); Speak(s); });
                Save("confirm-plain-hearing", s => { s.Phase = JarvisPhase.Confirming; s.PendingConfirmation = new PendingConfirmation("Run shell: mv ~/Downloads/a.pdf ~/Receipts", "Non-read-only shell command requires confirmation", "mv ~/Downloads/*.pdf ~/Documents/Receipts", Purpose: "Move the two PDFs into Receipts"); Speak(s); });
                Save("confirm-sensitive", s => { s.Phase = JarvisPhase.Confirming; s.PendingConfirmation = new PendingConfirmation("Send in Slack: design team", "It has private details in it, so have a look before it goes.", "The door code is 48213", IsMessage: true, IsSensitive: true); });
                Save("confirm-plain", s => { s.Phase = JarvisPhase.Confirming; s.PendingConfirmation = new PendingConfirmation("Run shell: mv ~/Downloads/a.pdf ~/Receipts", "Non-read-only shell command requires confirmation", "mv ~/Downloads/*.pdf ~/Documents/Receipts", Purpose: "Move the two PDFs into Receipts"); });
                Save("confirm-unknown", s => { s.Phase = JarvisPhase.Confirming; s.PendingConfirmation = new PendingConfirmation("Run shell: tidyup --all", "Non-read-only shell command requires confirmation", "tidyup --all"); });
                Save("page-asks", s => { s.Phase = JarvisPhase.Confirming; s.PendingConfirmation = new PendingConfirmation("Leave site?", "Agrees to a dialog that loses what was not saved", "Changes you made may not be saved.", Leaves: "Leave", Stays: "Cancel"); });
                Save("app-asks-long", s => { s.Phase = JarvisPhase.Confirming; s.PendingConfirmation = new PendingConfirmation("Do you want to close all tabs?", "Agrees to a dialog that loses what was not saved", "2 downloads are still going on. What was not saved will be lost.", Leaves: "Close all tabs anyway", Stays: "Cancel"); });
                Save("confirm-command", s => { s.Phase = JarvisPhase.Confirming; s.PendingConfirmation = new PendingConfirmation("Run shell: rm -rf ~/old", "Command requested in web-tainted session (prompt-injection guard)", "rm -rf ~/old\n" + string.Join('\n', Enumerable.Range(1, 9).Select(i => $"echo step {i}"))); });
            }, CancellationToken.None);
        }
        finally
        {
            Directory.Delete(dir, true);
        }

        // The mark alone, large and in its size on the bar.
        void SaveMarks()
        {
            var rows = new StackPanel { Spacing = 14, Margin = new Thickness(16) };
            foreach (var figure in new[] { BensonMark.Figure.Mascot, BensonMark.Figure.Pointer })
                foreach (double size in new[] { 120.0, 30 })
                {
                    var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 14 };
                    foreach (var palette in Enum.GetValues<BensonMark.Palette>()) row.Children.Add(new BensonMarkView(size) { Figure = figure, Tag = (palette, BensonMark.Motion.Still) });
                    foreach (var motion in Enum.GetValues<BensonMark.Motion>().Skip(1))
                        row.Children.Add(new BensonMarkView(size) { Figure = figure, Tag = (motion == BensonMark.Motion.Pulsing ? BensonMark.Palette.Amber : BensonMark.Palette.Blue, motion) });
                    rows.Children.Add(row);
                }
            var window = new Window { Width = 1260, Height = 380, Background = Avalonia.Media.Brushes.Black, Content = rows };
            window.Show();
            foreach (var mark in rows.Children.OfType<StackPanel>().SelectMany(r => r.Children.OfType<BensonMarkView>()))
            {
                var (palette, motion) = ((BensonMark.Palette, BensonMark.Motion))mark.Tag!;
                mark.Show(palette, motion);
                mark.SetLevel(0.6);
            }
            for (int i = 0; i < 12; i++)
            {
                Thread.Sleep(40);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            window.CaptureRenderedFrame()!.Save(Path.Combine(folder!, "linux-marks.png"));
            window.Close();
        }

        void Save(string name, Action<AppState> apply)
        {
            var (state, guide) = UiTests.NewState(dir);
            var bar = UiTests.NewBar(state, guide);
            apply(state);
            for (int i = 0; i < 12; i++)
            {
                Thread.Sleep(40);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            var picture = bar.CaptureRenderedFrame();
            Assert.That(picture, Is.Not.Null, name);
            picture!.Save(Path.Combine(folder!, $"linux-{name}.png"));
            bar.DisposeBar();
        }
    }
}
