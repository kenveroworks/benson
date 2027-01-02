import Combine
import CryptoKit
import Foundation
import os

/// What a yes on the phone takes, for the question that is open.
enum PhoneYes: String, Sendable {
    /// The PIN.
    case pin
    /// Face ID or the fingerprint.
    case face
    /// It is answered at the Mac. The phone can still say no.
    case computer
}

/// Benson from the user's phone. The phone opens a page that this Mac serves itself, on the own wifi or through the user's own
/// Tailscale, so there is nobody in between. It is paired once with a code on the screen. What is said there is the user's own
/// command, like one that is typed at the bar; a yes to a question takes more than having the phone in hand.
@MainActor
final class PhoneDesk {
    /// What the phone may do here.
    struct Hands {
        /// A command, or a word about the task that runs. It never answers a question with yes.
        var say: @MainActor (String) -> Void
        var stop: @MainActor () -> Void
        var answer: @MainActor (Bool) -> Void
        /// The screen as the AI would get it, with everything hidden that is hidden there. Nil when there is none.
        var picture: @MainActor () async -> Data?
        /// What was said into the phone, 16 kHz.
        var hear: (@MainActor ([Int16]) async -> String?)?
    }

    /// How long the code on the screen can be used, and how long a new phone may then say how its yes is proved.
    static let codeLife: TimeInterval = 5 * 60, settingUp: TimeInterval = 10 * 60
    /// The longest a phone waits for news in one request.
    nonisolated static let longestWait = Duration.seconds(20)
    private static let mostLines = 40, longestLine = 4_000, longestWords = 2_000, mostKept = 512
    private nonisolated static let longestTalk = 60 * 16_000
    /// A minute of speech in base64 and what is around it. A new phone sends only its name.
    private nonisolated static let longestRequest = longestTalk * 2 * 4 / 3 + 4_096, longestPairing = 2_048
    private nonisolated static let pairing = "pair"
    private static let done = "Done.", stopped = "Stopped.", left = "OK, I left it."

    typealias Told = [String: any Sendable]

    /// What a phone asks for. Fields that an op doesn't know are left alone.
    struct Asked: Decodable, Sendable {
        var n: Int64
        var op, s, text, name, pin, about, client, signature, key, pass, pcm, have: String?
        var id, v: Int?
        var yes: Bool?
    }

    /// The code on the screen, read by the server on its own thread.
    private struct Code: Equatable, Sendable { let key: Data, until: Date }

    /// What of the Mac's state the phone shows. The rest, as the level of the microphone, is no news.
    private struct Seen: Equatable {
        var phase: JarvisPhase = .sleeping
        var status = "", target = ""
        var reply: String?, note: String?
        var isLocked = false
        var question: PendingConfirmation?

        var isBusy: Bool { phase == .thinking || phase == .acting || phase == .confirming }
        var now: String? {
            guard isBusy else { return nil }
            return StatusPillController.resolvedStatusTitle(phase: phase, liveStatusText: status, isScreenRecording: false, recordingCountdown: nil,
                                                            isGuideActive: false, guideProgressLabel: "", liveStatusTarget: target)
        }
        var told: String? { reply?.isEmpty == false ? reply : nil }

        /// Whether the phone would show anything else for it.
        func looks(like other: Seen) -> Bool {
            isBusy == other.isBusy && now == other.now && told == other.told && note == other.note && isLocked == other.isLocked && question == other.question
        }
    }

    private struct Line { let id: Int, who: String, text: String }

    private let state: AppState
    private let hands: Hands
    private let now: @Sendable () -> Date
    private nonisolated let phones: PhoneStore
    private nonisolated let code = OSAllocatedUnfairLock<Code?>(initialState: nil)
    /// New with every start, so nothing that was sent before can be sent again.
    private let start = PhoneSeal.text(PhoneSeal.random(12))
    private var numbers: [String: Set<Int64>] = [:]
    private var lines: [Line] = []
    private var asked: [String: (number: Data, question: Int)] = [:]
    private var waiting: [UUID: CheckedContinuation<Void, Never>] = [:]
    private var server: PhoneServer?
    private var seen = Seen()
    private var questionID = 0, lineID = 0, version = 0
    private var isAnswered = true
    /// What the phone reads when the task it asked for ends without a word.
    private var ending = PhoneDesk.done
    private var watches: Set<AnyCancellable> = []

    /// For Settings: a phone came, went or was used, or the way to them changed.
    var onChange: (@MainActor () -> Void)?

    /// - Parameter file: Where the paired phones are kept. Nil keeps them only in memory.
    init(state: AppState, secret: PhoneSecret, hands: Hands, file: URL?, now: @escaping @Sendable () -> Date = { Date() }) {
        (self.state, self.hands, self.now) = (state, hands, now)
        let told = OSAllocatedUnfairLock<(@Sendable () -> Void)?>(initialState: nil)
        phones = PhoneStore(secret: secret, file: file) { told.withLock { $0 }?() }
        told.withLock { $0 = { [weak self] in Task { @MainActor in self?.onChange?() } } }
        watch(state.$phase) { $0.phase = $1 }
        watch(state.$liveStatusText) { $0.status = $1 }
        watch(state.$liveStatusTarget) { $0.target = $1 }
        watch(state.$replyText) { $0.reply = $1 }
        watch(state.$barNote) { $0.note = $1 }
        watch(state.$isListeningPausedForLock) { $0.isLocked = $1 }
        watch(state.$pendingConfirmation) { $0.question = $1 }
    }

    private func watch<Value>(_ value: Published<Value>.Publisher, _ set: @escaping @MainActor (inout Seen, Value) -> Void) {
        value.sink { [weak self] new in
            MainActor.assumeIsolated {
                guard let self else { return }
                var after = self.seen
                set(&after, new)
                self.look(after)
            }
        }.store(in: &watches)
    }

    var paired: [PairedPhone] { phones.all }
    var isOpen: Bool { server != nil }
    var port: UInt16 { server?.port ?? 0 }

    // MARK: - The way in

    /// Lets phones in. False when no port is free.
    /// - Parameter onlyFromHere: Tailscale brings them: then the wifi gets no door at all.
    func open(port: UInt16, onlyFromHere: Bool) -> Bool {
        server?.stop()
        server = PhoneServer.start(
            onlyFromHere: onlyFromHere, wanted: port > 0 ? port : PhoneServer.firstPort,
            longestBody: { [weak self] in self?.longest(from: $0) ?? 0 },
            answer: { [weak self] in await self?.answer($0, body: $1) ?? .nothing })
        onChange?()
        return isOpen
    }

    func close() {
        server?.stop()
        server = nil
        code.withLock { $0 = nil }
        onChange?()
    }

    /// What the code on the screen says: the page, and behind the # the key for this one pairing. A browser sends nobody what is behind it.
    /// - Parameter page: Where the phone finds this Mac, as "http://192.168.1.5:47113".
    func newCode(for page: String) -> String {
        let made = Code(key: PhoneSeal.random(PhoneSeal.keyBytes), until: now() + Self.codeLife)
        code.withLock { $0 = made }
        return "\(page)/#p=\(PhoneSeal.text(made.key))"
    }

    func dropCode() { code.withLock { $0 = nil } }

    /// A code is on the screen and can still be used.
    var hasCode: Bool { openCode() != nil }

    func remove(_ phone: PairedPhone) {
        phones.remove(phone.id)
        // Whatever it is waiting for ends now.
        news()
    }

    private nonisolated func longest(from phone: String?) -> Int {
        phone == Self.pairing ? (openCode() == nil ? 0 : Self.longestPairing) : phones.find(phone) == nil ? 0 : Self.longestRequest
    }

    private nonisolated func openCode() -> Code? {
        code.withLock { $0 }.flatMap { now() < $0.until ? $0 : nil }
    }

    // MARK: - Requests

    private nonisolated func answer(_ request: PhoneServer.Request, body: Data) async -> PhoneServer.Reply {
        switch (request.method, request.path) {
        case ("GET", "/"): return PhonePage.page ?? .nothing
        case ("GET", "/icon.png"): return PhonePage.icon ?? .nothing
        case ("POST", "/m"):
            guard let id = request.phone else { return .nothing }
            return await sealed(from: id, body: body).map { PhoneServer.Reply(status: 200, type: "application/octet-stream", body: $0) } ?? .refused
        default: return .nothing
        }
    }

    /// Opens a request, does it, and seals the answer to exactly this request. Nil when it is not from a phone of the user.
    nonisolated func sealed(from id: String, body: Data) async -> Data? {
        let phone = id == Self.pairing ? nil : phones.find(id)
        let used = id == Self.pairing ? openCode() : nil
        guard let key = used?.key ?? phone.map(phones.key(of:)), let plain = PhoneSeal.open(body, with: key, about: "ask:\(id)"),
              let asked = try? JSONDecoder().decode(Asked.self, from: plain) else { return nil }
        let told: Told = if let phone { await does(asked, for: phone) } else if let used { await pair(used, name: asked.name) } else { [:] }
        guard let text = try? JSONSerialization.data(withJSONObject: told) else { return nil }
        return PhoneSeal.seal(text, with: key, about: "answer:\(id):\(asked.n)")
    }

    private static func problem(_ what: String) -> Told { ["problem": what] }

    private func does(_ asked: Asked, for phone: PairedPhone) async -> Told {
        // The phone learns the number of this start first. What was overheard before it is worth nothing.
        guard asked.s == start else { return ["s": start] }
        guard isNew(asked.n, from: phone.id) else { return Self.problem("again") }
        switch asked.op {
        case "look": return await latest(for: phone, has: asked.v ?? -1)
        case "say": return say(asked.text)
        case "stop":
            ending = Self.stopped
            hands.stop()
            return [:]
        case "answer": return await answer(asked, from: phone)
        case "number": return number(for: phone, question: asked.id ?? 0)
        case "guard": return await protect(phone, asked)
        case "screen": return await screen(has: asked.have)
        case "hear": return await hear(asked.pcm)
        case "forget":
            remove(phone)
            return [:]
        default: return Self.problem("unknown")
        }
    }

    /// - Parameter have: The mark of the picture the phone shows. The same one isn't sent again: the phone asks about every second.
    private func screen(has have: String?) async -> Told {
        guard let picture = await hands.picture() else { return Self.problem("screen") }
        let mark = SHA256.hash(data: picture).prefix(8).map { String(format: "%02X", $0) }.joined()
        return mark == have ? ["same": true] : ["jpeg": picture.base64EncodedString(), "p": mark]
    }

    /// A number counts once. They go up, but two requests may overtake each other.
    private func isNew(_ number: Int64, from id: String) -> Bool {
        var known = numbers[id, default: []]
        if known.count >= Self.mostKept, let lowest = known.min(), number <= lowest { return false }
        guard known.insert(number).inserted else { return false }
        // The lowest stays as the mark below which nothing counts any more.
        if known.count > Self.mostKept, let lowest = known.min() { known.remove(lowest) }
        numbers[id] = known
        return true
    }

    private func pair(_ used: Code, name: String?) -> Told {
        let called = String((name ?? "").filter { !$0.unicodeScalars.contains { CharacterSet.controlCharacters.contains($0) } }.prefix(40)).trimmingCharacters(in: .whitespaces)
        // The first one that uses it has it.
        let isFirst = code.withLock { open in
            guard open == used else { return false }
            open = nil
            return true
        }
        guard isFirst else { return Self.problem("code") }
        let phone = PairedPhone(id: PhoneSeal.text(PhoneSeal.random(9)), name: called.isEmpty ? "Phone" : called, pairedAt: now())
        guard phones.add(phone) else { return Self.problem("full") }
        state.showBarNote("\(phone.name) can use \(AssistantName.current)", seconds: 3)
        state.appendLog("Phone: paired \(phone.name)")
        return ["id": phone.id, "key": PhoneSeal.text(phones.key(of: phone)), "s": start]
    }

    /// How a yes of this phone is proved. Only right after pairing, so a phone somebody else holds can't be given a new PIN or face.
    private func protect(_ phone: PairedPhone, _ asked: Asked) async -> Told {
        guard now() <= phone.pairedAt + Self.settingUp else { return Self.problem("late") }
        if let pin = asked.pin {
            guard !phone.hasPin, PairedPhone.isPin(pin) else { return Self.problem("pin") }
            // Hashing it takes a moment, and the bar must not stand still for that.
            _ = await away { $0.change(phone.id) { if !$0.hasPin { $0 = $0.with(pin: pin) } } }
            // Another page of this phone still shows the question.
            news()
            return [:]
        }
        let made = PhoneSeal.bytes(asked.key)
        guard phone.passKey == nil, let number = takeNumber(of: phone.id, question: 0), let pass = asked.pass, (1..<1_400).contains(pass.count),
              let origin = PassKeyProof.madeFor(publicKey: made, client: PhoneSeal.bytes(asked.client), number: number) else { return Self.problem("face") }
        phones.change(phone.id) { ($0.passKey, $0.passID, $0.passOrigin) = (made, pass, origin) }
        news()
        return [:]
    }

    private func away<Result: Sendable>(_ work: @escaping @Sendable (PhoneStore) -> Result) async -> Result {
        await Task.detached(priority: .userInitiated) { [phones] in work(phones) }.value
    }

    /// The number the phone signs for one question. Zero: for the key it makes when it is new.
    private func number(for phone: PairedPhone, question: Int) -> Told {
        let number = PhoneSeal.random(32)
        asked[phone.id] = (number, question)
        var told: Told = ["number": PhoneSeal.text(number)]
        if let pass = phone.passID { told["pass"] = pass }
        return told
    }

    private func takeNumber(of phone: String, question: Int) -> Data? {
        asked.removeValue(forKey: phone).flatMap { $0.question == question ? $0.number : nil }
    }

    // MARK: - What the phone says

    private func say(_ words: String?) -> Told {
        let text = (words ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty, text.count <= Self.longestWords else { return Self.problem("words") }
        guard !state.isListeningPausedForLock else { return Self.problem("locked") }
        // A yes in words needs no PIN and no face, so on the phone it counts for nothing.
        if let open = state.pendingConfirmation, saysYes(text, to: open) { return Self.problem("press") }
        addLine("you", text)
        news()
        (isAnswered, ending) = (false, Self.done)
        hands.say(text)
        return [:]
    }

    private func saysYes(_ text: String, to open: PendingConfirmation) -> Bool {
        let wakeWord = state.wakeWord, lexicon = VoiceLexicon.active
        return MessageAnswer(text, wakeWord: wakeWord, lexicon: lexicon, filterSideTalk: false) == .yes
            || WakeAndSTTManager.isPlainYes(text, wakeWord: wakeWord, lexicon: lexicon) || open.button(namedIn: text, wakeWord: wakeWord) == true
    }

    /// What it takes to say yes to this on that phone. Over the wifi alone, with a PIN, only to open or read a page: what is
    /// sent, paid, deleted or run is agreed to at the Mac, or with a face or a finger.
    static func takes(_ question: PendingConfirmation, on phone: PairedPhone) -> PhoneYes {
        if phone.passKey != nil { return .face }
        return question.onlyOpens && phone.hasPin && !phone.isPinLocked ? .pin : .computer
    }

    /// The question the phone means, while it is still the one that is open.
    private func question(_ id: Int?) -> PendingConfirmation? {
        guard id == questionID, let question = seen.question, state.pendingConfirmation == question else { return nil }
        return question
    }

    private func answer(_ asked: Asked, from phone: PairedPhone) async -> Told {
        guard let open = question(asked.id), let id = asked.id else { return Self.problem("gone") }
        guard asked.yes == true else {
            state.appendLog("Phone: turned down on \(phone.name)")
            ending = Self.left
            hands.answer(false)
            return [:]
        }
        switch Self.takes(open, on: phone) {
        case .face:
            guard let number = takeNumber(of: phone.id, question: id),
                  PassKeyProof.isRight(phone, number: number, about: PhoneSeal.bytes(asked.about), client: PhoneSeal.bytes(asked.client), signature: PhoneSeal.bytes(asked.signature))
            else { return Self.problem("face") }
        case .pin:
            let isRight = OSAllocatedUnfairLock(initialState: false), pin = asked.pin
            let after = await away { store in
                store.change(phone.id) { phone in
                    let (right, tried) = phone.trying(pin: pin)
                    phone = tried
                    isRight.withLock { $0 = right }
                }
            }
            guard isRight.withLock({ $0 }) else {
                news()
                return Self.problem(after?.isPinLocked == true ? "pin-locked" : "pin")
            }
        case .computer: return Self.problem("computer")
        }
        // The question may have changed while the phone's owner looked at it.
        guard question(id) == open else { return Self.problem("gone") }
        state.appendLog("Phone: allowed on \(phone.name)")
        hands.answer(true)
        return [:]
    }

    private func hear(_ talk: String?) async -> Told {
        guard let hear = hands.hear else { return Self.problem("deaf") }
        let samples = await Task.detached(priority: .userInitiated) { () -> [Int16]? in
            guard let bytes = Data(base64Encoded: talk ?? ""), bytes.count >= 2 * 1_600, bytes.count <= 2 * Self.longestTalk else { return nil }
            return bytes.withUnsafeBytes { raw in (0..<raw.count / 2).map { Int16(littleEndian: raw.loadUnaligned(fromByteOffset: $0 * 2, as: Int16.self)) } }
        }.value
        guard let samples, let text = await hear(samples), !text.isEmpty else { return Self.problem("words") }
        return ["text": text]
    }

    // MARK: - What the phone sees

    /// Something here changed. Most of it means nothing to the phone.
    private func look(_ now: Seen) {
        let before = seen
        seen = now
        guard !now.looks(like: before) else { return }
        if now.question != before.question, now.question != nil { questionID += 1 }
        if let reply = now.told, reply != before.told {
            // It is written word by word: the same line grows.
            if let start = before.told, reply.hasPrefix(start), let last = lines.last, last.who == "benson" { lines[lines.count - 1] = Line(id: last.id, who: last.who, text: Self.short(reply)) }
            else { addLine("benson", reply) }
            isAnswered = true
        }
        // A short word at the bar is all the answer that some commands get.
        if !isAnswered, let note = now.note, !note.isEmpty, note != before.note {
            addLine("benson", note)
            isAnswered = true
        }
        if !isAnswered, before.isBusy, !now.isBusy {
            // What went wrong is written down right after.
            Task { [weak self] in self?.end() }
        }
        news()
    }

    private func end() {
        guard !isAnswered, !seen.isBusy else { return }
        addLine("benson", seen.phase == .error ? "That didn\u{2019}t work." : ending)
        isAnswered = true
        news()
    }

    private static func short(_ text: String) -> String { text.count <= longestLine ? text : text.prefix(longestLine) + "\u{2026}" }

    private func addLine(_ who: String, _ text: String) {
        lineID += 1
        lines.append(Line(id: lineID, who: who, text: Self.short(text)))
        if lines.count > Self.mostLines { lines.removeFirst() }
    }

    private func news() {
        version += 1
        let all = waiting
        waiting = [:]
        for one in all.values { one.resume() }
    }

    /// Until there is something new, that time is over, or the phone has gone.
    private func news(within rest: Duration) async {
        let id = UUID()
        let timer = Task { [weak self] in
            try? await Task.sleep(for: rest)
            self?.waiting.removeValue(forKey: id)?.resume()
        }
        defer { timer.cancel() }
        await withTaskCancellationHandler {
            await withCheckedContinuation { go in
                if Task.isCancelled { go.resume() } else { waiting[id] = go }
            }
        } onCancel: {
            Task { @MainActor [weak self] in self?.waiting.removeValue(forKey: id)?.resume() }
        }
    }

    /// What the phone shows, as soon as it is not what it has.
    private func latest(for phone: PairedPhone, has: Int) async -> Told {
        let time = now()
        phones.change(phone.id) { if $0.seenAt.map({ time.timeIntervalSince($0) >= 60 }) ?? true { $0.seenAt = time } }
        let clock = ContinuousClock(), until = clock.now + Self.longestWait
        while !Task.isCancelled {
            guard let phone = phones.find(phone.id) else { return Self.problem("removed") }
            if version != has { return shown(to: phone) }
            let rest = clock.now.duration(to: until)
            if rest <= .zero { break }
            await news(within: rest)
            // Words come one by one: a few of them go together.
            try? await Task.sleep(for: .milliseconds(60))
        }
        return ["v": version]
    }

    private func shown(to phone: PairedPhone) -> Told {
        var told: Told = [
            "v": version, "busy": seen.isBusy, "locked": seen.isLocked, "hears": hands.hear != nil, "pin": phone.hasPin, "face": phone.passKey != nil,
            "new": now() <= phone.pairedAt + Self.settingUp,
            "lines": lines.map { ["id": $0.id, "who": $0.who, "text": $0.text] as Told }
        ]
        if let now = seen.now { told["now"] = now }
        if let question = question(questionID) {
            let copy = ConfirmCopy(question)
            told["ask"] = ["id": questionID, "title": copy.title, "text": copy.message, "detail": Self.short(copy.detail), "code": false,
                           "yes": copy.allow, "no": copy.deny, "takes": Self.takes(question, on: phone).rawValue] as Told
        }
        return told
    }
}
