import CoreGraphics
import Foundation

/// How much a piece of on-screen text stands on its own, the way the label of a button or link does.
public enum LabelStanding: Int, Comparable, Sendable {
    /// The letters sit inside another word ("ok" in "book").
    case partOfWord
    /// A word inside a sentence or a longer line.
    case insideText
    /// A short line that holds the label and a few words more ("Save as…" for "Save").
    case shortLabel
    /// Exactly the label, on a line or in a column of its own.
    case alone

    public static func < (a: Self, b: Self) -> Bool { a.rawValue < b.rawValue }
}

/// One line of text read from a picture of the screen, with the place of each word on it.
public struct ScreenTextLine: Sendable {
    public struct Word: Sendable {
        public let range: Range<String.Index>
        public let frame: CGRect

        public init(range: Range<String.Index>, frame: CGRect) {
            self.range = range
            self.frame = frame
        }
    }

    public let text: String
    public let frame: CGRect
    public let confidence: Float
    /// In reading order. Empty when the places are not known: the line then counts as one piece.
    public let words: [Word]

    public init(text: String, frame: CGRect, confidence: Float, words: [Word] = []) {
        self.text = text
        self.frame = frame
        self.confidence = confidence
        self.words = words
    }
}

/// Finds a control by its label on a screen known only from a picture. The same word is often on screen twice:
/// in the text that explains the choice and on the button itself. Text that stands alone wins over a word inside
/// a sentence; only between equals does nearness decide.
public enum OnScreenLabelSearch {

    /// A label may hold this many words more than were asked for and still be a label.
    static let extraLabelWords = 3
    /// Words further apart than this many line heights are separate labels that were read as one line.
    static let columnGapInLineHeights: CGFloat = 1.0
    /// Lines of one paragraph are closer than this many line heights. Buttons and menu rows have padding.
    static let paragraphGapInLineHeights: CGFloat = 0.55

    public static func matches(_ query: String, in lines: [ScreenTextLine]) -> [OCRHit] {
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !q.isEmpty else { return [] }
        var hits: [OCRHit] = []
        for (index, line) in lines.enumerated() {
            var from = line.text.startIndex
            while let range = line.text.range(of: q, options: .caseInsensitive, range: from..<line.text.endIndex) {
                let piece = self.piece(around: range, of: line)
                var standing = self.standing(of: range, for: q, in: piece.range, of: line.text)
                if standing > .insideText, continuesParagraph(piece.frame, line: index, in: lines) {
                    standing = .insideText
                }
                let frame = self.frame(of: range, in: line)
                let label = line.text[standing == .shortLabel ? piece.range : range]
                hits.append(OCRHit(
                    text: String(line.text[range]),
                    center: CGPoint(x: frame.midX, y: frame.midY),
                    frame: frame,
                    confidence: line.confidence,
                    standing: standing,
                    label: label.trimmingCharacters(in: .whitespacesAndNewlines)
                ))
                from = range.upperBound
            }
        }
        return hits
    }

    /// The best place to press for a label: what stands alone most, then the nearest to `nearPoint`.
    public static func best(_ hits: [OCRHit], nearPoint: CGPoint?) -> OCRHit? {
        guard let top = hits.map(\.standing).max() else { return nil }
        var best = PrivacyRedactor.selectBestOCRHit(hits.map { (hit: $0, isExact: $0.standing == top) }, nearPoint: nearPoint)
        // Two buttons called "Edit" are two; a word in two sentences is no control at all.
        if top == .alone { best?.sameNamed = hits.filter { $0.standing == top }.count - 1 }
        return best
    }

    // MARK: - Standing

    static func standing(of match: Range<String.Index>, for query: String, in piece: Range<String.Index>, of text: String) -> LabelStanding {
        guard isWordBoundary(text, at: match.lowerBound), isWordBoundary(text, at: match.upperBound) else { return .partOfWord }
        let label = text[piece].trimmingCharacters(in: .whitespacesAndNewlines)
        if label.compare(query, options: .caseInsensitive) == .orderedSame { return .alone }
        // Icons, bullets, brackets, key symbols and a closing "…" belong to a button's drawing, not to its name.
        // A question mark or full stop belongs to a sentence, so "Delete file?" is the question, not the button.
        let bare = trimmingDecoration(label)
        if bare.compare(trimmingDecoration(query), options: .caseInsensitive) == .orderedSame { return .alone }
        if core(label) == core(query) { return .shortLabel }
        if readsAsRunningText(bare) { return .insideText }
        return wordCount(bare) <= wordCount(query) + extraLabelWords ? .shortLabel : .insideText
    }

    /// Whether a line reads as a sentence and not as the name of a control.
    static func readsAsRunningText(_ text: String) -> Bool {
        guard let last = text.last(where: { !$0.isWhitespace }) else { return false }
        if ".?!。？！｡".contains(last), !text.hasSuffix("..") { return true }
        let chars = Array(text)
        for (i, c) in chars.enumerated().dropLast() where ",.;?!".contains(c) && chars[i + 1].isWhitespace { return true }
        return chars.contains { "，、。；？！".contains($0) }
    }

    /// Words in `text`. Scripts written without spaces count two characters as a word.
    static func wordCount(_ text: String) -> Int {
        var words = 0, unspaced = 0, inWord = false
        for c in text {
            if isUnspacedScript(c) {
                unspaced += 1
                inWord = false
            } else if c.isLetter || c.isNumber {
                if !inWord { words += 1 }
                inWord = true
            } else if c.isWhitespace {
                inWord = false
            }
        }
        return words + (unspaced + 1) / 2
    }

    private static func isWordBoundary(_ text: String, at index: String.Index) -> Bool {
        guard index > text.startIndex, index < text.endIndex else { return true }
        let before = text[text.index(before: index)], after = text[index]
        guard before.isLetter || before.isNumber, after.isLetter || after.isNumber else { return true }
        return isUnspacedScript(before) || isUnspacedScript(after)
    }

    static func isUnspacedScript(_ c: Character) -> Bool {
        guard let v = c.unicodeScalars.first?.value else { return false }
        return (0x0E00...0x0EFF).contains(v) || (0x3040...0x30FF).contains(v) || (0x3400...0x9FFF).contains(v)
    }

    private static func trimmingDecoration(_ text: String) -> String {
        var t = Substring(text)
        while let c = t.first, !(c.isLetter || c.isNumber) { t.removeFirst() }
        while let c = t.last, !(c.isLetter || c.isNumber) {
            if "?!。？！".contains(c) { break }
            if c == ".", !t.hasSuffix("..") { break }
            if c == "." { while t.last == "." { t.removeLast() } } else { t.removeLast() }
        }
        return String(t)
    }

    private static func core(_ text: String) -> String {
        text.lowercased().filter { $0.isLetter || $0.isNumber }
    }

    // MARK: - Layout

    /// The stretch of a line around a match, cut where a gap is too wide to be a space between two words.
    private static func piece(around match: Range<String.Index>, of line: ScreenTextLine) -> (range: Range<String.Index>, frame: CGRect) {
        let inside = line.words.indices.filter { line.words[$0].range.overlaps(match) }
        guard var first = inside.first, var last = inside.last else {
            return (line.text.startIndex..<line.text.endIndex, line.frame)
        }
        let widest = line.frame.height * columnGapInLineHeights
        while first > 0, line.words[first].frame.minX - line.words[first - 1].frame.maxX <= widest { first -= 1 }
        while last + 1 < line.words.count, line.words[last + 1].frame.minX - line.words[last].frame.maxX <= widest { last += 1 }
        let frame = line.words[first...last].reduce(CGRect.null) { $0.union($1.frame) }
        return (line.words[first].range.lowerBound..<line.words[last].range.upperBound, frame)
    }

    /// A sentence that wraps leaves its last words alone on a line. They sit right under a longer line of the same
    /// size, with no room for a button's edge between them.
    private static func continuesParagraph(_ piece: CGRect, line index: Int, in lines: [ScreenTextLine]) -> Bool {
        let h = piece.height
        guard h > 0 else { return false }
        return lines.enumerated().contains { i, above in
            guard i != index, above.frame.width > piece.width, wordCount(above.text) > extraLabelWords else { return false }
            let ratio = above.frame.height / h
            guard ratio > 0.7, ratio < 1.4 else { return false }
            let gap = piece.minY - above.frame.maxY
            guard gap > -0.5 * h, gap < paragraphGapInLineHeights * h else { return false }
            return abs(above.frame.minX - piece.minX) < 0.6 * h || abs(above.frame.midX - piece.midX) < 0.6 * h
        }
    }

    private static func frame(of match: Range<String.Index>, in line: ScreenTextLine) -> CGRect {
        let words = line.words.filter { $0.range.overlaps(match) }
        guard !words.isEmpty else { return line.frame }
        return words.reduce(CGRect.null) { $0.union($1.frame) }
    }
}
