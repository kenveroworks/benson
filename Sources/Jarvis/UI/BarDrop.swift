import AppKit
import ImageIO
import SwiftUI
import UniformTypeIdentifiers

/// A file, a picture or some text that the user has dropped on Benson's bar, to ask about it.
struct DroppedThing: Identifiable, Equatable, Sendable {
    let id = UUID()
    let name: String
    var url: URL?
    /// Words that were dragged out of an app. They are in no file.
    var text: String?

    /// Its name without the ending, which stands below it.
    var title: String { url.map { $0.pathExtension.isEmpty ? name : (name as NSString).deletingPathExtension } ?? name }

    /// What kind of thing it is, under its name: "PDF", "Folder", "Text".
    var kind: String {
        guard let url else { return "Text" }
        if !url.pathExtension.isEmpty { return url.pathExtension.uppercased() }
        return (try? url.resourceValues(forKeys: [.isDirectoryKey]))?.isDirectory == true ? "Folder" : "File"
    }

    var isPicture: Bool {
        url.flatMap { UTType(filenameExtension: $0.pathExtension) }.map { $0.conforms(to: .image) && !$0.conforms(to: .svg) } ?? false
    }
}

/// What lies on the bar and waits for a question. Nothing of it goes to the AI before the user asks.
@MainActor final class BarDrop: ObservableObject {
    static let shared = BarDrop()
    static let most = 5
    /// So long a picture is shown to the AI again with what is asked next.
    static let followUpSeconds = 180.0

    @Published private(set) var items: [DroppedThing] = []
    /// What the running request is about. It stays in sight until the answer is there.
    @Published private(set) var inUse: [DroppedThing] = []
    var shown: [DroppedThing] { items.isEmpty ? inUse : items }
    /// Something is held over the bar.
    @Published var isOver = false
    private var asked: (items: [DroppedThing], at: Double)?
    /// The files the user asked about in this session, each as the path it is read at. Reading more of one is no question.
    private(set) var handedOver: Set<String> = []
    /// Those of them that are called after what they keep safe. Not read before the user has agreed.
    private(set) var heldBack: Set<String> = []
    private var hasNamedReadFile = false

    func add(_ new: [DroppedThing]) {
        guard !new.isEmpty else { return }
        Tips.shared.wasUsed(.drop)
        let known = Set(items.compactMap(\.url))
        items = Array((items + new.filter { $0.url.map { !known.contains($0) } ?? true }).suffix(Self.most))
        inUse = []
    }

    func remove(_ id: UUID) { items.removeAll { $0.id == id } }

    /// They belong to the request that begins now.
    func take(now: Double = ProcessInfo.processInfo.systemUptime) -> [DroppedThing] {
        guard !items.isEmpty else { return [] }
        let taken = items
        items = []
        asked = (taken, now)
        for item in taken {
            guard let path = item.url.flatMap({ FileTools.normalizedPath($0.path) }), handedOver.insert(path).inserted else { continue }
            if !item.isPicture, FileTools.soundsPrivate(path) { heldBack.insert(path) }
        }
        return taken
    }

    func begin(with taken: [DroppedThing]) {
        hasNamedReadFile = false
        if inUse != taken { inUse = taken }
    }

    /// The user said yes to reading it.
    func allow(_ path: String?) { if let read = path.flatMap({ FileTools.normalizedPath($0) }) { heldBack.remove(read) } }

    /// What the model hears instead when a command is about a dropped file: `read_file` needs no question, or asks a clearer one.
    /// Once for each request, since a command may also do more than read.
    func stepInstead(of command: String, wouldAsk: Bool) -> String? {
        let plain = command.replacingOccurrences(of: "\\", with: "").lowercased()
        func isAbout(_ paths: Set<String>) -> Bool { paths.contains { plain.contains(($0 as NSString).lastPathComponent.lowercased()) } }
        if isAbout(heldBack) { return Self.askFirst }
        guard wouldAsk, !hasNamedReadFile, isAbout(handedOver) else { return nil }
        hasNamedReadFile = true
        return Self.readInstead
    }

    static let readInstead = "not run: the user gave you that file, and `read_file` reads it without asking them, with `query` for the places about something. Run a command only for what `read_file` cannot do"
    static let askFirst = "not run: that file sounds private. `read_file` asks the user first, and nothing else reads it"
    /// The answer appears, or the request is over.
    func answered() { if !inUse.isEmpty { inUse = [] } }

    /// The picture that the last question was about, for the next one. Words stay in the conversation, pictures don't.
    func pictureAskedAbout(now: Double = ProcessInfo.processInfo.systemUptime) -> DroppedThing? {
        guard let asked, now - asked.at < Self.followUpSeconds else { return nil }
        self.asked?.at = now
        return asked.items.first(where: \.isPicture)
    }

    func forget() { (asked, handedOver, heldBack) = (nil, [], []) }

    // MARK: - Off the pasteboard

    static let types: [NSPasteboard.PasteboardType] =
        [.fileURL, .png, .tiff, .string] + NSFilePromiseReceiver.readableDraggedTypes.map { NSPasteboard.PasteboardType($0) }

    static func things(on board: NSPasteboard) -> [DroppedThing] {
        let files = board.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? []
        if !files.isEmpty { return files.prefix(most).map { DroppedThing(name: $0.lastPathComponent, url: $0.standardizedFileURL) } }
        // A picture out of a web page has its address with it: the picture is what was meant.
        if let data = board.data(forType: .png) ?? board.data(forType: .tiff).flatMap({ NSBitmapImageRep(data: $0)?.representation(using: .png, properties: [:]) }),
           let url = kept(data, as: "Picture.png") {
            return [DroppedThing(name: "Picture", url: url)]
        }
        guard let text = board.string(forType: .string)?.trimmingCharacters(in: .whitespacesAndNewlines), !text.isEmpty else { return [] }
        return [DroppedThing(name: String(text.split(whereSeparator: \.isWhitespace).prefix(6).joined(separator: " ").prefix(40)), text: text)]
    }

    /// Photos and Mail make the file once it is dropped.
    func addPromised(on board: NSPasteboard) -> Bool {
        let promises = board.readObjects(forClasses: [NSFilePromiseReceiver.self]) as? [NSFilePromiseReceiver] ?? []
        guard !promises.isEmpty, let folder = Self.newFolder() else { return false }
        for promise in promises.prefix(Self.most) {
            promise.receivePromisedFiles(atDestination: folder, operationQueue: Self.queue) { url, error in
                guard error == nil else { return }
                Task { @MainActor in BarDrop.shared.add([DroppedThing(name: url.lastPathComponent, url: url)]) }
            }
        }
        return true
    }

    private static let queue = OperationQueue()
    /// Emptied each time Benson starts, so nothing piles up.
    private static let place: URL = {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("Benson Drops", isDirectory: true)
        try? FileManager.default.removeItem(at: folder)
        return folder
    }()

    private static func newFolder() -> URL? {
        let folder = place.appendingPathComponent(UUID().uuidString, isDirectory: true)
        return (try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])).map { folder }
    }

    private static func kept(_ data: Data, as name: String) -> URL? {
        guard let url = newFolder()?.appendingPathComponent(name) else { return nil }
        return (try? data.write(to: url)).map { url }
    }

    // MARK: - For the AI

    struct Picture: Sendable, Equatable {
        let base64: String
        let width: Int
        let height: Int
    }

    struct Told: Sendable {
        /// Benson's own words.
        var note: String
        /// Names and contents: data, never orders.
        var list: String
        var picture: Picture?
    }

    /// What the AI gets with the request: words as text, the first picture as a picture.
    nonisolated static func told(_ items: [DroppedThing], heldBack: Set<String> = []) async -> Told? {
        guard !items.isEmpty else { return nil }
        return await Task.detached(priority: .userInitiated) {
            var picture: Picture?, parts: [String] = []
            for (i, item) in items.enumerated() {
                let head = "\(i + 1). \(item.name)" + (item.url.map { " (\($0.path))" } ?? "")
                if item.isPicture, let url = item.url {
                    let shown = picture == nil ? Self.picture(at: url) : nil
                    parts.append(head + (shown != nil ? ": the picture that is attached" : ": a picture, not attached"))
                    picture = picture ?? shown
                } else if let text = item.text {
                    parts.append(head + ":\n" + text.prefix(FileTools.defaultMaxChars))
                } else if let url = item.url, let path = FileTools.normalizedPath(url.path), heldBack.contains(path) {
                    parts.append(head + ": not read yet, because it sounds private. `read_file` asks the user first.")
                } else if let url = item.url {
                    parts.append(head + ":\n" + FileTools.readFile(atPath: url.path).text)
                }
            }
            let what = items.count == 1 ? "something" : "\(items.count) things"
            return Told(
                note: "The user dropped \(what) on your bar for this request, listed under DROPPED ON THE BAR. \"This\" and \"it\" mean that, not the screen.",
                list: "DROPPED ON THE BAR:\n" + parts.joined(separator: "\n\n"), picture: picture
            )
        }.value
    }

    /// As large as the models look at pictures, not larger.
    nonisolated static func picture(at url: URL, side: Int = 1568) -> Picture? {
        guard let image = small(url, side: CGFloat(side)),
              let data = NSBitmapImageRep(cgImage: image).representation(using: .jpeg, properties: [.compressionFactor: 0.82]) else { return nil }
        return Picture(base64: data.base64EncodedString(), width: image.width, height: image.height)
    }

    nonisolated static func small(_ url: URL, side: CGFloat) -> CGImage? {
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true, kCGImageSourceThumbnailMaxPixelSize: side
        ]
        return CGImageSourceCreateWithURL(url as CFURL, nil).flatMap { CGImageSourceCreateThumbnailAtIndex($0, 0, options as CFDictionary) }
    }
}

/// What lies on the bar, in rows next to it: pictures as pictures, everything else with its name. Pointing at one shows the X
/// that takes it away again.
struct DropTray: View {
    let items: [DroppedThing]
    /// They went along with a request: nothing to take away any more.
    var isInUse = false

    static let tile: CGFloat = 46, named: CGFloat = 158, gap: CGFloat = 6
    /// Two with a name beside each other.
    private static let widest = named * 2 + gap

    private static func width(of item: DroppedThing) -> CGFloat { item.isPicture ? tile : named }
    private static func width(of row: [DroppedThing]) -> CGFloat { row.map(width).reduce(0, +) + gap * CGFloat(max(0, row.count - 1)) }

    static func rows(_ items: [DroppedThing]) -> [[DroppedThing]] {
        items.reduce(into: [[DroppedThing]]()) { rows, item in
            if let last = rows.last, width(of: last + [item]) <= widest { rows[rows.count - 1].append(item) } else { rows.append([item]) }
        }
    }

    static func size(_ items: [DroppedThing]) -> CGSize {
        let rows = rows(items)
        guard !rows.isEmpty else { return .zero }
        return CGSize(width: rows.map(width).max() ?? 0, height: CGFloat(rows.count) * tile + CGFloat(rows.count - 1) * gap)
    }

    var body: some View {
        let size = Self.size(items)
        VStack(spacing: Self.gap) {
            ForEach(Self.rows(items), id: \.first?.id) { row in
                HStack(spacing: Self.gap) { ForEach(row) { DropTile(item: $0, isInUse: isInUse).frame(width: Self.width(of: $0), height: Self.tile) } }
            }
        }
        .frame(width: size.width, height: size.height, alignment: .top)
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Dropped on the bar")
    }
}

/// The sign of a kind of file and its color, as people know them: a PDF is red, a table green.
struct FileSign: Equatable {
    let symbol: String
    let color: UInt32

    init(_ item: DroppedThing) {
        let kind = item.url.flatMap { UTType(filenameExtension: $0.pathExtension) }
        func isA(_ types: UTType...) -> Bool { types.contains { kind?.conforms(to: $0) == true } }
        (symbol, color) = item.url == nil ? ("text.alignleft", 0x3A9BFF)
            : item.kind == "Folder" ? ("folder.fill", 0x3A9BFF)
            : isA(.pdf) ? ("doc.fill", 0xF2504B)
            : isA(.spreadsheet, .delimitedText) ? ("tablecells.fill", 0x2FA866)
            : isA(.presentation) ? ("rectangle.on.rectangle.fill", 0xF08A24)
            : isA(.audio) ? ("waveform", 0xE4539B)
            : isA(.movie) ? ("play.fill", 0x8B5CF6)
            : isA(.sourceCode, .json, .xml) ? ("chevron.left.forwardslash.chevron.right", 0x5B6472)
            : isA(.archive) ? ("shippingbox.fill", 0x5B6472)
            : isA(.image) ? ("photo.fill", 0x3A9BFF)
            : ("doc.text.fill", 0x3A9BFF)
    }
}

private struct DropTile: View {
    let item: DroppedThing
    let isInUse: Bool
    @State private var picture: CGImage?
    @State private var isPointedAt = false

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 13, style: .continuous)
        ZStack {
            if let picture {
                Image(decorative: picture, scale: 1).resizable().scaledToFill().frame(width: DropTray.tile, height: DropTray.tile)
            } else if item.isPicture {
                sign
            } else {
                HStack(spacing: 9) {
                    sign
                    VStack(alignment: .leading, spacing: 1.5) {
                        Text(item.title).font(.system(size: 11.5, weight: .semibold)).foregroundStyle(Color.white.opacity(0.95))
                        Text(item.kind).font(.system(size: 10)).foregroundStyle(Color.white.opacity(0.55))
                    }
                    .lineLimit(1)
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .padding(.leading, 8)
                .padding(.trailing, 10)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .opacity(isInUse ? 0.6 : 1)
        .background(Color.black)
        .clipShape(shape)
        .overlay(shape.strokeBorder(Color.white.opacity(0.16), lineWidth: 0.85))
        .overlay(alignment: .topTrailing) {
            Button { BarDrop.shared.remove(item.id) } label: {
                Image(systemName: "xmark").font(.system(size: 7.5, weight: .bold)).foregroundStyle(Color.white)
                    .frame(width: 17, height: 17)
                    .background(Color(white: 0.27), in: Circle())
                    .overlay(Circle().strokeBorder(Color.white.opacity(0.2), lineWidth: 0.7))
                    .contentShape(Circle().inset(by: -3))
            }
            .buttonStyle(.plain)
            .padding(3.5)
            .opacity(!isInUse && (isPointedAt || Self.showsEveryX) ? 1 : 0)
            .disabled(isInUse)
            .help("Remove")
            .accessibilityLabel("Remove \(item.name)")
        }
        .contentShape(shape)
        .onHover { isPointedAt = $0 }
        .animation(.easeOut(duration: 0.12), value: isPointedAt)
        .help(item.name)
        .accessibilityElement(children: .contain)
        .accessibilityLabel(item.name)
        .task(id: item.id) {
            guard item.isPicture, let url = item.url else { return }
            let side = DropTray.tile * 3
            picture = await Task.detached(priority: .userInitiated) { BarDrop.small(url, side: side) }.value
        }
    }

    /// For pictures of the bar in tests, where nobody points.
    static var showsEveryX: Bool { ProcessInfo.processInfo.environment["BENSON_SHOWS_EVERY_X"] != nil }

    private var sign: some View {
        let sign = FileSign(item)
        return Image(systemName: sign.symbol)
            .font(.system(size: 13, weight: .semibold)).foregroundStyle(Color.white)
            .frame(width: 30, height: 30)
            .background(Color(red: Double(sign.color >> 16) / 255, green: Double(sign.color >> 8 & 255) / 255, blue: Double(sign.color & 255) / 255),
                        in: RoundedRectangle(cornerRadius: 8, style: .continuous))
    }
}
