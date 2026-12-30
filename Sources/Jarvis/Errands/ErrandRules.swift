import BrowserBridgeKit
import Foundation

/// What a background task does by itself, and what it asks the user first. Nobody watches it all the time, and the pages it
/// reads may try to give it orders. So: what counts is decided here and never by the AI, and a yes comes from a button.
///
/// Searching, opening a page and filling something in are never a question. What may be the user's own is left out instead.
/// Sending, posting, paying, booking, deleting and signing up are always one, also when the task says to do it.
struct ErrandRules: Sendable {
    /// What the user said for it, in their own words. Empty when it did not come from them.
    var own = ""
    /// The task was put into words after Benson had read something of somebody else's.
    var isTainted = false

    struct Risk: Equatable, Sendable {
        /// The question, or the reason when it is never done.
        let why: String
        var isNever = false
        /// What the AI is told to do instead. The user is not asked then.
        var instead: String?
        /// A yes holds for this press for the rest of the task, see `Place.agreed`. Nil: it is asked each time.
        var once: String?
    }

    /// Where a step happens.
    struct Place: Sendable {
        var host = ""
        /// It came encrypted.
        var isSecure = true
        var title = ""
        /// Typed there and not sent yet.
        var typed = ""
        /// Where the user signed in or helped, of what it has read, see `siteKey`.
        var personal: Set<String> = []
        /// What the user told it on the way, by the site that was open then, see `siteKey`.
        var told: [String: String] = [:]
        /// The sites that it has sent something to, see `site`.
        var sentTo: Set<String> = []
        /// The presses that need no second yes.
        var agreed: Set<String> = []
    }

    static let searchHost = "duckduckgo.com"

    /// Why Benson's browser does not go to an address at all, or nil.
    static func refusal(_ url: URL, isHidden: (String) -> Bool) -> String? {
        guard WebSearchEngine.isSafePublicHTTPURL(url) else { return "\(url.host ?? "That address") is not on the public web, so it was not opened." }
        return isHidden(url.absoluteString) ? "\(url.host ?? "That site") is hidden from Benson, so it was not opened." : nil
    }

    /// `press`: what a press on the element would send. Nil: nobody has asked the page.
    func risk(of step: ErrandStep, on element: PageElement?, at place: Place, press: ErrandPress? = nil) -> Risk? {
        switch step.op {
        case "search":
            return carrying(step.text ?? "", to: Self.searchHost, isSecure: true, from: place, instead: Self.plainerSearch)
        case "open":
            guard let url = Errand.address(step), let host = url.host else { return nil }
            let isSecure = url.scheme?.lowercased() == "https"
            if SafetyGate.containsSecretRawOrDecoded(url.absoluteString) { return Risk(why: "it holds a password or a key", isNever: true) }
            // A name in front of the site's own can carry something as well as the rest can.
            if SafetyGate.hostLooksLikeEncodedData(host), isTainted || !place.personal.isEmpty || !heard(on: host, isSecure: isSecure, place).elsewhere.isEmpty { return Risk(why: Self.mayBeTheirs, instead: Self.plainerPage) }
            let front = host.lowercased().replacingOccurrences(of: Self.site(host), with: "").replacingOccurrences(of: "www.", with: "")
            let words = [front, url.path, url.query ?? "", url.fragment ?? ""].map { $0.removingPercentEncoding ?? $0 }.joined(separator: " ")
                .split { "/?&=+_-. ".contains($0) }.joined(separator: " ")
            return words.isEmpty ? nil : carrying(words, to: host, isSecure: isSecure, from: place, instead: Self.plainerPage)
        case "type", "choose":
            return carrying(step.text ?? "", to: place.host, isSecure: place.isSecure, from: place, instead: Self.leftOut)
        case "click":
            return pressing(element, press, at: place)
        default: return nil
        }
    }

    // MARK: - What gets out

    private func carrying(_ text: String, to host: String, isSecure: Bool, from place: Place, instead: String) -> Risk? {
        if SafetyGate.containsSecretRawOrDecoded(text) { return Risk(why: "it holds a password or a key", isNever: true) }
        let words = SkillText.words(text), (here, elsewhere) = heard(on: host, isSecure: isSecure, place)
        guard !text.isEmpty, words.isEmpty || !words.allSatisfy(here.contains) else { return nil }
        let isFine: Bool
        if !place.personal.isEmpty || !elsewhere.isEmpty {
            // What it read where the user is signed in stays there, and so does what they answered, but for a few words to look
            // something up, and none of those from an answer.
            isFine = elsewhere.isEmpty && place.personal.allSatisfy { Self.mayGo(from: $0, to: host, isSecure: isSecure) }
                || host == Self.searchHost && Self.isPlain(text) && elsewhere.isDisjoint(with: words)
        } else {
            // Public pages are nobody's secret, so then only the task itself could give something away.
            isFine = !isTainted || Self.isPlain(text)
        }
        return isFine ? nil : Risk(why: Self.mayBeTheirs, instead: instead)
    }

    static let mayBeTheirs = "it may hold something of the user's"

    /// What the AI hears instead of the user being asked.
    static let plainerSearch = "say it in at most \(longestPlainText) characters, without e-mail addresses, codes or long numbers"
    static let plainerPage = "open the site's front page and go on from there, or search in a few plain words"
    static let leftOut = "leave it out, or find another way. Only when the task can't be done without it, ask the user for it and type what they answer"

    static func site(_ host: String) -> String { RequestedSitePolicy.site(of: host) }

    /// `host` belongs to `other` for certain: it is the same, with or without "www.", or stands below it. Two hosts beside
    /// each other never do, because each name under "github.io" or "com.pl" can be somebody else's.
    static func isPart(_ host: String, of other: String) -> Bool {
        let host = RequestedSitePolicy.canonical(host), other = RequestedSitePolicy.canonical(other)
        return !other.isEmpty && (host == other || host.hasSuffix(".\(other)"))
    }

    private static let open = "http://"

    /// What an answer or a sign-in is filed under. What came encrypted is not for the same host without that.
    static func siteKey(_ host: String, isSecure: Bool) -> String { (isSecure || host.isEmpty ? "" : open) + RequestedSitePolicy.canonical(host) }
    static func siteKey(_ place: Place) -> String { siteKey(place.host, isSecure: place.isSecure) }

    private static func host(of key: String) -> String { key.hasPrefix(open) ? String(key.dropFirst(open.count)) : key }

    /// What was read under `key`, where the user is signed in, may go to `host`.
    private static func mayGo(from key: String, to host: String, isSecure: Bool) -> Bool { (isSecure || key.hasPrefix(open)) && isPart(host, of: Self.host(of: key)) }

    /// The user is signed in there, or has helped there.
    private static func isTheirs(_ place: Place) -> Bool { place.personal.contains { isPart(place.host, of: host(of: $0)) } }

    /// The words that the user said for the task or as an answer on this very site, and those that they answered only elsewhere.
    private func heard(on host: String, isSecure: Bool, _ place: Place) -> (here: Set<String>, elsewhere: Set<String>) {
        let answers = place.told.filter { $0.key.hasPrefix(Self.open) != isSecure && Self.isPart(host, of: Self.host(of: $0.key)) }
        let here = Set(SkillText.words(own) + answers.values.flatMap { SkillText.words($0) })
        return (here, Set(place.told.values.flatMap { SkillText.words($0) }).subtracting(here))
    }

    /// Every word of it is one that the user said for the task.
    func isUsersOwn(_ text: String) -> Bool {
        let said = Set(SkillText.words(own)), words = SkillText.words(text)
        return !words.isEmpty && words.allSatisfy(said.contains)
    }

    private static let longestPlainText = 80

    /// A few ordinary words, such as what one looks for. Not an address, a number of somebody's or something packed.
    static func isPlain(_ text: String) -> Bool {
        guard text.count <= longestPlainText, !text.contains("@") else { return false }
        return text.split(whereSeparator: \.isWhitespace).allSatisfy { $0.count <= 30 && !Self.hasLongNumber($0) }
            && text.filter(\.isNumber).count <= 12
    }

    private static func hasLongNumber(_ word: Substring) -> Bool {
        word.split { !$0.isNumber }.contains { $0.count >= 6 }
    }

    static func short(_ text: String) -> String {
        let line = text.split(whereSeparator: \.isWhitespace).joined(separator: " ")
        // What the user can't see here they are told of, so that nothing is agreed to unseen.
        return line.count > 200 ? "\(line.prefix(180))\u{2026} and \(line.count - 180) more characters" : line
    }

    // MARK: - What a button does

    /// Buttons that spend, publish or sign up, besides those that the safety check knows. Nobody watches here, so rather one
    /// question too many. `typed`: what waits there to be sent, which makes a message of "Reply" and "Share".
    static func commits(_ name: String, typed: String = "") -> Bool {
        let words = SkillText.words(name), text = words.joined(separator: " ")
        guard name.count <= 36, let first = words.first else { return false }
        if !typed.isEmpty, ["reply", "comment", "share", "register", "book", "reserve"].contains(first) { return true }
        return ["pay", "buy", "subscribe", "donate", "bid", "publish", "post", "tweet", "send", "delete"].contains(first) || text == "confirm"
            || ["book now", "order now", "sign up", "apply now", "create account", "create my account", "start free trial"].contains(text)
            || ["confirm and", "confirm order", "confirm booking", "confirm purchase", "confirm payment", "complete order", "complete booking"].contains { text.hasPrefix($0) }
    }

    /// An answer of the user's can be in it: they have given one, and not every word is from what they said for the task.
    private func mayHoldAnAnswer(_ text: String, _ place: Place) -> Bool { place.told.values.contains { !SkillText.words($0).isEmpty } && !isUsersOwn(text) }

    /// What goes out with a press, when that counts as sending. Nil: nothing does, or it is only looked up.
    ///
    /// Two of the exceptions are not made where something of the user's could go out unasked: a search with several fields that
    /// may hold an answer of theirs, and a plain button beside another form, whose text a script could send as well.
    func message(in press: ErrandPress, at place: Place) -> String? {
        if !press.others.isEmpty, Self.isTheirs(place) || mayHoldAnAnswer(press.others, place) { return [press.text, press.others].filter { !$0.isEmpty }.joined(separator: ", ") }
        return press.sends && (!press.isSearch || (press.isOfSeveral && mayHoldAnAnswer(press.text, place))) ? press.text : nil
    }

    /// Judged like any press in the user's browser after reading a page, but without what the user said: there it can be the
    /// yes, here nobody sees what goes out until the card shows it.
    ///
    /// Two things a page can't be asked beforehand. A script can send what it holds to another site than its form says, or change
    /// where the form goes at the last moment. And what the user has put by hand into a line outside every form is not seen when
    /// a plain button is pressed: only what the task has typed, and boxes for longer texts.
    private func pressing(_ element: PageElement?, _ press: ErrandPress?, at place: Place) -> Risk? {
        let name = element?.name ?? "", message = press.flatMap { self.message(in: $0, at: place) }, elsewhere = Self.elsewhere(press?.to ?? "", place)
        let text = message ?? press?.text ?? "", typed = text.isEmpty ? place.typed : text
        let risk = SafetyGate.evaluateRisk(
            for: ActionStep(op: "press", target: name), frontmostApp: "Safari", frontmostBundleID: "com.apple.Safari", targetElementTitle: name, webTainted: true,
            // This is not the user's Safari, and hidden sites are never opened here.
            privacyShieldEnabled: false,
            outbound: SafetyOutboundContext(recentTypedText: typed, windowTitle: place.title, confirmSends: true, pageHost: place.host)
        )
        // What the page does counts, in every language. The words are for a button that sends nothing typed, such as "Delete".
        let button = name.isEmpty ? "a button without a name" : "\u{201C}\(Self.short(name))\u{201D}"
        guard risk != nil || Self.commits(name, typed: typed) || !elsewhere.isEmpty || message != nil else {
            // The last press of an order often sends nothing that was typed just now. The site knows the user, or has had it before.
            guard let press, press.posts, Self.isTheirs(place) || place.sentTo.contains(Self.site(place.host)) else { return nil }
            let once = press.form.isEmpty ? nil : [Self.siteKey(place), name, press.form].joined(separator: "\n")
            return once.map(place.agreed.contains) == true ? nil : Risk(why: "Press \(button) on \(place.host)?", once: once)
        }
        if let risk, risk.hardBlocked { return Risk(why: risk.reason, isNever: true) }
        let what = typed.isEmpty ? "" : ", with \u{201C}\(Self.short(typed))\u{201D}"
        return Risk(why: "Press \(button) on \(place.host)\(what)?\(elsewhere)")
    }

    /// For the question, when a form does not go where its page is from.
    private static func elsewhere(_ to: String, _ place: Place) -> String {
        guard !to.isEmpty else { return "" }
        guard let url = URL(string: to), let scheme = url.scheme, ["http", "https"].contains(scheme), let host = url.host.map(RequestedSitePolicy.canonical) else { return " It goes to \(short(to))." }
        if host != RequestedSitePolicy.canonical(place.host) { return " It goes to \(host)." }
        return place.isSecure && scheme == "http" ? " It goes to \(host) without encryption." : ""
    }
}
