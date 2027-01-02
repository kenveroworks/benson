import AppKit
import CoreImage
import Foundation

/// How a phone gets to this Mac.
enum PhoneWay: String, CaseIterable, Sendable { case wifi, tailscale }

/// What Settings shows and switches: whether phones may use Benson, how they get here, and which.
@MainActor
final class PhoneRemote: ObservableObject {
    static let shared = PhoneRemote(state: .shared, secret: .keychain, hands: JarvisOrchestrator.shared.handsForPhone(), file: kept)

    static let title = "Phone access"
    static let detail = "Opens in your phone\u{2019}s browser. This Mac has to be on and unlocked."
    static let howTitle = "Connection", add = "Add a phone", unpair = "Remove", scan = "Scan with your phone\u{2019}s camera."

    static func name(of way: PhoneWay) -> String { way == .tailscale ? "Anywhere, with Tailscale" : "Same wifi" }

    static func detail(of way: PhoneWay) -> String {
        way == .tailscale
            ? "Needs Tailscale on both. You can talk, and allow things with your face or fingerprint."
            : "Use a wifi you trust. Sending, paying and deleting are allowed at the Mac."
    }

    private static let kept = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first?
        .appendingPathComponent("Benson", isDirectory: true).appendingPathComponent("phones.json")
    private enum Key { static let isOn = "jarvis.phone.isOn", way = "jarvis.phone.way", port = "jarvis.phone.port" }

    @Published private(set) var isOn: Bool
    @Published private(set) var way: PhoneWay
    @Published private(set) var phones: [PairedPhone]
    /// Why phones can't get here right now, and what helps. Nil when they can.
    @Published private(set) var problem: String?
    /// The code on the screen.
    @Published private(set) var code: NSImage?
    /// One more phone is to come.
    @Published private var isAdding = false
    /// Settings is open at this place.
    private var isWatched = false
    private var showing: Task<Void, Never>?

    let desk: PhoneDesk
    private let tailscale: Tailscale
    private let defaults: UserDefaults
    private var page: String?
    /// One change of the way in after the other.
    private var turn: Task<Void, Never>?

    init(state: AppState, secret: PhoneSecret, hands: PhoneDesk.Hands, file: URL?, tailscale: Tailscale = .onThisMac, defaults: UserDefaults = .standard) {
        (self.tailscale, self.defaults) = (tailscale, defaults)
        let desk = PhoneDesk(state: state, secret: secret, hands: hands, file: file), isOn = defaults.bool(forKey: Key.isOn)
        (self.desk, self.isOn) = (desk, isOn)
        way = defaults.string(forKey: Key.way).flatMap(PhoneWay.init) ?? .wifi
        phones = isOn ? desk.paired : []
        desk.onChange = { [weak self] in self?.look() }
    }

    /// The app has started: phones that were let in before get in again. Without one there is nobody to open for.
    func start() {
        if isOn, !phones.isEmpty { Task { await inTurn { await self.open() } } }
    }

    func turn(_ isOn: Bool) async {
        self.isOn = isOn
        defaults.set(isOn, forKey: Key.isOn)
        phones = desk.paired
        isAdding = false
        renew()
        guard isOn else { return await inTurn { await self.close() } }
        // Without a phone the door opens with the first code.
        if !phones.isEmpty { await inTurn { await self.open() } }
    }

    func go(_ way: PhoneWay) async {
        guard way != self.way else { return }
        showing?.cancel()
        await inTurn {
            await self.close()
            self.way = way
            self.defaults.set(way.rawValue, forKey: Key.way)
            if self.isOn, !self.phones.isEmpty { await self.open() }
        }
        renew()
    }

    // MARK: - The code

    /// The code is there by itself until a phone is. After that it takes a click.
    var showsCode: Bool { isOn && (phones.isEmpty || isAdding) }

    /// Settings is open at this place, or no longer. A code that nobody looks at is no longer good.
    func watch(_ isWatched: Bool) {
        guard isWatched != self.isWatched else { return }
        self.isWatched = isWatched
        if !isWatched { isAdding = false }
        renew()
    }

    func add() {
        isAdding = true
        renew()
    }

    private func renew() {
        showing?.cancel()
        (showing, code) = (nil, nil)
        desk.dropCode()
        guard isWatched, showsCode else { return closeWhenNobodyIsLeft() }
        showing = Task { [weak self] in
            while !Task.isCancelled, let rest = await self?.newCode() { try? await Task.sleep(for: .seconds(rest)) }
        }
    }

    /// Puts a code on the screen, or says in `problem` why no phone can get here. Then how long to wait for the next one: the
    /// wifi may come back, and Tailscale may be switched on meanwhile.
    private func newCode() async -> TimeInterval? {
        await inTurn { await self.open() }
        guard !Task.isCancelled else {
            closeWhenNobodyIsLeft()
            return nil
        }
        code = problem == nil ? page.flatMap { Self.drawn(desk.newCode(for: $0)) } : nil
        return code == nil ? 5 : PhoneDesk.codeLife - 20
    }

    func remove(_ phone: PairedPhone) { desk.remove(phone) }

    private func look() {
        let now = desk.paired
        let isOther = now.count != phones.count
        if now != phones { phones = now }
        guard isOther else { return closeWhenNobodyIsLeft() }
        // A phone has used the code, or one has gone.
        isAdding = false
        renew()
    }

    private var isNobodyLeft: Bool { desk.isOpen && desk.paired.isEmpty && !desk.hasCode && !(isWatched && showsCode) }

    /// No phone, no code: then nothing listens here. The one that was just removed is told first.
    private func closeWhenNobodyIsLeft() {
        guard isNobodyLeft else { return }
        Task {
            try? await Task.sleep(for: .seconds(2))
            await inTurn { if self.isNobodyLeft { await self.close() } }
        }
    }

    private func inTurn(_ work: @escaping @MainActor () async -> Void) async {
        let before = turn
        let mine = Task {
            await before?.value
            await work()
        }
        turn = mine
        await mine.value
    }

    private func open() async {
        guard isOn else { return }
        (page, problem) = way == .tailscale ? await throughTailscale() : overWifi()
    }

    private func overWifi() -> (String?, String?) {
        guard let address = PhoneAddress.onThisNetwork() else { return (nil, "This Mac isn\u{2019}t on a network right now.") }
        return listens(onlyFromHere: false) ? ("http://\(address):\(desk.port)", nil) : (nil, Self.noPort)
    }

    private static let noPort = "No way in is free on this Mac. Restart it and try again."

    private func throughTailscale() async -> (String?, String?) {
        let there = await tailscale.look()
        guard there.isThere else { return (nil, "Tailscale isn\u{2019}t on this Mac. Get it free at tailscale.com, here and on your phone.") }
        guard let name = there.name else { return (nil, "Tailscale is off or signed out.") }
        guard listens(onlyFromHere: true) else { return (nil, Self.noPort) }
        if let trouble = await tailscale.open(port: desk.port) { return (nil, "Tailscale says: \(trouble)") }
        return ("https://\(name):\(desk.port)", nil)
    }

    /// One that is open already stays, so that a phone that is waiting is not cut off.
    private func listens(onlyFromHere: Bool) -> Bool {
        if desk.isOpen { return true }
        guard desk.open(port: UInt16(clamping: defaults.integer(forKey: Key.port)), onlyFromHere: onlyFromHere) else { return false }
        // The address on the phone has the port in it.
        defaults.set(Int(desk.port), forKey: Key.port)
        return true
    }

    private func close() async {
        let port = desk.port
        desk.close()
        (page, problem, code) = (nil, nil, nil)
        if way == .tailscale, port > 0 { await tailscale.close(port: port) }
    }

    /// "Used today", for the list in Settings.
    static func lastUsed(_ phone: PairedPhone, now: Date = Date(), calendar: Calendar = .current) -> String {
        guard let seen = phone.seenAt else { return "Not used yet" }
        let days = calendar.dateComponents([.day], from: calendar.startOfDay(for: seen), to: calendar.startOfDay(for: now)).day ?? 0
        return days <= 0 ? "Used today" : days == 1 ? "Used yesterday" : "Used \(days) days ago"
    }

    /// One square of it is one pixel. The white around it belongs to it.
    static func drawn(_ text: String) -> NSImage? {
        guard let filter = CIFilter(name: "CIQRCodeGenerator") else { return nil }
        filter.setValue(Data(text.utf8), forKey: "inputMessage")
        filter.setValue("M", forKey: "inputCorrectionLevel")
        guard let made = filter.outputImage, let image = CIContext().createCGImage(made, from: made.extent) else { return nil }
        return NSImage(cgImage: image, size: made.extent.size)
    }
}
