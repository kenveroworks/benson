import Foundation

/// "Mute", said to Benson about itself: done at once and without the model, as "stop" is. One rule: it is told to mute, and
/// nothing but Benson itself is named. "Mute the video", "can you mute when I'm in a call?" and all the rest go to the
/// model, which can mute Benson too (`mute_self`).
enum MuteOrder: Equatable, Sendable {
    /// "Mute yourself", "mute the microphone": nothing else can be meant.
    case itself
    /// "Mute" and nothing more. "The video" may still follow, and while something plays it is about that.
    case alone

    init?(_ said: String, verb: String = "mute", wakeWord: String) {
        guard var words = ShortOrder.words(said, wakeWord: wakeWord), words.first == verb else { return nil }
        words.removeFirst()
        switch words.joined(separator: " ") {
        case "": self = .alone
        case "yourself", "your self": self = .itself
        default:
            guard let last = words.popLast(), ["mic", "mike", "microphone"].contains(last), words.isEmpty || words == ["the"] || words == ["your"] || words == ["my"] else { return nil }
            self = .itself
        }
    }

    /// How long nothing more was said before it counts: the sentence may go on.
    var quietMs: Int { self == .itself ? 120 : 250 }
}
