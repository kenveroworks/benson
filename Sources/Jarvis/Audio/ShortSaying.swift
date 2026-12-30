import Foundation

/// A word or two on their own. Now and then the voice pack hears nothing in them, and it does with silence around them. So
/// words that were heard while the user was speaking are not lost at once: the voice pack listens once more, and they
/// count when it hears the same. A door or a cough doesn't come out as the same words both times.
///
/// Measured on 13 sayings of one or two words in which it had heard nothing, all by computer voices: 6 came out right, 2 as "Oops"
/// or "Oh". Of 114 sounds that are no words, one more came out as a word than before (10).
@MainActor
enum ShortSaying {
    private static let silence = [Int16](repeating: 0, count: 8_000)
    /// How much of the room stays around the words.
    private static let margin = 3_200

    /// - Parameters:
    ///   - window: What the voice pack has just heard no words in.
    ///   - live: What was heard while the user was speaking: the words on the bar, and those of the engine that listens all the time.
    ///   - words: The words of a hearing, without Benson's name.
    ///   - listen: The voice pack.
    static func hear(
        _ window: [Int16], live: [String], words: (String) -> String, with listen: ([Int16]) async -> LocalTranscription?
    ) async -> LocalTranscription? {
        let expected = Set(live.map { plain(words($0)) }).subtracting([""])
        guard !expected.isEmpty, let loud = loudPart(of: window) else { return nil }
        var ms = 0
        for clip in [silence + louder(window, around: loud) + silence, silence + window] {
            guard var heard = await listen(clip) else { return nil }
            ms += heard.latencyMs
            guard expected.contains(plain(words(heard.text))) else { continue }
            heard.latencyMs = ms
            return heard
        }
        return nil
    }

    /// From the first to the last 20 ms that are within 25 dB of the loudest.
    static func loudPart(of window: [Int16]) -> Range<Int>? {
        let step = 320
        let power = stride(from: 0, to: window.count - step + 1, by: step).map { start in
            window[start..<(start + step)].reduce(0.0) { $0 + Double($1) * Double($1) }
        }
        guard let most = power.max(), most > 0, let first = power.firstIndex(where: { $0 >= most / 316 }), let last = power.lastIndex(where: { $0 >= most / 316 }) else { return nil }
        return (first * step)..<((last + 1) * step)
    }

    /// The words with a little of the room, as loud as somebody close by.
    private static func louder(_ window: [Int16], around words: Range<Int>) -> [Int16] {
        let power = window[words].reduce(0.0) { $0 + Double($1) * Double($1) } / Double(words.count)
        let gain = min(30, max(1, 2_000 / max(1, power.squareRoot())))
        return window[max(0, words.lowerBound - margin)..<min(window.count, words.upperBound + margin)].map { Int16(max(-32_000, min(32_000, Double($0) * gain))) }
    }

    /// Both engines heard this while the user was speaking.
    static func heardTwice(_ live: [String], words: (String) -> String) -> String? {
        let heard = live.filter { !plain(words($0)).isEmpty }
        return heard.count > 1 && Set(heard.map { plain(words($0)) }).count == 1 ? heard[0] : nil
    }

    private static func plain(_ text: String) -> String {
        text.lowercased().split { !$0.isLetter && !$0.isNumber }.joined(separator: " ")
    }
}
