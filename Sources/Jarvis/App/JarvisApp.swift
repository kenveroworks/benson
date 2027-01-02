import AppKit
import AVFoundation
import Combine
import SwiftUI

public extension Notification.Name {
    static let bensonSettingsPopoverClosed = Notification.Name("com.kenveroworks.benson.settingsPopoverClosed")
    static let bensonOpenSettingsPopover = Notification.Name("com.kenveroworks.benson.openSettingsPopover")
}

@MainActor
public final class JarvisAppDelegate: NSObject, NSApplicationDelegate, NSPopoverDelegate {
    private var statusItem: NSStatusItem?
    private var popover: NSPopover?
    private var cancellables: Set<AnyCancellable> = []
    private var memTimer: Task<Void, Never>?
    private var appBeforePopover: NSRunningApplication?
    private var parakeetUnloadTask: Task<Void, Never>?
    private var liveBufferStopTask: Task<Void, Never>?
    private var liveBufferRecheckTask: Task<Void, Never>?
    private var updateCheckTask: Task<Void, Never>?
    private var updateQuestionTask: Task<Void, Never>?
    private var isQuitting = false
    private var lockObservers: [NSObjectProtocol] = []
    private var wasListeningBeforeLock = false
    private var unlockResumeRetryTask: Task<Void, Never>?

    /// Only a relaunch for an update can be refused here, when Benson became busy just as it was asked for.
    public func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        AppUpdater.shared.mayQuitNow(userAsked: isQuitting) ? .terminateNow : .terminateCancel
    }

    public func applicationWillTerminate(_ notification: Notification) {
        BrowserBridge.shared.stop()
        // A relaunch for an update comes straight here, without `quitApp`.
        AppState.shared.flushLogsNow()
        ConversationMemory.shared.saveNow()
        // An app that ends the usual way waits for macOS's audio service, and here that does not answer.
        if WakeAndSTTManager.shared.microphone.isUnanswered { _exit(0) }
    }

    public func applicationDidFinishLaunching(_ notification: Notification) {
        let state = AppState.shared
        JarvisOrchestrator.shared.recallEarlierConversation()
        LocalScheduler.shared.begin(
            mustWait: { JarvisOrchestrator.shared.mustWait($0) },
            onDue: { JarvisOrchestrator.shared.scheduledItemIsDue($0, late: $1) }
        )
        DispatchQueue.global(qos: .utility).async {
            SettingsMigration.removeRetiredFiles()
            // The browser extension's local socket, and its host registered with each Chromium browser.
            BrowserBridge.shared.start()
        }
        if state.providerChoice == .openRouter {
            // Public lists behind Benson's per-model OpenRouter routing; requests never wait for them.
            OpenRouterPrivacyStore.shared.refreshIfStale()
        }
        Task { await ChatGPTSession.shared.startKeepingFresh() }

        setupMenuBarAndPopover()
        HUDOverlayController.shared.start(appState: state)
        HUDOverlayController.shared.onReplyHoverChanged = { paused in
            AppState.shared.setReplyHoverPaused(paused)
        }
        StatusPillController.shared.start(appState: state)
        EveryDesktop.start()
        RestingTypeBarController.shared.start(appState: state)
        ImageWindow.shared.start(appState: state)
        NoteWindow.shared.start(appState: state)
        NotesDesk.shared.watchCalls()
        PhoneRemote.shared.start()
        SpokenLanguage.shared.resume()
        SpokenLanguage.shared.offerOnce()

        WakeAndSTTManager.shared.onCommandReady = { command, fromOpenSession in
            if JarvisOrchestrator.shared.leavesToLive(command, fromOpenSession: fromOpenSession) { return }
            JarvisOrchestrator.shared.handleUserCommand(command, fromOpenSession: fromOpenSession)
        }
        WakeAndSTTManager.shared.onSteeringNote = { note, fromOpenSession, isMaybeForOthers in
            if JarvisOrchestrator.shared.leavesToLive(note, fromOpenSession: fromOpenSession) { return }
            JarvisOrchestrator.shared.injectSteeringNote(note, fromOpenSession: fromOpenSession, isMaybeForOthers: isMaybeForOthers)
        }
        WakeAndSTTManager.shared.onSpeculativeTarget = { target in
            JarvisOrchestrator.shared.handleSpeculativeTarget(target)
        }
        EarlyOpener.shared.named = { words, apps in EarlyArranger.shared.heard(words, apps: apps) }
        EarlyOpener.shared.isForSomebodyElse = { WakeAndSTTManager.shared.isHearingSomebodyElse }
        WakeAndSTTManager.shared.onSpeculativeDraftReady = { draft, fromOpenSession in
            JarvisOrchestrator.shared.startSpeculativeDraft(draft, fromOpenSession: fromOpenSession)
        }
        WakeAndSTTManager.shared.onSpeculativeDraftCancelled = {
            JarvisOrchestrator.shared.cancelSpeculativeDraft()
        }
        OwnWindows.watch()
        WakeAndSTTManager.shared.onSpeechOnset = {
            OwnWindows.giveScreenBack()
            JarvisOrchestrator.shared.prewarmActiveProvider()
        }
        WakeAndSTTManager.shared.onPerceptionWarmup = { partialCommand in
            JarvisOrchestrator.shared.warmTurn1Perception(partialCommand: partialCommand)
        }
        WakeAndSTTManager.shared.onLiveDictationStart = { targetBox in
            JarvisOrchestrator.shared.startLiveDictation(targetBox: targetBox)
        }
        WakeAndSTTManager.shared.onLiveDictationDelta = { delta in
            JarvisOrchestrator.shared.appendLiveDictationDelta(delta)
        }
        WakeAndSTTManager.shared.onLiveDictationEnd = {
            JarvisOrchestrator.shared.finishLiveDictation()
        }
        WakeAndSTTManager.shared.onLiveScroll = { step in
            JarvisOrchestrator.shared.performLiveScroll(step)
        }
        WakeAndSTTManager.shared.onEmergencyStop = {
            JarvisOrchestrator.shared.emergencyStop(reason: "Voice STOP received.")
        }
        WakeAndSTTManager.shared.onQuickUndo = {
            JarvisOrchestrator.shared.undoLastTask()
        }
        WakeAndSTTManager.shared.onSleepListening = {
            JarvisOrchestrator.shared.sleepListening()
        }
        WakeAndSTTManager.shared.onConfirmationDecision = { approved in
            SafetyGate.shared.answer(approved: approved)
        }
        WakeAndSTTManager.shared.onMessageAnswer = { answer, mayMeanYes in
            JarvisOrchestrator.shared.takeMessageAnswer(answer, mayMeanYes: mayMeanYes)
        }
        WakeAndSTTManager.shared.onCardWords = { said, soundsLikeNo in
            JarvisOrchestrator.shared.takeCardWords(said, soundsLikeNo: soundsLikeNo)
        }
        WakeAndSTTManager.shared.onSmartDictationReady = { cleaned in
            JarvisOrchestrator.shared.handleSmartDictation(cleaned)
        }
        WakeAndSTTManager.shared.onListeningVoiceLevel = { level in
            VoiceMeterState.shared.update(level)
        }

        Self.wireHardwareCallbacks()
        InputInjector.shared.updateHotkeys(state.hotkeys, pushToTalk: state.pushToTalkTrigger)
        InputInjector.shared.startHardwareMonitor()
        // Smart speech detection is always on (basic detection covers the gap until it is downloaded).
        SileroVADController.shared.setEnabled(true)
        // Smart Turn ships with the app and is always on (it only ever lets Benson commit sooner).
        SmartTurnController.shared.setEnabled(true)
        SmartTurnController.removeLegacyDownloadIfBundled()

        SpeakerVerifierController.shared.onStateChanged = {
            let verifier = SpeakerVerifierController.shared
            let appState = AppState.shared
            appState.isSpeakerModelInstalled = verifier.isModelInstalled
            appState.isSpeakerEnrolled = verifier.isEnrolled
            appState.voiceIDRecordings = verifier.recordingCount(deviceID: SpeakerVerifierController.currentDefaultInputDeviceUID())
            appState.isSpeakerDownloading = verifier.isDownloading
            appState.speakerStatusNote = verifier.statusNote
        }
        SpeakerVerifierController.shared.setEnabled(state.useSpeakerVerification)
        SpeakerVerifierController.shared.prepareToTellVoices()

        SpeechEnhancerController.shared.onStateChanged = {
            let enhancer = SpeechEnhancerController.shared
            let appState = AppState.shared
            appState.isEnhancerModelInstalled = enhancer.isModelInstalled
            appState.isEnhancerDownloading = enhancer.isDownloading
            appState.enhancerStatusNote = enhancer.statusNote
        }
        SpeechEnhancerController.shared.setEnabled(state.useSpeechEnhancement)

        // OpenAI's WebSocket transport is a developer experiment with no switch:
        // `defaults write com.kenveroworks.benson jarvis.useOpenAIWebSocket -bool YES`.
        OpenAIClient.shared.useWebSocketMode = UserDefaults.standard.bool(forKey: "jarvis.useOpenAIWebSocket")
        // A bank or password manager site in the front browser tab hides that browser like a hidden app.
        SensitiveSiteGuard.shared.startMonitoring()
        // Protected video goes black while the screen is captured: no captures while it plays.
        ProtectedPlayback.shared.startMonitoring()

        Task {
            state.permissions.accessibility = AccessibilityEngine.shared.isTrusted(prompt: false)
            state.permissions.screenRecording = ScreenVisionEngine.shared.hasScreenRecordingPermission()
            state.refreshMemoryUsage()

            let needsSetup = Self.needsSetup(
                providerChoice: state.providerChoice,
                hasAnthropicKey: state.hasAnthropicKey,
                hasOpenAIKey: state.hasOpenAIKey,
                hasCustomKey: state.hasCustomKey,
                hasOpenRouterKey: state.hasOpenRouterKey,
                hasPro: state.hasPro,
                hasChatGPTSignIn: state.hasChatGPTSignIn,
                hasDeepSeekKey: state.hasDeepSeekKey,
                hasGeminiKey: state.hasGeminiKey,
                customBaseURL: state.customBaseURL,
                customModelID: state.customModelID,
                hasAccessibility: state.permissions.accessibility,
                hasScreenRecording: state.permissions.screenRecording
            )
            let needsVoicePack = OnboardingWindowController.needsVoicePack(
                sttMode: state.sttMode,
                isParakeetInstalled: state.isParakeetInstalled,
                isSileroVADInstalled: state.isSileroVADInstalled
            )
            let startStep = OnboardingWindowController.autoPresentStep(
                hasCompletedOnboarding: state.hasCompletedOnboarding,
                needsSetup: needsSetup,
                needsVoicePack: needsVoicePack
            )
            // Setup from its first page explains the microphone and asks for it there, not over its first window.
            if startStep != 0 || AVCaptureDevice.authorizationStatus(for: .audio) != .notDetermined {
                // Skips Speech Recognition prompt when Earlybird is on disk (.earlybird/.parakeet)
                // and starts listening once required audio permissions are granted.
                _ = await WakeAndSTTManager.shared.requestPermissions()
            }
            if let startStep {
                try? await Task.sleep(nanoseconds: 250_000_000)
                OnboardingWindowController.shared.show(startStep: startStep)
            } else {
                if !state.hasCompletedOnboarding && !needsSetup && !needsVoicePack {
                    state.hasCompletedOnboarding = true
                }
                if needsSetup {
                    try? await Task.sleep(nanoseconds: 250_000_000)
                    self.showPopover()
                }
            }
            // Setup does not wait for the voice pack; a download it started finishes in the background.
            OnboardingWindowController.resumeBackgroundVoicePackIfNeeded(state)
            // An English speaker with only Ultra on disk gets v2 in the background (Ultra stands in meanwhile).
            if state.hasCompletedOnboarding {
                ParakeetLocalSTT.shared.upgradeToPlannedModelIfNeeded()
            }
        }

        state.$isParakeetDownloading
            .combineLatest(state.$isParakeetInstalled, state.$isSileroVADDownloading, state.$isSileroVADInstalled)
            .receive(on: RunLoop.main)
            .sink { _, _, _, _ in
                OnboardingWindowController.shared.trackBackgroundVoicePack(AppState.shared)
            }
            .store(in: &cancellables)

        state.$phase
            .combineLatest(state.$isWakeListeningEnabled, state.$isSessionAwake, state.$activeWatcherSummary)
            .receive(on: RunLoop.main)
            .sink { [weak self] _, _, _, _ in
                self?.refreshMenuBarAppearance()
            }
            .store(in: &cancellables)

        // The menu bar also reflects things that used to be invisible: a mic that will not start,
        // the last error, an available update, and listening paused while the Mac is locked.
        state.$micFailureNote
            .combineLatest(state.$lastErrorSummary, state.$availableUpdateTag, state.$isListeningPausedForLock.combineLatest(state.$isMuted, state.$wakeWord))
            .receive(on: RunLoop.main)
            .sink { [weak self] _, _, _, _ in
                self?.refreshMenuBarAppearance()
            }
            .store(in: &cancellables)

        // Voice pack download progress, refreshed at most once a second.
        state.$isParakeetDownloading
            .combineLatest(state.$parakeetDownloadFraction)
            .throttle(for: .seconds(1), scheduler: RunLoop.main, latest: true)
            .sink { [weak self] _, _ in
                self?.refreshMenuBarAppearance()
            }
            .store(in: &cancellables)

        // The keyboard confirm (Control+Option+Return) exists only while a confirmation is pending.
        state.$pendingConfirmation
            .map { $0 != nil }
            .removeDuplicates()
            .receive(on: RunLoop.main)
            .sink { pending in
                InputInjector.shared.setConfirmationHotkeysActive(pending)
            }
            .store(in: &cancellables)

        // A changed microphone preference restarts capture on the chosen device.
        state.$preferredInputDeviceUID
            .dropFirst()
            .removeDuplicates()
            .receive(on: RunLoop.main)
            .sink { _ in
                WakeAndSTTManager.shared.applyInputDevicePreferenceChange()
            }
            .store(in: &cancellables)

        installLockAndPowerObservers()

        NotificationCenter.default.publisher(for: .bensonOpenSettingsPopover)
            .receive(on: RunLoop.main)
            .sink { [weak self] _ in
                self?.openSettingsFromExternal()
            }
            .store(in: &cancellables)

        // The live screen stream (2 FPS, 12 FPS while acting) follows
        // `ScreenCaptureResidency`: running while Benson listens, thinks or acts; kept warm for at most 30 s while the
        // session is awake but idle (no background OCR); stopped the moment Benson goes dormant.
        state.$isSessionAwake
            .combineLatest(state.$phase, state.$excludedPrivacyApps)
            .receive(on: RunLoop.main)
            .sink { [weak self] isAwake, phase, _ in
                self?.syncLiveScreenBuffer(isAwake: isAwake, phase: phase, audioEar: AppState.shared.enableSystemAudioEar)
            }
            .store(in: &cancellables)

        // The stream stops by itself for protected video. Once that has stopped it runs again, if Benson is awake.
        NotificationCenter.default.publisher(for: ProtectedPlayback.didChange)
            .receive(on: RunLoop.main)
            .sink { [weak self] _ in
                let state = AppState.shared, isOn = ProtectedPlayback.shared.isOn
                // Not what plays, or where: people paste this log into public reports.
                state.appendLog(isOn ? "Screen captures off for protected video" : "Screen captures back on")
                if isOn { return }
                self?.syncLiveScreenBuffer(isAwake: state.isSessionAwake, phase: state.phase, audioEar: state.enableSystemAudioEar)
            }
            .store(in: &cancellables)

        // Opt-in CoreML wespeaker_v2 speaker verification (macOS 15+, off by default)
        state.$useSpeakerVerification
            .dropFirst()
            .removeDuplicates()
            .receive(on: RunLoop.main)
            .sink { enabled in
                SpeakerVerifierController.shared.setEnabled(enabled)
            }
            .store(in: &cancellables)

        // Opt-in CoreML LocalVQE acoustic echo cancellation (macOS 14.2+, off by default)
        state.$useSpeechEnhancement
            .dropFirst()
            .removeDuplicates()
            .receive(on: RunLoop.main)
            .sink { enabled in
                SpeechEnhancerController.shared.setEnabled(enabled)
            }
            .store(in: &cancellables)

        // C8 + C17b: Live configurable hotkeys & Push-to-Talk trigger
        state.$notchBarHotkey.map { _ in }
            .merge(with: state.$abortHotkey.map { _ in }, state.$onOffHotkey.map { _ in }, state.$muteHotkey.map { _ in },
                   state.$voiceIDHotkey.map { _ in }, state.$notesHotkey.map { _ in }, state.$pushToTalkTrigger.map { _ in })
            .receive(on: RunLoop.main)
            .sink {
                let state = AppState.shared
                InputInjector.shared.updateHotkeys(state.hotkeys, pushToTalk: state.pushToTalkTrigger)
            }
            .store(in: &cancellables)

        state.$isSpeakerEnrolled.map { _ in }
            .merge(with: state.$isSpeakerModelInstalled.map { _ in })
            .receive(on: RunLoop.main)
            .sink { InputInjector.shared.setVoiceIDKeyActive(VoiceIDSwitch.isReady) }
            .store(in: &cancellables)

        // The mute key is only taken from other apps while Benson is on.
        state.$phase.map { _ in }
            .merge(with: state.$isSessionAwake.map { _ in }, state.$isMuted.map { _ in }, state.$isWakeListeningEnabled.map { _ in },
                   state.$pendingConfirmation.map { _ in }, state.$isListeningPausedForLock.map { _ in })
            .receive(on: RunLoop.main)
            .sink { InputInjector.shared.setMuteKeyActive(OnOff.isOn(OnOff.situation)) }
            .store(in: &cancellables)

        state.$phase
            .combineLatest(state.$isSessionAwake, state.$isWakeListeningEnabled, state.$isListeningPausedForLock)
            .combineLatest(state.$isHoldingForVoice)
            .receive(on: RunLoop.main)
            .sink { now, isHolding in
                let (phase, isAwake, listeningEnabled, pausedForLock) = now
                if let isFast = ScreenCaptureResidency.isFast(phase) { ScreenVisionEngine.shared.setActingHighFPS(isFast) }
                let meterNeeded = (phase == .listening) || phase == .confirming || isHolding
                    || (isAwake && listeningEnabled && !pausedForLock && phase == .sleeping)
                WakeAndSTTManager.shared.setListeningMeterActive(meterNeeded)
                if !meterNeeded {
                    VoiceMeterState.shared.update(0)
                }
            }
            .store(in: &cancellables)

        // Auto-load local Parakeet onto the Apple Neural Engine on wake (Parakeet and hybrid Earlybird modes).
        // After the session sleeps it stays loaded for a few minutes so the next command does not wait
        // for a reload, then unloads (~45 MB idle RAM). In Low Power Mode or under thermal pressure it
        // unloads right away.
        state.$isSessionAwake
            .receive(on: RunLoop.main)
            .sink { [weak self] isAwake in
                self?.syncParakeetResidency(isAwake: isAwake, mode: AppState.shared.sttMode)
            }
            .store(in: &cancellables)

        state.$parakeetModelChoice
            .dropFirst()
            .removeDuplicates()
            .receive(on: RunLoop.main)
            .sink { choice in
                ParakeetLocalSTT.shared.selectModelChoice(choice)
            }
            .store(in: &cancellables)

        // Auto-clear HUD annotations when the user switches away from or quits the annotated app.
        let wsCenter = NSWorkspace.shared.notificationCenter
        PreviousApp.shared.cameToFront(NSWorkspace.shared.frontmostApplication)
        wsCenter.publisher(for: NSWorkspace.didActivateApplicationNotification)
            .receive(on: RunLoop.main)
            .sink { note in
                let app = note.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication
                PreviousApp.shared.cameToFront(app)
                InputClock.noteFrontChosen()
                AppState.shared.handleWorkspaceAppChanged(activePID: app?.processIdentifier)
            }
            .store(in: &cancellables)
        wsCenter.publisher(for: NSWorkspace.didTerminateApplicationNotification)
            .receive(on: RunLoop.main)
            .sink { note in
                let app = note.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication
                PreviousApp.shared.quit(app)
                AppState.shared.handleWorkspaceAppChanged(terminatedPID: app?.processIdentifier)
            }
            .store(in: &cancellables)

        // Someone who said yes gets new releases installed (`AppUpdater`). Everyone else gets a passive check shortly
        // after launch and then once an hour, which only shows a link. Neither sends anything about the user.
        state.$phase
            .combineLatest(state.$isSessionAwake)
            .sink { _, _ in AppUpdater.shared.noteActivity() }
            .store(in: &cancellables)
        // The card about an update never stands in the way of what the user does with Benson.
        state.$phase
            .combineLatest(state.$isSessionAwake, state.$replyText.map { $0 != nil }.removeDuplicates())
            .receive(on: RunLoop.main)
            .sink { phase, isAwake, isReplying in
                if phase != .sleeping || isAwake || isReplying { UpdateNews.shared.makeRoom() }
            }
            .store(in: &cancellables)
        state.$updatesAutomatically
            .dropFirst()
            .removeDuplicates()
            .receive(on: RunLoop.main)
            .sink { [weak self] on in
                // The switch and the question are the same choice, so moving the switch answers it.
                UpdateQuestion.markAsked()
                AppState.shared.availableUpdateTag = nil
                if on { UpdateNews.shared.isAutomaticNow() }
                AppUpdater.shared.switchChanged(to: on)
                if !AppUpdater.shared.isHandlingUpdates { self?.showUpdateLinkIfNewer() }
            }
            .store(in: &cancellables)
        updateCheckTask = Task { @MainActor [weak self] in
            try? await Task.sleep(nanoseconds: 2_000_000_000)
            guard !Task.isCancelled else { return }
            self?.saySomethingAfterAnUpdate()
            AppUpdater.shared.start(automatic: AppState.shared.updatesAutomatically, host: AppUpdater.Host(
                quietSecondsNeeded: { [weak self] in self.flatMap { UpdateInstallPolicy.quietSecondsNeeded($0.updateActivity()) } },
                isWorking: { KeyboardAbortPolicy.shouldAct(Self.currentActivity()) },
                statusChanged: { status in
                    AppState.shared.updateStatus = status
                    switch status {
                    case .downloading, .ready, .installing: AppState.shared.availableUpdateTag = nil
                    default: break
                    }
                    if case .ready(let version) = status { Task { await UpdateNews.shared.isReady(version) } }
                },
                showDownloadLink: { [weak self] in self?.showUpdateLinkIfNewer(evenWhileUpdating: true) },
                updateNowFailed: { [weak self] wasRefused in
                    UpdateNews.shared.updateFailed(wasRefused: wasRefused)
                    if !wasRefused { self?.showUpdateLinkIfNewer() }
                },
                log: { AppState.shared.appendLog($0) }
            ))
            self?.askAboutUpdatesOnce()
            while !Task.isCancelled {
                guard let self else { return }
                if !AppUpdater.shared.isHandlingUpdates {
                    self.showUpdateLinkIfNewer()
                }
                UpdateChecker.lastCheckedAt = Date()
                // Sleep in hour steps so a Mac that slept through the interval still checks soon after waking.
                while !Task.isCancelled,
                      !UpdateChecker.shouldCheck(now: Date(), lastCheckedAt: UpdateChecker.lastCheckedAt) {
                    try? await Task.sleep(nanoseconds: 3_600_000_000_000)
                }
            }
        }

        // macOS window restoration re-opens the SwiftUI `Settings` scene window at launch whenever
        // the app was last terminated with it visible (the saved state is keyed by bundle ID, so it
        // survives rebuilds and reinstalls, and force-quits preserve it indefinitely). Benson's
        // settings window is on-demand only (⌘, / quick menu) and is its own window
        // (`SettingsWindowController`), so dismiss any restored scene instance. Restoration can
        // complete slightly after didFinishLaunching, hence the second sweep.
        Task { @MainActor [weak self] in
            guard self != nil else { return }
            Self.dismissRestoredSettingsWindow()
            try? await Task.sleep(nanoseconds: 600_000_000)
            guard !Task.isCancelled else { return }
            Self.dismissRestoredSettingsWindow()
            // From now on ⌘, (the SwiftUI Settings scene) opens Benson's Settings window.
            SettingsWindowController.shared.allowsSceneRedirect = true
        }
    }

    /// "Benson is now on 0.9.3." once, after an update. Benson restarts by itself for one, so it says why.
    /// What this version brought, once: on a card, or in a few words for someone who saw the card before the update.
    private func saySomethingAfterAnUpdate() {
        guard let current = Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String else { return }
        let defaults = UserDefaults.standard, state = AppState.shared
        let isUpdate = UpdateHistory.isFirstRunAfterUpdate(
            current: current, lastRun: defaults.string(forKey: UpdateHistory.lastRunKey), setupDone: state.hasCompletedOnboarding
        )
        defaults.set(current, forKey: UpdateHistory.lastRunKey)
        let hasNews = UpdateNews.shared.hasStarted(as: current, isUpdate: isUpdate)
        UpdateNews.shared.askAboutModel()
        guard isUpdate else { return }
        state.updatedToVersion = current
        state.appendLog("Updated: now running \(current)")
        // Never over something else.
        guard !hasNews, state.phase == .sleeping, state.replyText == nil, state.pendingConfirmation == nil else { return }
        state.showReply(
            UpdateHistory.message(version: current), autoHideAfter: 8, speak: false, actionLabel: "What\u{2019}s new",
            action: { NSWorkspace.shared.open(UpdateChecker.releasesPageURL) }
        )
        // It is not an answer, so "say that again" must not bring it back.
        state.clearLastReply()
    }

    /// - Parameter evenWhileUpdating: for an updater that keeps failing. Otherwise the link stays away when the switch
    ///   was turned on while GitHub was being asked.
    private func showUpdateLinkIfNewer(evenWhileUpdating: Bool = false) {
        Task { @MainActor in
            guard let latest = await UpdateChecker.checkForUpdate(),
                  evenWhileUpdating || !AppUpdater.shared.isHandlingUpdates else { return }
            AppState.shared.availableUpdateTag = latest
            await UpdateNews.shared.isOut(latest)
        }
    }

    /// Asks someone who finished setup before Benson could update itself, at the first moment Benson does nothing else.
    /// New users are asked in setup.
    private func askAboutUpdatesOnce() {
        guard UpdateQuestion.isOpen else { return }
        updateQuestionTask = Task { @MainActor [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(5))
                guard !Task.isCancelled, let self, UpdateQuestion.isOpen else { return }
                let state = AppState.shared
                guard UpdateQuestion.shouldAskNow(
                    isOpen: true,
                    setupDone: state.hasCompletedOnboarding,
                    isIdle: UpdateInstallPolicy.isIdle(self.updateActivity()),
                    phase: state.phase,
                    isReplyVisible: state.replyText != nil
                ) else { continue }
                UpdateQuestionWindowController.shared.show()
                return
            }
        }
    }

    /// Everything that keeps an update from relaunching Benson (`UpdateInstallPolicy`).
    private func updateActivity() -> UpdateInstallPolicy.Activity {
        let state = AppState.shared
        return UpdateInstallPolicy.Activity(
            work: Self.currentActivity(),
            isSessionAwake: state.isSessionAwake,
            isWatching: state.activeWatcherSummary != nil,
            hasScheduledItems: LocalScheduler.shared.isDue(within: 900),
            isDownloading: Self.isDownloadingModels(state),
            isWindowInUse: popover?.isShown == true || SettingsWindowController.shared.isInUse
                || NSApp.windows.contains { $0.isVisible && $0.styleMask.contains(.titled) && !SettingsWindowController.shared.owns($0) },
            isSettingsLeftOpen: SettingsWindowController.shared.isVisible,
            hasConversation: state.sessionTurnCount > 0,
            isLocked: state.isListeningPausedForLock
        )
    }

    private static func isDownloadingModels(_ state: AppState) -> Bool {
        if state.isParakeetDownloading || state.isSileroVADDownloading { return true }
        if state.isSpeakerDownloading || state.isEnhancerDownloading { return true }
        return false
    }

    static func currentActivity() -> KeyboardAbortPolicy.Activity {
        let state = AppState.shared
        return KeyboardAbortPolicy.Activity(
            phase: state.phase,
            hasRunningTask: JarvisOrchestrator.shared.hasRunningTask,
            hasPendingConfirmation: state.pendingConfirmation != nil,
            isSpeaking: DarianTTSPlayer.shared.isSpeaking,
            isCommandBarVisible: NotchCommandBarController.shared.isVisible,
            isGuideActive: GuideModeController.shared.isActive,
            isRecording: state.isScreenRecording || (state.screenRecordingCountdown ?? 0) > 0,
            isReplyStreaming: state.isReplyStreaming
        )
    }

    /// Closes the SwiftUI Settings-scene window if macOS window restoration re-opened it at launch.
    /// The system tags every `Settings` scene window with this identifier (and the same
    /// frame-autosave name — visible as the `NSWindow Frame com_apple_SwiftUI_Settings_window`
    /// prefs key), so either match identifies it.
    static func dismissRestoredSettingsWindow() {
        let settingsWindowID = "com_apple_SwiftUI_Settings_window"
        for window in NSApp.windows
        where window.identifier?.rawValue == settingsWindowID || window.frameAutosaveName == settingsWindowID {
            window.isRestorable = false
            window.close()
        }
    }

    private func currentPopoverCGFrame() -> CGRect? {
        guard let win = popover?.contentViewController?.view.window,
              let primaryH = NSScreen.screens.first?.frame.height else {
            return nil
        }
        let f = win.frame
        return CGRect(x: f.origin.x, y: primaryH - f.origin.y - f.height, width: f.width, height: f.height)
    }

    public func popoverWillShow(_ notification: Notification) {
        PopoverMetricsState.shared.setPopoverVisible(true, cgFrame: currentPopoverCGFrame())
        AppState.shared.refreshMemoryUsage()
        memTimer?.cancel()
        memTimer = Task { @MainActor in
            while !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 3_000_000_000)
                guard !Task.isCancelled else { break }
                AppState.shared.refreshMemoryUsage()
            }
        }
    }

    public func popoverDidShow(_ notification: Notification) {
        PopoverMetricsState.shared.setPopoverVisible(true, cgFrame: currentPopoverCGFrame())
    }

    /// Pure check for whether the setup popover should open automatically on launch.
    /// Localhost custom endpoints (e.g. Ollama, LM Studio, MLX) with a non-empty model ID do not require an API key.
    public nonisolated static func needsSetup(
        providerChoice: LLMProviderChoice,
        hasAnthropicKey: Bool,
        hasOpenAIKey: Bool,
        hasCustomKey: Bool,
        hasOpenRouterKey: Bool = false,
        hasPro: Bool = false,
        hasChatGPTSignIn: Bool = false,
        hasDeepSeekKey: Bool = false,
        hasGeminiKey: Bool = false,
        customBaseURL: String,
        customModelID: String,
        hasAccessibility: Bool,
        hasScreenRecording: Bool
    ) -> Bool {
        let hasLocalCustomEndpoint: Bool = {
            guard providerChoice == .custom,
                  !customModelID.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
                  let endpoint = CustomOpenAIClient.resolvedEndpointURL(from: customBaseURL) else {
                return false
            }
            return CustomOpenAIClient.isLocalEndpoint(endpoint)
        }()
        let hasConfiguredProvider = switch providerChoice {
        case .openRouter: hasOpenRouterKey
        case .pro: hasPro
        case .chatGPT: hasChatGPTSignIn
        case .deepSeek: hasDeepSeekKey
        case .gemini: hasGeminiKey
        default: hasAnthropicKey || hasOpenAIKey || hasCustomKey || hasLocalCustomEndpoint
        }
        return !hasConfiguredProvider || !hasAccessibility || !hasScreenRecording
    }

    public func popoverDidClose(_ notification: Notification) {
        memTimer?.cancel()
        memTimer = nil
        PopoverMetricsState.shared.setPopoverVisible(false, cgFrame: nil)
        NotificationCenter.default.post(name: .bensonSettingsPopoverClosed, object: nil)
        Task { @MainActor in OwnWindows.giveScreenBack() }
    }

    private nonisolated static func wireHardwareCallbacks() {
        InputInjector.shared.onHotkeyRegistration = { use, hotkey, registered in
            DispatchQueue.main.async {
                let state = AppState.shared
                guard state.hotkey(for: use) == hotkey, state.failedHotkeys.contains(use) == registered else { return }
                if registered { state.failedHotkeys.remove(use) } else { state.failedHotkeys.insert(use) }
            }
        }
        InputInjector.shared.onOnOffHotkey = {
            Task { @MainActor in OnOff.onOffPressed() }
        }
        InputInjector.shared.onMuteHotkey = {
            Task { @MainActor in OnOff.mutePressed() }
        }
        InputInjector.shared.onVoiceIDHotkey = {
            Task { @MainActor in VoiceIDSwitch.keyPressed() }
        }
        InputInjector.shared.onNotesHotkey = {
            Task { @MainActor in await NotesDesk.shared.shortcutPressed() }
        }
        InputInjector.shared.onDoubleEscapeAbort = {
            Task { @MainActor in
                // Esc twice in another app must do nothing while Benson is idle (no chime, no hidden undo chip).
                guard KeyboardAbortPolicy.shouldAct(currentActivity()) else { return }
                NotchCommandBarController.shared.hide(restoreFocus: false)
                JarvisOrchestrator.shared.emergencyStop(reason: "Stopped via keyboard.")
            }
        }
        InputInjector.shared.onConfirmationHotkey = { approved in
            Task { @MainActor in
                guard AppState.shared.pendingConfirmation != nil else { return }
                if !approved {
                    SafetyGate.shared.answer(approved: false, with: "a key")
                    return
                }
                // Same 300 ms reading delay as the Confirm button, and never right after one of
                // Benson's own key events.
                let shownFor = SafetyGate.shared.confirmationStartedAt.map { Date().timeIntervalSince($0) }
                guard InputInjector.shouldAcceptConfirmHotkey(
                    now: CFAbsoluteTimeGetCurrent(),
                    lastSyntheticKeyAt: InputInjector.shared.lastSyntheticKeyEventAt,
                    secondsSinceCardAppeared: shownFor
                ) else { return }
                SafetyGate.shared.resolveConfirmation(approved: true)
            }
        }
        InputInjector.shared.onManualWakeHotkey = {
            Task { @MainActor in
                StatusPillController.shared.talkShortcutPressed()
            }
        }
        InputInjector.shared.onHumanMouseOverride = {
            Task { @MainActor in
                JarvisOrchestrator.shared.pauseForUserTakeover()
            }
        }
        InputInjector.shared.onCursorGlideFrame = { pt in
            Task { @MainActor in
                AppState.shared.moveAgentCursor(to: pt, clicked: false, autoHideAfter: 0.7)
            }
        }
        InputInjector.shared.onPushToTalkDown = {
            Task { @MainActor in
                WakeAndSTTManager.shared.beginPushToTalkCapture()
            }
        }
        InputInjector.shared.onPushToTalkUp = {
            Task { @MainActor in
                WakeAndSTTManager.shared.endPushToTalkCapture()
            }
        }
        InputInjector.shared.onUserClickObserved = { pt in
            Task { @MainActor in
                GuideModeController.shared.handleUserClick(at: pt)
            }
        }
    }

    public func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        showPopover()
        return true
    }

    // MARK: - Direct Menu-Bar Popover (No Intermediate Gray Menu)

    private func setupMenuBarAndPopover() {
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        item.isVisible = true
        if let button = item.button {
            button.target = self
            button.action = #selector(handleStatusBarClick(_:))
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
        }
        self.statusItem = item

        let pop = NSPopover()
        pop.behavior = .transient
        pop.animates = true
        pop.delegate = self
        let rootView = MenuBarPanelView(
            appState: AppState.shared,
            onOpenNotchBar: { [weak self] in
                let prior = self?.appBeforePopover
                self?.closePopover()
                NotchCommandBarController.shared.show(preferredPreviousApp: prior)
            },
            onOpenSettings: { [weak self] page in
                self?.openSettingsWindow(page: page)
            },
            onReveal: { [weak self] entry in
                self?.closePopover()
                SettingsWindowController.shared.show(entry)
            },
            onRerunSetup: { [weak self] in
                self?.closePopover()
                OnboardingWindowController.shared.show(startStep: 0)
            },
            onQuit: { [weak self] in
                self?.quitApp()
            }
        )
        let host = NSHostingController(rootView: rootView)
        // The panel sizes itself to its content (it grows for banners and the setup checklist).
        host.sizingOptions = [.preferredContentSize]
        pop.contentViewController = host
        self.popover = pop
        OwnWindows.popover = pop
        PopoverMetricsState.shared.onRequestCloseSettingsPopover = { [weak self] in
            self?.closePopoverAndYieldFocus()
        }
        PopoverMetricsState.shared.onRequestOpenSettingsPopover = { [weak self] in
            self?.openSettingsFromExternal()
        }
        PopoverMetricsState.shared.onRequestOpenSettingsWindow = { [weak self] page in
            self?.openSettingsWindow(page: page)
        }
        SettingsWindowController.shared.onRerunSetup = {
            OnboardingWindowController.shared.show(startStep: 0)
        }

        refreshMenuBarAppearance()
    }

    private func refreshMenuBarAppearance() {
        guard let button = statusItem?.button else { return }
        let state = AppState.shared
        let symbolName: String?
        switch state.phase {
        case .sleeping:
            if state.activeWatcherSummary != nil {
                symbolName = "eye.circle.fill"
            } else if state.micFailureNote != nil {
                symbolName = "mic.slash.circle.fill"
            } else if !state.isWakeListeningEnabled || state.isListeningPausedForLock || state.isMuted {
                symbolName = "waveform.slash"
            } else {
                symbolName = state.isSessionAwake ? "waveform.circle.fill" : nil
            }
        case .listening: symbolName = "mic.circle.fill"
        case .thinking: symbolName = "sparkles"
        case .acting: symbolName = "cursorarrow.click.2"
        case .confirming: symbolName = "exclamationmark.triangle.fill"
        case .error: symbolName = "xmark.circle.fill"
        }
        // At rest it is Benson's own mark; every other state has its symbol.
        let image = symbolName.map { NSImage(systemSymbolName: $0, accessibilityDescription: AssistantName.current) } ?? BensonMark.menuBarImage
        if let image {
            image.isTemplate = true
            button.image = image
            button.imagePosition = .imageLeading
        }
        // A small arrow marks an available update without the user having to open Settings.
        button.title = state.availableUpdateTag == nil ? " \(AssistantName.current)" : " \(AssistantName.current) ↑"
        button.toolTip = Self.menuBarTooltip(
            watcher: state.activeWatcherSummary,
            micFailure: state.micFailureNote,
            lastError: state.lastErrorSummary,
            lastErrorAt: state.lastErrorAt,
            updateTag: state.availableUpdateTag,
            pausedForLock: state.isListeningPausedForLock,
            openMicActive: state.isSessionAwake && state.phase == .sleeping,
            voicePackProgress: state.isParakeetDownloading
                ? (state.parakeetStatusNote.isEmpty ? "Downloading the voice pack" : state.parakeetStatusNote)
                : nil
        )
        button.setAccessibilityLabel(Self.menuBarAccessibilityLabel(phase: state.phase, listening: state.isWakeListeningEnabled))
    }

    /// Tooltip lines for the menu-bar item, most urgent first. Nil when there is nothing to say.
    public nonisolated static func menuBarTooltip(
        watcher: String?,
        micFailure: String?,
        lastError: String?,
        lastErrorAt: Date?,
        updateTag: String?,
        pausedForLock: Bool,
        openMicActive: Bool,
        voicePackProgress: String? = nil,
        now: Date = Date()
    ) -> String? {
        var lines: [String] = []
        if let micFailure, !micFailure.isEmpty {
            lines.append("Microphone: \(micFailure)")
        }
        if let watcher, !watcher.isEmpty {
            lines.append(watcher)
        }
        if pausedForLock {
            lines.append("Listening is paused while the Mac is locked or asleep")
        } else if openMicActive {
            lines.append("Listening for follow-ups without the wake word")
        }
        // An old error is history, not status: show it for an hour.
        if let lastError, !lastError.isEmpty, let at = lastErrorAt, now.timeIntervalSince(at) < 3_600 {
            let minutes = max(0, Int(now.timeIntervalSince(at) / 60))
            let when = minutes == 0 ? "just now" : "\(minutes) min ago"
            lines.append("Last problem (\(when)): \(lastError)")
        }
        if let voicePackProgress, !voicePackProgress.isEmpty {
            lines.append(voicePackProgress)
        }
        if let updateTag, !updateTag.isEmpty {
            lines.append("Update available: \(updateTag)")
        }
        return lines.isEmpty ? nil : lines.joined(separator: "\n")
    }

    public nonisolated static func menuBarAccessibilityLabel(phase: JarvisPhase, listening: Bool) -> String {
        switch phase {
        case .sleeping: return listening ? "\(AssistantName.current), ready" : "\(AssistantName.current), listening off"
        case .listening: return "\(AssistantName.current), listening"
        case .thinking: return "\(AssistantName.current), thinking"
        case .acting: return "\(AssistantName.current), working"
        case .confirming: return "\(AssistantName.current), waiting for confirmation"
        case .error: return "\(AssistantName.current), problem"
        }
    }

    // MARK: - Live screen stream residency

    /// Starts, keeps warm or stops the live screen stream (`ScreenCaptureResidency`). The stop after the warm window
    /// is armed once per idle stretch, so phase changes inside it do not keep extending it.
    private func syncLiveScreenBuffer(isAwake: Bool, phase: JarvisPhase, audioEar: Bool) {
        let engine = ScreenVisionEngine.shared
        if !audioEar {
            engine.purgeSystemAudioBuffer()
        }
        let decision = ScreenCaptureResidency.decide(
            isSessionAwake: isAwake,
            phase: phase,
            hasRunningTask: JarvisOrchestrator.shared.hasRunningTask
        )
        switch decision {
        case .run:
            liveBufferStopTask?.cancel()
            liveBufferStopTask = nil
            let state = AppState.shared
            let privacyOn = state.enablePrivacyShield
            engine.startLiveBuffer(
                privacyShieldEnabled: privacyOn,
                excludedAppNames: privacyOn ? state.excludedAppNameSet() : Set<String>(),
                captureSystemAudio: audioEar,
                audioBufferSeconds: state.systemAudioBufferSeconds
            )
            engine.setBackgroundFramePreparation(true)
            // Smart waiting reads the same frames, so it knows what was already moving before a step.
            SettleDetector.shared.start()
            if phase == .sleeping || phase == .error {
                // A task is still winding down while the phase is already idle: look again once it has ended.
                liveBufferRecheckTask?.cancel()
                liveBufferRecheckTask = Task { @MainActor [weak self] in
                    try? await Task.sleep(nanoseconds: 2_000_000_000)
                    guard !Task.isCancelled, let self else { return }
                    let state = AppState.shared
                    self.syncLiveScreenBuffer(isAwake: state.isSessionAwake, phase: state.phase, audioEar: state.enableSystemAudioEar)
                }
            }
        case .warmFor(let seconds):
            engine.setBackgroundFramePreparation(false)
            guard engine.isLiveBufferRunning, liveBufferStopTask == nil else { return }
            liveBufferStopTask = Task { @MainActor [weak self] in
                try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
                guard !Task.isCancelled, let self else { return }
                self.liveBufferStopTask = nil
                let state = AppState.shared
                if case .warmFor = ScreenCaptureResidency.decide(
                    isSessionAwake: state.isSessionAwake,
                    phase: state.phase,
                    hasRunningTask: JarvisOrchestrator.shared.hasRunningTask
                ) {
                    ScreenVisionEngine.shared.stopLiveBuffer()
                    state.appendLog("Screen capture stopped after \(Int(seconds)) s idle")
                }
            }
        case .stopNow:
            liveBufferStopTask?.cancel()
            liveBufferStopTask = nil
            engine.setBackgroundFramePreparation(false)
            engine.purgeSystemAudioBuffer()
            if engine.isLiveBufferRunning {
                engine.stopLiveBuffer()
            }
        }
    }

    // MARK: - Parakeet residency

    private func syncParakeetResidency(isAwake: Bool, mode: STTProviderMode) {
        // In a language the voice pack does not cover, Apple's speech recognition transcribes commands instead.
        let usesParakeet = (mode == .parakeet || mode == .earlybird || ParakeetLocalSTT.isModelDownloaded())
            && SpeechLanguagePlan.current.usesVoicePack
        parakeetUnloadTask?.cancel()
        parakeetUnloadTask = nil
        switch ParakeetResidency.decide(isSessionAwake: isAwake, modeUsesParakeet: usesParakeet, power: .current,
                                        needsPreparing: ParakeetLocalSTT.shared.needsPreparing) {
        case .load:
            let loading = ParakeetLocalSTT.shared.warmLoadIfInstalled()
            guard !isAwake else { return }
            // Only prepared: it leaves memory again like after any session.
            parakeetUnloadTask = Task { @MainActor [weak self] in
                await loading?.value
                guard !Task.isCancelled, let self, !AppState.shared.isSessionAwake else { return }
                self.parakeetUnloadTask = nil
                self.syncParakeetResidency(isAwake: false, mode: AppState.shared.sttMode)
            }
        case .unloadNow:
            ParakeetLocalSTT.shared.unloadFromMemory()
        case .unloadAfter(let seconds):
            parakeetUnloadTask = Task { @MainActor [weak self] in
                try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000))
                guard !Task.isCancelled, let self else { return }
                self.parakeetUnloadTask = nil
                if !AppState.shared.isSessionAwake {
                    ParakeetLocalSTT.shared.unloadFromMemory()
                }
            }
        }
    }

    // MARK: - Lock, display sleep and power

    /// Pauses wake listening while the Mac is locked or the display is asleep (nobody can see what
    /// Benson would do), and eases off when the system asks apps to save power.
    private func installLockAndPowerObservers() {
        guard lockObservers.isEmpty else { return }
        let distributed = DistributedNotificationCenter.default()
        let workspace = NSWorkspace.shared.notificationCenter
        let local = NotificationCenter.default

        func observe(_ center: NotificationCenter, _ name: Notification.Name, _ handler: @escaping @MainActor (JarvisAppDelegate) -> Void) {
            let token = center.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                Task { @MainActor in
                    guard let self else { return }
                    handler(self)
                }
            }
            lockObservers.append(token)
        }

        observe(distributed, Notification.Name("com.apple.screenIsLocked")) { $0.pauseListeningForLock(reason: "screen locked") }
        observe(distributed, Notification.Name("com.apple.screenIsUnlocked")) { $0.resumeListeningAfterLock(retryIfStillLocked: true) }
        observe(workspace, NSWorkspace.screensDidSleepNotification) { $0.pauseListeningForLock(reason: "display asleep") }
        observe(workspace, NSWorkspace.screensDidWakeNotification) { $0.resumeListeningAfterLock(retryIfStillLocked: false) }
        observe(workspace, NSWorkspace.sessionDidResignActiveNotification) { $0.pauseListeningForLock(reason: "user switched") }
        observe(workspace, NSWorkspace.sessionDidBecomeActiveNotification) { $0.resumeListeningAfterLock(retryIfStillLocked: true) }
        observe(local, Notification.Name.NSProcessInfoPowerStateDidChange) { $0.handlePowerStateChanged() }
        observe(local, ProcessInfo.thermalStateDidChangeNotification) { $0.handlePowerStateChanged() }
    }

    private func pauseListeningForLock(reason: String) {
        unlockResumeRetryTask?.cancel()
        unlockResumeRetryTask = nil
        let state = AppState.shared
        guard state.pauseListeningWhenLocked, !state.isListeningPausedForLock else { return }
        wasListeningBeforeLock = WakeAndSTTManager.shared.isRunning
        state.isListeningPausedForLock = true
        if state.isSessionAwake {
            state.isSessionAwake = false
        }
        if wasListeningBeforeLock {
            WakeAndSTTManager.shared.stopListening()
        }
        state.appendLog("Listening paused (\(reason))")
    }

    private func resumeListeningAfterLock(retryIfStillLocked: Bool = false) {
        unlockResumeRetryTask?.cancel()
        unlockResumeRetryTask = nil
        let state = AppState.shared
        guard state.isListeningPausedForLock else { return }
        // The display can wake while the screen is still locked; stay paused until it is unlocked.
        if Self.isScreenLocked() {
            if retryIfStillLocked {
                // `com.apple.screenIsUnlocked` can arrive slightly before CGSession clears the lock flag.
                // Retry at 250 ms and 1.0 s so listening reliably resumes after unlock.
                unlockResumeRetryTask = Task { @MainActor [weak self] in
                    let retryDelaysNs: [UInt64] = [250_000_000, 750_000_000]
                    for delayNs in retryDelaysNs {
                        try? await Task.sleep(nanoseconds: delayNs)
                        guard !Task.isCancelled, let self else { return }
                        guard AppState.shared.isListeningPausedForLock else {
                            self.unlockResumeRetryTask = nil
                            return
                        }
                        if !Self.isScreenLocked() {
                            self.unlockResumeRetryTask = nil
                            self.finishResumingListeningAfterLock()
                            return
                        }
                    }
                    self?.unlockResumeRetryTask = nil
                }
            }
            return
        }
        finishResumingListeningAfterLock()
    }

    private func finishResumingListeningAfterLock() {
        let state = AppState.shared
        guard state.isListeningPausedForLock else { return }
        state.isListeningPausedForLock = false
        if wasListeningBeforeLock && state.isWakeListeningEnabled && !WakeAndSTTManager.shared.isRunning {
            WakeAndSTTManager.shared.startListening()
        }
        wasListeningBeforeLock = false
        state.appendLog("Listening resumed")
    }

    /// True while the login window owns the screen (locked, or at the fast-user-switching screen).
    static func isScreenLocked() -> Bool {
        guard let info = CGSessionCopyCurrentDictionary() as? [String: Any] else { return false }
        if let locked = info["CGSSessionScreenIsLocked"] as? Bool { return locked }
        if let locked = info["CGSSessionScreenIsLocked"] as? Int { return locked != 0 }
        return false
    }

    private func handlePowerStateChanged() {
        let power = VoicePowerPolicy.current
        AppState.shared.appendLog("Power: \(power.summary)")
        syncParakeetResidency(isAwake: AppState.shared.isSessionAwake, mode: AppState.shared.sttMode)
    }

    @objc private func handleStatusBarClick(_ sender: AnyObject?) {
        if let event = NSApp.currentEvent, event.type == .rightMouseUp {
            showQuickContextMenu()
            return
        }
        togglePopover()
    }

    private func togglePopover() {
        if let popover, popover.isShown {
            closePopover()
        } else {
            showPopover()
        }
    }

    /// Opens the menu-bar popover programmatically (e.g. from the pill when the mic is off).
    public func openSettingsFromExternal() {
        showPopover()
    }

    /// Opens the Settings window, optionally on a page (e.g. Model & Keys from an "Add Key" button).
    public func openSettingsWindow(page: SettingsPage? = nil) {
        closePopover()
        SettingsWindowController.shared.show(page: page)
    }

    private func showPopover() {
        guard let button = statusItem?.button, let popover else { return }
        if !popover.isShown {
            let front = NSWorkspace.shared.frontmostApplication
            if front?.bundleIdentifier != Bundle.main.bundleIdentifier {
                appBeforePopover = front
            }
            NSApp.activate(ignoringOtherApps: true)
            popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
            if let win = popover.contentViewController?.view.window {
                win.makeKey()
                win.makeFirstResponder(nil)
            }
            // AppKit's popover key-view loop can auto-focus the first TextField on the next runloop tick;
            // clear it so no input box is pre-selected when opening the menu.
            Task { @MainActor [weak self] in
                try? await Task.sleep(nanoseconds: 30_000_000)
                self?.popover?.contentViewController?.view.window?.makeFirstResponder(nil)
            }
        }
    }

    private func closePopover() {
        popover?.performClose(nil)
    }

    private func closePopoverAndYieldFocus() {
        popover?.performClose(nil)
        PopoverMetricsState.shared.setPopoverVisible(false, cgFrame: nil)
        OwnWindows.giveScreenBack()
    }

    private func showQuickContextMenu() {
        guard let button = statusItem?.button else { return }
        closePopover()
        let menu = NSMenu()

        if let updateTag = AppState.shared.availableUpdateTag {
            let updateItem = NSMenuItem(title: "Update Available: \(updateTag)…", action: #selector(menuOpenUpdate), keyEquivalent: "")
            updateItem.target = self
            menu.addItem(updateItem)
            menu.addItem(.separator())
        }

        if case .ready(let version) = AppState.shared.updateStatus {
            let restartItem = NSMenuItem(title: "Restart to Update to \(version)", action: #selector(menuRestartToUpdate), keyEquivalent: "")
            restartItem.target = self
            menu.addItem(restartItem)
            menu.addItem(.separator())
        }

        // Shortcuts live in the standard key-equivalent column (HIG "Menus"), not in titles.
        let barItem = NSMenuItem(title: "Notch Command Bar", action: #selector(menuNotchBar), keyEquivalent: " ")
        barItem.keyEquivalentModifierMask = [.option]
        barItem.target = self
        menu.addItem(barItem)

        let stopItem = NSMenuItem(title: "Stop (or press Esc twice)", action: #selector(menuEmergencyStop), keyEquivalent: "\u{1B}")
        stopItem.keyEquivalentModifierMask = [.option]
        stopItem.target = self
        menu.addItem(stopItem)

        let newSessItem = NSMenuItem(title: "New Session", action: #selector(menuNewSession), keyEquivalent: "")
        newSessItem.target = self
        menu.addItem(newSessItem)

        if AppState.shared.activeWatcherSummary != nil {
            let cancelWatcherItem = NSMenuItem(title: "Stop Watching", action: #selector(menuCancelWatcher), keyEquivalent: "")
            cancelWatcherItem.target = self
            menu.addItem(cancelWatcherItem)
        }

        if AppState.shared.lastReplyText != nil {
            menu.addItem(.separator())
            let showLastItem = NSMenuItem(title: "Show Last Reply", action: #selector(menuShowLastReply), keyEquivalent: "")
            showLastItem.target = self
            menu.addItem(showLastItem)

            let copyLastItem = NSMenuItem(title: "Copy Last Reply", action: #selector(menuCopyLastReply), keyEquivalent: "")
            copyLastItem.target = self
            menu.addItem(copyLastItem)
        }

        menu.addItem(.separator())

        let settingsItem = NSMenuItem(title: "Settings…", action: #selector(menuOpenSettings), keyEquivalent: ",")
        settingsItem.target = self
        menu.addItem(settingsItem)

        for (title, kind) in [("Report a Bug…", Feedback.bug), ("Send Feedback…", .feedback)] {
            let item = NSMenuItem(title: title, action: #selector(menuFeedback), keyEquivalent: "")
            item.representedObject = kind.rawValue
            item.target = self
            menu.addItem(item)
        }

        let quitItem = NSMenuItem(title: "Quit \(AssistantName.current)", action: #selector(menuQuit), keyEquivalent: "q")
        quitItem.target = self
        menu.addItem(quitItem)

        menu.popUp(positioning: nil, at: NSPoint(x: 0, y: button.bounds.height + 5), in: button)
    }

    /// Opens the Settings window, per the macOS convention of a real settings window distinct
    /// from the quick-status popover.
    @objc private func menuOpenSettings() {
        openSettingsWindow()
    }

    @objc private func menuFeedback(_ item: NSMenuItem) { (item.representedObject as? String).flatMap(Feedback.init)?.open() }

    @objc private func menuOpenUpdate() {
        guard let tag = AppState.shared.availableUpdateTag else { return }
        Task { await UpdateNews.shared.showWhatIsOut(tag) }
    }

    @objc private func menuRestartToUpdate() {
        AppUpdater.shared.installNow()
    }

    @objc private func menuNotchBar() {
        NotchCommandBarController.shared.show()
    }

    @objc private func menuEmergencyStop() {
        JarvisOrchestrator.shared.emergencyStop()
    }

    @objc private func menuNewSession() {
        JarvisOrchestrator.shared.clearSession(showConfirmation: true)
    }

    @objc private func menuCancelWatcher() {
        WatchDesk.stopNow()
    }

    @objc private func menuShowLastReply() {
        AppState.shared.recallLastReply()
    }

    @objc private func menuCopyLastReply() {
        guard let text = AppState.shared.lastReplyText, !text.isEmpty else { return }
        NSPasteboard.general.clearContents()
        _ = NSPasteboard.general.setString(text, forType: .string)
    }

    @objc private func menuQuit() {
        quitApp()
    }

    private func quitApp() {
        isQuitting = true
        memTimer?.cancel()
        memTimer = nil
        parakeetUnloadTask?.cancel()
        updateCheckTask?.cancel()
        updateQuestionTask?.cancel()
        unlockResumeRetryTask?.cancel()
        unlockResumeRetryTask = nil
        DarianTTSPlayer.shared.stop()
        WatchDesk.shared.end()
        GuideModeController.shared.stop(completed: false)
        SileroVADController.shared.unload()
        SmartTurnController.shared.setEnabled(false)
        SpeakerVerifierController.shared.setEnabled(false)
        SpeechEnhancerController.shared.setEnabled(false)
        OpenAIClient.shared.resetWebSocketSession()
        EarlybirdLocalSTT.shared.unloadFromMemory()
        ParakeetLocalSTT.shared.unloadFromMemory()
        WakeAndSTTManager.shared.setListeningMeterActive(false)
        VoiceMeterState.shared.update(0)
        WakeAndSTTManager.shared.stopListening()
        ScreenVisionEngine.shared.purgeSystemAudioBuffer()
        ScreenVisionEngine.shared.stopLiveBuffer()
        NotchCommandBarController.shared.hide(restoreFocus: false)
        StatusPillController.shared.hide()
        AppState.shared.flushLogsNow()
        if ScreenRecorderEngine.shared.isRecordingOrCountingDown {
            Task { @MainActor in
                await ScreenRecorderEngine.shared.stopRecording(silent: true)
                NSApplication.shared.terminate(nil)
            }
        } else {
            NSApplication.shared.terminate(nil)
        }
    }
}

public struct JarvisApp: App {
    @NSApplicationDelegateAdaptor(JarvisAppDelegate.self) private var delegate

    public init() {}

    public var body: some Scene {
        Settings {
            SettingsSceneRedirectView()
        }
    }
}
