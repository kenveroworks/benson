import AppKit
import AVFoundation

/// Turning Benson on and off, and muting it. "Off" is the same switch as Listening in the menu: the microphone is off, for
/// the name too, and the bar is gone. Muted, only the microphone is off: a task goes on, a command that was just said is
/// still done, the bar stays and you can type.
@MainActor
enum OnOff {
    struct Situation: Equatable {
        /// The Listening switch in the menu.
        var isListeningOn = true
        /// Listening without the name.
        var isAwake = false
        /// Hearing a command, thinking, working, answering or asking something.
        var isBusy = false
        var isMuted = false
    }

    /// Waiting for its name is off: the key then starts it.
    nonisolated static func isOn(_ now: Situation) -> Bool { now.isBusy || now.isMuted || (now.isListeningOn && now.isAwake) }

    static var situation: Situation {
        let state = AppState.shared
        return Situation(
            isListeningOn: state.isWakeListeningEnabled && !state.isListeningPausedForLock,
            isAwake: state.isSessionAwake,
            isBusy: JarvisOrchestrator.shared.hasRunningTask || state.pendingConfirmation != nil || DarianTTSPlayer.shared.isSpeaking
                || [.listening, .thinking, .acting, .confirming].contains(state.phase),
            isMuted: state.isMuted
        )
    }

    static func onOffPressed() {
        if turnsOff(situation, isTyping: StatusPillController.shared.isCommandBarVisible, hasMicrophone: hasMicrophone) { turnOff() } else { turnOn() }
    }

    /// What the key does now. Without a microphone "on" is the bar to type in, and the same key closes that.
    nonisolated static func turnsOff(_ now: Situation, isTyping: Bool, hasMicrophone: Bool) -> Bool {
        isOn(now) || (isTyping && !hasMicrophone)
    }

    private static var hasMicrophone: Bool { AudioInputDevices.isThereOne }

    /// Only while Benson is on (`InputInjector.setMuteKeyActive`).
    static func mutePressed() {
        guard isOn(situation) else { return }
        if AppState.shared.isMuted { unmute() } else { mute() }
    }

    /// Muted when it was turned off, so muted when it is turned on again. The switch in the menu starts anew.
    static var comesBackMuted = false

    /// Listens at once, and until it is turned off. Muted, it does all of that but listen.
    private static func turnOn() {
        let state = AppState.shared, staysMuted = comesBackMuted
        state.isMuted = false
        state.barNote = nil
        if staysMuted {
            state.isListeningPausedForLock = false
            state.isWakeListeningEnabled = true
            state.isSessionAwake = true
            state.staysOn = true
            return mute()
        }
        guard hasMicrophone else {
            // As it is on a Mac that never had one: the bar stays, and it listens as soon as there is one.
            state.isWakeListeningEnabled = true
            return StatusPillController.shared.showCommandBar()
        }
        StatusPillController.shared.listen(staysOn: true)
    }

    /// Everything stops: the task, a question (that is a No) and the microphone.
    private static func turnOff() {
        let state = AppState.shared
        // The app that the bar to type in was opened over gets the keyboard back.
        NotchCommandBarController.shared.hide(restoreFocus: NotchCommandBarController.shared.isVisible)
        if GuideModeController.shared.isActive { GuideModeController.shared.stop(completed: false) }
        JarvisOrchestrator.shared.sleepListening(reason: "Turned off with the keyboard")
        ErrandDesk.shared.stopAll()
        WatchDesk.shared.end()
        let wasMuted = state.isMuted
        state.isMuted = false
        state.isWakeListeningEnabled = false
        comesBackMuted = wasMuted
        state.micFailureNote = nil
        WakeAndSTTManager.shared.stopListening()
        WakeAndSTTManager.shared.forgetCaller()
        state.showBarNote(state.onOffHotkey.map { "Off. Press \($0.glyphs) to turn on" } ?? "Off")
    }

    /// Also what "mute yourself" does (`mute_self`).
    static func mute() {
        let state = AppState.shared
        guard !state.isMuted else { return }
        state.isMuted = true
        WakeAndSTTManager.shared.stopListeningAfterCommand()
        state.appendLog("Microphone muted")
        StatusPillController.shared.syncNow(appState: state)
    }

    /// Listens again, without the name. With a question open, for the answer.
    static func unmute() {
        let state = AppState.shared
        state.isMuted = false
        state.appendLog("Microphone on again")
        guard state.pendingConfirmation == nil else {
            WakeAndSTTManager.shared.startListening()
            WakeAndSTTManager.shared.resetForConfirmation()
            return
        }
        StatusPillController.shared.listen(staysOn: state.staysOn)
    }
}
