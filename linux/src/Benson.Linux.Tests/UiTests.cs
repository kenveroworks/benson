using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using Avalonia.VisualTree;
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
                try
                {
                    action();
                    // What still waits would run after the fonts are gone, fail unseen, and take the next windows with it.
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                }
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

    internal static TopBarWindow NewBar(AppState state, GuideModeController guide, Func<bool>? running = null, List<string>? submitted = null, Action? stopWatching = null, Action<bool>? answer = null) =>
        new(state, guide,
            hasRunningTask: running ?? (() => false),
            onStop: () => { },
            onUndo: () => { },
            onResolveConfirmation: answer ?? (_ => { }),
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
            var answers = new List<bool>();
            var bar = NewBar(state, guide, stopWatching: () => stoppedWatching++, answer: answers.Add);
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
            Assert.That(shown, Does.Contain("Say \u201Cgo ahead\u201D or \u201Callow\u201D, or ask me about it."));
            Assert.That(bar.GetLogicalDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content),
                Is.EquivalentTo(new[] { "Stop", "Deny", "Go ahead" }));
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
                Is.EquivalentTo(new[] { "Stop", "Deny", "Go ahead" }), "nothing offers to show the command");

            // After reading a page the model's words are only quoted, and the command is there to see.
            state.PendingConfirmation = new PendingConfirmation("Run shell: rm a b c", "Command requested in web-tainted session (prompt-injection guard)", "rm a b c", Purpose: "Delete three old files");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Texts(), Is.SupersetOf(new[] { "Run this command?", "rm a b c" }));

            // What to change in a message can be typed while it stays in view.
            state.PendingConfirmation = new PendingConfirmation("Send in Slack: Anna", "Sends this message. Confirm before sending.", "Lunch on Friday?", IsMessage: true, SendsTo: new SendPlace("app:slack", "Slack"));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Texts(), Is.SupersetOf(new[]
            {
                "Send this?", "Slack: Anna", "Lunch on Friday?", "Say \u201CBenson, send\u201D, or keep talking."
            }));
            Assert.That(bar.GetLogicalDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content),
                Is.EquivalentTo(new[] { "Stop", "Deny", "Send", "Don't ask again" }));
            // "Don't ask again" asks for how long, and that click is the yes as well.
            void Click(string label)
            {
                bar.GetLogicalDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && label.Equals(b.Content)).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            Click("Don't ask again");
            Assert.That(Texts(), Does.Contain("Don't ask for Slack"));
            Assert.That((answers.Count, state.SendPermissions.Count), Is.EqualTo((0, 0)));
            Thread.Sleep(320);
            Click("For today");
            Assert.That(answers, Is.EqualTo(new[] { true }));
            Assert.That(state.SendPermissions.Select(p => (p.Name, p.HowLong)), Is.EqualTo(new[] { ("Slack", "For today") }));
            // The next message starts with the offer again.
            state.PendingConfirmation = state.PendingConfirmation! with { CommandPreview = "And on Monday?" };
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.GetLogicalDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content), Does.Contain("Don't ask again").And.Not.Contain("For today"));
            bar.EnterTypingMode();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(bar.IsTypingMode, Is.True);
            Assert.That(Texts(), Does.Contain("And on Monday?"));
            // A click into the message makes it a field. Everything is about the new words until it is closed.
            Thread.Sleep(320);
            bar.ChangeMessage();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            string?[] Buttons() => [.. bar.GetLogicalDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content as string)];
            TextBox Field() => bar.GetLogicalDescendants().OfType<MessageEditor>().Single().GetLogicalDescendants().OfType<TextBox>().Single();
            Assert.That((state.Draft.Words, bar.IsTypingMode, Field().IsEffectivelyVisible, Field().Text), Is.EqualTo(("And on Monday?", false, true, "And on Monday?")));
            Assert.That(Buttons(), Does.Contain("Undo changes").And.Contain("Send").And.Not.Contain("Deny").And.Not.Contain("Don't ask again"));
            Assert.That(Texts(), Does.Contain(MessageEditor.Hint));
            Field().Text = "And on Tuesday?";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(state.Draft.Words, Is.EqualTo("And on Tuesday?"));
            if (Environment.GetEnvironmentVariable("BENSON_UI_PICTURES") is { Length: > 0 } pictures)
            {
                Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                bar.CaptureRenderedFrame()?.Save(Path.Combine(pictures, "message-edit.png"));
            }
            Click("Undo changes");
            Assert.That((state.Draft.IsOpen, Field().IsEffectivelyVisible, answers.Count), Is.EqualTo((false, false, 1)));
            Assert.That(Texts(), Does.Contain("And on Monday?"));
            Assert.That(Buttons(), Does.Contain("Deny").And.Contain("Don't ask again"));
            // A sensitive one says why, and is asked about each time.
            state.PendingConfirmation = new PendingConfirmation("Post in Firefox: Home", "Everyone can read it once it is posted.", "Hello all", IsMessage: true, IsSensitive: true);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Texts(), Is.SupersetOf(new[] { "Post this?", "Firefox: Home\nEveryone can read it once it is posted.", "Hello all" }));
            Assert.That(bar.GetLogicalDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content), Is.SupersetOf(new[] { "Deny", "Post" }));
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
            TheToDoListIsUnderTheBar();
            TheSkillsPageMakesShowsAndDeletesASkill();
            VoiceIdIsSetUpWithFiveSentences();
            OpenAIRunsOnAKeyOrAPlan();
            BensonProStandsWhereTheKeyWould();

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
            // Shows one page, or null for the setup.
            void On(SettingsTab? page, SettingsFeature? feature = null, SettingsWindow.Part part = SettingsWindow.Part.Cards)
            {
                settings.Go(page, feature, part);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            List<string> Labels() => PartsOf(settings).OfType<TextBlock>().Select(static t => t.Text ?? string.Empty).ToList();
            // A button by its words or its name.
            void Press(string button)
            {
                PartsOf(settings).OfType<Button>().Single(b => b.Content as string == button || b.Name == button).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            // What every page says, and what the page of every feature says.
            List<string> Everywhere()
            {
                var all = new List<string>();
                void Read() => all.AddRange(PartsOf(settings).OfType<TextBlock>().Select(static t => t.Text ?? string.Empty));
                foreach (var page in Enum.GetValues<SettingsTab>())
                    foreach (var part in Enum.GetValues<SettingsWindow.Part>()) { On(page, null, part); Read(); }
                foreach (var feature in settings.Features) { On(SettingsTab.Features, feature); Read(); }
                return all;
            }
            settings.Open();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Everywhere();
            On(SettingsTab.General);
            state.ProviderChoice = LLMProviderChoice.Custom;
            settings.Rebuild();
            settings.RefreshMicStatus();
            settings.RefreshVoicePack();
            settings.RefreshShortcutStatus();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(settings.IsVisible, Is.True);

            // Words can be selected and copied. The ones on a button leave the click to it.
            var words = PartsOf(settings).OfType<SettingWords>().Where(static w => w.GetVisualRoot() is not null).ToList();
            var (onButtons, free) = (words.Where(static w => w.FindAncestorOfType<Button>() is not null).ToList(), words.Where(static w => w.FindAncestorOfType<Button>() is null).ToList());
            Assert.That(free, Is.Not.Empty);
            Assert.That(free.All(static w => w.Focusable && w.IsHitTestVisible && !KeyboardNavigation.GetIsTabStop(w)), Is.True);
            Assert.That(onButtons.All(static w => !w.Focusable && !w.IsHitTestVisible), Is.True);
            var line = free.First(static w => w.IsEffectivelyVisible && w.Bounds.Width > 60 && w.Text?.Contains(' ') == true);
            line.BringIntoView();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var at = line.TranslatePoint(new Point(12, line.Bounds.Height / 2), settings)!.Value;
            for (int i = 0; i < 2; i++)
            {
                settings.MouseDown(at, MouseButton.Left);
                settings.MouseUp(at, MouseButton.Left);
            }
            Assert.That(line.SelectedText, Is.Not.Empty, $"two clicks select a word of: {line.Text}");

            // The masking line shows in Setup and Privacy while it applies, and hides when it no longer does.
            string? warned = maskingWarning;
            foreach (var page in new SettingsTab?[] { null, SettingsTab.Privacy })
            {
                maskingWarning = warned;
                On(page);
                var masking = PartsOf(settings).OfType<TextBlock>().Single(t => t.Text == warned);
                Assert.That(masking.IsEffectivelyVisible, Is.True);
                maskingWarning = null;
                settings.RefreshPrivacyMasking();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.That(!masking.IsEffectivelyVisible || string.IsNullOrEmpty(masking.Text), Is.True);
            }
            On(SettingsTab.Features, SettingsFeature.Background);
            Assert.That(PartsOf(settings).OfType<TextBlock>().Count(static t => t.Text == OwnBrowserText.Missing(OwnBrowserText.WebKitGtk)), Is.EqualTo(1), "its page says why there are no background tasks");

            // A card has a switch, or what to say. Both ways the page of the feature is one press away, and so is the way back.
            On(SettingsTab.Features);
            var cards = PartsOf(settings).OfType<Button>().Where(static b => b.Name == "FeatureCard").ToList();
            Assert.That(cards.Select(static c => c.Tag), Is.EqualTo(settings.Features));
            Assert.That(settings.Features, Does.Not.Contain(SettingsFeature.Phone).And.Not.Contain(SettingsFeature.MiniApps), "parts that did not start have no card");
            List<string> OnCard(SettingsFeature feature) => [.. cards.Single(c => c.Tag is SettingsFeature f && f == feature).GetLogicalDescendants().OfType<TextBlock>().Select(static t => t.Text ?? string.Empty)];
            Assert.That(OnCard(SettingsFeature.Ramble), Does.Contain("\u201Cramble mode\u201D"));
            Assert.That(OnCard(SettingsFeature.CallNotes), Does.Contain(SettingsText.Off));
            Assert.That(OnCard(SettingsFeature.Background), Does.Contain("Not set up"));
            var notes = PartsOf(settings).OfType<ToggleSwitch>().Single(static t => t.Name == "CallNotesSwitch");
            notes.IsChecked = true;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That((state.TakesNotesInCalls, OnCard(SettingsFeature.CallNotes).Contains(SettingsText.On)), Is.EqualTo((true, true)));
            state.TakesNotesInCalls = false;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That((notes.IsChecked, OnCard(SettingsFeature.CallNotes).Contains(SettingsText.Off)), Is.EqualTo(((bool?)false, true)));
            cards.Single(static c => c.Tag is SettingsFeature.Memory).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(PartsOf(settings).OfType<TextBlock>().Select(static t => t.Text), Does.Contain("Personal memory"));
            PartsOf(settings).OfType<Button>().Single(static b => b.Name == "BackToFeatures").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(PartsOf(settings).OfType<CardGrid>().Count(), Is.EqualTo(1));

            // The version below the pages says whether there is a newer one, and opens About.
            Button VersionLine() => PartsOf(settings).OfType<Button>().Single(static b => b.Name == "SettingsVersion");
            state.AvailableUpdateTag = "v9.9.9";
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(VersionLine().Content, Is.EqualTo($"Benson {SettingsWindow.Version} \u00B7 Update available"));
            state.AvailableUpdateTag = null;
            VersionLine().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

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
            On(null);
            Assert.That(LaunchSwitch().IsChecked, Is.True);
            Assert.That(startsWithDesktop, Is.False, "nothing is registered before Finish setup");
            LaunchSwitch().IsChecked = false;
            settings.Rebuild();
            Assert.That(LaunchSwitch().IsChecked, Is.False, "a rebuilt page keeps the choice");
            PressFinishSetup();
            Assert.That(startsWithDesktop, Is.False);
            state.HasCompletedOnboarding = false;
            On(null);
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
                On(null);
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
            On(null);
            var voiceTexts = VoiceSetup()!.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.That(voiceTexts, Does.Contain("Wake phrase").And.Contain("Microphone ready."));
            VoiceSetup()!.GetLogicalDescendants().OfType<ComboBox>().Single().SelectedIndex = 1;
            Assert.That(state.WakeWord, Is.EqualTo("hey benson"));
            state.WakeWord = "benson";
            state.HasCompletedOnboarding = true;
            settings.Rebuild();
            Assert.That(VoiceSetup(), Is.Null);

            // A name of one's own: the phrase stays until one is typed.
            On(SettingsTab.Voice);
            ComboBox Phrases() => PartsOf(settings).OfType<ComboBox>().Single(c => c.Name == "WakePhrase");
            var ownName = PartsOf(settings).OfType<TextBox>().Single(b => b.Name == "OwnWakePhrase");
            Assert.That(Phrases().Items.OfType<ComboBoxItem>().Select(i => i.Content), Is.EqualTo(new[] { "Benson", "Hey Benson", SettingsCards.AnotherName }));
            Assert.That(ownName.IsVisible, Is.False);
            Phrases().SelectedIndex = 2;
            Assert.That(ownName.IsVisible, Is.True);
            Assert.That(state.WakeWord, Is.EqualTo("benson"));
            ownName.Text = " Athena ";
            ownName.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
            Assert.That(state.WakeWord, Is.EqualTo("Athena"));
            settings.Rebuild();
            Assert.That(Phrases().SelectedIndex, Is.EqualTo(2));
            Phrases().SelectedIndex = 0;
            Assert.That(state.WakeWord, Is.EqualTo("benson"));

            // Without a key a first setup starts on Benson Pro. OpenRouter is next, where signing in takes one approval in the browser.
            StackPanel? SignIn() => PartsOf(settings).OfType<StackPanel>().SingleOrDefault(p => p.Name == "OpenRouterSignIn");
            ComboBox Provider() => PartsOf(settings).OfType<ComboBox>().Single(c => c.Name == "ProviderCombo");
            void PickProvider(string name)
            {
                Provider().SelectedItem = Provider().Items.OfType<ComboBoxItem>().Single(i => Equals(i.Content, name));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            var providerBefore = state.ProviderChoice;
            state.ProviderChoice = LLMProviderChoice.Anthropic;
            On(SettingsTab.Model, null, SettingsWindow.Part.Advanced);
            Assert.That(SignIn(), Is.Null, "after setup the page shows the provider in use");
            state.HasCompletedOnboarding = false;
            On(null);
            Assert.That((((ComboBoxItem)Provider().SelectedItem!).Content, SignIn()), Is.EqualTo(((object)BensonPro.Name, (StackPanel?)null)));
            PickProvider("OpenRouter (recommended)");
            var signInButtons = SignIn()!.GetLogicalDescendants().OfType<Button>().ToList();
            Assert.That(signInButtons.Where(b => b.IsVisible).Select(b => b.Content), Is.EqualTo(new[] { "Sign in with OpenRouter" }));
            signInButtons[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(SignIn()!.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text), Does.Contain("Benson could not open your browser. Paste a key instead."));
            PickProvider("Anthropic");
            Assert.That(SignIn(), Is.Null);
            Assert.That(((ComboBoxItem)Provider().SelectedItem!).Content, Is.EqualTo("Anthropic"));
            // What does best stands above the choice while another provider is in use.
            Assert.That(PartsOf(settings).OfType<TextBlock>().Select(t => t.Text), Does.Contain(OpenRouterCatalog.BestInOurTests));
            // Gemini says what a free key means right where the key is pasted.
            PickProvider("Gemini");
            Assert.That((((ComboBoxItem)Provider().SelectedItem!).Content, state.ProviderChoice), Is.EqualTo(((object)"Gemini", LLMProviderChoice.Gemini)));
            Assert.That(PartsOf(settings).OfType<TextBlock>().Single(t => t.Name == "GeminiNote").Text, Does.Contain(GeminiCatalog.WhereKeys).And.Contain(GeminiCatalog.Note));
            PartsOf(settings).OfType<ComboBox>().Single(c => c.Name == "GeminiModelCombo").SelectedIndex = 1;
            Assert.That(state.GeminiModelId, Is.EqualTo(GeminiCatalog.HeliumModel));
            state.ProviderChoice = providerBefore;
            state.HasCompletedOnboarding = setupWasDone;

            // The helper model is behind Advanced once setup is done.
            state.HasCompletedOnboarding = false;
            On(null);
            Assert.That(Labels(), Does.Not.Contain(HelperModels.Note));
            state.HasCompletedOnboarding = true;
            foreach (var (provider, isOffered) in new[] { (LLMProviderChoice.OpenRouter, false), (LLMProviderChoice.OpenAI, true) })
            {
                state.ProviderChoice = provider;
                On(SettingsTab.Model);
                Assert.That(Labels(), Does.Not.Contain(HelperModels.Note));
                Press("AdvancedCard");
                Assert.That(Labels().Any(l => l?.StartsWith("Recommended.", StringComparison.Ordinal) == true), Is.EqualTo(isOffered), provider.ToString());
                Assert.That(Labels().Contains(HelperModels.Note), Is.EqualTo(isOffered), provider.ToString());
            }
            Assert.That(PartsOf(settings).OfType<TextBox>().Select(t => t.Watermark), Does.Contain($"Paste your {HelperModels.KeyName}"));
            Press("BackToPage");
            Assert.That(PartsOf(settings).OfType<PickCard>(), Is.Not.Empty);

            // The first card says whether the model can be used, and leads to what is missing.
            state.ProviderChoice = LLMProviderChoice.OpenRouter;
            On(SettingsTab.Model);
            Button[] InSource() => [.. PartsOf(settings).OfType<Border>().Single(static b => b.Name == "SourceCard").GetLogicalDescendants().OfType<Button>().Where(static b => b.IsVisible)];
            Assert.That(InSource().Select(static b => b.Content), Is.EqualTo(new[] { SettingsCards.PasteKey, SettingsCards.SignIn }));
            InSource()[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That((settings.FocusManager?.GetFocusedElement() as TextBox)?.Watermark, Is.EqualTo("Paste your API key"));
            state.HasCompletedOnboarding = setupWasDone;

            // Removed and automatic settings have no control; what is behind Advanced counts too.
            state.ProviderChoice = LLMProviderChoice.Anthropic;
            var labels = Everywhere();
            foreach (var gone in new[]
                     {
                         "Reasoning effort", "Check the screen after each task", "Pause while locked or asleep", "Engine", "Voice pack",
                         "Silero speech detection", "Prefer the built-in mic over Bluetooth", "Confirm before sending",
                         "Guard unrequested links", "Allow shell commands", "Port", "Hidden apps (comma separated)", "Hidden apps and sites (comma separated)",
                         "Background mode", "Use the browser's debugging port", "Remember recent sound", "Click coordinates", "Server-side web search",
                         "GPT-6.1 Terra for screenshots", "Google Decision 2", "Things to try"
                     })
            {
                Assert.That(labels, Does.Not.Contain(gone), $"\"{gone}\" must be gone");
            }
            Assert.That(labels, Does.Contain(SettingsCards.HiddenAlready));
            Assert.That(labels, Does.Contain("Claude Haiku 5.5"), "Anthropic uses the tuned model, not a free-text field");
            List<string?> Rows() => [.. PartsOf(settings).OfType<Button>().Where(static b => b.Name == "PageRow").Select(static b => Avalonia.Automation.AutomationProperties.GetName(b))];
            string[] pages = ["General", "Features", "Model", "Voice", "Privacy", "Usage"];
            state.HasCompletedOnboarding = true;
            On(SettingsTab.Model);
            Assert.That(Rows(), Is.EqualTo(pages));
            state.HasCompletedOnboarding = false;
            On(SettingsTab.Model);
            Assert.That(Rows(), Is.EqualTo(pages.Prepend("Set up")), "until setup is done it has a row of its own");
            state.HasCompletedOnboarding = setupWasDone;

            // How hard it thinks: three cards, one of them chosen.
            On(SettingsTab.Model);
            PickCard[] Efforts() => [.. PartsOf(settings).OfType<PickCard>().Where(static c => Enum.TryParse<SimpleEffortLevel>(c.Tag as string, out _))];
            Assert.That(Efforts().Select(static c => c.Tag), Is.EqualTo(new[] { "Fast", "Balanced", "Thorough" }));
            var effortBefore = state.ReasoningEffort;
            foreach (var level in Efforts().Reverse())
            {
                level.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.That((state.ReasoningEffort.ToSimpleEffort().ToString(), Efforts().Single(static c => c.IsChosen)), Is.EqualTo((level.Tag, level)));
            }
            state.ReasoningEffort = effortBefore;

            On(SettingsTab.General);
            Assert.That(Labels(), Does.Contain("Talk or type").And.Contain("On or off").And.Contain("Stop").And.Not.Contain("Push to talk"));
            Assert.That(PartsOf(settings).OfType<ToggleSwitch>().Count(), Is.EqualTo(5), "the bar, the mascot, the tips, the start with the computer and the updates");
            // A shortcut is changed by a click on its card.
            var stop = PartsOf(settings).OfType<Button>().Single(static b => b.Tag is ShortcutUse.Stop);
            stop.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Labels(), Does.Contain(SettingsCards.PressKeys).And.Contain(SettingsCards.LeavesKeys));
            stop.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Labels(), Does.Not.Contain(SettingsCards.PressKeys));
            Press("AdvancedCard");
            Assert.That(Labels(), Does.Contain("Mute the microphone").And.Contain("Push to talk").And.Contain("Terminal commands").And.Not.Contain("Talk or type"));
            Assert.That(PartsOf(settings).OfType<ToggleSwitch>().Count(), Is.EqualTo(1));

            // "Run setup again" shows what a first setup shows, until the window is closed.
            state.HasCompletedOnboarding = true;
            On(SettingsTab.General, null, SettingsWindow.Part.Advanced);
            Press("Open setup\u2026");
            Assert.That(VoiceSetup(), Is.Not.Null);
            Assert.That(state.HasCompletedOnboarding, Is.True);
            settings.Hide();
            settings.Show();
            settings.Rebuild();
            Assert.That(VoiceSetup(), Is.Null);
            Assert.That(Everywhere(), Does.Contain("Personal memory").And.Contain("Avalonia"));
            On(SettingsTab.About);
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
            On(SettingsTab.Features, SettingsFeature.Memory);
            Assert.That(Labels(), Does.Contain(VoiceShortcutStore.Title).And.Contain(VoiceShortcutStore.Detail));
            PartsOf(settings).OfType<Button>().Single(b => b.Name == "ClearVoiceShortcuts")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.That(shortcuts.All(), Is.Empty);
            Assert.That(Labels(), Does.Contain(VoiceShortcutStore.Cleared));
            state.HasCompletedOnboarding = setupWasDone;
            settings.Rebuild();

            // The activity log fills while the window is open.
            On(SettingsTab.Usage);
            state.AppendLog("The kettle is on");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Labels(), Has.Some.Contains("The kettle is on"));

            // What Benson has cost is kept up to date while the window is open.
            state.HasCompletedOnboarding = true;
            settings.Rebuild();
            Assert.That(PartsOf(settings).OfType<TextBlock>().Single(t => t.Text == SettingsCards.WhoWasPaid.Title).IsEffectivelyVisible, Is.False, "nobody was paid yet");
            state.RecordUsage(1_000, 0, 100, 1.234, "OpenRouter");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Labels(), Does.Contain(SettingsCards.ThisSession).And.Contain(SettingsCards.Days30).And.Contain(SettingsCards.Days90));
            Assert.That(Written().Count(static t => t == "$1.23"), Is.GreaterThanOrEqualTo(3), "the whole dollars are only larger");
            Assert.That(Labels(), Does.Contain("OpenRouter").And.Contain("$1.23").And.Contain(SettingsCards.TimeWith).And.Contain(SettingsCards.Commands(0)));
            state.CountCommand();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(Labels(), Does.Contain(SettingsCards.Commands(1)));
            state.HasCompletedOnboarding = setupWasDone;
            settings.Rebuild();

            // What is written in more than one size has no text of its own.
            IEnumerable<string> Written() => PartsOf(settings).OfType<TextBlock>().Select(static t => t.Inlines is { Count: > 0 } parts ? string.Concat(parts.OfType<Avalonia.Controls.Documents.Run>().Select(static r => r.Text)) : t.Text ?? string.Empty);
            int Switches() => PartsOf(settings).OfType<ToggleSwitch>().Count();
            On(SettingsTab.Privacy);
            Assert.That(Switches(), Is.EqualTo(2), "Ask me first and Remember our talks: Privacy Shield is always on");
            Assert.That(Labels(), Does.Contain(SettingsCards.Remembers.Title));
            On(SettingsTab.Voice);
            Assert.That(Switches(), Is.EqualTo(1), "Chimes");
            Assert.That(state.PopoverMetrics.IsVisibleForAudioTap, Is.True, "the bars beside the microphone move");
            // A name it should know: added in a small window, and taken away with its cross.
            void Ask(Button asks, string text)
            {
                var row = (StackPanel)((Flyout)asks.Flyout!).Content!;
                row.Children.OfType<TextBox>().Single().Text = text;
                row.Children.OfType<Button>().Single().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            Ask(PartsOf(settings).OfType<Button>().Single(static b => Avalonia.Automation.AutomationProperties.GetName(b) == "Add a name"), "Kanvero");
            Assert.That((state.OwnWords.Count, state.OwnWords[^1].Name, Labels().Contains("Kanvero")), Is.EqualTo((1, "Kanvero", true)));
            PartsOf(settings).OfType<Button>().Single(static b => Avalonia.Automation.AutomationProperties.GetName(b) == "Remove Kanvero").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.That(state.OwnWords, Is.Empty);
            On(SettingsTab.Voice, null, SettingsWindow.Part.Advanced);
            Assert.That(Switches(), Is.EqualTo(1), "Listen for the wake word");
            Assert.That(state.PopoverMetrics.IsVisibleForAudioTap, Is.False);

            // One click picks a model. OpenRouter and Custom keep a free-text model field.
            state.ProviderChoice = LLMProviderChoice.OpenRouter;
            On(SettingsTab.Model);
            PickCard Pick(string id) => PartsOf(settings).OfType<PickCard>().Single(c => c.Tag as string == id);
            foreach (var pick in OpenRouterCatalog.QuickPicks.Reverse())
            {
                Pick(pick.Id).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.That((state.OpenRouterModelId, Pick(pick.Id).IsChosen), Is.EqualTo((pick.Id, true)));
            }
            Pick(string.Empty).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.That(PartsOf(settings).OfType<TextBox>().Any(b => b.Text == state.OpenRouterModelId), Is.True, "all others are one click away");
            state.ProviderChoice = LLMProviderChoice.Custom;
            On(SettingsTab.Model, null, SettingsWindow.Part.Advanced);
            Assert.That(PartsOf(settings).OfType<TextBox>().Any(b => b.Text == state.CustomModelId), Is.True);
            Assert.That(PartsOf(settings).OfType<TextBox>().Any(b => b.Text == state.CustomBaseUrl), Is.True);

            // What is hidden shows sites too, stored as hosts.
            state.ExcludedPrivacyApps = "1Password, online.mybank.com";
            On(SettingsTab.Privacy);
            string[] Hidden() => [.. PartsOf(settings).OfType<HiddenThing>().Select(static thing => (string)thing.Tag!)];
            Assert.That(Hidden(), Is.EqualTo(new[] { "1Password", "online.mybank.com" }));
            Ask(PartsOf(settings).OfType<Button>().Single(static b => b.Name == "HideAnother"), "https://mail.example.com/inbox");
            Assert.That(Hidden(), Is.EqualTo(new[] { "1Password", "online.mybank.com", "mail.example.com" }));
            PartsOf(settings).OfType<Button>().Single(static b => Avalonia.Automation.AutomationProperties.GetName(b) == SettingsCards.StopHiding("1Password")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.That((Hidden().Length, state.ExcludedPrivacyApps), Is.EqualTo((2, "online.mybank.com, mail.example.com")));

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

    /// <summary>The to-do list: one card with the bar, ticked off, deleted and written with the pointer, and out of the way of a question.</summary>
    private void TheToDoListIsUnderTheBar()
    {
        var (state, guide) = NewState();
        var list = new ToDoList(System.IO.Path.Combine(_dir, $"to-do-{Guid.NewGuid():N}.json"));
        var bar = NewBar(state, guide);
        bar.ShowToDos(list);
        void Settle() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        ToDoCard Card() => PartsOf(bar).OfType<ToDoCard>().Single();
        List<string?> Texts() => Card().GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        void Press(string name)
        {
            var part = Card().GetLogicalDescendants().OfType<Border>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == name);
            var at = part.TranslatePoint(new Point(part.Bounds.Width / 2, part.Bounds.Height / 2), bar)!.Value;
            bar.MouseDown(at, Avalonia.Input.MouseButton.Left);
            bar.MouseUp(at, Avalonia.Input.MouseButton.Left);
            Settle();
        }
        Border Ready() => PartsOf(bar).OfType<Border>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Ask Benson");

        Settle();
        Assert.That(Card().IsVisible, Is.False, "nothing on it");
        Assert.That(Ready().CornerRadius, Is.EqualTo(new CornerRadius(18)));
        list.Add("send Sarah the draft");
        list.Add("renew the domain");
        Settle();
        Assert.That(Texts(), Is.EqualTo(new[] { "To do", "2", "Send Sarah the draft", "Renew the domain" }));
        Assert.That(Card().Bounds.Width, Is.EqualTo(Ready().Bounds.Width), "the same width");
        Assert.That(Ready().CornerRadius, Is.EqualTo(new CornerRadius(18, 18, 0, 0)), "one card");
        Assert.That(Card().TranslatePoint(default, bar)!.Value.Y, Is.EqualTo(Ready().TranslatePoint(new Point(0, Ready().Bounds.Height), bar)!.Value.Y).Within(0.5), "and no gap");

        Press("Done: Send Sarah the draft");
        Assert.That(Texts(), Is.EqualTo(new[] { "To do", "1", "Renew the domain", "Send Sarah the draft" }));
        Press("Not done: Send Sarah the draft");
        Press("Delete: Renew the domain");
        Assert.That(list.Tasks.Select(static t => t.Text), Is.EqualTo(new[] { "Send Sarah the draft" }));

        Press("Add one");
        var field = Card().GetLogicalDescendants().OfType<TextBox>().Single();
        Assert.That((field.IsFocused, bar.IsTypedIn), Is.EqualTo((true, true)));
        field.Text = "call the bank";
        field.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
        Settle();
        Assert.That(Texts(), Does.Contain("Call the bank"));
        Assert.That(Card().IsWriting, Is.True, "the next one can follow");
        field.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape });
        Settle();
        Assert.That((Card().IsWriting, list.Tasks.Count), Is.EqualTo((false, 2)));

        Press("Minimise");
        Assert.That(Texts(), Is.EqualTo(new[] { "2 to do" }));
        Press("Show the to-do list");
        Assert.That(Texts(), Has.Count.EqualTo(4));

        // Its first line is as good as the button.
        var head = Card().GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Text == "To do");
        var words = head.TranslatePoint(new Point(head.Bounds.Width + 60, 8), bar)!.Value;
        bar.MouseDown(words, Avalonia.Input.MouseButton.Left);
        bar.MouseUp(words, Avalonia.Input.MouseButton.Left);
        Settle();
        Assert.That(list.IsFolded, Is.True);
        Press("Show the to-do list");

        // A tip is under the list, as wide as it, and covers nothing.
        TipLine Tip() => PartsOf(bar).OfType<TipLine>().Single();
        state.Idea = Benson.Core.State.Tip.Ramble;
        Settle();
        Assert.That(Tip().IsVisible, Is.False, "only while Benson works");
        state.Phase = JarvisPhase.Acting;
        Settle();
        Assert.That((Tip().IsVisible, Tip().Bounds.Width), Is.EqualTo((true, Card().Bounds.Width)));
        Assert.That(Tip().GetLogicalDescendants().OfType<TextBlock>().Single().Inlines!.Text, Does.StartWith("Tip: Say"), "it says what it is");
        double top = Card().TranslatePoint(default, bar)!.Value.Y, end = top + Card().Bounds.Height;
        Assert.That(Tip().TranslatePoint(default, bar)!.Value.Y, Is.EqualTo(end + 6).Within(0.5));
        list.Fold();
        Settle();
        Assert.That(Card().TranslatePoint(default, bar)!.Value.Y, Is.EqualTo(top).Within(0.5), "the list does not jump");
        Assert.That(Tip().TranslatePoint(default, bar)!.Value.Y, Is.EqualTo(top + Card().Bounds.Height + 6).Within(0.5), "under the folded line");
        list.Fold(false);
        state.PendingConfirmation = new PendingConfirmation("Delete the file", "It goes for good", string.Empty);
        Settle();
        Assert.That(Tip().IsVisible, Is.False, "a question comes first");
        state.PendingConfirmation = null;
        state.Phase = JarvisPhase.Acting;
        Settle();
        Assert.That(Tip().IsVisible, Is.True);
        var close = Tip().GetLogicalDescendants().OfType<Border>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Close the tip");
        var at = close.TranslatePoint(new Point(11, 10), bar)!.Value;
        bar.MouseDown(at, Avalonia.Input.MouseButton.Left);
        bar.MouseUp(at, Avalonia.Input.MouseButton.Left);
        Settle();
        Assert.That((state.Idea, Tip().IsVisible), Is.EqualTo(((Benson.Core.State.Tip?)null, false)));
        state.Phase = JarvisPhase.Sleeping;
        Settle();

        state.PendingConfirmation = new PendingConfirmation("Delete the file", "It goes for good", string.Empty);
        Settle();
        Assert.That(Card().IsVisible, Is.False, "a question has the place for itself");
        state.PendingConfirmation = null;
        bar.EnterTypingMode();
        Settle();
        Assert.That((Card().IsVisible, Card().Width), Is.EqualTo((true, 456.0)), "as wide as the bar");
        bar.ExitTypingMode(restoreFocus: false);
        Settle();
        list.Hide();
        Settle();
        Assert.That(Card().IsVisible, Is.False);
        Assert.That(Ready().CornerRadius, Is.EqualTo(new CornerRadius(18)));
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
                Save("tip", s => { s.Phase = JarvisPhase.Acting; s.LiveStatusText = "Clicking"; s.Idea = Benson.Core.State.Tip.Ramble; });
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
