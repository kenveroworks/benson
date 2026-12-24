import Foundation

/// How long words stay on the screen: the time to notice them and look over, and then to read them once without hurry.
///
/// People read about 240 words a minute in silence. This counts on 200, because the eyes come from somewhere else on the
/// screen and may go back once.
enum ReadingTime {
    static let toNotice = 2.0
    static let wordsPerSecond = 200.0 / 60
    /// Even a single word needs to be found first.
    static let shortest = 3.0
    /// About 600 words. A longer one is moved along faster, and stays while the mouse is on it.
    static let longest = 180.0

    static func seconds(for text: String) -> Double {
        min(longest, max(shortest, toNotice + words(in: text) / wordsPerSecond))
    }

    /// Where a text that is too long for its window stands (0 its beginning, 1 its end), `elapsed` seconds after it came up.
    /// The words being read are kept in the middle, so the beginning and the end both rest for half a window.
    static func scrolled(after elapsed: Double, of needed: Double, height: Double, window: Double) -> Double {
        guard height > window, window > 0 else { return 0 }
        let read = max(0, elapsed - toNotice) / max(1, needed - toNotice)
        return min(1, max(0, (height * read - window / 2) / (height - window)))
    }

    /// Words as the language itself has them, so that Chinese and Japanese, which are written without spaces, count too.
    /// A long one (an address, a file name) takes as long as the words it could hold.
    static func words(in text: String) -> Double {
        var count = 0
        text.enumerateSubstrings(in: text.startIndex..., options: [.byWords, .substringNotRequired]) { _, _, _, _ in count += 1 }
        return max(Double(count), Double(text.count) / 8)
    }
}
