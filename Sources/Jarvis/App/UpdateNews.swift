import AppKit
import IOKit.pwr_mgt

/// Brings up the card about an update (`UpdateCard`) once nobody is talking to Benson and somebody is there to read it.
@MainActor
final class UpdateNews {
    static let shared = UpdateNews(.live)

    /// What it needs from the app around it. Tests have their own.
    struct Means {
        var isRightMoment: @MainActor () -> Bool
        var isPointerOnCard: @MainActor () -> Bool
        var show: @MainActor (UpdateCard?) -> Void
        var notes: @MainActor () async -> UpdateNotes?
        /// Whether this copy can replace itself.
        var canUpdate: @MainActor () -> Bool
        /// Starts the update. False when that is not possible after all.
        var update: @MainActor () -> Bool
        var openPage: @MainActor () -> Void
        /// What they work with, when it is not the model Benson does best with.
        var otherModel: @MainActor () -> OtherModel?
        var useOtherModel: @MainActor () -> Void
        var openEmailList: @MainActor () -> Void
        var log: @MainActor (String) -> Void
        var now: @MainActor () -> Date
        var sleep: @MainActor (Double) async -> Void
        var memory: UserDefaults
    }

    static let shownKey = "jarvis.updateCardShown", putOffKey = "jarvis.updateCardPutOffAt", waitingKey = "jarvis.updateCardWaiting"
    /// Set as well once they leave the model Benson does best with: they know it then (`AppState.leftRecommendedModel`).
    static let modelIsDecidedKey = "jarvis.otherModelIsDecided"

    private let means: Means
    private(set) var card: UpdateCard? {
        didSet { if card != oldValue { means.show(card) } }
    }
    private var waiting: UpdateCard?
    private var work: Task<Void, Never>?
    private var question: Task<Void, Never>?
    private var shownAt = Date.distantPast
    /// What the newest release says about itself, asked once per version.
    private var known: UpdateNotes?

    init(_ means: Means) { self.means = means }

    private var shown: String? { means.memory.string(forKey: Self.shownKey) }

    // MARK: - What there is to say

    /// Benson has just started. `isUpdate`: it was an older version the last time. True when there is a card to come. One
    /// that nobody was there to see is not forgotten when Benson is started again.
    func hasStarted(as version: String, isUpdate: Bool) -> Bool {
        let isStillWaiting = means.memory.string(forKey: Self.waitingKey) == version
        guard UpdateCardRules.showsWhatIsHere(current: version, shown: shown, isUpdate: isUpdate || isStillWaiting) else { return false }
        means.memory.set(version, forKey: Self.waitingKey)
        bringUp(UpdateCard(kind: .isHere, notes: .own(version: version)))
        return true
    }

    /// The plain check found a newer version, which this copy does not install by itself.
    func isOut(_ tag: String) async {
        guard card == nil, waiting == nil else { return }
        offer(await notes(ofTag: tag))
    }

    /// The same, asked for in the menu.
    func showWhatIsOut(_ tag: String) async { put(isOut(await notes(ofTag: tag))) }

    private func isOut(_ notes: UpdateNotes) -> UpdateCard { UpdateCard(kind: .isOut, notes: notes, canUpdate: means.canUpdate()) }

    private func notes(ofTag tag: String) async -> UpdateNotes {
        let version = tag.hasPrefix("v") ? String(tag.dropFirst()) : tag
        return await notes(of: version) ?? UpdateNotes(version: version)
    }

    /// Updates install by themselves from now on, so there is nothing left to ask about an ordinary one.
    func isAutomaticNow() {
        if let next = waiting, next.kind == .isOut, !next.isImportant { waiting = nil }
        if let now = card, now.kind == .isOut, !now.isImportant { close() }
    }

    /// An update is downloaded and installs by itself in a quiet moment. Only an important one is worth a question.
    func isReady(_ version: String) async {
        guard card == nil, let notes = await notes(of: version), notes.important != nil else { return }
        offer(notes)
    }

    private func notes(of version: String) async -> UpdateNotes? {
        if known?.version != version { known = await means.notes() }
        return known?.version == version ? known : nil
    }

    private func offer(_ notes: UpdateNotes) {
        guard card == nil, UpdateCardRules.showsWhatIsOut(
            notes, shown: shown, putOffAt: means.memory.object(forKey: Self.putOffKey) as? Date, now: means.now()
        ) else { return }
        bringUp(isOut(notes))
    }

    /// From Settings: what this version brought, again.
    func showAgain(_ version: String) { put(UpdateCard(kind: .isHere, notes: .own(version: version))) }

    /// To be called at the start. Whoever works with another model is asked once about the one that everybody new gets,
    /// when nothing else has been on the screen for a while.
    func askAboutModel() {
        guard mayAskAboutModel else { return }
        question?.cancel()
        question = Task { [weak self] in
            while !Task.isCancelled, let means = self?.means {
                await means.sleep(UpdateCardRules.betweenCardsSeconds)
                guard let self, !Task.isCancelled, mayAskAboutModel, let model = means.otherModel() else { return }
                guard card == nil, waiting == nil, means.isRightMoment() else { continue }
                put(UpdateCard(kind: .otherModel, notes: UpdateNotes(version: ""), model: model))
                return
            }
        }
    }

    private var mayAskAboutModel: Bool { means.otherModel() != nil && !means.memory.bool(forKey: Self.modelIsDecidedKey) }

    // MARK: - The card

    private func bringUp(_ next: UpdateCard) {
        waiting = next
        work?.cancel()
        work = Task { [weak self] in
            while !Task.isCancelled, let self, let next = waiting {
                if means.isRightMoment() {
                    waiting = nil
                    put(next)
                    return
                }
                await means.sleep(5)
            }
        }
    }

    private func put(_ next: UpdateCard) {
        work?.cancel()
        waiting = nil
        card = next
        shownAt = means.now()
        means.log("Update card: \(next.title)")
        guard [.isHere, .isOut, .otherModel].contains(next.kind), !next.isImportant else { return }
        // It needs no answer, so it goes by itself. The time stands still while the pointer is on it.
        work = Task { [weak self] in
            var left = UpdateCardRules.readingSeconds
            while !Task.isCancelled, let self, card == next {
                await means.sleep(1)
                guard !Task.isCancelled, card == next else { return }
                if !means.isPointerOnCard() { left -= 1 }
                if left <= 0 { close() }
            }
        }
    }

    /// Takes the card away for good: this version is not brought up again.
    private func close() {
        guard let was = card else { return }
        work?.cancel()
        if was.kind == .otherModel {
            means.memory.set(true, forKey: Self.modelIsDecidedKey)
        } else {
            means.memory.set(was.notes.version, forKey: Self.shownKey)
            means.memory.removeObject(forKey: Self.waitingKey)
        }
        card = nil
    }

    /// Benson is being used: the card makes room. It comes back when it was hardly there or still wants an answer.
    func makeRoom() {
        guard let was = card, was.kind != .updating else { return }
        guard was.isImportant || means.now().timeIntervalSince(shownAt) < UpdateCardRules.glanceSeconds else { return close() }
        card = nil
        if was.kind == .otherModel { askAboutModel() } else { bringUp(was) }
    }

    /// The release on GitHub, with everything that is new.
    func openPage() { means.openPage() }

    func answer(yes: Bool) {
        guard let was = card, was.kind != .updating else { return }
        if was.kind == .isOut, !yes { means.memory.set(means.now(), forKey: Self.putOffKey) }
        close()
        switch (was.kind, yes) {
        case (.isHere, false): means.openEmailList()
        case (.isOut, true) where was.canUpdate: startUpdate(was.notes)
        case (.isOut, true), (.byHand, true): means.openPage()
        case (.otherModel, true): means.useOtherModel()
        default: break
        }
    }

    /// "Update now" in Settings.
    func update(toTag tag: String) async {
        guard means.canUpdate() else { return means.openPage() }
        startUpdate(await notes(ofTag: tag))
    }

    private func startUpdate(_ notes: UpdateNotes) {
        put(UpdateCard(kind: .updating, notes: notes))
        if !means.update() { put(UpdateCard(kind: .byHand, notes: notes)) }
    }

    /// What "Update now" started came to nothing.
    func updateFailed(wasRefused: Bool) {
        guard let was = card, was.kind == .updating else { return }
        put(UpdateCard(kind: wasRefused ? .refused : .byHand, notes: was.notes))
    }
}

extension UpdateNews.Means {
    @MainActor static var live: UpdateNews.Means {
        UpdateNews.Means(
            isRightMoment: { UpdateNews.isRightMoment },
            isPointerOnCard: { StatusPillController.shared.isPointerOnCard },
            show: { AppState.shared.updateCard = $0 },
            notes: { await UpdateNotes.ofNewestRelease() },
            canUpdate: { AppUpdater.shared.canUpdate },
            update: { AppUpdater.shared.updateNow() },
            openPage: { NSWorkspace.shared.open(UpdateChecker.releasesPageURL) },
            otherModel: { AppState.shared.hasCompletedOnboarding ? AppState.shared.otherModel : nil },
            useOtherModel: { ModelSwitch.shared.start() },
            openEmailList: { NSWorkspace.shared.open(Feedback.emailList) },
            log: { AppState.shared.appendLog($0) },
            now: { Date() },
            sleep: { try? await Task.sleep(for: .seconds($0)) },
            memory: .standard
        )
    }
}

extension UpdateNews {
    fileprivate static var isRightMoment: Bool {
        let state = AppState.shared
        return UpdateCardRules.isRightMoment(
            work: JarvisAppDelegate.currentActivity(), isSessionAwake: state.isSessionAwake, isLocked: state.isListeningPausedForLock,
            isReplyShowing: state.replyText != nil, isAskingAboutUpdates: UpdateQuestion.isOpen || UpdateQuestionWindowController.shared.isShowing,
            secondsSinceInput: WatchDesk.secondsSinceAnyInput(), isWatchingSomething: isFilmOrTalk
        )
    }

    /// An app has the whole screen and keeps it from going dark: a film, a call or a presentation.
    private static var isFilmOrTalk: Bool {
        guard NSApp.currentSystemPresentationOptions.contains(.fullScreen) else { return false }
        var levels: Unmanaged<CFDictionary>?
        guard IOPMCopyAssertionsStatus(&levels) == kIOReturnSuccess, let held = levels?.takeRetainedValue() as? [String: Int] else { return false }
        return ["PreventUserIdleDisplaySleep", "NoDisplaySleepAssertion"].contains { held[$0, default: 0] > 0 }
    }
}
