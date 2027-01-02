import AppKit
import CoreText

/// The notes as a file of the user's, once they press Save.
enum NoteFile {
    private static let longestTitle = 60

    /// As a PDF, which every computer and phone shows as it is meant. As text where none can be made.
    /// - Returns: Where it is, or nil when nothing could be written.
    static func save(_ card: NoteCard, in folder: URL? = nil, pdf: (NoteCard) -> Data? = NotePaper.pdf) -> URL? {
        guard let folder = folder ?? FileManager.default.urls(for: .documentDirectory, in: .userDomainMask).first else { return nil }
        return pdf(card).flatMap { write($0, card, ".pdf", folder) } ?? write(Data(card.whole.utf8), card, ".md", folder)
    }

    private static func write(_ data: Data, _ card: NoteCard, _ ending: String, _ folder: URL) -> URL? {
        let name = "\(plain(card.title)), \(NoteCard.day("d MMM yyyy", card.madeAt))"
        for number in 1..<100 {
            let file = folder.appendingPathComponent(number == 1 ? name + ending : "\(name) \(number)\(ending)")
            // A file of that name is somebody's, and never written over.
            guard !FileManager.default.fileExists(atPath: file.path) else { continue }
            do {
                try data.write(to: file, options: .withoutOverwriting)
                return file
            } catch CocoaError.fileWriteFileExists { continue } catch { return nil }
        }
        return nil
    }

    /// The model chose the title, so nothing in it may lead to another folder.
    private static func plain(_ title: String) -> String {
        let signs = CharacterSet(charactersIn: "/\\:*?\"<>|").union(.controlCharacters).union(.newlines)
        let words = title.components(separatedBy: signs).joined(separator: " ").split(separator: " ").joined(separator: " ")
        let edges = CharacterSet(charactersIn: ". ")
        let plain = String(words.trimmingCharacters(in: edges).prefix(longestTitle)).trimmingCharacters(in: edges)
        return plain.isEmpty ? "Notes" : plain
    }
}

/// The notes as a PDF. The text in it is text: it can be searched and copied.
enum NotePaper {
    private static let side = 54.0, top = 57.0, indent = 14.0

    static func pdf(_ card: NoteCard) -> Data? { pdf(card, paper: Locale.current.measurementSystem == .us ? CGSize(width: 612, height: 792) : CGSize(width: 595, height: 842)) }

    static func pdf(_ card: NoteCard, paper: CGSize) -> Data? {
        var box = CGRect(origin: .zero, size: paper)
        let data = NSMutableData()
        guard let consumer = CGDataConsumer(data: data), let context = CGContext(consumer: consumer, mediaBox: &box, [kCGPDFContextTitle: card.title] as CFDictionary) else { return nil }
        let (text, heads) = text(card.page)
        let setter = CTFramesetterCreateWithAttributedString(text), room = CGPath(rect: box.insetBy(dx: side, dy: top), transform: nil)
        var from = 0
        while from < text.length {
            var frame = CTFramesetterCreateFrame(setter, CFRange(location: from, length: 0), room, nil)
            var end = from + CTFrameGetVisibleStringRange(frame).length
            guard end > from else { return nil }
            // A heading stays with what stands under it.
            if end < text.length, let head = heads.last(where: { $0.contains(end - 1) }), head.lowerBound > from {
                end = head.lowerBound
                frame = CTFramesetterCreateFrame(setter, CFRange(location: from, length: end - from), room, nil)
            }
            context.beginPDFPage(nil)
            CTFrameDraw(frame, context)
            context.endPDFPage()
            from = end
        }
        context.closePDF()
        return data as Data
    }

    private static func text(_ parts: [NotePart]) -> (NSAttributedString, heads: [Range<Int>]) {
        let all = NSMutableAttributedString()
        var heads: [Range<Int>] = [], before: NotePart.Kind?
        for part in parts {
            let isUnderTitle = part.kind == .head && before == .title
            let (size, weight, colour, room): (CGFloat, NSFont.Weight, Int, CGFloat) = switch part.kind {
            case .title: (20, .semibold, 0x15161A, 0)
            case .head: (10, isUnderTitle ? .regular : .semibold, 0x6B6F7A, isUnderTitle ? 3 : 16)
            case .text, .point: (11, .regular, 0x15161A, before == .head ? 4 : before == .point && part.kind == .point ? 3 : 6)
            }
            let start = all.length
            all.append(NSAttributedString(string: (part.kind == .point ? "\u{2022}\t" : "") + part.text + "\n", attributes: [
                .font: NSFont.systemFont(ofSize: size, weight: weight),
                NSAttributedString.Key(kCTForegroundColorAttributeName as String): CGColor(
                    red: CGFloat(colour >> 16) / 255, green: CGFloat(colour >> 8 & 255) / 255, blue: CGFloat(colour & 255) / 255, alpha: 1),
                NSAttributedString.Key(kCTParagraphStyleAttributeName as String): style(room: before == nil ? 0 : room, size: size, isPoint: part.kind == .point)
            ]))
            if part.kind == .head { heads.append(start..<all.length) }
            before = part.kind
        }
        return (all, heads)
    }

    private static func style(room: CGFloat, size: CGFloat, isPoint: Bool) -> CTParagraphStyle {
        var room = room, line = (size * 1.4).rounded(), indent = isPoint ? indent : 0
        var tabs = [CTTextTabCreate(.left, Self.indent, nil)] as CFArray
        return withUnsafeBytes(of: &room) { room in
            withUnsafeBytes(of: &line) { line in
                withUnsafeBytes(of: &indent) { indent in
                    withUnsafeBytes(of: &tabs) { tabs in
                        CTParagraphStyleCreate([
                            CTParagraphStyleSetting(spec: .paragraphSpacingBefore, valueSize: MemoryLayout<CGFloat>.size, value: room.baseAddress!),
                            CTParagraphStyleSetting(spec: .minimumLineHeight, valueSize: MemoryLayout<CGFloat>.size, value: line.baseAddress!),
                            CTParagraphStyleSetting(spec: .headIndent, valueSize: MemoryLayout<CGFloat>.size, value: indent.baseAddress!),
                            CTParagraphStyleSetting(spec: .tabStops, valueSize: MemoryLayout<CFArray>.size, value: tabs.baseAddress!)
                        ], 4)
                    }
                }
            }
        }
    }
}
