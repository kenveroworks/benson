import Carbon.HIToolbox
import XCTest
@testable import JarvisCore

/// The keys for Benson's shortcuts. Windows and Linux have the same tests (KeyComboTests).
final class KeyComboTests: XCTestCase {
    /// A French keyboard: the letters sit elsewhere than on a US one.
    private func french(_ key: UInt16) -> String? {
        [UInt16(kVK_ANSI_Q): "a", UInt16(kVK_ANSI_A): "q", UInt16(kVK_ANSI_Semicolon): "m", UInt16(kVK_ANSI_M): ",", UInt16(kVK_ANSI_B): "b"][key]
    }

    func testChoicesFromTheOldListsKeepWorking() {
        let old: [(String, KeyCombo)] = [
            ("optionSpace", KeyCombo(.option, kVK_Space)), ("cmdShiftSpace", KeyCombo([.command, .shift], kVK_Space)),
            ("ctrlSpace", KeyCombo(.control, kVK_Space)), ("optionJ", KeyCombo(.option, kVK_ANSI_J)),
            ("optionEsc", KeyCombo(.option, kVK_Escape)), ("ctrlEsc", KeyCombo(.control, kVK_Escape))
        ]
        for (text, combo) in old { XCTAssertEqual(KeyCombo.saved(text, else: KeyCombo([], kVK_F19)), combo, text) }
        XCTAssertNil(KeyCombo.saved("doubleEscOnly", else: .optionEsc), "Esc twice only: no key of its own")
    }

    func testAKeyIsSavedAsTextAndReadBack() {
        for combo in [KeyCombo(.option, kVK_ANSI_B), KeyCombo([.control, .option, .shift, .command], kVK_LeftArrow), KeyCombo([], kVK_F6)] {
            XCTAssertEqual(KeyCombo(text: combo.text), combo, combo.text)
        }
        XCTAssertEqual(KeyCombo(.option, kVK_ANSI_B).text, "option+11")
        for text in ["", "option", "option+", "hyper+11", "option+999", "shift+11", "11", "option+b"] {
            XCTAssertNil(KeyCombo(text: text), text)
            XCTAssertEqual(KeyCombo.saved(text, else: .optionSpace), .optionSpace, "what cannot be read is the usual key")
        }
        XCTAssertEqual(KeyCombo.saved(nil, else: .optionSpace), .optionSpace)
        XCTAssertNil(KeyCombo.saved(KeyCombo.none, else: .optionSpace), "removed stays removed")
    }

    func testItIsShownAsMacOSDoesAndByTheUsersKeyboard() {
        let mute = KeyCombo([.option, .command], kVK_ANSI_Semicolon)
        XCTAssertEqual(mute.glyphs(french), "⌥⌘M")
        XCTAssertEqual(KeyCombo([.shift, .control], kVK_F3).glyphs(french), "⌃⇧F3")
        XCTAssertEqual(KeyCombo(.option, kVK_Space).glyphs(french), "⌥Space")
        XCTAssertEqual(KeyboardLayout.key(typing: "m", else: kVK_ANSI_M, french), kVK_ANSI_Semicolon, "Option + M is where M is")
        XCTAssertEqual(KeyboardLayout.key(typing: "z", else: kVK_ANSI_Z, french), kVK_ANSI_Z)
    }

    func testWhatCanBeAShortcut() {
        func problem(_ combo: KeyCombo, for use: KeyCombo.Use = .mute, others: [KeyCombo.Use: KeyCombo] = [:], system: Bool = false, free: Bool = true) -> KeyCombo.Problem? {
            combo.problem(for: use, others: others, isUsedBySystem: { _ in system }, isFree: { _ in free })
        }
        XCTAssertNil(problem(KeyCombo(.option, kVK_ANSI_K)))
        XCTAssertNil(problem(KeyCombo([], kVK_F8)))
        XCTAssertNil(problem(KeyCombo(.shift, kVK_F8)))
        XCTAssertEqual(problem(KeyCombo([], kVK_ANSI_K)), .needsModifier)
        XCTAssertEqual(problem(KeyCombo(.shift, kVK_ANSI_K)), .needsModifier, "Shift alone types a capital")
        XCTAssertEqual(problem(KeyCombo(.control, kVK_ANSI_K), system: true), .usedBySystem)
        XCTAssertEqual(problem(KeyCombo(.control, kVK_ANSI_K), free: false), .usedByAnotherApp)

        let others: [KeyCombo.Use: KeyCombo] = [.onOff: KeyCombo(.option, kVK_ANSI_B), .mute: KeyCombo(.option, kVK_ANSI_M), .confirm: InputInjector.confirmHotKey]
        XCTAssertEqual(problem(KeyCombo(.option, kVK_ANSI_B), others: others), .used(by: .onOff))
        XCTAssertEqual(problem(InputInjector.confirmHotKey, others: others), .used(by: .confirm), "the keys for a question are taken too")
        XCTAssertNil(problem(KeyCombo(.option, kVK_ANSI_M), others: others, free: false), "its own keys again")
        XCTAssertTrue(KeyCombo.Problem.used(by: .onOff).text(KeyCombo([], kVK_F2)).contains("Turn Benson on or off"))
    }

    func testKeysThatAppsUseThemselvesComeWithAWarning() {
        XCTAssertNotNil(KeyCombo(.command, kVK_ANSI_B).warning)
        XCTAssertNil(KeyCombo([.command, .shift], kVK_ANSI_B).warning)
        XCTAssertNil(KeyCombo(.option, kVK_ANSI_B).warning)
        XCTAssertNil(KeyCombo(.command, kVK_F5).warning)
    }

    @MainActor
    func testNoTwoShortcutsShareKeysFromTheStart() {
        let all = KeyCombo.Use.allCases.map(AppState.standardHotkey)
        XCTAssertEqual(Set(all).count, all.count)
        XCTAssertTrue(all.allSatisfy(\.isAllowed))
        XCTAssertEqual(AppState.standardHotkey(for: .onOff).modifiers, .option)
        XCTAssertEqual(AppState.standardHotkey(for: .onOff).keyLabel(), "B")
        XCTAssertEqual(AppState.standardHotkey(for: .mute).keyLabel(), "M")
    }

    @MainActor
    func testTheKeyForVoiceIDLeavesAloneWhatSomebodyChose() throws {
        let name = "KeyComboTests.voiceID", defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        let usual = AppState.standardHotkey(for: .voiceID)
        XCTAssertEqual(usual.keyLabel(), "V")
        XCTAssertEqual(AppState.savedLaterHotkey(.voiceID, in: defaults, others: [.optionSpace, nil]), usual)
        XCTAssertNil(AppState.savedLaterHotkey(.voiceID, in: defaults, others: [.optionSpace, usual]), "that is their key for something else")
        defaults.set(KeyCombo.none, forKey: AppState.hotkeyDefaultsKey(.voiceID))
        XCTAssertNil(AppState.savedLaterHotkey(.voiceID, in: defaults, others: []))
    }

    @MainActor
    func testTheKeyForNotesLeavesTheLettersPeopleTypeWithOption() throws {
        let name = "KeyComboTests.notes", defaults = try XCTUnwrap(UserDefaults(suiteName: name))
        defer { defaults.removePersistentDomain(forName: name) }
        let usual = AppState.standardHotkey(for: .notes)
        XCTAssertEqual(usual.keyLabel(), "N")
        XCTAssertEqual(usual.modifiers, [.option, .shift], "Option + N alone begins a \u{F1}")
        XCTAssertEqual(AppState.savedLaterHotkey(.notes, in: defaults, others: [.optionSpace]), usual)
        XCTAssertNil(AppState.savedLaterHotkey(.notes, in: defaults, others: [usual]))
        XCTAssertTrue(InputInjector.chosenUses.contains(.notes), "or it is never asked for")
    }

    /// One switch for its key, the menu bar and Settings, and the bar says which it is now.
    @MainActor
    func testVoiceIDIsSwitchedAndSaid() {
        XCTAssertTrue(VoiceIDSwitch.isReady(isSupported: true, hasModel: true, hasVoice: true))
        XCTAssertFalse(VoiceIDSwitch.isReady(isSupported: true, hasModel: true, hasVoice: false))
        XCTAssertFalse(VoiceIDSwitch.isReady(isSupported: true, hasModel: false, hasVoice: true))
        let state = AppState.shared, before = state.useSpeakerVerification
        defer {
            state.useSpeakerVerification = before
            state.barNote = nil
        }
        state.useSpeakerVerification = false
        VoiceIDSwitch.toggle(state)
        XCTAssertTrue(state.useSpeakerVerification)
        XCTAssertEqual(state.barNote, "Voice ID on")
        VoiceIDSwitch.toggle(state)
        XCTAssertFalse(state.useSpeakerVerification)
        XCTAssertEqual(state.barNote, "Voice ID off")
    }

    /// On without a voice to tell apart would be a switch that does nothing.
    @MainActor
    func testTurningVoiceIDOnWithoutAVoiceStartsItsSetup() {
        let state = AppState.shared, before = state.useSpeakerVerification
        defer { state.useSpeakerVerification = before }
        state.useSpeakerVerification = false
        var setups = 0
        VoiceIDSwitch.turn(true, state, isReady: false) { setups += 1 }
        XCTAssertEqual([setups, state.useSpeakerVerification ? 1 : 0], [1, 0])
        VoiceIDSwitch.turn(true, state, isReady: true) { setups += 1 }
        XCTAssertEqual([setups, state.useSpeakerVerification ? 1 : 0], [1, 1])
        VoiceIDSwitch.turn(false, state, isReady: false) { setups += 1 }
        XCTAssertEqual([setups, state.useSpeakerVerification ? 1 : 0], [1, 0])
    }

    func testKeysThatBensonPressesAreNotForBenson() {
        let mute = KeyCombo(.option, kVK_ANSI_M), other = KeyCombo(.option, kVK_ANSI_B)
        var presses = [(combo: mute, at: 100.0)]
        XCTAssertFalse(InputInjector.isOwnPress(other, at: 100.1, presses: &presses))
        XCTAssertTrue(InputInjector.isOwnPress(mute, at: 100.1, presses: &presses))
        XCTAssertFalse(InputInjector.isOwnPress(mute, at: 100.2, presses: &presses), "the next one is the user's")
        presses = [(combo: mute, at: 100.0)]
        XCTAssertFalse(InputInjector.isOwnPress(mute, at: 101, presses: &presses), "that was long ago")
    }

    func testAPressMatchesOnlyTheSameKeys() {
        let combo = KeyCombo(.option, kVK_ANSI_B)
        XCTAssertTrue(combo.matches(keyCode: Int64(kVK_ANSI_B), flags: [.maskAlternate, .maskNonCoalesced, .maskAlphaShift]))
        XCTAssertFalse(combo.matches(keyCode: Int64(kVK_ANSI_B), flags: [.maskAlternate, .maskShift]))
        XCTAssertFalse(combo.matches(keyCode: Int64(kVK_ANSI_N), flags: .maskAlternate))
    }
}

/// Turning Benson on and off, and muting it. Windows and Linux have the same tests (OnOffTests).
@MainActor
final class OnOffTests: XCTestCase {
    private func isOn(_ change: (inout OnOff.Situation) -> Void) -> Bool {
        var now = OnOff.Situation()
        change(&now)
        return OnOff.isOn(now)
    }

    func testWhatCountsAsOn() {
        XCTAssertFalse(isOn { _ in }, "waiting for its name: the key starts it")
        XCTAssertFalse(isOn { $0.isListeningOn = false; $0.isAwake = true }, "listening is off")
        XCTAssertTrue(isOn { $0.isAwake = true })
        XCTAssertTrue(isOn { $0.isListeningOn = false; $0.isBusy = true }, "a typed command is running")
        XCTAssertTrue(isOn { $0.isListeningOn = false; $0.isMuted = true })
    }

    func testWithoutAMicrophoneTheKeyOpensAndClosesTheBarToTypeIn() {
        let waiting = OnOff.Situation()
        XCTAssertFalse(OnOff.turnsOff(waiting, isTyping: false, hasMicrophone: false))
        XCTAssertTrue(OnOff.turnsOff(waiting, isTyping: true, hasMicrophone: false))
        XCTAssertFalse(OnOff.turnsOff(waiting, isTyping: true, hasMicrophone: true), "typing with a microphone there: the key starts it listening")
        var awake = waiting
        awake.isAwake = true
        XCTAssertTrue(OnOff.turnsOff(awake, isTyping: false, hasMicrophone: true))
    }

    private func withRunningTask(_ body: (Task<Void, Never>) async throws -> Void) async rethrows {
        let state = AppState.shared, listening = state.isWakeListeningEnabled, chimes = state.enableChimes
        state.enableChimes = false
        StatusPillController.shared.isDisplayEnabled = false
        let task = Task<Void, Never> { while !Task.isCancelled { try? await Task.sleep(nanoseconds: 5_000_000) } }
        JarvisOrchestrator.shared.setRunningTaskInTests(task)
        state.phase = .acting
        state.isSessionAwake = true
        defer {
            task.cancel()
            JarvisOrchestrator.shared.setRunningTaskInTests(nil)
            state.isMuted = false
            state.isSessionAwake = false
            state.phase = .sleeping
            state.barNote = nil
            state.isWakeListeningEnabled = listening
            state.enableChimes = chimes
            StatusPillController.shared.isDisplayEnabled = true
        }
        try await body(task)
    }

    func testOffStopsEverything() async {
        await withRunningTask { task in
            OnOff.onOffPressed()
            let state = AppState.shared
            XCTAssertTrue(task.isCancelled)
            XCTAssertFalse(JarvisOrchestrator.shared.hasRunningTask)
            XCTAssertFalse(state.isWakeListeningEnabled, "the switch in the menu")
            XCTAssertFalse(state.isSessionAwake)
            XCTAssertFalse(WakeAndSTTManager.shared.isRunning, "not for its name either")
            XCTAssertEqual(state.barNote, state.onOffHotkey.map { "Off. Press \($0.glyphs) to turn on" } ?? "Off")
            XCTAssertFalse(OnOff.isOn(OnOff.situation))
        }
    }

    func testMuteLeavesTheTaskRunning() async {
        await withRunningTask { task in
            OnOff.mutePressed()
            let state = AppState.shared
            XCTAssertTrue(state.isMuted)
            XCTAssertFalse(task.isCancelled)
            XCTAssertTrue(JarvisOrchestrator.shared.hasRunningTask)
            XCTAssertFalse(WakeAndSTTManager.shared.isRunning)
            WakeAndSTTManager.shared.startListening()
            XCTAssertFalse(WakeAndSTTManager.shared.isRunning, "nothing else opens the microphone")
            XCTAssertTrue(OnOff.isOn(OnOff.situation), "muted is on")
            state.isWakeListeningEnabled.toggle()
            XCTAssertFalse(state.isMuted, "the switch in the menu starts anew")
        }
    }

    /// An update restarted Benson while it was muted, and it listened again.
    func testItIsStillMutedAfterARestart() async {
        await withRunningTask { _ in
            func isSaved() -> Bool { UserDefaults.standard.bool(forKey: AppState.mutedKey) }
            OnOff.mutePressed()
            XCTAssertTrue(isSaved())
            OnOff.unmute()
            XCTAssertFalse(isSaved())
            OnOff.mute()
            XCTAssertTrue(isSaved())
            OnOff.onOffPressed()
            XCTAssertFalse(isSaved(), "off is off")
        }
    }

    /// The on/off key leaves alone whether the microphone is muted.
    func testTurnedOffMutedItComesBackMuted() async {
        await withRunningTask { _ in
            let state = AppState.shared
            state.isWakeListeningEnabled = true
            OnOff.mutePressed()
            OnOff.onOffPressed()
            XCTAssertFalse(OnOff.isOn(OnOff.situation))
            XCTAssertFalse(state.isMuted, "off is off")
            OnOff.onOffPressed()
            XCTAssertTrue(OnOff.isOn(OnOff.situation))
            XCTAssertTrue(state.isMuted && state.isWakeListeningEnabled && state.isSessionAwake && state.staysOn)
            XCTAssertFalse(WakeAndSTTManager.shared.isRunning)
            // Turned off again, and on with the switch in the menu: that starts anew, also for the key.
            OnOff.onOffPressed()
            state.isWakeListeningEnabled = true
            XCTAssertFalse(state.isMuted || OnOff.comesBackMuted)
        }
    }

    func testMuteDoesNothingWhileBensonIsOff() {
        guard !OnOff.isOn(OnOff.situation) else { return XCTFail("another test left it on") }
        OnOff.mutePressed()
        XCTAssertFalse(AppState.shared.isMuted)
    }

    func testTurnedOnItStaysOn() {
        let state = AppState.shared
        state.isSessionAwake = true
        state.staysOn = true
        XCTAssertFalse(WakeAndSTTManager.shared.closeOpenMicIfUnused(at: ProcessInfo.processInfo.systemUptime + 100_000))
        XCTAssertTrue(state.isSessionAwake)
        state.isSessionAwake = false
        XCTAssertFalse(state.staysOn, "asleep, the next time is for as long as Settings says")
    }

    func testTheBar() {
        func bar(always: Bool = true, listening: Bool = true, awake: Bool = false, muted: Bool = false, note: String? = nil) -> UnifiedBarDisplayMode {
            StatusPillController.resolvedUnifiedBarMode(
                isTyping: false, isSteeringTyping: false, alwaysShowCommandBar: always, phase: .sleeping, isSessionAwake: awake,
                isListeningEnabled: listening, isPausedForLock: false, hasPendingConfirmation: false, isScreenRecording: false,
                recordingCountdown: nil, canUndoLastTask: false, errorPillLabel: nil, pausedByUserTakeover: false, isGuideActive: false,
                isMuted: muted, note: note)
        }
        XCTAssertEqual(bar(), .ready(isOpenMic: false))
        XCTAssertEqual(bar(listening: false), .hidden, "off is off")
        XCTAssertEqual(bar(listening: false, note: "Off"), .ready(isOpenMic: false), "after it has said so")
        XCTAssertEqual(bar(always: false, awake: true, muted: true), .ready(isOpenMic: false), "muted, the bar stays")
        XCTAssertEqual(bar(awake: true), .ready(isOpenMic: true))
        var form = TopBarFormPolicy.Inputs(mode: .ready(isOpenMic: false))
        XCTAssertFalse(TopBarFormPolicy.needsFullBar(form))
        form.hasNote = true
        XCTAssertTrue(TopBarFormPolicy.needsFullBar(form))
    }
}
