import AppKit

/// The card about an update, under the bar. Every version gets one, and never two. One question that has nothing to do with
/// a version is asked in the same place (`otherModel`).
struct UpdateCard: Equatable, Sendable {
    enum Kind: Equatable, Sendable {
        /// Benson was updated and has just started as this version.
        case isHere
        /// This version is out, and nothing happens before the user says so.
        case isOut
        /// They said so.
        case updating
        /// It did not work, or this copy can't replace itself. The download page is what is left.
        case byHand
        /// It did not pass its signature check. Nothing may point to it then.
        case refused
        /// They work with another model than the one Benson does best with (`model`). Whether that one may take its place is
        /// asked a single time, because it costs something else and sends what they say somewhere else.
        case otherModel
    }

    var kind: Kind
    var notes: UpdateNotes
    /// This copy can replace itself. Another one can only show the page.
    var canUpdate = true
    /// What they work with, for `otherModel`.
    var model = OtherModel(kind: .haiku)

    /// It waits for an answer, and comes back until it got one.
    var isImportant: Bool { notes.important != nil && kind == .isOut }

    var title: String {
        switch kind {
        case .isHere: "Benson \(notes.shortVersion) is here"
        case .isOut: isImportant ? "Important update" : "Benson \(notes.shortVersion) is out"
        case .updating: "Getting Benson \(notes.shortVersion)\u{2026}"
        case .byHand: "Benson \(notes.shortVersion) could not be installed"
        case .refused: "Update refused"
        case .otherModel: model.title
        }
    }

    var message: String {
        switch kind {
        case .isHere: ""
        case .isOut: notes.important ?? ""
        case .updating: "It restarts by itself once everything is there."
        case .byHand: "You can get it from the download page."
        case .refused: "It did not pass its signature check, so nothing was installed."
        case .otherModel: model.message
        }
    }

    /// The lines about what is new. An important update only says what it is about.
    var lines: [String] {
        switch kind {
        case .isHere: notes.lines
        case .isOut: isImportant ? [] : notes.lines
        case .updating, .byHand, .refused, .otherModel: []
        }
    }

    var yes: String? {
        switch kind {
        case .isHere: "Got it"
        case .isOut: canUpdate ? "Update now" : "Open the page"
        case .updating: nil
        case .byHand: "Open the page"
        case .refused: "OK"
        case .otherModel: model.yes
        }
    }

    var no: String? {
        switch kind {
        case .isHere: "Get news by email"
        case .isOut, .byHand: "Later"
        case .updating, .refused: nil
        case .otherModel: model.no
        }
    }
}

enum UpdateCardRules {
    /// How long a card stays that needs no answer. The time stands still while the pointer is on it.
    static let readingSeconds = 30.0
    /// Gone sooner than this, nobody has read it.
    static let glanceSeconds = 6.0
    /// Two different ones are at least this far apart.
    static let betweenCardsSeconds = 60.0
    /// An important update that was put off is brought up again after this long.
    static let laterSeconds: TimeInterval = 24 * 60 * 60
    /// Somebody has touched the Mac this recently, so somebody is there to see it.
    static let presentSeconds = 45.0

    /// Whether this version still has to be shown, right after it started. A new user has nothing to compare it with, and
    /// who saw the card before the update has read it.
    static func showsWhatIsHere(current: String, shown: String?, isUpdate: Bool) -> Bool {
        isUpdate && (shown.map { UpdateChecker.isNewerVersion(latest: current, current: $0) } ?? true)
    }

    /// Whether to say that this version is out: once, or once a day as long as an important one is missing.
    static func showsWhatIsOut(_ notes: UpdateNotes, shown: String?, putOffAt: Date?, now: Date) -> Bool {
        guard let shown, !UpdateChecker.isNewerVersion(latest: notes.version, current: shown) else { return true }
        guard notes.important != nil else { return false }
        return putOffAt.map { now.timeIntervalSince($0) >= laterSeconds || now < $0 } ?? true
    }

    /// Benson is not being used, nothing else of it is on the screen, and somebody is there who is not in the middle of a
    /// film or a talk.
    static func isRightMoment(work: KeyboardAbortPolicy.Activity, isSessionAwake: Bool, isLocked: Bool, isReplyShowing: Bool, isAskingAboutUpdates: Bool,
                              secondsSinceInput: Double, isWatchingSomething: Bool) -> Bool {
        !KeyboardAbortPolicy.shouldAct(work) && work.phase == .sleeping && !isSessionAwake && !isLocked && !isReplyShowing && !isAskingAboutUpdates
            && secondsSinceInput < presentSeconds && !isWatchingSomething
    }
}
