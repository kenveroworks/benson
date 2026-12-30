import CryptoKit
import XCTest
@testable import JarvisCore

/// The card about an update: once for every version, at a moment when somebody is there and Benson is not in use.
@MainActor
final class UpdateNewsTests: XCTestCase {
    /// An app that is made up, on a clock that only the test moves.
    @MainActor private final class Stage {
        var time = Date(timeIntervalSince1970: 1_800_000_000)
        var isRight = true, isPointerOnCard = false, canUpdate = true, starts = true
        var model: OtherModel?
        var newest: UpdateNotes?
        private(set) var shown: [String] = [], did: [String] = [], timesAsked = 0
        let memory: UserDefaults
        private let suite = "UpdateNewsTests.\(UUID().uuidString)"
        private var sleepers: [(until: Date, wake: CheckedContinuation<Void, Never>)] = []
        private(set) var news: UpdateNews!

        init(memory: UserDefaults? = nil) {
            self.memory = memory ?? UserDefaults(suiteName: suite)!
            news = UpdateNews(UpdateNews.Means(
                isRightMoment: { [self] in isRight },
                isPointerOnCard: { [self] in isPointerOnCard },
                show: { [self] in shown.append($0?.title ?? "-") },
                notes: { [self] in timesAsked += 1; return newest },
                canUpdate: { [self] in canUpdate },
                update: { [self] in did.append("update"); return starts },
                openPage: { [self] in did.append("page") },
                otherModel: { [self] in model },
                useOtherModel: { [self] in did.append("model"); model = nil },
                openEmailList: { [self] in did.append("news") },
                log: { _ in },
                now: { [self] in time },
                sleep: { [self] seconds in
                    await withCheckedContinuation { sleepers.append((time.addingTimeInterval(seconds), $0)) }
                },
                memory: self.memory
            ))
        }

        /// Lets this many seconds go by.
        func run(_ seconds: Int) async {
            for second in 0...seconds {
                if second > 0 { time += 1 }
                let due = sleepers.filter { $0.until <= time }
                sleepers.removeAll { $0.until <= time }
                due.forEach { $0.wake.resume() }
                for _ in 0..<4 { await Task.yield() }
            }
        }

        func clean() {
            sleepers.forEach { $0.wake.resume() }
            sleepers = []
            memory.removePersistentDomain(forName: suite)
        }
    }

    private var stages: [Stage] = []

    private func stage(memory: UserDefaults? = nil) -> Stage {
        let made = Stage(memory: memory)
        stages.append(made)
        return made
    }

    override func tearDown() async throws {
        stages.forEach { $0.clean() }
        stages = []
    }

    // MARK: - Another model or DeepSeek

    func testWhoeverWorksWithAnotherModelIsAskedOnce() async {
        let one = stage()
        one.model = OtherModel(kind: .haiku)
        one.news.askAboutModel()
        await one.run(70)
        XCTAssertEqual(one.shown, ["Switch to DeepSeek?"])
        one.news.answer(yes: false)
        XCTAssertEqual(one.did, [], "nothing changes without a yes")
        let again = stage(memory: one.memory)
        again.model = OtherModel(kind: .haiku)
        again.news.askAboutModel()
        await again.run(300)
        XCTAssertEqual(again.shown, [])
        XCTAssertTrue(again.news.hasStarted(as: "1.2.4", isUpdate: true), "the answer has nothing to do with the cards about versions")
    }

    func testAYesChangesTheModelAndSilenceDoesNot() async {
        let yes = stage(), silent = stage()
        for one in [yes, silent] {
            one.model = OtherModel(kind: .haiku)
            one.news.askAboutModel()
            await one.run(70)
        }
        yes.news.answer(yes: true)
        XCTAssertEqual(yes.did, ["model"])
        await silent.run(60)
        XCTAssertEqual(silent.shown, ["Switch to DeepSeek?", "-"], "it goes by itself")
        XCTAssertEqual(silent.did, [])
        silent.news.askAboutModel()
        await silent.run(300)
        XCTAssertEqual(silent.shown.count, 2)
    }

    func testNobodyIsAskedWhoWorksWithDeepSeekOrHasDecided() async {
        let other = stage(), decided = stage()
        other.news.askAboutModel()
        decided.model = OtherModel(kind: .haiku)
        decided.memory.set(true, forKey: UpdateNews.modelIsDecidedKey)
        decided.news.askAboutModel()
        for one in [other, decided] {
            await one.run(300)
            XCTAssertEqual(one.shown, [])
        }
    }

    func testTheCardIsAboutWhatTheyWorkWith() async {
        for kind in OtherModel.Kind.allCases {
            let one = stage()
            one.model = OtherModel(kind: kind, needsSignIn: true)
            one.news.askAboutModel()
            await one.run(70)
            XCTAssertEqual(one.news.card?.model, one.model)
            XCTAssertEqual(one.news.card?.title, kind == .deepSeekItself ? "Switch to OpenRouter?" : "Switch to DeepSeek?")
        }
    }

    func testTheModelWaitsForTheCardAboutTheVersionAndForAQuietMoment() async {
        let one = stage()
        one.model = OtherModel(kind: .haiku)
        XCTAssertTrue(one.news.hasStarted(as: "1.2.4", isUpdate: true))
        one.news.askAboutModel()
        one.isPointerOnCard = true
        await one.run(200)
        XCTAssertEqual(one.shown, ["Benson 1.2.4 is here"])
        one.isPointerOnCard = false
        one.news.answer(yes: true)
        one.isRight = false
        await one.run(200)
        XCTAssertEqual(one.shown.count, 2, "nobody is there")
        one.isRight = true
        for _ in 0..<61 where one.shown.count == 2 { await one.run(1) }
        XCTAssertEqual(one.shown.last, "Switch to DeepSeek?")
        one.news.makeRoom()
        await one.run(61)
        XCTAssertEqual(one.shown.filter { $0 == "Switch to DeepSeek?" }.count, 2, "it was hardly there")
    }

    // MARK: - After an update

    func testSaysOnceWhatThisVersionBrought() async {
        let one = stage()
        XCTAssertTrue(one.news.hasStarted(as: "1.2.0", isUpdate: true))
        await one.run(10)
        XCTAssertEqual(one.shown, ["Benson 1.2 is here"])
        await one.run(40)
        XCTAssertEqual(one.shown, ["Benson 1.2 is here", "-"], "it goes by itself")
        let again = stage(memory: one.memory)
        XCTAssertFalse(again.news.hasStarted(as: "1.2.0", isUpdate: false))
        await again.run(60)
        XCTAssertEqual(again.shown, [])
        XCTAssertTrue(again.news.hasStarted(as: "1.2.1", isUpdate: true), "the next one has its own")
    }

    func testANewUserGetsNone() async {
        let one = stage()
        XCTAssertFalse(one.news.hasStarted(as: "1.2.0", isUpdate: false))
        await one.run(60)
        XCTAssertEqual(one.shown, [])
    }

    func testWaitsForTheRightMomentAlsoOverARestart() async {
        let one = stage()
        one.isRight = false
        XCTAssertTrue(one.news.hasStarted(as: "1.2.0", isUpdate: true))
        await one.run(600)
        XCTAssertEqual(one.shown, [], "nobody is there")
        let next = stage(memory: one.memory)
        XCTAssertTrue(next.news.hasStarted(as: "1.2.0", isUpdate: false), "started again before anybody saw it")
        await next.run(10)
        XCTAssertEqual(next.shown, ["Benson 1.2 is here"])
    }

    func testThePointerHoldsItAndUsingBensonTakesItAway() async {
        let one = stage()
        _ = one.news.hasStarted(as: "1.2.0", isUpdate: true)
        one.isPointerOnCard = true
        await one.run(300)
        XCTAssertEqual(one.shown.count, 1, "somebody reads it")
        one.isRight = false
        one.news.makeRoom()
        await one.run(60)
        XCTAssertEqual(one.shown.last, "-")
        one.isRight = true
        await one.run(60)
        XCTAssertEqual(one.shown.count, 2, "it was read")

        let short = stage()
        _ = short.news.hasStarted(as: "1.2.0", isUpdate: true)
        await short.run(2)
        short.isRight = false
        short.news.makeRoom()
        await short.run(60)
        XCTAssertEqual(short.shown, ["Benson 1.2 is here", "-"])
        short.isRight = true
        await short.run(10)
        XCTAssertEqual(short.shown.count, 3, "two seconds are not enough to read it")
    }

    func testItsButtons() async {
        let one = stage()
        _ = one.news.hasStarted(as: "1.2.0", isUpdate: true)
        await one.run(10)
        one.news.answer(yes: false)
        XCTAssertEqual(one.did, ["news"])
        XCTAssertNil(one.news.card)
        one.news.showAgain("1.2.0")
        XCTAssertEqual(one.news.card?.kind, .isHere, "from Settings, as often as they like")
        one.news.answer(yes: true)
        XCTAssertEqual(one.did, ["news"])
        XCTAssertNil(one.news.card)
    }

    // MARK: - Before an update

    func testSaysOnceThatAVersionIsOut() async {
        let one = stage()
        one.newest = UpdateNotes(version: "1.2.0", lines: ["A", "B"])
        await one.news.isOut("v1.2.0")
        await one.run(10)
        XCTAssertEqual(one.news.card, UpdateCard(kind: .isOut, notes: one.newest!))
        await one.run(40)
        XCTAssertEqual(one.shown, ["Benson 1.2 is out", "-"])
        for _ in 0..<5 { await one.news.isOut("v1.2.0") }
        await one.run(60)
        XCTAssertEqual(one.shown.count, 2, "not every hour")
        XCTAssertEqual(one.timesAsked, 1, "and it is asked for once")
        // Installed by hand afterwards: they have seen what is new.
        let after = stage(memory: one.memory)
        XCTAssertFalse(after.news.hasStarted(as: "1.2.0", isUpdate: true))
        one.newest = nil
        await one.news.isOut("v1.3.0")
        await one.run(10)
        XCTAssertEqual(one.shown.last, "Benson 1.3 is out", "also when its lines can't be read")
    }

    func testAnImportantOneAsksAgainTheNextDayUntilItIsIn() async {
        let one = stage()
        one.newest = UpdateNotes(version: "1.2.1", important: "It fixes a bug that could delete files.", lines: ["A"])
        await one.news.isReady("1.2.1")
        await one.run(300)
        XCTAssertEqual(one.shown, ["Important update"], "it stays until it is answered")
        XCTAssertEqual(one.news.card?.message, "It fixes a bug that could delete files.")
        XCTAssertEqual(one.news.card?.lines, [])
        one.isRight = false
        one.news.makeRoom()
        await one.run(60)
        one.isRight = true
        await one.run(10)
        XCTAssertEqual(one.shown, ["Important update", "-", "Important update"], "Benson was used meanwhile")
        one.news.answer(yes: false)
        await one.news.isReady("1.2.1")
        await one.run(60)
        XCTAssertNil(one.news.card, "later means later")
        one.time += 24 * 60 * 60
        await one.news.isReady("1.2.1")
        await one.run(10)
        XCTAssertEqual(one.news.card?.title, "Important update")
        one.news.answer(yes: true)
        XCTAssertEqual(one.did, ["update"])
        XCTAssertEqual(one.news.card?.kind, .updating)
    }

    func testAnOrdinaryUpdateThatInstallsByItselfIsNoQuestion() async {
        let one = stage()
        one.newest = UpdateNotes(version: "1.2.0", lines: ["A"])
        await one.news.isReady("1.2.0")
        await one.run(60)
        XCTAssertEqual(one.shown, [])
        one.isRight = false
        await one.news.isOut("v1.2.0")
        one.news.isAutomaticNow()
        one.isRight = true
        await one.run(60)
        XCTAssertEqual(one.shown, [], "they turned automatic updates on before it showed")
    }

    func testUpdateNow() async {
        let one = stage()
        one.newest = UpdateNotes(version: "1.2.0", lines: ["A"])
        await one.news.isOut("v1.2.0")
        await one.run(10)
        one.news.answer(yes: true)
        XCTAssertEqual(one.news.card?.kind, .updating)
        one.news.makeRoom()
        one.news.answer(yes: false)
        await one.run(120)
        XCTAssertEqual(one.news.card?.kind, .updating, "it stays until Benson restarts")
        one.news.updateFailed(wasRefused: false)
        XCTAssertEqual(one.news.card?.kind, .byHand)
        one.news.answer(yes: true)
        XCTAssertEqual(one.did, ["update", "page"])

        await one.news.update(toTag: "v1.2.0")
        one.news.updateFailed(wasRefused: true)
        XCTAssertEqual(one.news.card?.title, "Update refused")
        XCTAssertNil(one.news.card?.no)
        one.news.answer(yes: true)
        XCTAssertEqual(one.did, ["update", "page", "update"], "nothing points to an update that failed its check")

        one.starts = false
        await one.news.update(toTag: "v1.2.0")
        XCTAssertEqual(one.news.card?.kind, .byHand)
        one.news.answer(yes: false)
        one.canUpdate = false
        await one.news.showWhatIsOut("v1.2.0")
        XCTAssertEqual(one.news.card?.yes, "Open the page", "a copy that can't replace itself does not promise it")
        one.news.answer(yes: true)
        XCTAssertEqual(one.did.suffix(2), ["update", "page"])
        one.news.updateFailed(wasRefused: false)
        XCTAssertNil(one.news.card, "nothing was started")
    }

    func testTheRightMoment() {
        func isRight(_ work: KeyboardAbortPolicy.Activity = .init(phase: .sleeping), awake: Bool = false, locked: Bool = false, reply: Bool = false,
                     asking: Bool = false, idle: Double = 3, film: Bool = false) -> Bool {
            UpdateCardRules.isRightMoment(work: work, isSessionAwake: awake, isLocked: locked, isReplyShowing: reply, isAskingAboutUpdates: asking,
                                          secondsSinceInput: idle, isWatchingSomething: film)
        }
        XCTAssertTrue(isRight())
        for phase in [JarvisPhase.listening, .thinking, .acting, .confirming, .error] { XCTAssertFalse(isRight(.init(phase: phase)), "\(phase)") }
        XCTAssertFalse(isRight(.init(phase: .sleeping, isCommandBarVisible: true)))
        XCTAssertFalse(isRight(.init(phase: .sleeping, isRecording: true)))
        XCTAssertFalse(isRight(awake: true))
        XCTAssertFalse(isRight(locked: true))
        XCTAssertFalse(isRight(reply: true))
        XCTAssertFalse(isRight(asking: true))
        XCTAssertFalse(isRight(idle: 600), "nobody is there")
        XCTAssertFalse(isRight(film: true))
    }

    // MARK: - Its words

    func testTheLinesOfTheNextRelease() throws {
        let notes = UpdateNotes.own(version: "1.2.0")
        XCTAssertTrue((1...UpdateNotes.mostLines).contains(notes.lines.count))
        let file = VoiceLexicon.repoSharedDirectory.appendingPathComponent(UpdateNotes.fileName)
        let all = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
        for system in ["mac", "windows", "linux"] {
            for line in try XCTUnwrap(all[system] as? [String]) {
                XCTAssertLessThanOrEqual(line.count, UpdateNotes.longestLine, line)
                XCTAssertFalse(line.contains("\u{2014}"), line)
            }
        }
        XCTAssertNotNil(UpdateChecker.parseVersion(try XCTUnwrap(all["version"] as? String)))
    }

    func testWhatIsReadIsKeptShort() {
        let notes = UpdateNotes(version: "1.2.0", important: "  ", lines: [" One\n two ", "", String(repeating: "x", count: 400), "3", "4", "5", "6", "7", "And more", "9"])
        XCTAssertNil(notes.important)
        XCTAssertEqual(notes.lines.suffix(3), ["6", "7", "And more"])
        XCTAssertEqual(notes.lines.count, 8)
        XCTAssertEqual(notes.lines[0], "One two")
        XCTAssertEqual(notes.lines[1].count, UpdateNotes.longestLine)
        XCTAssertEqual(["1.2.0", "1.2.1", "1.1.2.1", "1.2"].map { UpdateNotes(version: $0).shortVersion }, ["1.2", "1.2.1", "1.1.2.1", "1.2"])
    }

    /// The file that `scripts/update_feeds.mjs` makes for every release.
    func testReadsOnlyWhatBensonsKeySigned() throws {
        let key = Curve25519.Signing.PrivateKey(), known = key.publicKey.rawRepresentation.base64EncodedString()
        func file(_ manifest: String, by signer: Curve25519.Signing.PrivateKey? = nil) throws -> Data {
            let body = Data(manifest.utf8), signature = try (signer ?? key).signature(for: body)
            return try JSONSerialization.data(withJSONObject: ["manifest": body.base64EncodedString(), "signature": signature.base64EncodedString()])
        }
        let good = #"{"files":[],"format":1,"notes":{"important":"It fixes a bug.","mac":["A","B"],"windows":["C"]},"product":"Benson","version":"1.2.0"}"#
        XCTAssertEqual(UpdateNotes.signed(try file(good), publicKey: known), UpdateNotes(version: "1.2.0", important: "It fixes a bug.", lines: ["A", "B"]))
        XCTAssertNil(UpdateNotes.signed(try file(good, by: Curve25519.Signing.PrivateKey()), publicKey: known), "somebody else's key")
        var bent = try file(good)
        bent[bent.count / 2] ^= 1
        XCTAssertNil(UpdateNotes.signed(bent, publicKey: known))
        XCTAssertNil(UpdateNotes.signed(try file(good.replacingOccurrences(of: "\"Benson\"", with: "\"Other\"")), publicKey: known))
        XCTAssertNil(UpdateNotes.signed(try file(good.replacingOccurrences(of: "1.2.0", with: "soon")), publicKey: known))
        XCTAssertNil(UpdateNotes.signed(Data(good.utf8), publicKey: known), "not signed at all")
        let older = #"{"files":[],"format":1,"product":"Benson","version":"1.1.2"}"#
        XCTAssertEqual(UpdateNotes.signed(try file(older), publicKey: known), UpdateNotes(version: "1.1.2"), "the releases before had no lines")
    }

    func testTheMailCarriesTheVersionAndNothingElse() {
        XCTAssertEqual(Feedback.mail(about: "1.2.0").absoluteString, "mailto:\(Feedback.address)?subject=Benson%201.2.0")
    }
}
