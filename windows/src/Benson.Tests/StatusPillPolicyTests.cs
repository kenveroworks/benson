using Benson.Core.Brain;
using Benson.Core.Models;
using Benson.Core.Security;
using Benson.Core.State;
using NUnit.Framework;

namespace Benson.Tests;

[TestFixture]
public sealed class StatusPillPolicyTests
{
    [Test]
    public void ResolvedStatusTitle_EnforcesFixedVocabularyAndPrioritizesPauseAndError()
    {
        // Known target allowed with "Opening".
        Assert.That(
            StatusPillPolicy.ResolvedStatusTitle(
                JarvisPhase.Acting, "Opening", false, null, false, null, liveStatusTarget: "YouTube"),
            Is.EqualTo("Opening YouTube"));
        Assert.That(
            StatusPillPolicy.ResolvedStatusTitle(
                JarvisPhase.Acting, "Clicking", false, null, false, null, liveStatusTarget: "YouTube"),
            Is.EqualTo("Clicking"));

        // Arbitrary transcript text is never echoed in the pill.
        Assert.That(
            StatusPillPolicy.ResolvedStatusTitle(
                JarvisPhase.Acting, "Opening my secret bank account", false, null, false, null),
            Is.EqualTo("Working"));

        // Invalid characters in target are rejected cleanly.
        Assert.That(StatusPillPolicy.SanitizedPillTarget("https://evil.test?x=1"), Is.Null);
        Assert.That(StatusPillPolicy.SanitizedPillTarget("a"), Is.Null);
        Assert.That(StatusPillPolicy.SanitizedPillTarget("Google Chrome"), Is.EqualTo("Google Chrome"));

        // Paused by user takeover owns the pill.
        Assert.That(
            StatusPillPolicy.ResolvedStatusTitle(
                JarvisPhase.Paused, "Working", false, null, false, null, pausedByUserTakeover: true),
            Is.EqualTo(PausePolicy.PausedStatusLabel));
        Assert.That(
            StatusPillPolicy.ResolvedStatusTitle(
                JarvisPhase.Sleeping, "", false, null, false, null, pausedByUserTakeover: true),
            Is.EqualTo(PausePolicy.PausedStatusLabel));

        // Error label owns the pill in Sleeping/Error phases.
        Assert.That(
            StatusPillPolicy.ResolvedStatusTitle(
                JarvisPhase.Sleeping, "", false, null, false, null, errorLabel: "API key rejected"),
            Is.EqualTo("API key rejected"));
    }

    [Test]
    public void TheWaveStandsInPlaceOfTheWordListeningFromTheStart()
    {
        var state = new AppState(new InMemorySecretStore(), settingsPath: Path.Combine(Path.GetTempPath(), $"benson-{Guid.NewGuid():N}.json")) { Phase = JarvisPhase.Listening };
        Assert.That(state.LiveCaption.HasText, Is.False);
        Assert.That(StatusPillPolicy.ShowsWave(state), Is.True, "nothing was said yet");
        state.ScreenRecordingCountdown = 3;
        Assert.That(StatusPillPolicy.ShowsWave(state), Is.False, "the countdown stays readable");
        state.ScreenRecordingCountdown = null;
        foreach (var phase in new[] { JarvisPhase.Sleeping, JarvisPhase.Thinking, JarvisPhase.Acting, JarvisPhase.Confirming, JarvisPhase.Paused })
        {
            state.Phase = phase;
            Assert.That(StatusPillPolicy.ShowsWave(state), Is.False, phase.ToString());
        }
    }

    /// <summary>The bar says so while the effort is higher than the user's setting, and only then.</summary>
    [Test]
    public void TheBarSaysWhenBensonThinksHarder()
    {
        static string Title(JarvisPhase phase, string live) => StatusPillPolicy.ResolvedStatusTitle(phase, live, false, null, false, null);
        Assert.That(Title(JarvisPhase.Thinking, "Checking screen"), Is.EqualTo("Thinking"));
        Assert.That(Title(JarvisPhase.Thinking, StatusPillPolicy.ThinkingHarderLabel), Is.EqualTo("Thinking harder"));
        Assert.That(Title(JarvisPhase.Listening, StatusPillPolicy.ThinkingHarderLabel), Is.EqualTo("Listening"));
        Assert.That(TurnReasoningPolicy.ThinksHarderInTrouble(ReasoningEffortLevel.Low), Is.True);
        Assert.That(TurnReasoningPolicy.ThinksHarderInTrouble(ReasoningEffortLevel.Medium), Is.False);
        Assert.That(TurnReasoningPolicy.ThinksHarderInTrouble(ReasoningEffortLevel.Max), Is.False);
    }

    /// <summary>The name the command gave goes with the first "Opening", and with nothing after it.</summary>
    [Test]
    public void OpeningSaysWhat_Once()
    {
        using var folder = new NameCheckTests.TempFolder();
        var state = folder.NewState(new InMemorySecretStore());
        string Title() => StatusPillPolicy.ResolvedStatusTitle(state.Phase, state.LiveStatusText, false, null, false, null, state.LiveStatusTarget);

        state.NoteStatusTarget("open YouTube");
        state.Phase = JarvisPhase.Thinking;
        state.LiveStatusText = "Thinking";
        Assert.That(state.LiveStatusTarget, Is.Empty);
        state.Phase = JarvisPhase.Acting;
        state.LiveStatusText = "Opening";
        Assert.That(Title(), Is.EqualTo("Opening YouTube"));
        state.LiveStatusText = "Clicking";
        Assert.That(Title(), Is.EqualTo("Clicking"));
        state.LiveStatusText = "Opening";
        Assert.That(Title(), Is.EqualTo("Opening"));

        state.NoteStatusTarget("open Slack");
        state.LiveStatusText = "Clicking";
        state.LiveStatusText = "Opening";
        Assert.That(Title(), Is.EqualTo("Opening Slack"));
        state.Phase = JarvisPhase.Sleeping;
        Assert.That(state.LiveStatusTarget, Is.Empty);

        state.NoteStatusTarget("open my secret project");
        state.Phase = JarvisPhase.Acting;
        state.LiveStatusText = "Clicking";
        state.LiveStatusText = "Opening";
        Assert.That(Title(), Is.EqualTo("Opening"), "only names from Benson's own table");
    }

    [Test]
    public void AuditFix_ErrorAndPausedStatesAlwaysTakePriorityOverUndoChipAndOpenMicIndicator()
    {
        // Normal sleeping state with undo available shows Undo chip only.
        Assert.That(
            StatusPillPolicy.ShowsUndoChipOnly(
                JarvisPhase.Sleeping,
                canUndoLastTask: true,
                hasPendingConfirmation: false,
                isScreenRecording: false,
                recordingCountdown: null,
                isGuideActive: false,
                errorPillLabel: null,
                pausedByUserTakeover: false),
            Is.True);

        // Audit fix: Error pill ALWAYS suppresses Undo chip!
        Assert.That(
            StatusPillPolicy.ShowsUndoChipOnly(
                JarvisPhase.Sleeping,
                canUndoLastTask: true,
                hasPendingConfirmation: false,
                isScreenRecording: false,
                recordingCountdown: null,
                isGuideActive: false,
                errorPillLabel: "Connection failed",
                pausedByUserTakeover: false),
            Is.False);

        // Audit fix: Paused by user takeover ALWAYS suppresses Undo chip!
        Assert.That(
            StatusPillPolicy.ShowsUndoChipOnly(
                JarvisPhase.Sleeping,
                canUndoLastTask: true,
                hasPendingConfirmation: false,
                isScreenRecording: false,
                recordingCountdown: null,
                isGuideActive: false,
                errorPillLabel: null,
                pausedByUserTakeover: true),
            Is.False);

        // Audit fix: Error pill and user-takeover pause BOTH block open-mic indicator via HasBlockingPillContent!
        bool blockedByError = StatusPillPolicy.HasBlockingPillContent(
            JarvisPhase.Sleeping,
            hasPendingConfirmation: false,
            isScreenRecording: false,
            recordingCountdown: null,
            canUndoLastTask: false,
            errorPillLabel: "Rate limited",
            pausedByUserTakeover: false,
            isGuideActive: false);
        Assert.That(blockedByError, Is.True);
        Assert.That(
            StatusPillPolicy.ShowsOpenMicIndicator(
                JarvisPhase.Sleeping, isSessionAwake: true, isListeningEnabled: true, isPausedForLock: false, hasOtherPillContent: blockedByError),
            Is.False);

        bool blockedByPause = StatusPillPolicy.HasBlockingPillContent(
            JarvisPhase.Sleeping,
            hasPendingConfirmation: false,
            isScreenRecording: false,
            recordingCountdown: null,
            canUndoLastTask: false,
            errorPillLabel: null,
            pausedByUserTakeover: true,
            isGuideActive: false);
        Assert.That(blockedByPause, Is.True);
        Assert.That(
            StatusPillPolicy.ShowsOpenMicIndicator(
                JarvisPhase.Sleeping, isSessionAwake: true, isListeningEnabled: true, isPausedForLock: false, hasOtherPillContent: blockedByPause),
            Is.False);

        // Open-mic indicator shows when sleeping, awake, listening, unlocked, and no blocking content.
        Assert.That(
            StatusPillPolicy.ShowsOpenMicIndicator(
                JarvisPhase.Sleeping, isSessionAwake: true, isListeningEnabled: true, isPausedForLock: false, hasOtherPillContent: false),
            Is.True);
        Assert.That(
            StatusPillPolicy.ShowsOpenMicIndicator(
                JarvisPhase.Sleeping, isSessionAwake: true, isListeningEnabled: true, isPausedForLock: true, hasOtherPillContent: false),
            Is.False);
    }

    [TestCase(true, true, false, UnifiedBarDisplayMode.Ready)]
    [TestCase(true, true, true, UnifiedBarDisplayMode.ReadyOpenMic)]
    [TestCase(false, true, false, UnifiedBarDisplayMode.Hidden)]
    [TestCase(false, true, true, UnifiedBarDisplayMode.ReadyOpenMic)]
    [TestCase(true, false, false, UnifiedBarDisplayMode.Hidden)]
    [TestCase(true, false, true, UnifiedBarDisplayMode.Hidden)]
    public void OffIsOff_TheIdleBarGoesToo(bool always, bool listening, bool awake, UnifiedBarDisplayMode expected) =>
        Assert.That(IdleBar(always, listening, awake), Is.EqualTo(expected));

    /// <summary>Whoever asks for the list sees it, also while Benson is off or with a bar that only comes when there is something to do.</summary>
    [Test]
    public void TheListTheUserAskedForKeepsTheBar()
    {
        Assert.That(IdleBar(listening: false, list: true), Is.EqualTo(UnifiedBarDisplayMode.Ready));
        Assert.That(IdleBar(always: false, list: true), Is.EqualTo(UnifiedBarDisplayMode.Ready));
        Assert.That(IdleBar(awake: true, list: true), Is.EqualTo(UnifiedBarDisplayMode.ReadyOpenMic), "the microphone is open as before");
    }

    /// <summary>Off, you can still type or hold the talk key, and then the bar is there.</summary>
    [Test]
    public void WhileOffTheBarStillShowsWhatGoesOn()
    {
        Assert.That(IdleBar(listening: false, phase: JarvisPhase.Thinking), Is.EqualTo(UnifiedBarDisplayMode.Working));
        Assert.That(IdleBar(listening: false, typing: true), Is.EqualTo(UnifiedBarDisplayMode.Typing));
        Assert.That(IdleBar(listening: false, error: "Offline"), Is.EqualTo(UnifiedBarDisplayMode.Working));
    }

    private static UnifiedBarDisplayMode IdleBar(
        bool always = true, bool listening = true, bool awake = false, JarvisPhase phase = JarvisPhase.Sleeping, bool typing = false, string? error = null,
        bool muted = false, string? note = null, bool list = false) =>
        StatusPillPolicy.ResolveUnifiedBarMode(
            phase: phase, isTypingMode: typing, hasRunningTask: false, alwaysShowCommandBar: always, isSessionAwake: awake, isListeningEnabled: listening,
            isPausedForLock: false, hasPendingConfirmation: false, isScreenRecording: false, recordingCountdown: null, canUndoLastTask: false,
            errorPillLabel: error, pausedByUserTakeover: false, isGuideActive: false, isMuted: muted, note: note, isListAskedFor: list);

    [Test]
    public void MutedTheBarStays_AndOffSaysSoFirst()
    {
        Assert.That(IdleBar(listening: false, note: "Off"), Is.EqualTo(UnifiedBarDisplayMode.Ready), "it goes after it has said so");
        Assert.That(IdleBar(always: false, awake: true, muted: true), Is.EqualTo(UnifiedBarDisplayMode.Ready));
        Assert.That(IdleBar(awake: true, muted: true), Is.EqualTo(UnifiedBarDisplayMode.Ready), "the microphone is not open");
        Assert.That(IdleBar(muted: true, phase: JarvisPhase.Acting), Is.EqualTo(UnifiedBarDisplayMode.Working));

        Assert.That(StatusPillPolicy.ReadyText("Benson", isMuted: false, note: null), Is.EqualTo("Ask Benson\u2026"));
        Assert.That(StatusPillPolicy.ReadyText("Nova", isMuted: true, note: null), Is.EqualTo("Muted. Click to type\u2026"));
        Assert.That(StatusPillPolicy.ReadyText("Nova", isMuted: true, note: "Off"), Is.EqualTo("Off"));
        Assert.That(StatusPillPolicy.MicrophoneHint(isOpenMic: false, isMuted: true, isListeningEnabled: true, isPausedForLock: false), Is.EqualTo("The microphone is muted. Click to turn it on."));
    }

    [Test]
    public void KnownTargetInCommand_AndPlacementGeometry_WorkAcrossMonitors()
    {
        Assert.That(StatusPillPolicy.KnownTargetInCommand("open YouTube"), Is.EqualTo("YouTube"));
        Assert.That(StatusPillPolicy.KnownTargetInCommand("please open Slack and check unread"), Is.EqualTo("Slack"));
        Assert.That(StatusPillPolicy.KnownTargetInCommand("open my secret project"), Is.Null);
        Assert.That(StatusPillPolicy.KnownTargetInCommand("if I say open YouTube it opens it"), Is.Null);

        Assert.That(StatusPillPolicy.ParsePlacement("topLeft"), Is.EqualTo(StatusPillPlacement.TopLeft));
        Assert.That(StatusPillPolicy.ParsePlacement("top_right"), Is.EqualTo(StatusPillPlacement.TopRight));
        Assert.That(StatusPillPolicy.ParsePlacement("anything"), Is.EqualTo(StatusPillPlacement.TopCenter));
        Assert.That(StatusPillPolicy.ToWireValue(StatusPillPlacement.TopLeft), Is.EqualTo("topLeft"));
        Assert.That(StatusPillPolicy.ToWireValue(StatusPillPlacement.TopCenter), Is.EqualTo("topCenter"));
        Assert.That(StatusPillPolicy.ToWireValue(StatusPillPlacement.TopRight), Is.EqualTo("topRight"));

        var primary = new RectD(0, 0, 1920, 1080);
        var secondary = new RectD(1920, 0, 2560, 1440);
        Assert.That(StatusPillPolicy.PanelOriginX(StatusPillPlacement.TopLeft, primary, 200, margin: 10), Is.EqualTo(10.0));
        Assert.That(StatusPillPolicy.PanelOriginX(StatusPillPlacement.TopCenter, primary, 200), Is.EqualTo(860.0));
        Assert.That(StatusPillPolicy.PanelOriginX(StatusPillPlacement.TopRight, primary, 200, margin: 10), Is.EqualTo(1710.0));

        Assert.That(StatusPillPolicy.PlacementForCenterX(200, primary), Is.EqualTo(StatusPillPlacement.TopLeft));
        Assert.That(StatusPillPolicy.PlacementForCenterX(960, primary), Is.EqualTo(StatusPillPlacement.TopCenter));
        Assert.That(StatusPillPolicy.PlacementForCenterX(1700, primary), Is.EqualTo(StatusPillPlacement.TopRight));

        var chosen = StatusPillPolicy.ScreenFrameInUse(new PointD(2200, 300), [primary, secondary]);
        Assert.That(chosen, Is.EqualTo(secondary));
        var fallback = StatusPillPolicy.ScreenFrameInUse(new PointD(-500, -500), [primary, secondary]);
        Assert.That(fallback, Is.EqualTo(primary));
    }
}
