import CoreGraphics
import Foundation

/// The screen and the time, as the waiting code sees them. Tests put an app with a timetable in its place, and a clock
/// that needs no waiting.
@MainActor
protocol ScreenSource: AnyObject {
    /// Milliseconds of a clock that only runs forward.
    var nowMs: Int { get }
    func sleep(_ ms: Int) async
    /// Until something on screen moves or the app says something: `ms` at most.
    func waitForMovement(_ ms: Int) async
    /// Reads the window in front. `usable`: what is in it can be pressed by its number afterwards. The numbers of the list
    /// that the model saw stay good either way.
    func read(limit: Int, usable: Bool) async -> DesktopContextSnapshot
    /// A step is about to touch the app, with the pointer at `point`.
    func stepBegins(at point: CGPoint?)
    /// It touched nothing after all, so what moves still comes from the step before it.
    func stepWasNone()
    /// It has done so.
    func stepActed()
    /// When the picture last moved since the step, away from these places. nil when it did not, or nobody can tell.
    func movedAt(awayFrom quiet: [CGRect]) -> Int?
    /// The picture is followed there and stood still before the step, so that no movement means that the step did nothing.
    func seesPicture(at point: CGPoint) -> Bool
    /// Whether what has the keyboard takes text. nil when the app does not say.
    func keyboardTakesText() async -> Bool?
    /// Where the thing is that has the keyboard. nil when the app does not say.
    func keyboardPlace() async -> CGRect?
    /// How long the text is in the field that has the keyboard. nil when it does not say.
    func textLength() async -> Int?
    /// The button of the dialog or window in front that Enter stands for. nil when it names none, as in a web page.
    func enterButton() async -> EnterButton?
    /// Something keeps moving that stood still before the step.
    var keepsMoving: Bool { get }
    /// When a control was last scrolled into view for a press.
    var scrolledAt: Int { get }
    func pageLoad(of app: pid_t) async -> PageLoad
    /// Whether the page has come to rest, from a browser that says so itself. nil when none does.
    func pageSettles(within ms: Int) async -> Bool?
    /// How a file lies on disk now. nil when it is not there.
    func file(at path: String) async -> OpenDocument?
}

/// The button that Enter stands for.
struct EnterButton: Sendable, Equatable {
    let frame: CGRect
    let isEnabled: Bool
}

/// Follows the window in front while Benson works: what the model saw, what is there now, and what came and went in
/// between. All waiting goes through here. It ends on what is seen on screen, and the limits are only for when nothing
/// comes (rule 1). The same as `ScreenWatch.cs` on Windows and Linux.
@MainActor
final class ScreenWatch {
    /// A named control may take this long to appear, and one that the model saw this long to turn up again.
    static let nameMs = 2_500, spotMs = 1_200
    /// A press may take this long to show. Less when the next control is known and still there: digits on a calculator.
    static let effectMs = 1_200, knownNextMs = 300
    static let windowMs = 8_000, pageMs = PageLoadPolicy.maxWaitMs
    /// When nothing has come or moved for this long, a control that is not there yet will not come by itself.
    static let quietMs = 500
    /// The button that Enter stands for may stay grey this long after something was typed.
    static let enterMs = 1_000
    /// A text that got longer by an Enter and stays so.
    static let newLineMs = 40
    /// A list that is being drawn anew may hold everything twice for this long.
    static let redrawMs = 120
    /// A drop-down moves something in the picture before the app says what is in its list. The picture alone counts after this.
    static let listMs = 400
    /// Two looks this far apart with a control in one place mean that it stands still.
    static let samePlaceMs = 50
    static let commandPollMs = 100, commandLookMs = 400
    /// Something older is read again before a step, so that what changed by itself is not taken for its work.
    static let staleMs = 800
    static let restOfAnswerMs = 800
    /// What changes this soon after a step may still be its work.
    static let lateMs = 4_000
    private static let mostWindows = 4, mostNews = 60

    private let source: ScreenSource
    private let interrupted: () -> Bool
    private var limit = 120

    /// The list that went to the model with its last request.
    private(set) var seen: DesktopContextSnapshot?
    private(set) var seenDigest: ScreenDigest?
    /// The newest reading.
    private(set) var now: DesktopContextSnapshot?
    private(set) var nowDigest: ScreenDigest?
    /// Right before the last step.
    private(set) var before: ScreenDigest?
    /// What came since then.
    private var answer: StepAnswer?
    /// Whether the last step showed on screen. nil when that is not known, because nothing was waited for.
    private(set) var answered: Bool?
    /// The last click only put the cursor somewhere.
    private(set) var isAtCursor = false
    private var doubted: (words: String, title: String)?
    private var isUsable = false
    private var nowAt = 0, beforeAt = 0, changedAt = Int.min / 2, inputAt = Int.min / 2
    /// Benson has scrolled to a control since the model was shown the list, so other controls show now.
    private var hasScrolled = false
    private var expected = StepExpectation.nothing
    private(set) var mayHaveOpened = false
    /// A step was meant for something that the step before it did not bring, such as a question that the app did not ask.
    private(set) var waitedForNothing = false
    private var hasActed = false
    private var byPress = false
    private var pressedInPopup = false
    private var wroteInNew = false
    /// The last step has a name that says that a dialog asks for more, as "Character…" does. `askedFor`: the dialogs that
    /// came with such steps of this reply.
    private var asksInDialog = false, askedFor: Set<String> = []
    private var choseAt: Int?
    static let choiceMs = 400
    /// How long the text was before Enter was pressed in it, and since when it is longer.
    private var writing: (length: Int, longerSince: Int?)?, aboutToEnter: Int?
    /// The last Enter only began a new line, as in a letter.
    private(set) var beganNewLine = false
    private var quiet: [CGRect] = []
    private var pressed: AXNodeSnapshot?
    /// What the press before the last step was on, and the screen until then, when it brought something.
    private var opened: (by: AXNodeSnapshot, before: ScreenDigest)?
    /// The screen before the first of the menus that opened one after another.
    private var underMenus: ScreenDigest?
    private var moving = OwnMovement()
    private var came: [ScreenDigest.Item] = []
    private var windows: [ScreenDigest] = []
    /// Puts back what `beforeInput` changed, until its step has done something.
    private var undo: (() -> Void)?
    private var awaited: (name: String, role: String?, near: String?)?
    /// It has come, and its steps have gone on. That counts once until something else is done, or they would go round and round.
    private var cameBack: (name: String, role: String?, near: String?)?
    private var earlier: (seen: DesktopContextSnapshot?, digest: ScreenDigest?, came: [ScreenDigest.Item], shownAt: Date)?
    /// The document in front, or the one the model saw when another window is in front, as its file lies on disk.
    private(set) var document: OpenDocument?
    private var shownAt = Date.distantFuture

    init(source: ScreenSource, interrupted: @escaping () -> Bool) {
        self.source = source
        self.interrupted = interrupted
    }

    private var isOver: Bool { interrupted() || Task.isCancelled }
    private var sinceInput: Int { source.nowMs - inputAt }
    private var age: Int { source.nowMs - nowAt }

    // MARK: - Looks

    /// The model gets this list next. Everything from here on is told as a change to it. `ageMs`: how long ago it was
    /// read, for a request that began while the user was still speaking.
    func show(_ shown: DesktopContextSnapshot, limit: Int, ageMs: Int = 0) {
        let digest = ScreenDigest(shown)
        noteMenus()
        earlier = (seen, seenDigest, came, shownAt)
        if let nowDigest { remember(nowDigest, leftFor: digest) }
        if let old = seenDigest, !ScreenChange.isSameWindow(old, digest) { moving = OwnMovement() }
        (seen, seenDigest) = (shown, digest)
        (now, nowDigest) = (shown, digest)
        (document, shownAt) = (shown.document, Date(timeIntervalSinceNow: Double(-ageMs) / 1000))
        nowAt = source.nowMs - ageMs
        (before, beforeAt, answer) = (digest, nowAt, StepAnswer(before: digest, pressed: nil))
        hasScrolled = false
        self.limit = limit
        isUsable = true
        expected = .nothing
        (pressed, answered, mayHaveOpened) = (nil, nil, false)
        (hasActed, waitedForNothing, wroteInNew) = (false, false, false)
        (asksInDialog, askedFor) = (false, [])
        (came, undo) = ([], nil)
    }

    /// The model never answered to the list it was last shown, because the screen changed first. What happened is told as
    /// a change to the list before it.
    func takeBack() {
        guard let earlier else { return }
        (seen, seenDigest, shownAt) = (earlier.seen, earlier.digest, earlier.shownAt)
        came = earlier.came + came
        self.earlier = nil
    }

    /// What the steps since the last look did, compared with the list that is about to be shown.
    func receipt(_ fresh: DesktopContextSnapshot) -> String {
        let digest = ScreenDigest(fresh)
        note(digest)
        // For an answer from knowledge only a few controls were read. What this look has beside them is not new.
        guard let seenDigest, limit >= ControlList.lines else { return ScreenReceipt.heading + "nothing yet" }
        let change = ScreenChange.between(seenDigest, digest, ignoring: moving), title = (was: seenDigest.window, now: digest.window)
        // What an app that is slow to answer, or does not answer at all, says nothing of may still be there.
        if digest.isPartial || digest.isEmpty { return ScreenReceipt.write(change.withoutGone, title: title) }
        let there = Set(digest.items.map(ScreenReceipt.name)).union(digest.otherNames.compactMap { $0.split(separator: "\u{1F}").last.map(String.init) })
        let flashed = came.filter { !there.contains(ScreenReceipt.name($0)) && !moving.movesByItself($0) }
        return ScreenReceipt.write(change, flashed: flashed.suffix(3).map(ScreenReceipt.name), title: title)
    }

    var changeSinceLook: ScreenDifference? {
        guard let seenDigest, let nowDigest else { return nil }
        return ScreenChange.between(seenDigest, nowDigest, ignoring: moving)
    }

    /// The last step brought up controls beside what was there, as a menu does. Some of them are only there while the
    /// pointer is over them. A page or a window that took the place of another does not need it. A menu that took the place
    /// of the menu before it does, and what an unfinished reading leaves out may still be there.
    var broughtMore: Bool {
        guard let before, let nowDigest, ScreenChange.isSameWindow(before, nowDigest),
              !ScreenChange.between(before, nowDigest, ignoring: moving).appeared.isEmpty else { return false }
        let old = pressedInMenu ? before : underMenus ?? before
        return nowDigest.isPartial || ScreenChange.between(old, nowDigest, ignoring: moving).gone.count < ScreenChange.manyGone
    }

    /// What was pressed had come with the menu. What takes the menu's place then is no other menu, but what was chosen in it.
    private var pressedInMenu: Bool {
        guard let pressed, let underMenus else { return false }
        return !underMenus.items.contains { $0.role == pressed.role && $0.title == pressed.title } && !underMenus.otherNames.contains("\(pressed.role)\u{1F}\(pressed.title)")
    }

    /// To be called before `before` moves on to the next step or look.
    private func noteMenus() { if hasActed { underMenus = broughtMore ? underMenus ?? before : nil } }

    /// The screen now, for what a name means on it.
    var changed: ChangedScreen? { now.map(changed) }
    /// The same for a longer reading of it.
    func changed(_ now: DesktopContextSnapshot) -> ChangedScreen {
        ChangedScreen(now: now, seen: seenDigest, before: before, mayHaveOpened: mayHaveOpened, openedList: openedList, isInMenu: openedList || byPress && pressedInPopup, wroteInNew: wroteInNew)
    }
    var openedList: Bool { byPress && pressed.map(TargetResolver.opensAList) == true }

    /// The screen just as the model was shown it, where nothing is new.
    var asShown: ChangedScreen? { seen.map { ChangedScreen(now: $0, seen: seenDigest, before: seenDigest, mayHaveOpened: false) } }

    @discardableResult
    private func look(usable: Bool) async -> ScreenDigest {
        let snapshot = await source.read(limit: limit, usable: usable), digest = ScreenDigest(snapshot)
        document = if let shown = snapshot.document { shown } else if let path = seen?.document?.path { await source.file(at: path) } else { nil }
        nowAt = source.nowMs
        if let last = nowDigest {
            if ScreenChange.answered(before: last, now: digest, byPress: false, ignoring: moving) { changedAt = nowAt }
            remember(last, leftFor: digest)
        }
        (now, nowDigest, isUsable) = (snapshot, digest, usable)
        answer?.note(digest)
        note(digest)
        return digest
    }

    /// Another window is in front now. The one before may come back when that one closes.
    private func remember(_ left: ScreenDigest, leftFor now: ScreenDigest) {
        guard left.app > 0, !left.isPartial, !left.isEmpty, !ScreenChange.isSameWindow(left, now) else { return }
        windows.removeAll { ScreenChange.isSameWindow($0, left) }
        windows.append(left)
        if windows.count > Self.mostWindows { windows.removeFirst() }
    }

    /// Remembers names that were not there at the last look, so that a message that has gone again is still told.
    private func note(_ reading: ScreenDigest) {
        guard came.count < Self.mostNews else { return }
        var known = Set((seenDigest.map { Array($0.items) } ?? []).map(ScreenReceipt.name)).union(came.map(ScreenReceipt.name))
        for item in reading.items.sorted(by: { ($0.y, $0.x, $0.title) < ($1.y, $1.x, $1.title) }) {
            let name = ScreenReceipt.name(item)
            // What a menu or dialog held is no news once it has closed; a message that came and went is.
            if !item.inPopup, ScreenReceipt.hasWords(name), known.insert(name).inserted { came.append(item) }
        }
    }

    /// The document's file was written since the model looked. A model that cannot see that saves again and again, or waits
    /// for a question that the app did not ask.
    var isSaved: Bool { document?.isSaved(since: seen?.document, lookedAt: shownAt) ?? false }

    // MARK: - A step

    /// Reads again when the newest reading is old. To be called before `beforeInput`.
    func ensureFresh() async {
        if now == nil || age > Self.staleMs { await look(usable: true) }
    }

    /// To be called right before a step touches the app, so that what it does can be told from what was there.
    func beforeInput(_ expected: StepExpectation, pressed: AXNodeSnapshot? = nil, at point: CGPoint? = nil, byPress: Bool = false) {
        undo = takeBackStep()
        if asksInDialog { askedFor.formUnion(newPopups.filter { before?.popups.contains($0) != true }.map(\.name)) }
        asksInDialog = false
        opened = if self.byPress, let pressed = self.pressed, let before, let nowDigest, ScreenChange.between(before, nowDigest, ignoring: moving).bringsAnything { (pressed, before) } else { nil }
        noteMenus()
        (before, beforeAt) = (nowDigest, nowAt)
        let item = pressed.flatMap { control in nowDigest?.items.first { $0.role == control.role && $0.title == control.title && PressTargetPolicy.samePlace($0.frame, control.frame) } }
        answer = nowDigest.map { StepAnswer(before: $0, pressed: item) }
        self.expected = expected
        self.byPress = byPress
        pressedInPopup = pressed.map { changed?.isInPopup($0) ?? false } ?? false
        if pressed == nil, point == nil { noteKeys() }
        (writing, aboutToEnter, beganNewLine) = (aboutToEnter.map { ($0, nil) }, nil, false)
        mayHaveOpened = expected == .change
        hasActed = true
        self.pressed = pressed
        (awaited, cameBack, answered) = (nil, nil, nil)
        quiet = pressed.map { [$0.frame.insetBy(dx: -8, dy: -8)] } ?? []
        // The field that loses the keyboard loses its cursor and its colour with it.
        for item in nowDigest?.items ?? [] where item.isFocused && item.h <= TargetResolver.oneLineHeight { quiet.append(item.frame.insetBy(dx: -8, dy: -8)) }
        if let point { quiet.append(CGRect(x: point.x - 24, y: point.y - 24, width: 48, height: 48)) }
        source.stepBegins(at: point ?? pressed?.center)
        inputAt = source.nowMs
    }

    private func takeBackStep() -> () -> Void {
        let screen = (before, beforeAt, answer, answered, quiet), dialogs = (asksInDialog, askedFor, opened, underMenus)
        let step = (expected, byPress, pressedInPopup, pressed, mayHaveOpened, hasActed), rest = (writing, aboutToEnter, beganNewLine, wroteInNew, awaited, cameBack)
        return { [unowned self] in
            (before, beforeAt, answer, answered, quiet) = screen
            (asksInDialog, askedFor, opened, underMenus) = dialogs
            (expected, byPress, pressedInPopup, pressed, mayHaveOpened, hasActed) = step
            (writing, aboutToEnter, beganNewLine, wroteInNew, awaited, cameBack) = rest
            source.stepWasNone()
        }
    }

    /// The step that began found nothing to do: no app, tab or window of that name. Nothing comes of it, so what is waited
    /// for is still what the step before it does. To be called before `afterInput`.
    func didNothing() {
        undo?()
        undo = nil
    }

    /// The step before this one has pressed `control` and brought something, such as its list: how often each name was there
    /// until then. nil when the last press was on something else, or did nothing.
    func namesBeforeOpening(_ control: AXNodeSnapshot) -> [String: Int]? {
        guard let opened, PressTargetPolicy.samePlace(opened.by.frame, control.frame) else { return nil }
        return Dictionary(opened.before.items.map { ("\($0.role)\u{1F}\($0.title)", 1) } + opened.before.otherNames.map { ($0, 1) }, uniquingKeysWith: +)
    }

    /// The step is done, and waiting for what it does counts from here. `instead`: what it turned out to be, such as an
    /// app that was open already.
    func afterInput(instead: StepExpectation? = nil) {
        source.stepActed()
        (inputAt, undo) = (source.nowMs, nil)
        if let instead { expected = instead }
    }

    /// The text that a one-line field came with, when the model has not seen that field and no step has been in it. `used`: what
    /// the steps before this one went to.
    func cameWith(_ field: AXNodeSnapshot?, used: [AXNodeSnapshot]) -> String? {
        guard let field, field.h > 0, field.h <= TargetResolver.oneLineHeight, let old = field.value, old.contains(where: { !$0.isWhitespace }) else { return nil }
        func isIt(_ other: AXNodeSnapshot) -> Bool { PressTargetPolicy.samePlace(other.frame, field.frame) || other.role == field.role && !other.title.isEmpty && other.title == field.title }
        return used.contains(where: isIt) || seen.map { ($0.elements + $0.alsoVisible).contains(where: isIt) } ?? true ? nil : old
    }

    private func noteKeys() {
        guard !wroteInNew, let changed else { return }
        wroteInNew = (changed.now.elements + changed.now.alsoVisible).contains { changed.isInPopup($0) && !changed.wasSeen($0) }
    }

    /// To be called right before Enter. `hasTyped`: into the field where the keyboard is, by the step before.
    /// A file dialog keeps "Open" grey until it has looked up the name that was typed, and an Enter before that does nothing.
    func beforeEnter(hasTyped: Bool) async {
        if now?.hasPage != true {
            let start = source.nowMs
            while let button = await source.enterButton(), !button.isEnabled, source.nowMs - start < Self.enterMs, !isOver { await source.sleep(Self.samePlaceMs) }
        }
        aboutToEnter = hasTyped ? await source.textLength() : nil
    }

    /// Enter began a new line in the text that a step has just written, as in a letter. It has sent nothing, and nothing
    /// more comes of it. Only once it has been seen for a moment: a page may add the line and send the text right after.
    private func seesNewLine() async -> Bool {
        guard let writing else { return false }
        guard let length = await source.textLength(), length > writing.length else {
            self.writing?.longerSince = nil
            return false
        }
        let since = writing.longerSince ?? source.nowMs
        self.writing?.longerSince = since
        beganNewLine = source.nowMs - since >= Self.newLineMs
        return beganNewLine
    }

    /// Benson has just filled this field. The list is as new as that now, or the text would be taken for something that the
    /// next step brought.
    func learn(_ field: AXNodeSnapshot, holds value: String) {
        guard let digest = nowDigest, let old = digest.items.first(where: { $0.isControl && PressTargetPolicy.samePlace($0.frame, field.frame) }) else { return }
        nowDigest = digest.replacing(old, value: value)
    }

    /// Waits until the last press shows, so that the next step meets the screen it leads to. Ends at once when there is
    /// nothing to wait for. `next`: the control the next step is for, when the model has seen it. `typesNext`: the next step
    /// writes. After a click on no control, as in the middle of an editor, the cursor is all that moves then, which shows
    /// nothing to wait for: it is enough that the keyboard is in something that takes text. The same goes for a number field,
    /// unless the press met one of its arrows. It is no text field, so an app may not tell of it.
    func effect(next: AXNodeSnapshot? = nil, typesNext: Bool = false) async {
        let expected = expected
        self.expected = .nothing
        isAtCursor = false
        let isNumber = pressed.map { TargetResolver.isNumberField(role: $0.role) } == true
        let putsCursor = typesNext && expected == .change && byPress && (isNumber || pressed.map { TargetResolver.isInteractive(role: $0.role) } != true)
        guard expected != .nothing else { return }
        let limit = switch expected {
        case .window: Self.windowMs
        case .page: Self.pageMs
        case .atOnce: Self.knownNextMs
        default: next != nil && pressed != nil && next?.frame != pressed?.frame ? Self.knownNextMs : Self.effectMs
        }
        while !isOver {
            var isShown = await seesNewLine()
            let screen = await look(usable: true)
            if !isShown { isShown = await shows(expected, screen) }
            if putsCursor, isShown || sinceInput >= Self.knownNextMs, let before, !ScreenChange.answered(before: before, now: screen, byPress: false, ignoring: moving) {
                isAtCursor = await source.keyboardTakesText() ?? isNumber
            }
            if isShown { answered = true }
            if isShown || isAtCursor { return }
            // What has begun to move by then is a dialog on its way out.
            let most = expected == .atOnce && (source.keepsMoving || source.movedAt(awayFrom: quiet) != nil) ? Self.effectMs : limit
            guard sinceInput < most else { break }
            if writing?.longerSince != nil { await source.sleep(20) } else { await source.waitForMovement(min(100, max(20, most - sinceInput))) }
        }
        if sinceInput >= Self.effectMs { answered = false }
    }

    private func shows(_ expected: StepExpectation, _ screen: ScreenDigest) async -> Bool {
        guard let before else { return true }
        if screen.isPartial { return false }
        let isAnswer = ScreenChange.answered(before: before, now: screen, byPress: byPress, ignoring: moving)
        func isAtRest(_ ms: Int) -> Bool { source.movedAt(awayFrom: quiet).map { source.nowMs - $0 >= ms } ?? true }
        switch expected {
        case .window:
            // A start picture or an empty window comes first. It is the app's own once it has something to press, or has
            // stood still for a while.
            return !ScreenChange.isSameWindow(before, screen) && (screen.items.contains(where: \.isControl) || sinceInput > 1_000 && isAtRest(800))
        case .page:
            guard isAnswer else { return false }
            switch await source.pageLoad(of: screen.app) {
            case .loaded: return true
            case .loading: return false
            case .unknown: return answer?.isStillLoading(screen, seen: before, ignoring: moving) != true && isAtRest(300)
            }
        default:
            // Until the list is there, a press on the page behind would go before it, and the list would open afterwards.
            let still = byPress && pressed.map(TargetResolver.opensAList) == true ? Self.listMs : RestWatch.pixelsStillMs
            return isAnswer || source.movedAt(awayFrom: quiet).map { source.nowMs - $0 >= still } ?? false
        }
    }

    /// What a switch says after it was pressed, as soon as that is something else than before (rule 2.9). nil when the app
    /// does not tell. `opened`: it brought new controls instead. It wants something first, such as a phone number, and that
    /// is where the task goes on. `read`: what it says now.
    func switchAfterPress(was: Bool, read: () async -> Bool?) async -> (state: Bool?, opened: Bool) {
        let start = source.nowMs
        var openedAt: Int?, lookedAt = start
        while true {
            let state = await read()
            if state != was { return (state, false) }
            let now = source.nowMs
            if openedAt == nil, now - lookedAt >= 100, let before {
                if !ScreenChange.between(before, await look(usable: false), ignoring: moving).appeared.isEmpty { openedAt = source.nowMs }
                lookedAt = source.nowMs
            }
            // Some do both: they go on and show what can be set.
            if now - start >= Self.effectMs || openedAt.map({ source.nowMs - $0 >= RestWatch.stillMs * 2 }) == true || isOver { return (state, openedAt != nil) }
            await source.sleep(20)
        }
    }

    /// A click at `point` is for what the steps of this reply have put there, and not for the control that the model saw at
    /// that spot. Either the last step opened a menu, a list or a palette over it. Nobody reckons with a dialog, so there the
    /// step has to name what is at that point. Or the control was in a dialog that is closed by now, and the step does not
    /// name it. `words`: what the step calls its goal.
    func isForWhatIsThereNow(_ point: CGPoint, called words: String) -> Bool {
        guard hasActed, let seen, let changed, let was = PressTargetPolicy.listedControl(at: point, in: seen.elements + seen.alsoVisible, popups: seen.popups, inPopup: seen.popupIDs),
              words.isEmpty || !NameMatching.mentions(words, was.title) else { return false }
        if let dialog = seen.popups.last(where: { !$0.frame.isEmpty && $0.frame.contains(was.center) }), !changed.now.popups.contains(where: { $0.name == dialog.name || $0.frame.contains(was.center) }) { return true }
        guard mayHaveOpened, let there = control(at: point), changed.isInPopup(there), changed.isNew(there) else { return false }
        let isDialog = !openedList && changed.now.popups.contains { popup in popup.frame.contains(point) && !seen.popups.contains(popup) }
        return !isDialog || !words.isEmpty && NameMatching.mentions(words, there.title)
    }

    /// To be called after such a step. What the same reply gives a point for after that is in the dialog, and not behind it.
    func dialogAsks() { asksInDialog = true }

    /// Something was chosen from a list of the app itself. The list says so before the app has taken it over: a file that was
    /// saved within 100 ms after "Desktop" was chosen went to the folder before it, every time.
    func chose(_ control: AXNodeSnapshot?) { choseAt = control.map { now?.pageIDs.contains($0.id) == true } == true ? nil : source.nowMs }

    /// To be called before a step that uses what was chosen. A page takes it over at once.
    func letChoiceCount() async {
        guard let at = choseAt else { return }
        choseAt = nil
        let left = at + Self.choiceMs - source.nowMs
        if left > 0, now?.hasPage != true || now?.popups.isEmpty == false { await source.sleep(left) }
    }

    private var newPopups: [OpenPopup] { (now?.popups ?? []).filter { seen?.popups.contains($0) != true } }

    /// The point lies in a dialog that a step of this reply has asked for. It comes a moment after the menu has closed, and
    /// has to be at rest.
    func isForDialogAskedFor(_ point: CGPoint) async -> Bool {
        func isInIt() -> Bool { newPopups.contains { $0.frame.contains(point) && (asksInDialog || askedFor.contains($0.name)) } }
        while asksInDialog, !isOver, !openedSomething, sinceInput < Self.effectMs {
            await source.waitForMovement(min(100, max(20, Self.effectMs - sinceInput)))
            await look(usable: true)
        }
        if isInIt() { await settle() }
        return isInIt()
    }

    /// What is listed at that spot now.
    func control(at point: CGPoint) -> AXNodeSnapshot? {
        now.flatMap { PressTargetPolicy.listedControl(at: point, in: $0.elements + $0.alsoVisible, popups: $0.popups, inPopup: $0.popupIDs) }
    }

    /// Why a click at `point` is not taken when its own words name another control of the same kind than the one there: the
    /// place of one product and the name of the next. nil when the words fit the place, or fit nothing or several, and
    /// when the same click comes again: it is meant like that.
    func doubt(aClickAt point: CGPoint, called words: String) -> String? {
        guard !words.isEmpty, let now else { return nil }
        let all = now.elements + now.alsoVisible
        guard let there = PressTargetPolicy.listedControl(at: point, in: all, popups: now.popups, inPopup: now.popupIDs), !there.title.trimmingCharacters(in: .whitespaces).isEmpty,
              !NameMatching.mentions(words, there.title), doubted.map({ $0 == (words, there.title) }) != true else { return nil }
        let role = TargetResolver.normalizedRole(there.role)
        let named = all.filter { TargetResolver.normalizedRole($0.role) == role && NameMatching.mentions(words, $0.title) }
        guard named.count == 1 else { return nil }
        doubted = (words, there.title)
        return "not clicked: \"\(there.title.prefix(60))\" is at that spot, and not what you called it. Press \"\(named[0].title.prefix(60))\" by its name if that is the one"
    }

    /// The one text field that has come since the model looked. A step that opens something to write in is followed by the
    /// writing.
    func onlyNewField() async -> AXNodeSnapshot? {
        if !isUsable || age > Self.samePlaceMs * 2 { await look(usable: true) }
        guard let changed else { return nil }
        let new = (changed.now.elements + changed.now.alsoVisible).filter { TargetResolver.isTextField(role: $0.role) && $0.isEnabled != false && !changed.wasSeen($0) }
        return new.count == 1 ? new[0] : nil
    }

    /// To be called right before text is typed, for `tookText`.
    func beforeTyping() {
        noteKeys()
        source.stepBegins(at: nil)
    }

    /// Whether anything on screen has changed since the typing began. When nothing has, no field took the text. What only
    /// went away meanwhile, such as a bubble that closed, says nothing about it. Also true when nobody can tell, or when a
    /// text field has the keyboard for certain.
    func tookText() async -> Bool {
        guard let now, let was = nowDigest, source.seesPicture(at: CGPoint(x: now.windowFrame.midX, y: now.windowFrame.midY)), await source.keyboardTakesText() != true else { return true }
        let start = source.nowMs
        var hasMoved = false
        while true {
            let screen = await look(usable: false), change = ScreenChange.between(was, screen, ignoring: moving)
            if !change.updated.isEmpty || change.bringsAnything { return true }
            let closed = was.popups.map(\.frame).filter { frame in !screen.popups.contains { $0.frame.contains(CGPoint(x: frame.midX, y: frame.midY)) } } + change.gone.filter(\.inPopup).map(\.frame)
            let moves = source.movedAt(awayFrom: closed) != nil || source.keepsMoving
            // The picture shows that something closed a moment before the list does.
            if moves, hasMoved { return true }
            hasMoved = moves
            if source.nowMs - start >= RestWatch.noChangeMs || isOver { return isOver }
            await source.sleep(40)
        }
    }

    // MARK: - Before the next look

    /// Waits until the screen has answered the last step and is at rest, so that the next picture shows the result and not
    /// the way there (rules 1.5 and 1.6). `isEnd`: nothing comes after this, so an answer that is late is worth waiting for.
    /// `saves`: a step was to save the document. Its file says when that is done.
    @discardableResult
    func settle(isEnd: Bool = false, saves: Bool = false) async -> RestOutcome {
        let began = source.nowMs
        if expected == .window {
            await effect()
            inputAt = source.nowMs
        }
        let expected = expected
        self.expected = .nothing
        func outcome(_ end: RestWatch.End, _ looks: Int) -> RestOutcome {
            if end == .nothingChanged { if answered != true { answered = false } } else if end == .still { answered = true }
            return RestOutcome(end: end, pictureChanged: source.movedAt(awayFrom: []) != nil, waitedMs: source.nowMs - began, looks: looks)
        }
        // Where the browser itself says when the page is at rest, nothing knows it better.
        if byPress || expected == .page, await source.pageSettles(within: expected == .page ? Self.pageMs : RestWatch.limitMs) != nil {
            await look(usable: false)
            return outcome(.still, 1)
        }
        let saves = saves && document != nil
        let noChange = switch expected {
        case .page: Self.pageMs
        case _ where saves: RestWatch.lastAnswerMs
        // Also after what it does was waited for: the rest of it may still come.
        default: !mayHaveOpened ? RestWatch.quietNoChangeMs : isEnd ? RestWatch.lastAnswerMs : RestWatch.noChangeMs
        }
        var watch = RestWatch(
            seen: hasScrolled ? before : seenDigest, before: before, answer: answer, moving: moving, earlier: windows, byPress: byPress, scrolled: source.scrolledAt > beforeAt,
            noChangeMs: noChange, loadingMs: expected == .page ? Self.pageMs : RestWatch.loadingMs, trustsPicture: !isEnd || !mayHaveOpened || pressed == nil && Self.isThin(changed?.now), waitsForFile: saves
        )
        var first: ScreenDigest?, looks = 0
        while !isOver {
            let screen = await look(usable: false)
            looks += 1
            let page = screen.hasPage ? await source.pageLoad(of: screen.app) : .unknown
            let marks = first.map { ScreenChange.highlights(before: $0, now: screen) } ?? []
            if first == nil { first = screen }
            let step = watch.next(screen, atMs: sinceInput, pixelsAt: source.movedAt(awayFrom: quiet + marks).map { $0 - inputAt }, keepsMoving: source.keepsMoving, isWorking: isWorkingOnIt, isSaved: saves && isSaved, page: page)
            switch step {
            case .done(let end):
                return outcome(end, looks)
            case .lookAgain(let ms): await source.sleep(ms)
            }
        }
        return outcome(.limit, looks)
    }

    /// Before the fresh eyes look, when the user has already heard "done". An app may answer in two parts: the tick at once, and
    /// the row that then leaves the list a moment later. With the picture from in between, they call that a gap.
    func awaitRestOfAnswer() async {
        let left = Self.restOfAnswerMs - sinceInput
        if left > 0, !isOver { await source.sleep(left) }
    }

    /// For what takes longer than a step: waits until something has come since the last step and is at rest. False when
    /// nothing did in that time.
    func awaitSomething(atMostMs: Int) async -> Bool {
        var watch = RestWatch(seen: seenDigest, before: before, answer: answer, moving: moving, earlier: windows, byPress: byPress, noChangeMs: atMostMs, limitMs: atMostMs + Self.quietMs, trustsPicture: false)
        while !isOver {
            let screen = await look(usable: false), page = screen.hasPage ? await source.pageLoad(of: screen.app) : .unknown
            switch watch.next(screen, atMs: sinceInput, pixelsAt: source.movedAt(awayFrom: quiet).map { $0 - inputAt }, isWorking: isWorkingOnIt, page: page) {
            case .done(let end):
                if end == .nothingChanged { answered = false } else if end == .still { answered = true }
                return end == .still
            case .lookAgain(let ms): await source.sleep(ms)
            }
        }
        return false
    }

    /// For a command: waits until it has ended. A program that shows a window ends only when somebody closes it, so its
    /// window, once it is there and at rest, will do as well. `owns`: whether an app is the command's own. A script that
    /// brings another app to the front is still at work there.
    func awaitEnd(atMostMs: Int, owns: (pid_t) -> Bool = { _ in false }, hasEnded: () -> Bool) async -> CommandState {
        let start = source.nowMs, app = nowDigest?.app
        while !hasEnded(), source.nowMs - start < atMostMs, !isOver {
            await source.sleep(Self.commandPollMs)
            guard !hasEnded(), age >= Self.commandLookMs else { continue }
            let screen = await look(usable: false)
            guard screen.app > 0, screen.app != app, !screen.isPartial, owns(screen.app), source.nowMs - changedAt >= Self.quietMs else { continue }
            return .showsWindow
        }
        return hasEnded() ? .ended : .goesOn
    }

    /// After OK or Enter in a dialog, keys still go to that dialog while it is on its way out. Waits until it is gone and the
    /// window behind it is there, or until it plainly stays.
    func leaveDialog() async {
        guard let before, !before.popups.isEmpty, !(await isKeyboardOutside(before.popups)) else { return }
        while sinceInput < Self.effectMs, (nowDigest?.popups.count ?? 0) >= before.popups.count, !isOver {
            await source.sleep(Self.samePlaceMs)
            await look(usable: false)
        }
        await settle()
    }

    /// The keyboard is in none of these for certain. A notice in the corner of a window is listed as a dialog too, and never
    /// takes the keyboard.
    private func isKeyboardOutside(_ popups: [OpenPopup]) async -> Bool {
        guard let keyboard = await source.keyboardPlace(), !keyboard.isNull else { return false }
        return popups.allSatisfy { !$0.frame.isEmpty && !$0.frame.intersects(keyboard) }
    }

    /// The name of a dialog that the model saw and that is still open, in the way of the keyboard. nil when there is none.
    func dialogInTheWay() async -> String? {
        guard let open = now?.popups.last, seenDigest?.popups.contains(where: { $0.name == open.name }) == true, !(await isKeyboardOutside([open])) else { return nil }
        return open.name
    }

    /// The same after a step that was to finish it: Enter, or `pressed`, the button that Enter stands for.
    func dialogThatStayed(afterPress pressed: AXNodeSnapshot?) async -> String? {
        guard let dialog = await dialogInTheWay(), let button = await source.enterButton(), pressed.map({ PressTargetPolicy.samePlace($0.frame, button.frame) }) ?? true else { return nil }
        return dialog
    }

    /// Enter was pressed in a dialog, which is to close it, and the next step means a control behind that dialog. By hand
    /// nobody could press there before it is gone, but an app does it when it is asked to, and then its dialogs get mixed
    /// up. Waits until it is gone. The name of the dialog when it plainly stays. `known`: the control, when the step gives
    /// its number or its place.
    func dialogThatStays(over name: String, role: String?, near: String?, known: AXNodeSnapshot?) async -> String? {
        guard !name.isEmpty || known != nil, let before, !before.popups.isEmpty, before.items.contains(where: { $0.isFocused && $0.inPopup }) else { return nil }
        await look(usable: true)
        while let screen = changed, screen.now.popups.count >= before.popups.count {
            var meant = known.flatMap { known in screen.now.elements.first { $0.role == known.role && $0.title == known.title && PressTargetPolicy.samePlace($0.frame, known.frame) } }
            if meant == nil, !name.isEmpty, case .one(let match, _) = screen.pick(label: name, role: role, near: near, orLonger: false) { meant = match.node }
            guard let meant, !screen.isPartOfPopup(meant) else { return nil }
            if sinceInput >= Self.effectMs || isOver { return screen.now.popups.last?.name ?? "" }
            await source.sleep(Self.samePlaceMs)
            await look(usable: true)
        }
        return nil
    }

    // MARK: - Finding what a step means

    struct Found {
        let pick: TargetResolver.Pick
        let screen: ChangedScreen
        /// It was given up because nothing moved any more, not because its time was over. A slow app may still bring it.
        var mayStillCome = false
        /// These cells of a sheet were meant, and the control is the first of them.
        var cells: CellRange?
    }

    /// The cell of a sheet that has this address, or where to begin with several. In a sheet "C2" is the cell, also while the
    /// box with the address of the chosen cell says the same. A size of paper in a list that lies over it can be called "A4".
    /// `lines`: whole rows and columns as well, for when nothing else has that name.
    func cell(_ name: String, lines: Bool = false) -> (node: AXNodeSnapshot, several: CellRange?)? {
        now.flatMap { $0.popups.isEmpty ? $0.grid?.cell(name, lines: lines) : nil }
    }

    /// The cell that a step means, once it is there. nil when the name is no address, or no sheet is in front.
    func cellInSheet(_ name: String) async -> ReadyControl? {
        guard now?.grid != nil, now?.popups.isEmpty == true, CellAddress.chosen(name) != nil else { return nil }
        if cell(name) == nil { await look(usable: true) }
        if case .one(let match, _) = await find(name, orLonger: false).pick, SheetGrid.isCell(match.node.id) { return .ready(match.node) }
        return cellIsElsewhere(name).map { .refused($0) }
    }

    /// Why a cell that would have to be scrolled to is not pressed.
    func cellIsElsewhere(_ name: String) -> String? {
        guard let now, let grid = now.grid, now.popups.isEmpty, cell(name) == nil, let address = CellAddress.chosen(name) else { return nil }
        return SheetGrid.notOnScreenDetail(address, box: grid.nameBox(in: now.elements + now.alsoVisible))
    }

    /// The address that a step writes into the box over a sheet that says which cell is chosen.
    func addressWritten(into field: AXNodeSnapshot?, _ text: String?) -> String? {
        guard let now, let grid = now.grid, let field, let box = grid.nameBox(in: now.elements + now.alsoVisible), PressTargetPolicy.samePlace(box.frame, field.frame) else { return nil }
        return CellAddress.chosen(text)
    }

    /// The control called `name`, once it is there, can be used and stands still (rule 1.2). Nothing else is ever chosen in
    /// its place: when it does not come, or several answer to it, the pick says so. `orLonger`: see `TargetResolver.bestMatch`.
    /// `inPicture`: the app lists so little that the name has to be looked for in the picture, once the screen is at rest.
    /// `addresses`: where links of one name lead, asked only for a tie.
    func find(
        _ name: String, role: String? = nil, near: String? = nil, orLonger: Bool, limitMs: Int = nameMs, inPicture: Bool = false,
        addresses: (DesktopContextSnapshot) async -> [Int: String] = { _ in [:] }
    ) async -> Found {
        let start = source.nowMs
        var held: AXNodeSnapshot?, several: (names: [String], at: Int)?, isNew = false
        while true {
            if !isNew, !isUsable || now == nil || age > Self.samePlaceMs * 2 {
                await look(usable: true)
                isNew = true
            }
            guard let screen = changed else { return Found(pick: .none, screen: ChangedScreen(now: .nothing, seen: nil, before: nil, mayHaveOpened: false)) }
            func found(_ cell: (node: AXNodeSnapshot, several: CellRange?)) -> Found {
                (awaited, several) = (nil, nil)
                return Found(pick: .one(TargetResolver.Match(node: cell.node), needsScroll: false), screen: screen, cells: cell.several)
            }
            if let cell = cell(name) { return found(cell) }
            var pick = screen.pick(label: name, role: role, near: near, orLonger: orLonger)
            if case .none = pick, let cell = cell(name, lines: true) {
                if isNew { return found(cell) }
                // A button of that name may have come since.
                await look(usable: true)
                isNew = true
                continue
            }
            if case .several = pick {
                let known = await addresses(screen.now)
                if !known.isEmpty { pick = screen.pick(label: name, role: role, near: near, orLonger: orLonger, address: { known[$0] }) }
            }
            let isLast = source.nowMs - start >= limitMs || isOver
            switch pick {
            case .one(let match, let needsScroll):
                (awaited, several) = (nil, nil)
                if needsScroll || isLast { return Found(pick: pick, screen: screen) }
                // Plain text of that name, or a longer one that nobody asked for, will do once nothing better can come.
                if screen.isFirm(match, orLonger: orLonger) || (screen.mayBeALabel(match) ? isQuiet : isSettled) {
                    // It is where the model saw it, or where it was a moment ago, so nothing is moving here.
                    if screen.stoodThere(match.node) || held.map({ PressTargetPolicy.samePlace($0.frame, match.node.frame) }) == true { return Found(pick: pick, screen: screen) }
                    held = match.node
                }
            case .several(let rivals):
                // Two of one name for a moment is a list that is being drawn anew. Two that stay are a choice for the model.
                let names = rivals.map { "\($0.title)@\($0.x),\($0.y)" }.sorted()
                if several?.names != names { several = (names, source.nowMs) }
                if isLast || source.nowMs - (several?.at ?? 0) >= Self.redrawMs { return Found(pick: pick, screen: screen) }
            case .greyedOut:
                if isLast { return Found(pick: pick, screen: screen) }
            case .none:
                if isLast || isQuiet, hasActed, mayHaveOpened, !broughtSomething { waitedForNothing = true }
                if isLast { return Found(pick: pick, screen: screen) }
                if inPicture, isSettled { return Found(pick: pick, screen: screen) }
                if isQuiet {
                    awaited = (name, role, near)
                    return Found(pick: pick, screen: screen, mayStillCome: true)
                }
            }
            if held != nil { await source.sleep(Self.samePlaceMs) } else { await source.waitForMovement(80) }
            await look(usable: true)
            isNew = true
        }
    }

    /// The last step opened a menu or a dialog, or something new came in one that was open.
    var openedSomething: Bool {
        guard let changed, let before else { return false }
        return changed.now.popups.contains { !before.popups.contains($0) } || (changed.now.elements + changed.now.alsoVisible).contains { changed.isInPopup($0) && changed.isNew($0) }
    }

    /// The last step brought controls or words: they were not there before it, or they were gone in between, as in a list
    /// that is loaded again.
    var broughtSomething: Bool { nowDigest.flatMap { answer?.hasBrought($0, ignoring: moving) } ?? false }

    /// The button that was pressed is still there and cannot be pressed any more, and nothing has come: the app is working
    /// on it, however long that takes.
    var isWorkingOnIt: Bool {
        guard byPress, let pressed, pressed.isEnabled != false, let nowDigest, !broughtSomething else { return false }
        return nowDigest.items.contains { $0.isControl && !$0.isEnabled && $0.role == pressed.role && $0.title == pressed.title && PressTargetPolicy.samePlace($0.frame, pressed.frame) }
    }

    /// The app lists so little about its window that the picture has to say the rest.
    static func isThin(_ list: DesktopContextSnapshot?) -> Bool { list.map { ($0.elements + $0.alsoVisible).count < ScreenshotPolicy.thinList } ?? false }

    /// The last step has shown what it does, or has had the time to, and the list has been the same for a moment.
    private var isSettled: Bool {
        guard source.nowMs - changedAt >= RestWatch.stillMs, let nowDigest else { return false }
        guard sinceInput < RestWatch.noChangeMs, let before else { return true }
        return ScreenChange.answered(before: before, now: nowDigest, byPress: byPress, ignoring: moving) && !onlyClosed
    }

    private var onlyClosed: Bool { nowDigest.flatMap { answer?.onlyClosed($0, ignoring: moving, earlier: windows) } ?? false }

    /// The app has done what the last step asked for, and has been still since. Nothing more comes of it, so waiting longer
    /// for a control that is not there is of no use.
    private var isQuiet: Bool {
        guard let nowDigest, !nowDigest.isPartial, !source.keepsMoving else { return false }
        let last = max(changedAt, inputAt, source.movedAt(awayFrom: quiet) ?? Int.min)
        return source.nowMs - last >= Self.quietMs && !(before.flatMap { answer?.isStillLoading(nowDigest, seen: $0, ignoring: moving) } ?? false)
    }

    /// Asks again and again until `ready` gives the control that the model saw, for a step by number or by point: it may be
    /// drawn anew or greyed out for a moment (rule 1.2). The last refusal when it does not come.
    func waitUntilReady(_ ready: () async -> ReadyControl) async -> ReadyControl {
        let found = await retry(ready) { if case .refused = $0 { true } else { false } }
        // A page can answer a press at once. Only a look from before the press, with everything in its new place, shows that.
        if case .ready = found, source.scrolledAt > nowAt {
            await look(usable: false)
            hasScrolled = true
        }
        return found
    }

    func retry<T>(_ attempt: () async -> T, while isRefused: (T) -> Bool) async -> T {
        let start = source.nowMs
        while true {
            let found = await attempt()
            guard isRefused(found), source.nowMs - start < Self.spotMs, !isOver else { return found }
            await look(usable: false)
            if isQuiet { return found }
            await source.waitForMovement(Self.samePlaceMs * 2)
        }
    }

    /// The control that was given up last has come after all, and can be pressed.
    var hasCome: Bool {
        awaited.map { awaited in cameBack.map { $0 == awaited } != true && changed?.isThere(awaited.name, role: awaited.role, near: awaited.near, itself: true) == true } ?? false
    }

    /// The steps that waited for it go on.
    func goesOn() { cameBack = awaited }

    // MARK: - While the model thinks

    /// Returns true as soon as the screen has changed so much since the list was shown that an answer to it is of no use
    /// (rule 7): controls came or went, a dialog opened, another window is in front. False when it is cancelled first.
    func becomesOutdated() async -> Bool {
        var last = nowDigest
        let hadCome = hasCome
        while !Task.isCancelled {
            let readAt = nowAt
            await source.waitForMovement(600)
            // Something moves all the time on some pages. That is no reason to read without a pause.
            let rest = 250 - (source.nowMs - readAt)
            if rest > 0 { await source.sleep(rest) }
            guard !Task.isCancelled else { return false }
            let screen = await look(usable: false)
            guard !screen.isPartial, !screen.isEmpty, let seenDigest else { continue }
            if let last { moving.note(before: last, now: screen) }
            last = screen
            if ScreenChange.makesOutdated(seen: seenDigest, now: screen, ignoring: moving, sinceInputMs: sinceInput) || (!hadCome && hasCome) { return true }
        }
        return false
    }

    /// One look, for a request that began while the user was still speaking: is it still the screen it was about?
    func isOutdated() async -> Bool {
        let screen = await look(usable: false)
        guard !screen.isPartial, !screen.isEmpty, let seenDigest else { return false }
        return ScreenChange.makesOutdated(seen: seenDigest, now: screen, ignoring: moving, sinceInputMs: sinceInput)
    }

    /// The last step in few words, for the log.
    var brought: String {
        guard let before, let nowDigest else { return "" }
        return ScreenReceipt.short(ScreenChange.between(before, nowDigest, ignoring: moving))
    }
}

extension DesktopContextSnapshot {
    /// No window at all.
    static let nothing = DesktopContextSnapshot(
        appName: "", bundleID: "", pid: 0, windowTitle: "", windowFrame: .zero, screenSize: .zero, elements: [], secureFieldRects: [], elapsedMs: 0
    )
}
