import CoreGraphics
import Foundation
@testable import JarvisCore

/// An app whose window changes by a timetable, and the time that goes with it. Every reading takes as long as a real one.
/// The same as `ScriptedApp.cs` on Windows and Linux.
@MainActor
final class ScriptedApp: ScreenSource {
    /// A control or a text of the window. `key` keeps it apart from another of the same name.
    struct Node {
        var node: AXNodeSnapshot
        var isText = false, inPopup = false, inPage = false
    }

    private let jumps: Bool
    private var jumped = 1_000
    private let began = ProcessInfo.processInfo.systemUptime
    private var later: [(at: Int, change: @MainActor () -> Void)] = []
    private var started = 0
    private var pictureMoves: [Int] = []
    private var stepAt = Int.max, wasMoving = false, earlier = (at: Int.max, wasMoving: false)

    var nodes: [Node] = []
    var popups: [OpenPopup] = []
    var further: [AXNodeSnapshot] = []
    var title = "Window", app: pid_t = 7
    var hasPage = false, isPartial = false
    var load = PageLoad.unknown
    /// Whether what has the keyboard takes text. nil: the app does not say.
    var keyboardTakes: Bool?
    /// Where the keyboard is. nil: the app does not say.
    var keyboardAt: CGRect?
    /// How long the text is where the keyboard is.
    var length: Int?
    var enterStandsFor: EnterButton?
    /// The file that the window shows.
    var document: OpenDocument?
    /// The cells of the sheet in the window.
    var grid: SheetGrid?
    var readingMs = 40
    private(set) var readings = 0
    private(set) var pressed: [String] = []
    private(set) var pressedAt: [String: Int] = [:]
    var whenPressed: (@MainActor (String) -> Void)?
    /// A control got another value.
    var whenChanged: (@MainActor (String) -> Void)?
    var scrolledAt = 0
    /// Something for the eye only: raise it and the picture has changed.
    var picture = 0 { didSet { if picture != oldValue { pictureMoves.append(nowMs) } } }
    static let pictureFrame = CGRect(x: 300, y: 200, width: 80, height: 80)

    /// `jumps`: the clock jumps ahead instead of waiting, so a test of a two-second wait takes no time.
    init(jumps: Bool = true) {
        self.jumps = jumps
        started = nowMs
        set(Self.button("New", 10, 10), Self.button("Open", 100, 10))
        guard !jumps else { return }
        // In real time the app goes on whether anybody looks or not.
        Task { @MainActor [weak self] in
            while self != nil {
                self?.catchUp()
                try? await Task.sleep(nanoseconds: 10_000_000)
            }
        }
    }

    // MARK: Time

    var nowMs: Int { jumps ? jumped : Int((ProcessInfo.processInfo.systemUptime - began) * 1000) }

    func sleep(_ ms: Int) async {
        if jumps { jumped += max(1, ms); await Task.yield() } else { try? await Task.sleep(nanoseconds: UInt64(max(1, ms)) * 1_000_000) }
        catchUp()
    }

    func waitForMovement(_ ms: Int) async {
        let end = nowMs + ms, readBefore = pictureMoves.count
        while nowMs < end, !Task.isCancelled {
            await sleep(min(10, end - nowMs))
            if pictureMoves.count > readBefore { return }
        }
    }

    /// Runs a change so many milliseconds after the start of the test, or after now.
    func at(_ ms: Int, _ change: @escaping @MainActor () -> Void) { later.append((started + ms, change)) }
    func `in`(_ ms: Int, _ change: @escaping @MainActor () -> Void) { later.append((nowMs + ms, change)) }

    private func catchUp() {
        while let next = later.indices.filter({ later[$0].at <= nowMs }).min(by: { later[$0].at < later[$1].at }) { later.remove(at: next).change() }
    }

    // MARK: The window

    static func button(_ name: String, _ x: Int, _ y: Int, w: Int = 80, h: Int = 24, enabled: Bool = true, role: String = "Button", value: String? = nil, popup: Bool = false) -> Node {
        Node(node: AXNodeSnapshot(id: 0, role: role, title: name, value: value, x: x, y: y, w: w, h: h, isEnabled: enabled), inPopup: popup)
    }
    static func text(_ words: String, _ x: Int, _ y: Int, popup: Bool = false) -> Node {
        Node(node: AXNodeSnapshot(id: 0, role: "StaticText", title: words, value: nil, x: x, y: y, w: words.count * 7, h: 16), isText: true, inPopup: popup)
    }
    static func field(_ name: String, _ x: Int, _ y: Int, value: String? = nil, focused: Bool = false, popup: Bool = false) -> Node {
        Node(node: AXNodeSnapshot(id: 0, role: "TextField", title: name, value: value, x: x, y: y, w: 200, h: 24, isFocused: focused, isEnabled: true), inPopup: popup)
    }
    static func box(_ name: String, _ x: Int, _ y: Int, on: Bool = false) -> Node { button(name, x, y, w: 120, h: 20, role: "CheckBox", value: on ? "on" : "off") }

    func set(_ new: Node...) { nodes = new }
    func set(_ new: [Node]) { nodes = new }
    func add(_ new: Node...) { nodes += new }
    func remove(_ name: String) { nodes.removeAll { $0.node.title == name } }
    func change(_ name: String, y: Int? = nil, value: String? = nil, enabled: Bool? = nil, focused: Bool? = nil) {
        nodes = nodes.map { old in
            guard old.node.title == name else { return old }
            let n = old.node
            var new = old
            new.node = AXNodeSnapshot(
                id: 0, role: n.role, title: n.title, value: value ?? n.value, x: n.x, y: y ?? n.y, w: n.w, h: n.h, isFocused: focused ?? n.isFocused,
                isEnabled: enabled ?? n.isEnabled, isSelected: n.isSelected, isExpanded: n.isExpanded
            )
            return new
        }
        if value != nil { whenChanged?(name) }
    }

    func snapshot() -> DesktopContextSnapshot {
        catchUp()
        let numbered = nodes.enumerated().map { at, one -> Node in
            var one = one
            let n = one.node
            one.node = AXNodeSnapshot(
                id: at + 1, role: n.role, title: n.title, value: n.value, x: n.x, y: n.y, w: n.w, h: n.h, isFocused: n.isFocused, isEnabled: n.isEnabled, isSelected: n.isSelected,
                isExpanded: n.isExpanded
            )
            return one
        }
        func ids(_ those: (Node) -> Bool) -> Set<Int> { Set(numbered.filter(those).map(\.node.id)) }
        return DesktopContextSnapshot(
            appName: "App", bundleID: "app", pid: app, windowTitle: title, windowFrame: CGRect(x: 0, y: 0, width: 1000, height: 800), screenSize: CGSize(width: 1000, height: 800),
            elements: numbered.filter { !$0.isText }.map(\.node), secureFieldRects: [], elapsedMs: readingMs, staticAnchors: numbered.filter(\.isText).map(\.node), further: further,
            hasPage: hasPage, pageIDs: ids(\.inPage), popupIDs: ids(\.inPopup), popups: popups, isPartial: isPartial, document: document, grid: grid
        )
    }

    func read(limit: Int, usable: Bool) async -> DesktopContextSnapshot {
        readings += 1
        let now = snapshot()
        if readingMs > 0 { if jumps { jumped += readingMs } else { try? await Task.sleep(nanoseconds: UInt64(readingMs) * 1_000_000) } }
        catchUp()
        return now
    }

    func keyboardPlace() async -> CGRect? { keyboardAt }
    func textLength() async -> Int? { length }
    func enterButton() async -> EnterButton? { enterStandsFor }

    func press(_ name: String) {
        catchUp()
        pressed.append(name)
        if pressedAt[name] == nil { pressedAt[name] = nowMs }
        whenPressed?(name)
    }

    // MARK: The picture

    func stepBegins(at point: CGPoint?) {
        earlier = (stepAt, wasMoving)
        stepAt = nowMs
        wasMoving = pictureMoves.filter { $0 > nowMs - 1_000 }.count >= 4
    }
    func stepWasNone() { (stepAt, wasMoving) = earlier }
    func stepActed() {}
    func movedAt(awayFrom quiet: [CGRect]) -> Int? {
        guard !wasMoving, !quiet.contains(where: { $0.contains(Self.pictureFrame) || $0.intersection(Self.pictureFrame).width > 60 }) else { return nil }
        let since = pictureMoves.filter { $0 >= stepAt }
        return keepsMoving ? nil : since.last
    }
    func seesPicture(at point: CGPoint) -> Bool { !wasMoving }
    func keyboardTakesText() async -> Bool? { keyboardTakes }

    var keepsMoving: Bool {
        let since = pictureMoves.filter { $0 >= stepAt }
        return !wasMoving && since.count >= 4 && nowMs - since.last! < 250 && zip(since, since.dropFirst()).suffix(3).allSatisfy { $1 - $0 < 250 }
    }
    func pageLoad(of app: pid_t) async -> PageLoad { load }
    func pageSettles(within ms: Int) async -> Bool? { nil }
    func file(at path: String) async -> OpenDocument? { document?.path == path ? document : nil }
    /// The document is written to its file.
    func saves() { document = document.map { OpenDocument(path: $0.path, written: Date(), size: $0.size + 1) } }

    func watch(interrupted: @escaping () -> Bool = { false }) -> ScreenWatch {
        let watch = ScreenWatch(source: self, interrupted: interrupted)
        watch.show(snapshot(), limit: 120)
        return watch
    }
}
