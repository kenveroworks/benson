import AppKit
import ApplicationServices
import CoreGraphics
import Foundation

// Before the next look: wait until the screen has answered the last step and stands still, so that the model sees where
// the step led and not the way there. The same rules as `ScreenWatch.cs` on Windows and Linux.

// MARK: - A page that is on its way

/// Whether the page in the front window is still coming. `unknown` when the app has no page or does not say.
public enum PageLoad: String, Sendable, Equatable {
    case loading, loaded, unknown

    /// `browserSays`: what the browser itself says, from the moment a page was asked for. `areaLoaded`: what the page on
    /// screen says, which is the old one until the new one answers. `finishedSinceStep`: a page reported that it was
    /// done after the step; nil when nobody asked.
    static func state(browserSays: Bool?, areaLoaded: Bool?, finishedSinceStep: Bool?) -> PageLoad {
        if browserSays == false || areaLoaded == false { return .loading }
        guard areaLoaded == true else { return .unknown }
        return browserSays == true || finishedSinceStep != false ? .loaded : .unknown
    }

    /// Safari keeps "IsPageLoaded=true" or "=false" in the identifier of the view around its page: within about 35 ms
    /// after a link was pressed, and in every language.
    static func browserSays(identifier: String) -> Bool? {
        guard let mark = identifier.range(of: "IsPageLoaded=") else { return nil }
        return identifier[mark.upperBound...].hasPrefix("true") ? true : identifier[mark.upperBound...].hasPrefix("false") ? false : nil
    }
}

// MARK: - When it stands still

/// Decides from looks fed to it whether the screen stands still (rules 1.5 and 1.6). Times are ms after the step.
public struct RestWatch: Sendable {
    public static let noChangeMs = 650, stillMs = 80, limitMs = 1_800, loadingMs = 2_500
    /// A step that often shows nothing (a hover, a scroll at the end, typed text): no change for this long is enough.
    public static let quietNoChangeMs = 180
    /// At the end of a task: a server that is slow may still come back with a question.
    public static let lastAnswerMs = 1_500
    /// For what comes in after a page has loaded.
    static let afterLoadingMs = 600
    /// A picture that moved with no change in the list has to stop for this long.
    static let pixelsStillMs = 120
    /// The sign of a busy browser may pause for this long.
    static let busyGapMs = 400
    /// A window with nothing in it that does not move is not going to have anything.
    static let emptyWindowMs = 1_000

    public enum End: String, Sendable, Equatable {
        case still, nothingChanged = "nothing changed", limit, loadingLimit = "still loading"
    }
    public enum Step: Sendable, Equatable { case lookAgain(inMs: Int), done(End) }

    private var seen: ScreenDigest?
    private var before: ScreenDigest?
    private var answer: StepAnswer?
    private let scrolled: Bool
    private let byPress: Bool
    private let noChange: Int
    private let loading: Int
    private let trustsPicture: Bool
    private let waitsForFile: Bool
    private var limit: Int
    private var held: (screen: ScreenDigest, atMs: Int)?
    private var last: ScreenDigest?
    private let movedBefore: OwnMovement
    /// With what kept changing since the step, so that a clock does not hold up the rest.
    private var moving: OwnMovement
    private let earlier: [ScreenDigest]
    private var loadingUntil: Int?
    private var hasLoaded = false
    private var busyAt: Int?

    /// `seen`: the list the model answered. `before`: the look right before the step. `moving`: what moved by itself
    /// before the step. `earlier`: windows that were in front before this one, the last one last. `scrolled`: Benson
    /// scrolled to the control first, so everything has moved since `before` and the first look after the press is what
    /// later ones are compared with. `trustsPicture`: something that moved in the picture is an answer although the list
    /// stayed as it was. At the end of a task it is not: a menu that fades or a mark around the button comes before the
    /// answer does, and nothing would look again. `waitsForFile`: a document is being saved. Only its file says when that is
    /// done, and something new on screen can be a question about it. `answer`: what the looks since the step have shown,
    /// when there were some.
    init(
        seen: ScreenDigest?, before: ScreenDigest?, answer: StepAnswer? = nil, moving: OwnMovement = OwnMovement(), earlier: [ScreenDigest] = [], byPress: Bool, scrolled: Bool = false,
        noChangeMs: Int = noChangeMs, loadingMs: Int = loadingMs, limitMs: Int = limitMs, trustsPicture: Bool = true, waitsForFile: Bool = false
    ) {
        self.seen = seen
        self.before = before
        self.answer = answer ?? before.map { StepAnswer(before: $0, pressed: nil) }
        self.moving = moving
        movedBefore = moving
        self.earlier = earlier
        self.byPress = byPress
        self.scrolled = scrolled
        noChange = noChangeMs
        loading = loadingMs
        limit = limitMs
        self.trustsPicture = trustsPicture && !waitsForFile
        self.waitsForFile = waitsForFile
    }

    /// `pixelsAt`: when the picture last changed, away from the pressed control. `keepsMoving`: the window
    /// was still before the step and has kept changing since. `isWorking`: the pressed button is greyed out until the app
    /// is done with it. `isSaved`: the file that is waited for was written.
    public mutating func next(_ now: ScreenDigest, atMs: Int, pixelsAt: Int?, keepsMoving: Bool = false, isWorking: Bool = false, isSaved: Bool = false, page: PageLoad) -> Step {
        if scrolled, last == nil, before?.app == now.app, before?.window == now.window { (seen, before, answer) = (now, now, answer?.starting(at: now)) }
        answer?.note(now)
        if let last = last ?? before { moving.note(before: last, now: now) }
        last = now
        if keepsMoving { busyAt = atMs }
        // What changes after the step is its answer, also the second time: a heading that says how far a form has come, a
        // counter that began to run. Only what moved before the step does so by itself.
        let answered = before.map { ScreenChange.answered(before: $0, now: now, byPress: byPress, ignoring: movedBefore) } ?? true
        // What only closed is half an answer: what the command in that menu brings is still to come.
        let onlyClosed = answered && answer?.onlyClosed(now, ignoring: movedBefore, earlier: earlier) == true
        let brought = !waitsForFile || answer?.hasBrought(now, ignoring: movedBefore) != false
        let hasCome = isSaved || answered && !onlyClosed && brought
        /// Something turns while the list stays as it was: the server has not answered. After a step that often shows
        /// nothing, it is only something that plays.
        let isTurning = keepsMoving && !hasCome && noChange > Self.quietNoChangeMs
        func isLoading() -> Bool {
            if page == .loading || isTurning || isWorking { return true }
            // The browser does not say, but it is showing that it is busy.
            if page == .unknown, now.hasPage, let busyAt, atMs - busyAt < Self.busyGapMs, !answered { return true }
            guard let seen, answer?.isStillLoading(now, seen: seen, ignoring: movedBefore) ?? ScreenChange.isStillLoading(seen: seen, now: now, ignoring: movedBefore) else { return false }
            return seen.app == now.app || atMs < Self.emptyWindowMs
        }

        if let until = loadingUntil, !hasLoaded {
            guard !isLoading() else { return atMs >= until ? .done(.loadingLimit) : .lookAgain(inMs: 50) }
            // The page is there. What it still brings in gets a moment.
            hasLoaded = true
            limit = atMs + Self.afterLoadingMs
            held = nil
        }

        var end: End?
        let same = held.map { !ScreenChange.answered(before: $0.screen, now: now, byPress: false, ignoring: moving) } ?? false
        if !same { held = (now, atMs) }
        // A window that could only be read in part says nothing yet.
        if now.isPartial { held = nil }
        if same, let held, atMs - held.atMs >= Self.stillMs {
            // What was busy may have been something else on the page, such as an advert.
            if hasLoaded || hasCome { end = answered || isSaved || pixelsAt != nil ? .still : .nothingChanged }
            else if !onlyClosed, let pixelsAt, trustsPicture || atMs >= noChange { if atMs - pixelsAt >= Self.pixelsStillMs { end = .still } }
            else if atMs >= noChange { end = answered ? .still : .nothingChanged }
        }
        if end == nil, atMs >= limit || (isTurning && atMs >= noChange) { end = .limit }
        guard let end else { return .lookAgain(inMs: max(20, min(Self.stillMs - (atMs - (held?.atMs ?? atMs)), Self.stillMs))) }
        guard !hasLoaded, isLoading() else { return .done(end) }
        loadingUntil = atMs + loading
        return .lookAgain(inMs: 50)
    }
}

/// What the wait before a look came to.
public struct RestOutcome: Sendable, Equatable {
    public let end: RestWatch.End
    /// Whether anything moved in the picture, also at the pressed control.
    public let pictureChanged: Bool
    public let waitedMs: Int
    public let looks: Int
}

// MARK: - The live side

extension AccessibilityEngine {
    /// Whether the page in the front window of `pid` is still coming. `since`: when the step began (system uptime), so
    /// that the old page, which is of course loaded, is not taken for the new one. A Chromium browser says nothing until
    /// the new page answers, so right after a press it is `unknown` there.
    public func pageLoad(pid: pid_t, since: Double? = nil) -> PageLoad {
        guard pid > 0, isTrusted(prompt: false) else { return .unknown }
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.15)
        var windowObj: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedWindowAttribute as CFString, &windowObj) == .success,
              let window = Self.asAXElement(windowObj) else { return .unknown }
        let names = [kAXRoleAttribute, kAXIdentifierAttribute, kAXChildrenAttribute] as CFArray
        var browserSays: Bool?, queue: [(AXUIElement, Int)] = [(window, 0)], at = 0
        while at < queue.count, at < 400 {
            let (element, depth) = queue[at]
            at += 1
            AXUIElementSetMessagingTimeout(element, 0.1)
            var raw: CFArray?
            guard AXUIElementCopyMultipleAttributeValues(element, names, [], &raw) == .success, let got = raw as? [Any], got.count == 3 else { continue }
            if let says = (got[1] as? String).flatMap(PageLoad.browserSays(identifier:)) { browserSays = says }
            if got[0] as? String == "AXWebArea" {
                var loadedObj: CFTypeRef?, progressObj: CFTypeRef?
                AXUIElementCopyAttributeValue(element, "AXLoaded" as CFString, &loadedObj)
                AXUIElementCopyAttributeValue(element, "AXLoadingProgress" as CFString, &progressObj)
                return PageLoad.state(
                    browserSays: browserSays,
                    areaLoaded: PageLoadPolicy.isLoaded(loaded: Self.extractBool(loadedObj), progress: (progressObj as? NSNumber)?.doubleValue),
                    finishedSinceStep: since.map { SettleDetector.shared.sawPageLoad(since: $0, pid: pid) }
                )
            }
            if depth < 14, let children = got[2] as? [AXUIElement] { queue += children.prefix(40).map { ($0, depth + 1) } }
        }
        return browserSays == false ? .loading : .unknown
    }
}
