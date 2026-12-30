import XCTest
@testable import JarvisCore

/// Voice ID where other people talk before, after and in between.
final class RoomVoicesTests: XCTestCase {
    private let second: Int64 = 16_000

    /// Looks at the last second, twice a second, of a room where the user talks from `from` to `to` (seconds) and others
    /// all the rest of the time.
    private func room(user from: Double, _ to: Double, until end: Double, silent: ClosedRange<Double>? = nil) -> RoomVoices {
        var voices = RoomVoices()
        for step in stride(from: 1.0, through: end, by: RoomVoices.every) {
            if let silent, silent.contains(step - 0.5) { continue }
            let share = max(0, min(to, step) - max(from, step - 1))
            voices.add(.init(start: Int64((step - 1) * 16_000), end: Int64(step * 16_000), score: Float(0.05 + 0.6 * share)))
        }
        return voices
    }

    private func seconds(_ part: Range<Int64>?) -> (from: Double, to: Double)? {
        part.map { (Double($0.lowerBound) / 16_000, Double($0.upperBound) / 16_000) }
    }

    func testTheUsersSentenceIsCutOutOfTheTalkingAroundIt() throws {
        for (from, to) in [(2.0, 5.0), (2.3, 4.1), (3.7, 6.2), (2.0, 3.2)] {
            let part = try XCTUnwrap(seconds(room(user: from, to, until: to + 2).usersPart(from: 0, to: Int64((to + 2) * 16_000))))
            XCTAssertEqual(part.from, from, accuracy: 0.35, "\(from)-\(to)")
            XCTAssertEqual(part.to, to, accuracy: 0.35, "\(from)-\(to)")
            XCTAssertLessThanOrEqual(part.from, from + 0.05, "never a word short")
        }
    }

    func testNothingIsCutWhereNobodyElseTalked() {
        let alone = room(user: 0, 6, until: 6)
        XCTAssertNil(alone.usersPart(from: 0, to: 6 * second))
        XCTAssertFalse(alone.heardSomeoneElse(since: 0))
        XCTAssertFalse(alone.userHasStopped(since: 0))
        XCTAssertNil(RoomVoices().usersPart(from: 0, to: second))
    }

    func testOthersOnlyBeforeOrOnlyAfter() throws {
        let before = try XCTUnwrap(seconds(room(user: 3, 6, until: 6).usersPart(from: 0, to: 6 * second)))
        XCTAssertEqual(before.from, 3, accuracy: 0.35)
        XCTAssertEqual(before.to, 6)
        let after = try XCTUnwrap(seconds(room(user: 0, 3, until: 6).usersPart(from: 0, to: 6 * second)))
        XCTAssertEqual(after.from, 0)
        XCTAssertEqual(after.to, 3, accuracy: 0.35)
    }

    func testTheUserHasStoppedAlthoughTheTalkingGoesOn() {
        XCTAssertFalse(room(user: 2, 5, until: 5).userHasStopped(since: 0))
        XCTAssertFalse(room(user: 2, 5, until: 5.5).userHasStopped(since: 0), "one look can be a cough")
        XCTAssertTrue(room(user: 2, 5, until: 6.5).userHasStopped(since: 0))
        XCTAssertFalse(room(user: 20, 21, until: 8).userHasStopped(since: 0), "the user has not said anything")
    }

    /// Silence is never looked at, so thinking for a while is not the end.
    func testAPauseIsNotSomeoneElse() {
        XCTAssertFalse(room(user: 0, 9, until: 9, silent: 3...6).userHasStopped(since: 0))
        XCTAssertNil(room(user: 0, 9, until: 9, silent: 3...6).usersPart(from: 0, to: 9 * second))
    }

    func testOnlyThisCommandCounts() {
        let voices = room(user: 6, 9, until: 9)
        XCTAssertTrue(voices.heardSomeoneElse(since: 0))
        XCTAssertFalse(voices.heardSomeoneElse(since: 6 * second))
        XCTAssertNil(voices.usersPart(from: 6 * second, to: 9 * second))
    }

    /// "Write a report about the harbour", somebody else talks for four seconds, "it is due on Friday": the two are one command,
    /// and theirs is not heard again.
    func testWhatOthersSaidInBetweenIsNotHeardAgain() throws {
        let command = 0..<(3 * second), next = (3 * second)..<(9 * second)
        let voices = room(user: 7, 9, until: 9)
        let part = try XCTUnwrap(voices.usersPart(from: next.lowerBound, to: next.upperBound))
        XCTAssertTrue(voices.heardSomeoneElse(since: command.upperBound, until: part.lowerBound))
        let again = RoomVoices.heardAgain([command], and: part, isElseBetween: true)
        XCTAssertEqual(again, [command, part])
        XCTAssertGreaterThan(part.lowerBound, 6 * second)

        // They go on after a third part as well.
        let third = (12 * second)..<(13 * second)
        XCTAssertEqual(RoomVoices.heardAgain(again, and: third, isElseBetween: true), [command, part, third])
        XCTAssertEqual(RoomVoices.heardAgain(again, and: third, isElseBetween: false), [command, part.lowerBound..<third.upperBound])
    }

    func testWithNobodyElseInBetweenItIsOneStretch() {
        let command = second..<(3 * second)
        XCTAssertEqual(RoomVoices.heardAgain([command], and: (3 * second)..<(5 * second), isElseBetween: true), [second..<(5 * second)],
                       "the user went straight on, and the others came later")
        XCTAssertEqual(RoomVoices.heardAgain([command], and: (4 * second)..<(5 * second), isElseBetween: false), [second..<(5 * second)],
                       "a pause of their own stays in it")
        XCTAssertEqual(RoomVoices.heardAgain([], and: command, isElseBetween: false), [command], "the beginning is no longer there")
        XCTAssertEqual(RoomVoices.heardAgain([command], and: (2 * second)..<(5 * second / 2), isElseBetween: true), [command])
    }

    func testOthersAreLookedForInBetweenOnly() {
        let voices = room(user: 3, 6, until: 9)
        XCTAssertTrue(voices.heardSomeoneElse(since: 0, until: 3 * second), "before the user")
        XCTAssertFalse(voices.heardSomeoneElse(since: 3 * second, until: 6 * second))
        XCTAssertTrue(voices.heardSomeoneElse(since: 3 * second), "after them")
    }

    /// The user's own "allow", or a word cut in two, can look like anybody's. It must not make every quick yes after it need more.
    func testAWordIsNotSomeoneElseTalking() {
        var voices = room(user: 0, 4, until: 4)
        voices.add(.init(start: 4 * second, end: 5 * second, score: 0.21, speech: 0.5))
        XCTAssertTrue(voices.heardSomeoneElse(since: 0), "for a command it is looked at as before")
        XCTAssertFalse(voices.heardSomeoneElseTalking(since: 0))
        voices.add(.init(start: 5 * second, end: 6 * second, score: 0.08, speech: 0.8))
        XCTAssertTrue(voices.heardSomeoneElseTalking(since: 0))
        XCTAssertFalse(voices.heardSomeoneElseTalking(since: 6 * second))
    }

    func testWhoIsTalkingNow() {
        let voices = room(user: 4, 6, until: 6)
        XCTAssertEqual(voices.talking(at: 6 * second), .user)
        XCTAssertNil(voices.talking(at: 8 * second), "that was a while ago")
        XCTAssertEqual(room(user: 4, 6, until: 3).talking(at: 3 * second), .someoneElse)
        var unclear = room(user: 4, 6, until: 3)
        unclear.add(.init(start: 2 * second, end: 3 * second, score: 0.3))
        XCTAssertNil(unclear.talking(at: 3 * second))
        XCTAssertEqual(unclear.talkedLast(at: 3 * second), .someoneElse)
        XCTAssertNil(unclear.talkedLast(at: 9 * second))
    }

    /// Ten seconds of talking with short pauses at `pauses` (seconds), a fifth of a second each.
    private func talking(pausesAt pauses: [Double], pauseLevel: Int16 = 20) -> [Int16] {
        var sound: [Int16] = (0..<160_000).map { $0 % 80 < 40 ? 2_500 : -2_500 }
        for pause in pauses {
            let middle = Int(pause * 16_000)
            for i in (middle - 1_600)..<(middle + 1_600) { sound[i] = i % 2 == 0 ? pauseLevel : -pauseLevel }
        }
        return sound
    }

    func testTheUsersStretchBeginsAndEndsInAPause() {
        let sound = talking(pausesAt: [3.1, 6.6, 8.9]), all: Range<Int64> = 0..<160_000
        func cut(_ from: Double, _ to: Double) -> (from: Double, to: Double) {
            let part = RoomVoices.toPauses(Int64(from * 16_000)..<Int64(to * 16_000), in: all) { Array(sound[Int($0.lowerBound)..<Int($0.upperBound)]) }
            return (Double(part.lowerBound) / 16_000, Double(part.upperBound) / 16_000)
        }
        for (from, to) in [(2.8, 6.9), (3.3, 6.4), (3.1, 6.6), (3.42, 6.31)] {
            XCTAssertEqual(cut(from, to).from, 3.1, accuracy: 0.07, "\(from)")
            XCTAssertEqual(cut(from, to).to, 6.6, accuracy: 0.07, "\(to)")
        }
        XCTAssertEqual(cut(4.5, 7.7).from, 4.5, accuracy: 0.02, "no pause near it")
        XCTAssertEqual(cut(4.5, 7.7).to, 7.7, accuracy: 0.02)
    }

    func testWhereNobodyElseTalkedTheStretchKeepsItsEnds() {
        let sound = talking(pausesAt: [0.3, 9.7]), all: Range<Int64> = 0..<160_000
        let part = RoomVoices.toPauses(0..<(5 * second), in: all) { Array(sound[Int($0.lowerBound)..<Int($0.upperBound)]) }
        XCTAssertEqual(part.lowerBound, 0)
        XCTAssertEqual(RoomVoices.toPauses(all, in: all) { _ in XCTFail("nothing to look for"); return [] }, all)
    }

    /// What was recorded so long ago is no longer there.
    func testAnEdgeStaysWhereItsSoundIsGone() {
        XCTAssertEqual(RoomVoices.toPauses((3 * second)..<(6 * second), in: 0..<(9 * second)) { _ in [] }, (3 * second)..<(6 * second))
    }

    func testAVoiceThatIsPlainlyAnotherNeedsNoAnswer() {
        XCTAssertFalse(VoiceCheck(answer: .no, score: 0.1).mayHaveBeenTheUser)
        XCTAssertTrue(VoiceCheck(answer: .no, score: 0.4).mayHaveBeenTheUser)
        XCTAssertTrue(VoiceCheck(answer: .failed).mayHaveBeenTheUser)
    }
}
