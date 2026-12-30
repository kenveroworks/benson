import AppKit
import Foundation
import UniformTypeIdentifiers

/// Read-only file tools for the agent: find files through Spotlight and read a file's text.
/// Nothing here writes, moves or deletes. Credential stores and settings files can never be read.
public enum FileTools {
    public struct FoundFile: Sendable, Equatable {
        public let path: String
        public let name: String
        public let modified: Date?
        public let sizeBytes: Int?

        public init(path: String, name: String, modified: Date? = nil, sizeBytes: Int? = nil) {
            self.path = path
            self.name = name
            self.modified = modified
            self.sizeBytes = sizeBytes
        }
    }

    public struct ReadOutcome: Sendable, Equatable {
        public let ok: Bool
        public let text: String

        public init(ok: Bool, text: String) {
            self.ok = ok
            self.text = text
        }
    }

    public static let defaultResultLimit = 12
    public static let defaultMaxChars = 8000
    /// Plain-text and document files larger than this are refused instead of read into memory.
    public static let maxTextFileBytes = 5 * 1024 * 1024
    /// So much of a document is searched for the places that a question is about: some 150 pages.
    static let mostSearchedChars = 500_000
    /// PDF files larger than this are refused before opening.
    public static let maxPDFBytes = 25 * 1024 * 1024

    // MARK: - Path safety

    /// Path fragments that mark credential stores, keys and Benson's own settings.
    private static let blockedPathFragments: [String] = [
        "/.ssh/", "/.aws/", "/.gnupg/", "/.kube/", "/.docker/", "/.azure/", "/.config/gcloud/",
        "/.config/gh/", "/.zsh_history", "/.bash_history", "/.pypirc", "/.cargo/credentials",
        "/library/keychains/", "/library/cookies/", "/library/application support/google/chrome/",
        "/library/application support/bravesoftware/", "/library/application support/firefox/",
        "/library/application support/arc/", "/library/application support/microsoft edge/",
        "/library/application support/benson/", "/library/application support/jarvis/",
        "/library/group containers/",
        "/library/preferences/com.kenveroworks.benson",
        "/library/preferences/com.jarvis.desktop", "/library/mail/", "/library/messages/",
        "/library/safari/", "/library/containers/com.apple.mail/", "/.password-store/"
    ]

    private static let blockedFileNames: Set<String> = [
        ".env", ".netrc", ".npmrc", ".git-credentials", ".pgpass", "id_rsa", "id_ed25519", "id_ecdsa",
        "credentials", "credentials.json", "login data", "logins.json", "key4.db", "cookies.sqlite",
        "cookies", "web data", "local state", "wallet.dat", "keychain-db"
    ]

    private static let blockedExtensions: Set<String> = [
        "keychain", "keychain-db", "pem", "key", "p12", "pfx", "kdbx", "kdb", "ppk", "asc", "gpg", "jks", "ovpn"
    ]

    /// Canonical absolute path for a model-supplied path (expands `~`, resolves `..` and symlinks).
    public static func normalizedPath(_ raw: String) -> String? {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, !trimmed.contains("\0") else { return nil }
        var expanded = (trimmed as NSString).expandingTildeInPath
        if expanded.hasPrefix("file://"), let url = URL(string: expanded), url.isFileURL {
            expanded = url.path
        }
        guard expanded.hasPrefix("/") else { return nil }
        return URL(fileURLWithPath: expanded).standardizedFileURL.resolvingSymlinksInPath().path
    }

    /// Why a path may not be read, or nil when it may. Checked on the resolved path, so a symlink into a
    /// credential store is caught.
    public static func readBlockReason(forResolvedPath path: String) -> String? {
        let low = path.lowercased()
        let name = (low as NSString).lastPathComponent
        let ext = (name as NSString).pathExtension
        if blockedPathFragments.contains(where: { (low + "/").contains($0) }) {
            return "Blocked: that location holds credentials, mail, browser data or app settings."
        }
        if blockedFileNames.contains(name) || blockedExtensions.contains(ext) {
            return "Blocked: that file type holds keys or credentials."
        }
        if name.hasPrefix(".env") {
            return "Blocked: environment files hold secrets."
        }
        return nil
    }

    /// Protected system and configuration roots where deterministic file write/move/mkdir ops are refused.
    private static let blockedWritePrefixes: [String] = [
        "/system/", "/library/", "/usr/", "/bin/", "/sbin/", "/etc/", "/private/etc/",
        "/private/var/", "/applications/"
    ]

    /// Why a path may not be mutated (created/moved), or nil when safe.
    public static func writeBlockReason(forResolvedPath path: String, homeDirectory: String = NSHomeDirectory()) -> String? {
        if let readReason = readBlockReason(forResolvedPath: path) {
            return readReason
        }
        let low = path.lowercased()
        let lowSlash = low.hasSuffix("/") ? low : (low + "/")
        if blockedWritePrefixes.contains(where: { lowSlash.hasPrefix($0) }) {
            return "Blocked: modifying system or application directories is not allowed."
        }
        let homeLib = (homeDirectory.lowercased().hasSuffix("/") ? homeDirectory.lowercased() : homeDirectory.lowercased() + "/") + "library/"
        if lowSlash.hasPrefix(homeLib) {
            return "Blocked: modifying ~/Library is not allowed."
        }
        if low == "/" || low == homeDirectory.lowercased() {
            return "Blocked: cannot target root or home directory itself."
        }
        return nil
    }

    private static let privateNames = [
        "password", "passwd", "passcode", "passphrase", "credential", "private key", "api key", "seed phrase", "recovery phrase", "recovery code", "recovery key",
        "backup code", "passwort", "passwört", "wachtwoord", "contraseña", "mot de passe", "mots de passe"
    ]

    /// Whether a file is called after what it keeps safe: "Passwords.txt", "my-api-keys.csv". Told by its name alone.
    static func soundsPrivate(_ path: String) -> Bool {
        let name = ((path as NSString).lastPathComponent as NSString).deletingPathExtension.precomposedStringWithCanonicalMapping
            .replacingOccurrences(of: "(?<=[a-z])(?=[A-Z])", with: " ", options: .regularExpression).lowercased()
            .components(separatedBy: CharacterSet.alphanumerics.inverted).filter { !$0.isEmpty }
        let words = name.joined(separator: " ")
        return privateNames.contains { words.contains($0) } || name.contains { ["secret", "secrets", "logins", "senhas"].contains($0) }
    }

    // MARK: - Safe Finder Operations (SafetyGate-checked before invocation)

    /// Reveals an existing file or folder in Finder without launching or mutating it.
    @MainActor
    public static func revealInFinder(atPath rawPath: String) -> ReadOutcome {
        guard let path = normalizedPath(rawPath) else {
            return ReadOutcome(ok: false, text: "Give an absolute path (or one starting with ~).")
        }
        if let reason = readBlockReason(forResolvedPath: path) {
            return ReadOutcome(ok: false, text: reason)
        }
        guard FileManager.default.fileExists(atPath: path) else {
            return ReadOutcome(ok: false, text: "No file or folder at \(path).")
        }
        let url = URL(fileURLWithPath: path)
        NSWorkspace.shared.activateFileViewerSelecting([url])
        return ReadOutcome(ok: true, text: "Revealed \(path) in Finder.")
    }

    /// Creates a new folder at `rawPath` (creating missing intermediate folders inside safe user space).
    public static func createFolder(atPath rawPath: String, homeDirectory: String = NSHomeDirectory()) -> ReadOutcome {
        guard let path = normalizedPath(rawPath) else {
            return ReadOutcome(ok: false, text: "Give an absolute path (or one starting with ~).")
        }
        if let reason = writeBlockReason(forResolvedPath: path, homeDirectory: homeDirectory) {
            return ReadOutcome(ok: false, text: reason)
        }
        var isDir: ObjCBool = false
        if FileManager.default.fileExists(atPath: path, isDirectory: &isDir) {
            return isDir.boolValue
                ? ReadOutcome(ok: true, text: "Folder already exists at \(path).")
                : ReadOutcome(ok: false, text: "A file already exists at \(path).")
        }
        do {
            try FileManager.default.createDirectory(atPath: path, withIntermediateDirectories: true)
            return ReadOutcome(ok: true, text: "Created folder \(path).")
        } catch {
            return ReadOutcome(ok: false, text: "Could not create folder: \(error.localizedDescription)")
        }
    }

    /// Saves a picture of the screen on the Desktop, where macOS puts them too, and never over another file.
    public static func saveScreenshot(named name: String?, homeDirectory: String = NSHomeDirectory(), at time: Date = Date(),
                                      take: (String) -> Bool = takeScreenshot) -> ReadOutcome {
        let path = screenshotPath(named: name, homeDirectory: homeDirectory, at: time)
        guard take(path), FileManager.default.fileExists(atPath: path) else {
            return ReadOutcome(ok: false, text: "macOS saved no picture of the screen.")
        }
        return ReadOutcome(ok: true, text: "Saved the screenshot on the Desktop: \(path)")
    }

    static func screenshotPath(named name: String?, homeDirectory: String, at time: Date) -> String {
        let given = (name ?? "").components(separatedBy: CharacterSet(charactersIn: "/:\\\n\r")).joined(separator: " ")
            .trimmingCharacters(in: CharacterSet(charactersIn: ". ").union(.whitespacesAndNewlines))
        let clock = DateFormatter()
        clock.locale = Locale(identifier: "en_US_POSIX")
        clock.dateFormat = "yyyy-MM-dd 'at' HH.mm.ss"
        var base = given.isEmpty ? "Screenshot \(clock.string(from: time))" : String(given.prefix(80))
        if base.lowercased().hasSuffix(".png") { base = String(base.dropLast(4)) }
        let folder = homeDirectory + "/Desktop/"
        var path = folder + base + ".png"
        var n = 2
        while FileManager.default.fileExists(atPath: path) {
            path = folder + "\(base) \(n).png"
            n += 1
        }
        return path
    }

    public static func takeScreenshot(to path: String) -> Bool {
        let camera = Process()
        camera.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
        camera.arguments = ["-x", path]
        do { try camera.run() } catch { return false }
        camera.waitUntilExit()
        return camera.terminationStatus == 0
    }

    /// Safely moves or renames a file/folder inside user space, refusing system/credential paths and refusing overwrites.
    public static func moveFile(
        from rawSource: String,
        to rawDestination: String,
        homeDirectory: String = NSHomeDirectory()
    ) -> ReadOutcome {
        guard let src = normalizedPath(rawSource), let dstRaw = normalizedPath(rawDestination) else {
            return ReadOutcome(ok: false, text: "Give absolute paths (or paths starting with ~) for source and destination.")
        }
        if let reason = writeBlockReason(forResolvedPath: src, homeDirectory: homeDirectory) {
            return ReadOutcome(ok: false, text: reason)
        }
        if let reason = writeBlockReason(forResolvedPath: dstRaw, homeDirectory: homeDirectory) {
            return ReadOutcome(ok: false, text: reason)
        }
        guard FileManager.default.fileExists(atPath: src) else {
            return ReadOutcome(ok: false, text: "Source does not exist: \(src)")
        }
        var dstIsDir: ObjCBool = false
        var finalDst = dstRaw
        if FileManager.default.fileExists(atPath: dstRaw, isDirectory: &dstIsDir) {
            if dstIsDir.boolValue {
                let name = (src as NSString).lastPathComponent
                finalDst = (dstRaw as NSString).appendingPathComponent(name)
            } else {
                return ReadOutcome(ok: false, text: "Refused overwrite: destination already exists at \(dstRaw).")
            }
        }
        if FileManager.default.fileExists(atPath: finalDst) {
            return ReadOutcome(ok: false, text: "Refused overwrite: destination already exists at \(finalDst).")
        }
        do {
            try FileManager.default.moveItem(atPath: src, toPath: finalDst)
            return ReadOutcome(ok: true, text: "Moved \(src) -> \(finalDst).")
        } catch {
            return ReadOutcome(ok: false, text: "Could not move file: \(error.localizedDescription)")
        }
    }

    // MARK: - Reading

    private static let plainTextExtensions: Set<String> = [
        "txt", "md", "markdown", "csv", "tsv", "json", "yaml", "yml", "xml", "log", "ini", "toml", "conf",
        "swift", "py", "js", "ts", "tsx", "jsx", "java", "kt", "c", "h", "cpp", "hpp", "cs", "go", "rs", "rb",
        "php", "sh", "zsh", "sql", "html", "htm", "css", "tex", "srt", "vtt", "plist", "strings"
    ]

    private static func richTextDocumentType(forExtension ext: String) -> NSAttributedString.DocumentType? {
        switch ext {
        case "rtf": return .rtf
        case "doc": return .docFormat
        default: return nil
        }
    }

    /// Reads a file's text: PDF through PDFKit, rich text and Word documents through AppKit with explicit
    /// non-WebKit document types, everything else as plain text. Of one that is longer than `maxChars` it gives the
    /// beginning, or with `about` the places about that. A file that is open in its app can be read all the same.
    public static func readFile(atPath rawPath: String, maxChars: Int = defaultMaxChars, about: String? = nil) -> ReadOutcome {
        guard let path = normalizedPath(rawPath) else {
            return ReadOutcome(ok: false, text: "Give an absolute path (or one starting with ~).")
        }
        if let reason = readBlockReason(forResolvedPath: path) {
            return ReadOutcome(ok: false, text: reason)
        }
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: path, isDirectory: &isDirectory) else {
            return ReadOutcome(ok: false, text: "No file at \(path).")
        }
        guard let attrs = try? FileManager.default.attributesOfItem(atPath: path),
              let fileType = attrs[.type] as? FileAttributeType else {
            return ReadOutcome(ok: false, text: "Could not inspect that file (permission may be needed for this folder).")
        }
        if fileType == .typeDirectory || isDirectory.boolValue {
            guard fileType == .typeDirectory else {
                return ReadOutcome(ok: false, text: "Blocked: only regular files and folders can be read.")
            }
            let entries = ((try? FileManager.default.contentsOfDirectory(atPath: path)) ?? [])
                .filter { !$0.hasPrefix(".") }
                .sorted()
            let listed = entries.prefix(60).joined(separator: "\n")
            let more = entries.count > 60 ? "\n(and \(entries.count - 60) more)" : ""
            return ReadOutcome(ok: true, text: "FOLDER \(path) (\(entries.count) items):\n\(listed)\(more)")
        }

        // Refuse FIFOs, character/block devices (such as /dev/zero or /dev/urandom), sockets, and symlinks
        // BEFORE opening or reading the file in any branch.
        guard fileType == .typeRegular else {
            return ReadOutcome(ok: false, text: "Blocked: only regular files can be read (special devices, pipes, and sockets are not allowed).")
        }

        let url = URL(fileURLWithPath: path)
        let ext = url.pathExtension.lowercased()
        if ext == "webarchive" {
            return ReadOutcome(ok: false, text: "Web archive files (.webarchive) are not supported.")
        }

        guard let rawSize = (attrs[.size] as? NSNumber)?.int64Value, rawSize >= 0 else {
            return ReadOutcome(ok: false, text: "Could not determine the size of that file.")
        }
        let maxBytes = Int64(ext == "pdf" || OfficeText.isKnown(ext) ? maxPDFBytes : maxTextFileBytes)
        if rawSize > maxBytes {
            let sizeMB = max(1, rawSize / (1024 * 1024))
            let limitMB = maxBytes / (1024 * 1024)
            return ReadOutcome(ok: false, text: "That file is \(sizeMB) MB, too large to read (limit is \(limitMB) MB).")
        }

        // All of it is read, because the answer may be on the last page. Of a PDF only for a question: that takes long.
        let question = about?.trimmingCharacters(in: .whitespacesAndNewlines) ?? "", most = question.isEmpty && ext == "pdf" ? maxChars : mostSearchedChars
        let words: String, source: String
        if ext == "pdf" {
            guard let pdf = WindowTextReader.readPDFText(at: url, maxChars: most + 1) else { return ReadOutcome(ok: false, text: "Could not open that PDF.") }
            guard pdf.ok else { return ReadOutcome(ok: false, text: pdf.text) }
            (words, source) = (pdf.text, "pdf")
        } else {
            guard let data = FileManager.default.contents(atPath: path) else {
                return ReadOutcome(ok: false, text: "Could not read that file (permission may be needed for this folder).")
            }
            if let docType = richTextDocumentType(forExtension: ext) {
                guard let attributed = try? NSAttributedString(data: data, options: [.documentType: docType], documentAttributes: nil) else {
                    return ReadOutcome(ok: false, text: "Could not read that document.")
                }
                (words, source) = (WindowTextReader.assemble([attributed.string], maxChars: most + 1).text, "document")
            } else if OfficeText.isKnown(ext) {
                guard let text = OfficeText.read(data, most: most) else {
                    return ReadOutcome(ok: false, text: "Could not read that document. It may be locked with a password. Open it in its app instead.")
                }
                (words, source) = (text, "document")
            } else {
                // Refuse binary files rather than returning noise.
                if data.prefix(4096).contains(0), !plainTextExtensions.contains(ext) {
                    return ReadOutcome(ok: false, text: "That file is not text (\(ext.isEmpty ? "no extension" : ext)).")
                }
                (words, source) = (String(data: data, encoding: .utf8) ?? String(decoding: data, as: UTF8.self), "text")
            }
        }
        guard !words.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            return ReadOutcome(ok: false, text: source == "document" ? "That document has no text." : "That file is empty.")
        }

        guard words.count > maxChars else { return ReadOutcome(ok: true, text: "FILE \(path) (\(source)):\n\(words)") }
        guard !question.isEmpty else {
            let atEnd = maxChars / 4
            let end = ext == "pdf" ? WindowTextReader.endOfPDF(at: url, maxChars: atEnd) : words.count < mostSearchedChars || source == "text" ? String(words.suffix(atEnd)) : nil
            guard let end, !end.isEmpty else {
                return ReadOutcome(ok: true, text: "FILE \(path) (\(source), cut off at \(maxChars) characters):\n\(words.prefix(maxChars))\n[It goes on. `read_file` with `query` finds the places about something.]")
            }
            let length = ext == "pdf" ? "" : " of \(words.count)"
            return ReadOutcome(ok: true, text: "FILE \(path) (\(source), cut off at \(maxChars) characters\(length), its beginning and its end):\n\(words.prefix(maxChars - atEnd))\n\(leftOut)\n\(fromALine(end))\n[That is its end. `read_file` with `query` finds the places about something in all of it.]")
        }
        guard let places = TextSearch.around(words, about: question, most: maxChars) else {
            return ReadOutcome(ok: false, text: "None of the words \"\(question)\" is in that file. Try other words, or read it without `query`.")
        }
        return ReadOutcome(ok: true, text: "FILE \(path) (\(source), only the places about \"\(question)\"):\n\(places)")
    }

    static let leftOut = "[The middle is left out here.]"

    /// Begins where a line or a word begins, so no number is shown by half.
    private static func fromALine(_ end: String) -> Substring {
        let start = end.prefix(end.count / 2)
        guard let cut = start.firstIndex(where: \.isNewline) ?? start.firstIndex(where: \.isWhitespace) else { return end[...] }
        return end[end.index(after: cut)...]
    }

    // MARK: - Finding (Spotlight)

    private static let kindContentTypes: [String: String] = [
        "pdf": "com.adobe.pdf",
        "image": "public.image", "photo": "public.image", "picture": "public.image", "screenshot": "public.image",
        "folder": "public.folder", "directory": "public.folder",
        "audio": "public.audio", "music": "public.audio",
        "video": "public.movie", "movie": "public.movie",
        "presentation": "public.presentation", "slides": "public.presentation",
        "spreadsheet": "public.spreadsheet",
        "text": "public.text",
        "app": "com.apple.application-bundle", "application": "com.apple.application-bundle"
    ]

    static func meansAnyKind(_ kind: String) -> Bool { ["", "any", "all", "file", "files", "*"].contains(kind) }

    /// Spotlight predicate: the words appear in the file name or its text, optionally narrowed to a kind
    /// ("pdf", "image", "folder", ...) or a file extension. Values are bound as arguments, never spliced in.
    public static func spotlightPredicate(query: String, kind: String? = nil) -> NSPredicate? {
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
        var k = (kind ?? "").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !q.isEmpty || !k.isEmpty else { return nil }
        if meansAnyKind(k) {
            k = ""
            if q.isEmpty { return NSPredicate(format: "%K LIKE %@", NSMetadataItemFSNameKey, "*") }
        }
        var parts: [NSPredicate] = []
        if !q.isEmpty {
            parts.append(NSCompoundPredicate(orPredicateWithSubpredicates: [
                NSPredicate(format: "%K LIKE[cd] %@", NSMetadataItemFSNameKey, "*\(q)*"),
                NSPredicate(format: "%K CONTAINS[cd] %@", NSMetadataItemTextContentKey, q)
            ]))
        }
        if !k.isEmpty {
            if let type = kindContentTypes[k] {
                parts.append(NSPredicate(format: "%K == %@", "kMDItemContentTypeTree", type))
            } else {
                let ext = k.hasPrefix(".") ? String(k.dropFirst()) : k
                let safeExt = ext.filter { $0.isLetter || $0.isNumber }
                guard !safeExt.isEmpty else { return nil }
                parts.append(NSPredicate(format: "%K LIKE[c] %@", NSMetadataItemFSNameKey, "*.\(safeExt)"))
            }
        }
        return parts.count == 1 ? parts[0] : NSCompoundPredicate(andPredicateWithSubpredicates: parts)
    }

    /// Drops hidden files, system and library locations, and anything `readBlockReason` would refuse.
    public static func isListable(path: String, homeDirectory: String = NSHomeDirectory()) -> Bool {
        let low = path.lowercased()
        if readBlockReason(forResolvedPath: path) != nil { return false }
        if path.split(separator: "/").contains(where: { $0.hasPrefix(".") }) { return false }
        if low.hasPrefix(homeDirectory.lowercased() + "/library/") { return false }
        return true
    }

    /// The folder that a search was asked to look in. Without one it looks in the user's own folders.
    static func searchFolder(_ raw: String?) -> (folder: String?, why: String?) {
        guard let raw = raw?.trimmingCharacters(in: .whitespacesAndNewlines), !raw.isEmpty else { return (nil, nil) }
        guard let folder = normalizedPath(raw) else { return (nil, "Give an absolute path (or one starting with ~).") }
        if let reason = readBlockReason(forResolvedPath: folder) { return (nil, reason) }
        var isFolder: ObjCBool = false
        return FileManager.default.fileExists(atPath: folder, isDirectory: &isFolder) && isFolder.boolValue ? (folder, nil) : (nil, "No folder at \(folder).")
    }

    /// `folder` is where it looked, when that was not the user's own folders.
    public static func formatResults(_ files: [FoundFile], query: String, homeDirectory: String = NSHomeDirectory(), folder: String? = nil) -> String {
        guard !files.isEmpty else {
            return "No files found for \"\(query.prefix(60))\" in " + (folder.map { "\($0)." } ?? "the user's own folders. With `path` it looks in another one.")
        }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd"
        let lines = files.map { file -> String in
            let shown = file.path.hasPrefix(homeDirectory + "/")
                ? "~" + file.path.dropFirst(homeDirectory.count)
                : file.path
            var detail: [String] = []
            if let modified = file.modified { detail.append("modified \(formatter.string(from: modified))") }
            if let size = file.sizeBytes {
                detail.append(size >= 1_048_576 ? String(format: "%.1f MB", Double(size) / 1_048_576.0) : "\(max(1, size / 1024)) KB")
            }
            return detail.isEmpty ? shown : "\(shown) (\(detail.joined(separator: ", ")))"
        }
        return "FILES matching \"\(query.prefix(60))\" (newest first; use read_file with a path to read one):\n"
            + lines.joined(separator: "\n")
    }

    /// The files of a folder and what is in it, by their names, newest first. Spotlight leaves out some folders, such as those
    /// of the system and of some disks.
    nonisolated static func look(in folder: String, query: String, kind: String?, limit: Int, seconds: TimeInterval = 2.5) -> [FoundFile] {
        let words = query.trimmingCharacters(in: CharacterSet(charactersIn: "* \n\t"))
        let kind = (kind ?? "").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let type = kindContentTypes[kind].flatMap { UTType($0) }, ending = kind.filter { $0.isLetter || $0.isNumber }
        let keys: [URLResourceKey] = [.contentTypeKey, .contentModificationDateKey, .fileSizeKey, .isSymbolicLinkKey]
        guard let all = FileManager.default.enumerator(
            at: URL(fileURLWithPath: folder), includingPropertiesForKeys: keys, options: [.skipsHiddenFiles, .skipsPackageDescendants]
        ) else { return [] }
        let end = Date().addingTimeInterval(seconds)
        var found: [FoundFile] = [], seen = 0
        while let url = all.nextObject() as? URL {
            seen += 1
            if seen > 25_000 || Date() > end || Task.isCancelled { break }
            let name = url.lastPathComponent
            guard words.isEmpty || name.localizedCaseInsensitiveContains(words), isListable(path: url.path),
                  let facts = try? url.resourceValues(forKeys: Set(keys)), facts.isSymbolicLink != true else { continue }
            if !meansAnyKind(kind) {
                guard let type else {
                    if url.pathExtension.lowercased() == ending { found.append(FoundFile(path: url.path, name: name, modified: facts.contentModificationDate, sizeBytes: facts.fileSize)) }
                    continue
                }
                guard facts.contentType?.conforms(to: type) == true else { continue }
            }
            found.append(FoundFile(path: url.path, name: name, modified: facts.contentModificationDate, sizeBytes: facts.fileSize))
        }
        return Array(found.sorted { ($0.modified ?? .distantPast) > ($1.modified ?? .distantPast) }.prefix(limit))
    }

    /// Runs one Spotlight search over the user's home folder, or over `folder`.
    @MainActor
    public static func findFiles(
        query: String,
        kind: String? = nil,
        in folder: String? = nil,
        limit: Int = defaultResultLimit,
        timeoutSeconds: TimeInterval = 2.5
    ) async -> [FoundFile] {
        guard let predicate = spotlightPredicate(query: query, kind: kind) else { return [] }
        let most = max(1, min(limit, 40))
        let found = await SpotlightRun(predicate: predicate, folder: folder, limit: most).start(timeoutSeconds: timeoutSeconds)
        guard found.isEmpty, let folder, !Task.isCancelled else { return found }
        return await Task.detached(priority: .userInitiated) { look(in: folder, query: query, kind: kind, limit: most) }.value
    }
}

/// One `NSMetadataQuery` run, kept on the main actor where the query delivers its notifications.
@MainActor
private final class SpotlightRun {
    private let query = NSMetadataQuery()
    private let limit: Int
    private var continuation: CheckedContinuation<[FileTools.FoundFile], Never>?
    private var observer: NSObjectProtocol?
    private var timeoutTask: Task<Void, Never>?
    private var isCancelled = false

    init(predicate: NSPredicate, folder: String?, limit: Int) {
        self.limit = limit
        query.predicate = predicate
        query.searchScopes = folder.map { [URL(fileURLWithPath: $0)] } ?? [NSMetadataQueryUserHomeScope]
        query.sortDescriptors = [NSSortDescriptor(key: NSMetadataItemFSContentChangeDateKey, ascending: false)]
    }

    func start(timeoutSeconds: TimeInterval) async -> [FileTools.FoundFile] {
        if Task.isCancelled { return [] }
        return await withTaskCancellationHandler {
            await withCheckedContinuation { (cont: CheckedContinuation<[FileTools.FoundFile], Never>) in
                if isCancelled || Task.isCancelled {
                    cleanupQuery()
                    cont.resume(returning: [])
                    return
                }
                continuation = cont
                observer = NotificationCenter.default.addObserver(
                    forName: .NSMetadataQueryDidFinishGathering,
                    object: query,
                    queue: .main
                ) { [weak self] _ in
                    Task { @MainActor in self?.finish() }
                }
                if !query.start() {
                    finish()
                    return
                }
                timeoutTask = Task { @MainActor [weak self] in
                    try? await Task.sleep(nanoseconds: UInt64(max(0, timeoutSeconds) * 1_000_000_000))
                    guard !Task.isCancelled else { return }
                    self?.finish()
                }
            }
        } onCancel: {
            Task { @MainActor in
                self.cancel()
            }
        }
    }

    private func cancel() {
        isCancelled = true
        timeoutTask?.cancel()
        timeoutTask = nil
        cleanupQuery()
        if let cont = continuation {
            continuation = nil
            cont.resume(returning: [])
        }
    }

    private func cleanupQuery() {
        query.disableUpdates()
        query.stop()
        if let observer {
            NotificationCenter.default.removeObserver(observer)
            self.observer = nil
        }
    }

    private func finish() {
        guard let cont = continuation else { return }
        continuation = nil
        timeoutTask?.cancel()
        timeoutTask = nil
        query.disableUpdates()
        var found: [FileTools.FoundFile] = []
        let home = NSHomeDirectory()
        for index in 0..<query.resultCount {
            guard found.count < limit,
                  let item = query.result(at: index) as? NSMetadataItem,
                  let path = item.value(forAttribute: NSMetadataItemPathKey) as? String,
                  FileTools.isListable(path: path, homeDirectory: home) else {
                continue
            }
            let name = (item.value(forAttribute: NSMetadataItemFSNameKey) as? String) ?? (path as NSString).lastPathComponent
            let modified = item.value(forAttribute: NSMetadataItemFSContentChangeDateKey) as? Date
            let size = (item.value(forAttribute: NSMetadataItemFSSizeKey) as? NSNumber)?.intValue
            found.append(FileTools.FoundFile(path: path, name: name, modified: modified, sizeBytes: size))
        }
        cleanupQuery()
        cont.resume(returning: found)
    }
}
