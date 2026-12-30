import Foundation

/// Where to go in the guide that is on the screen, said or typed: done at once and without the model, as its buttons are.
/// One rule: it says which way, and besides that only small words. "Go to the next tab" names something, so that goes to the
/// model, which can move the guide too when it is said in other words.
enum GuideOrder: Equatable, Sendable {
    case next, back, done

    private static let ways: [String: GuideOrder] = ["next": .next, "continue": .next, "back": .back, "previous": .back, "done": .done]
    private static let small: Set<String> = ["a", "am", "go", "i", "is", "m", "me", "move", "on", "one", "s", "show", "step", "the", "to", "what"]

    init?(_ said: String, wakeWord: String) {
        guard let words = ShortOrder.words(said, wakeWord: wakeWord) else { return nil }
        let ways = words.filter { !Self.small.contains($0) }.map { Self.ways[$0] }
        guard let first = ways.first, let way = first, ways.allSatisfy({ $0 == way }) else { return nil }
        self = way
    }
}
