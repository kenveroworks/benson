import CoreGraphics
import Foundation

/// The windows Benson keeps an eye on for the user. Looking is free: the AI is asked only once something in the window has
/// changed (`WatchEye`), and Benson takes over only when it is free and the user's hands are still.
@MainActor
final class WatchDesk {
    static let shared = WatchDesk(means: .live)
    static let most = 3
    /// Nobody waits for it any more after that.
    static let longest: TimeInterval = 8 * 3_600
    static let mostFailures = 8

    enum News: Equatable {
        /// What they wanted to know has happened.
        case happened(String)
        /// It can't happen any more, and why, in the words of the AI.
        case over(String)
        /// Benson has stopped looking, and why: the first half of a sentence.
        case gaveUp(String)
    }

    /// What the desk needs from the rest of Benson.
    struct Means {
        var look: @MainActor (NativeOSTools.WindowSummary) async -> WindowCamera.Look
        /// The picture as the AI may see it. nil when it may not.
        var show: @MainActor (CGImage, NativeOSTools.WindowSummary) async -> Data?
        var ask: @MainActor (_ words: String, _ pictures: [SideRequest.Picture]) async throws -> (text: String, costUSD: Double)
        var isLimitReached: @MainActor () -> Bool
        /// It has cost more than a command may without a question.
        var mayGoOn: @MainActor (WatchOrder) async -> Bool
        /// Benson works itself, or the Mac is locked: nothing is looked at.
        var mustWait: @MainActor () -> Bool
        /// Something lies all over it. A browser stops drawing then, so what it shows may be old.
        var isCovered: @MainActor (WatchOrder) -> Bool
        /// Benson is free, and the user's hands are still.
        var mayTakeOver: @MainActor (WatchOrder) -> Bool
        /// Gives back the window that was in front before, when it was another one.
        var bringForward: @MainActor (WatchOrder) async -> NativeOSTools.WindowSummary?
        var takeOver: @MainActor (WatchOrder, NativeOSTools.WindowSummary?) -> Void
        var tell: @MainActor (WatchOrder, News) -> Void
        var changed: @MainActor (String?) -> Void
        var log: @MainActor (String) -> Void
        var now: @MainActor () -> Int
        var sleep: @MainActor (Int) async -> Void
    }

    private struct Watched {
        var order: WatchOrder
        /// The window from before, and what Benson did itself after that.
        var before: Data?
        var ownSteps: String?
        /// The model saw the first one. From then on it is the window as it was when nothing had happened yet.
        var isBeforeOwnSteps = true
        /// It has happened, and the user is still at the keyboard.
        var isHeldUp = false
        /// Why Benson can't see it at the moment, for the bar.
        var trouble: String?
        var task: Task<Void, Never>?
    }

    private let means: Means
    private var watched: [Watched] = []

    init(means: Means) { self.means = means }

    var orders: [WatchOrder] { watched.map(\.order) }

    /// - Parameters:
    ///   - before: The window as the model saw it when it decided to wait.
    ///   - ownSteps: What it did after that.
    /// - Returns: false when enough is being watched already.
    @discardableResult
    func start(_ order: WatchOrder, before: Data?, ownSteps: String?) -> Bool {
        // The same thing again takes the place of the one before.
        end { $0.window.windowID == order.window.windowID && $0.condition.caseInsensitiveCompare(order.condition) == .orderedSame }
        guard watched.count < Self.most else { return false }
        var new = Watched(order: order, before: before, ownSteps: ownSteps)
        new.task = Task { [weak self] in await self?.follow(order.id) }
        watched.append(new)
        means.log("Watching (\(order.window.appName)): until \(order.condition)")
        changed()
        return true
    }

    /// Ends all of them, or the ones it is about. Returns those.
    @discardableResult
    func end(where isMeant: (WatchOrder) -> Bool = { _ in true }) -> [WatchOrder] {
        let over = watched.filter { isMeant($0.order) }
        guard !over.isEmpty else { return [] }
        for one in over {
            one.task?.cancel()
            watched.removeAll { $0.order.id == one.order.id }
        }
        changed()
        return over.map(\.order)
    }

    /// By the words the model was given for it, or the ones it makes of them.
    func end(called name: String) -> [WatchOrder] {
        func words(_ text: String) -> Set<Substring> { Set(text.lowercased().split { !$0.isLetter && !$0.isNumber }) }
        let wanted = words(name)
        guard !wanted.isEmpty else { return end() }
        let fits = orders.map { (id: $0.id, share: Double(words($0.condition).intersection(wanted).count) / Double(wanted.count)) }
        guard let best = fits.map(\.share).max(), best >= 0.5 else { return [] }
        let meant = Set(fits.filter { $0.share == best }.map(\.id))
        return end { meant.contains($0.id) }
    }

    /// What a task has cost that began to watch something.
    func add(_ usd: Double, to ids: [UUID]) {
        for id in ids where usd > 0 { self[id]?.order.spentUSD += usd }
    }

    private func changed() {
        means.changed(
            watched.contains(where: \.isHeldUp) ? "Waiting for you to pause" : watched.compactMap(\.trouble).first ?? WatchOrder.summary(orders)
        )
    }

    /// Gives it up from within its own task, which goes on to its end.
    private func finish(_ id: UUID, _ news: News? = nil) {
        guard let place = watched.firstIndex(where: { $0.order.id == id }) else { return }
        let order = watched.remove(at: place).order
        changed()
        if let news { means.tell(order, news) }
    }

    private subscript(_ id: UUID) -> Watched? {
        get { watched.first { $0.order.id == id } }
        set { if let newValue, let place = watched.firstIndex(where: { $0.order.id == id }) { watched[place] = newValue } }
    }

    // MARK: - Looking

    /// The first look or two can fail while a window opens. More than that is for the user to know.
    static let mostLooksWithoutAPicture = 4
    static let pauseInTrouble = 3_000

    private func follow(_ id: UUID) async {
        var eye = WatchEye(), failures = 0, timesClosed = 0, timesHidden = 0, wasRefused = false
        while true {
            await means.sleep(self[id]?.trouble == nil ? eye.pause(at: means.now()) : Self.pauseInTrouble)
            guard !Task.isCancelled, let one = self[id] else { return }
            if means.mustWait() { continue }
            guard one.order.startedAt.timeIntervalSinceNow > -Self.longest else { return finish(id, .gaveUp("It has not happened for \(Int(Self.longest / 3_600)) hours")) }

            let picture: CGImage, app = one.order.window.appName, unseen = "Can't see the \(app) window"
            switch await means.look(one.order.window) {
            case .hidden(let why):
                timesHidden += 1
                if timesHidden == Self.mostLooksWithoutAPicture {
                    means.log("Watching, no picture: \(why)")
                    isInTrouble(id, unseen)
                }
                continue
            case .closed:
                timesClosed += 1
                if timesClosed >= 3 { return finish(id, .gaveUp("The window is closed")) }
                continue
            case .seen(let seen): (picture, timesClosed, timesHidden) = (seen, 0, 0)
            }
            isInTrouble(id, means.isCovered(one.order) ? "Covered: bring the \(app) window into view" : wasRefused ? unseen : nil)
            guard let glimpse = await Task.detached(priority: .utility, operation: { Glimpse(picture) }).value,
                  !Task.isCancelled, !means.mustWait(), eye.isWorthAsking(glimpse, at: means.now()) else { continue }

            guard !means.isLimitReached() else { return finish(id, .gaveUp("Today's spending limit is reached")) }
            if let spent = self[id]?.order.spentUSD, spent >= one.order.asksAtUSD {
                let goesOn = await means.mayGoOn(one.order)
                guard !Task.isCancelled else { return }
                guard goesOn else { return finish(id, .gaveUp("It had cost \(SpendingGuard.formatUSD(spent))")) }
                self[id]?.order.asksAtUSD = SpendingGuard.nextCheckpoint(after: one.order.asksAtUSD, spentUSD: spent)
            }
            let shown = await means.show(picture, one.order.window)
            wasRefused = shown == nil
            guard let shown else {
                // A page that is hidden from Benson. It goes on once another one is there.
                isInTrouble(id, unseen)
                eye.gotNoAnswer(at: means.now())
                continue
            }
            let answer: WatchQuestion.Answer?
            do {
                let reply = try await BensonPro.$together.withValue(id.uuidString.lowercased()) {
                    try await means.ask(
                        WatchQuestion.words(one.order, ownSteps: one.isBeforeOwnSteps ? one.ownSteps : nil, hasBefore: one.before != nil),
                        (one.before.map { [SideRequest.Picture(name: "BEFORE", jpeg: $0)] } ?? []) + [SideRequest.Picture(name: "NOW", jpeg: shown)]
                    )
                }
                self[id]?.order.spentUSD += reply.costUSD
                answer = WatchQuestion.answer(in: reply.text)
            } catch {
                guard !Task.isCancelled else { return }
                failures += 1
                guard failures < Self.mostFailures, error is URLError || SideRequest.mayPass(error) else {
                    return finish(id, .gaveUp(SideRequest.explain(error).split(separator: ".").first.map(String.init) ?? "Your AI did not answer"))
                }
                eye.gotNoAnswer(at: means.now())
                await means.sleep(min(5_000 << (failures - 1), 60_000))
                continue
            }
            guard !Task.isCancelled, self[id] != nil else { return }
            failures = 0
            switch answer {
            case .happened(let what):
                means.log("Watching, it has happened: \(what)")
                return await hasHappened(id, what)
            case .over(let why):
                means.log("Watching, it can't happen any more: \(why)")
                return finish(id, why.isEmpty ? .gaveUp("It can't happen any more") : .over(why))
            case .notYet, nil:
                means.log("Watching, not yet")
                eye.meantNothing(glimpse, at: means.now())
                if self[id]?.isBeforeOwnSteps == true {
                    self[id]?.before = shown
                    self[id]?.isBeforeOwnSteps = false
                }
            }
        }
    }

    private func isInTrouble(_ id: UUID, _ trouble: String?) {
        guard let one = self[id], one.trouble != trouble else { return }
        self[id]?.trouble = trouble
        changed()
    }

    private func hasHappened(_ id: UUID, _ what: String) async {
        guard let order = self[id]?.order else { return }
        if order.isOnlyToTell {
            while means.mustWait() {
                await means.sleep(200)
                guard !Task.isCancelled else { return }
            }
            return finish(id, .happened(what))
        }
        let since = means.now()
        var from: NativeOSTools.WindowSummary?
        repeat {
            while !means.mayTakeOver(order) {
                if means.now() - since > 2_000, self[id]?.isHeldUp == false {
                    self[id]?.isHeldUp = true
                    changed()
                }
                await means.sleep(200)
                guard !Task.isCancelled else { return }
            }
            from = await means.bringForward(order) ?? from
            guard !Task.isCancelled else { return }
        } while !means.mayTakeOver(order)
        guard let now = self[id]?.order else { return }
        finish(id)
        means.takeOver(now, from)
    }
}
