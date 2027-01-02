import AppKit

/// What the user makes of the offer to take notes of a call.
enum OfferAnswer: Sendable { case takeNotes, notNow, neverAgain }

/// The offer to take notes, for whoever has not switched them on: in the first call, and after that at most once a week. It is
/// only a card, because the others in the call would hear a question. Before the yes nothing is listened to for it.
struct CallOffer: Sendable {
    /// A call this young may be an app that only tries out the microphone. In seconds, like the rest.
    static let after = 20.0
    /// The card goes by itself after this. No answer is "not now".
    static let shows = 60.0
    static let again = 7 * 86_400.0
    /// How often it looks for a call to offer it in. Nearly always there is none.
    static let look = 10.0

    static let question = "You\u{2019}re in a call. Want me to take notes?"
    static let detail = "You get a summary and your tasks when it ends, and no sound is kept. Tell the others first: in many places they have to agree."
    static let yes = "Take notes", notNow = "Not now", never = "Never again"
    /// On the card with the summary.
    static let always = "Do this in every call", isAlways = "On for every call"

    /// In the settings.
    static let title = "Suggest notes in calls"
    static var settingDetail: String { "\(AssistantName.current) asks now and then during a call, at most once a week." }

    private var since: Double?, lastSeen: Double?, shownAt: Double?

    static func isDue(last: Date?, now: Date = Date()) -> Bool { last.map { abs(now.timeIntervalSince($0)) >= again } ?? true }

    /// True: show the card. False: put it away. Nil: leave it as it is.
    /// - Parameter isPossible: Benson could take notes now, and has nothing else to show.
    mutating func turn(isInCall: Bool, isPossible: Bool, now: Double) -> Bool? {
        if isInCall { (since, lastSeen) = (since ?? now, now) } else if let seen = lastSeen, now - seen >= CallTurns.hungUp { (since, lastSeen) = (nil, nil) }
        if let shown = shownAt {
            if isPossible, since != nil, now - shown < Self.shows { return nil }
            shownAt = nil
            return false
        }
        guard isInCall, isPossible, let since, now - since >= Self.after else { return nil }
        shownAt = now
        return true
    }

    /// What these words say to the card. In a call only Benson's name brings them here, so a "yes" to the others never does.
    static func read(_ said: String, wakeWord: String) -> OfferAnswer? {
        let lexicon = VoiceLexicon.active
        let words = NameMatcher.joined(WakeAndSTTManager.stripLeadingWakeWord(in: said, wakeWord: wakeWord) ?? said)
        for (label, answer) in [(yes, OfferAnswer.takeNotes), (notNow, .notNow), (never, .neverAgain)] where words == NameMatcher.joined(label) { return answer }
        if WakeAndSTTManager.isPlainYes(said, wakeWord: wakeWord, lexicon: lexicon) || WakeAndSTTManager.isClearGoAhead(said, wakeWord: wakeWord, lexicon: lexicon) { return .takeNotes }
        return WakeAndSTTManager.isPlainNo(said, wakeWord: wakeWord, lexicon: lexicon) ? .notNow : nil
    }

    /// Whether the screen is being shared or recorded. The others would see the card then: since macOS 15 a window can no
    /// longer keep itself out of every picture. There is no public call for it, so without this one the answer is no.
    static func isScreenWatched() -> Bool { isWatched?() ?? false }

    private static let isWatched: (@convention(c) () -> Bool)? = {
        guard let lib = dlopen("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics", RTLD_LAZY), let call = dlsym(lib, "CGSIsScreenWatcherPresent") else { return nil }
        return unsafeBitCast(call, to: (@convention(c) () -> Bool).self)
    }()
}
