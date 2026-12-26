import AppKit
import ApplicationServices
import Foundation

/// Finds a post, a paragraph or any other passage in the window in front by its first and last words, and gives it back
/// word for word, with the part that is off screen. Nothing is selected, scrolled or clicked: dragging over a long text
/// only ever reaches what is on screen.
enum TextPassage {
    /// What matters of an accessibility element, so that the rest can be tested without one.
    struct Node {
        var role: String
        var text = ""
        var children: [Node] = []
        /// A web page: all its text in one piece, which knows the line breaks the elements leave out.
        var whole: String?
    }

    /// One run of text. `joint` is what stands between it and the run before.
    struct Piece: Equatable {
        var text: String
        var joint = ""
        var isLink = false
        /// The words on a button: they are no part of the text around it.
        var isControl = false
        var blocks: [Int] = []
    }

    enum Found: Equatable {
        case passage(String, after: String)
        case noStart
        /// The first words are there, the last ones are not. `goesOn`: the text from the first words on.
        case noEnd(goesOn: String)
    }

    // MARK: - From elements to text

    private static let inlineRoles: Set<String> = ["AXStaticText", "AXLink", "AXImage", "AXListMarker"]

    static func pieces(of root: Node) -> [Piece] {
        var nextBlock = 0
        func flow(_ node: Node, blocks: [Int], inLink: Bool) -> [Piece] {
            guard node.children.isEmpty else { return container(node, blocks: blocks, inLink: inLink) }
            guard !node.text.isEmpty else { return [] }
            return [Piece(text: node.text, isLink: inLink || node.role == "AXLink", isControl: node.role == "AXButton", blocks: blocks)]
        }
        func container(_ node: Node, blocks: [Int], inLink: Bool) -> [Piece] {
            var out: [Piece] = []
            var wasInline = false
            let hasOwnText = node.children.contains { $0.role == "AXStaticText" }
            for child in node.children {
                let isInline = inlineRoles.contains(child.role) || (hasOwnText && isOnlyALink(child))
                if !isInline { nextBlock += 1 }
                var run = flow(child, blocks: isInline ? blocks : blocks + [nextBlock], inLink: inLink || node.role == "AXLink")
                guard !run.isEmpty else { continue }
                if let before = out.last {
                    if node.role == "AXRow" {
                        run[0].joint = "\t"
                    } else if isInline && wasInline {
                        run[0].joint = before.isLink && run[0].isLink ? " " : ""
                    } else {
                        run[0].joint = "\n"
                    }
                }
                wasInline = isInline
                out += run
            }
            if let whole = node.whole { addMissingBreaks(to: &out, from: whole) }
            return out
        }
        return flow(root, blocks: [0], inLink: false)
    }

    /// A name or a link that a page puts in a box of its own in the middle of a sentence.
    private static func isOnlyALink(_ node: Node) -> Bool {
        var node = node
        while node.role == "AXGroup", node.children.count == 1 { node = node.children[0] }
        return node.role == "AXLink"
    }

    /// Two runs in the same paragraph can have a line break between them that neither holds.
    private static func addMissingBreaks(to pieces: inout [Piece], from whole: String) {
        let page = whole as NSString
        var at = 0
        for i in pieces.indices {
            let found = page.range(of: pieces[i].text, options: .literal, range: NSRange(location: at, length: min(page.length - at, (pieces[i].text as NSString).length + 2000)))
            guard found.location != NSNotFound else { continue }
            if i > 0, pieces[i].joint.isEmpty, at > 0 {
                let gap = page.substring(with: NSRange(location: at, length: found.location - at))
                if gap.count <= 4, gap.allSatisfy({ $0.isWhitespace || $0 == "\u{FFFC}" }) { pieces[i].joint = gap.filter { $0 != "\u{FFFC}" } }
            }
            at = found.location + found.length
        }
    }

    // MARK: - The passage

    /// Without `until` it is the whole post, paragraph or field that starts with, or holds, the first words.
    static func find(from first: String, until last: String?, in pieces: [Piece]) -> Found {
        var text: [Character] = []
        var owner: [Int] = []
        for (i, piece) in pieces.enumerated() {
            for character in (i == 0 ? "" : piece.joint) + piece.text { text.append(character); owner.append(i) }
        }
        // Only letters and digits count: quotes, dots and spaces are often written another way.
        var plain: [Character] = []
        var place: [Int] = []
        for (i, character) in text.enumerated() where isWord(character) {
            for part in character.lowercased() { plain.append(part); place.append(i) }
        }
        func words(_ raw: String) -> [Character] { raw.filter(isWord).flatMap { Array($0.lowercased()) } }
        let start = words(first), end = words(last ?? "")
        guard !start.isEmpty else { return .noStart }
        let starts = matches(of: start, in: plain)
        guard !starts.isEmpty else { return .noStart }

        var best: (from: Int, to: Int)?
        for begin in starts {
            let from = place[begin]
            let to: Int
            if end.isEmpty {
                let block = pieces[owner[from]].blocks.last ?? 0
                to = (owner.lastIndex { pieces[$0].blocks.contains(block) } ?? from) + 1
                if best.map({ to - from > $0.to - $0.from }) ?? true { best = (from, to) }
            } else {
                guard let stop = matches(of: end, in: plain, from: begin, reaching: begin + start.count).first else { continue }
                to = place[stop + end.count - 1] + 1
                if best.map({ to - from < $0.to - $0.from }) ?? true { best = (from, to) }
            }
        }
        guard let best else {
            let from = place[starts[0]]
            return .noEnd(goesOn: String(text[from..<min(text.count, from + 600)]))
        }
        var from = best.from, to = best.to
        // An emoji, a quote mark or a bullet before the first word belongs to it, and so does what closes the last one.
        var lineStart = from
        while lineStart > 0, !text[lineStart - 1].isNewline, !isWord(text[lineStart - 1]) { lineStart -= 1 }
        if lineStart == 0 || text[lineStart - 1].isNewline {
            from = lineStart
        } else {
            while from > 0, !text[from - 1].isWhitespace, !isWord(text[from - 1]) { from -= 1 }
        }
        var lineEnd = to
        while lineEnd < text.count, !text[lineEnd].isNewline, !isWord(text[lineEnd]) { lineEnd += 1 }
        if lineEnd == text.count || text[lineEnd].isNewline {
            to = lineEnd
        } else {
            while to < text.count, !text[to].isWhitespace, !isWord(text[to]), !"@#([{“‘".contains(text[to]) { to += 1 }
        }
        var passage = ""
        for i in from..<to where !pieces[owner[i]].isControl { passage.append(text[i]) }
        passage = passage.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !passage.isEmpty else { return .noStart }
        return .passage(passage, after: String(text[to..<min(text.count, to + 200)]).trimmingCharacters(in: .whitespacesAndNewlines))
    }

    private static func isWord(_ character: Character) -> Bool { character.isLetter || character.isNumber }

    private static func matches(of needle: [Character], in hay: [Character], from: Int = 0, reaching: Int = 0) -> [Int] {
        guard !needle.isEmpty, hay.count >= needle.count, from <= hay.count - needle.count else { return [] }
        var out: [Int] = []
        for i in from...(hay.count - needle.count) where hay[i] == needle[0] && i + needle.count >= reaching {
            if hay[i..<(i + needle.count)].elementsEqual(needle) {
                out.append(i)
                // With a start given, the first one is the answer.
                if reaching > 0 { break }
            }
        }
        return out
    }

    // MARK: - Reading the window

    private static let skipped: Set<String> = ["AXMenuBar", "AXMenu", "AXToolbar", "AXScrollBar", "AXSecureTextField"]
    private static let maxElements = 20_000
    private static let deadline: CFAbsoluteTime = 2.5

    /// The window in front as text, or nil when it shows none. The caller has checked that the app may be read.
    static func readWindow(pid: pid_t) -> [Piece]? {
        guard AXIsProcessTrusted() else { return nil }
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.5)
        var raw: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedWindowAttribute as CFString, &raw) == .success, let raw,
              CFGetTypeID(raw) == AXUIElementGetTypeID() else { return nil }
        let window = raw as! AXUIElement
        AXUIElementSetMessagingTimeout(window, 0.5)
        let end = CFAbsoluteTimeGetCurrent() + deadline
        var seen = 0
        let names = [kAXRoleAttribute, kAXSubroleAttribute, kAXValueAttribute, kAXTitleAttribute, kAXDescriptionAttribute, kAXChildrenAttribute] as CFArray

        func read(_ element: AXUIElement, depth: Int) -> Node? {
            guard depth < 80, seen < maxElements, CFAbsoluteTimeGetCurrent() < end else { return nil }
            seen += 1
            var values: CFArray?
            guard AXUIElementCopyMultipleAttributeValues(element, names, [], &values) == .success,
                  let found = values as? [Any], found.count == 6 else { return nil }
            let role = found[0] as? String ?? ""
            guard !skipped.contains(role), found[1] as? String != "AXSecureTextField" else { return nil }
            let value = found[2] as? String ?? "", title = found[3] as? String ?? "", about = found[4] as? String ?? ""
            switch role {
            case "AXStaticText", "AXTextArea", "AXTextField", "AXComboBox", "AXSearchField", "AXListMarker":
                return Node(role: role, text: value.isEmpty ? title : value)
            case "AXButton":
                return Node(role: role, text: title.isEmpty ? about : title)
            case "AXImage":
                return Node(role: role, text: emoji(in: about))
            default:
                var node = Node(role: role)
                node.children = (found[5] as? [AXUIElement] ?? []).compactMap { read($0, depth: depth + 1) }
                if node.children.isEmpty, role == "AXLink" { node.text = title.isEmpty ? about : title }
                if role == "AXWebArea" { node.whole = wholeText(of: element) }
                return node
            }
        }
        guard let root = read(window, depth: 0) else { return nil }
        let pieces = pieces(of: root)
        return pieces.isEmpty ? nil : pieces
    }

    /// Pages often draw emoji as small pictures whose description is the emoji.
    static func emoji(in description: String) -> String {
        let start = description.prefix { !$0.isLetter && !$0.isWhitespace && !".,:;".contains($0) }
        guard !start.isEmpty, start.unicodeScalars.contains(where: { $0.properties.isEmoji && $0.value > 0x7F }) else { return "" }
        return String(start)
    }

    private static func wholeText(of page: AXUIElement) -> String? {
        var range: CFTypeRef?, text: CFTypeRef?
        guard AXUIElementCopyParameterizedAttributeValue(page, "AXTextMarkerRangeForUIElement" as CFString, page, &range) == .success, let range,
              AXUIElementCopyParameterizedAttributeValue(page, "AXStringForTextMarkerRange" as CFString, range, &text) == .success else { return nil }
        return text as? String
    }

    /// Text that came without its elements (a PDF, a page read by the browser extension): each line is a run, and the
    /// lines up to an empty one belong together.
    static func pieces(ofPlainText text: String) -> [Piece] {
        var block = 1
        return text.components(separatedBy: "\n").enumerated().map { i, line in
            if line.trimmingCharacters(in: .whitespaces).isEmpty { block += 1 }
            return Piece(text: line, joint: i == 0 ? "" : "\n", blocks: [0, block])
        }
    }
}
