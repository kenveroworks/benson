import Foundation

/// The file that a window shows, and how it lies on disk at the moment of the reading. It says when a document was saved,
/// which no app shows reliably (rule 14).
public struct OpenDocument: Sendable, Equatable {
    public let path: String
    let written: Date
    let size: Int64

    var name: String { (path as NSString).lastPathComponent }

    init(path: String, written: Date, size: Int64) {
        (self.path, self.written, self.size) = (path, written, size)
    }

    /// nil when there is no such file. A folder is no document, unless it is one that the Finder shows as a file.
    init?(path: String) {
        var info = stat()
        guard path.hasPrefix("/"), stat(path, &info) == 0 else { return nil }
        let kind = info.st_mode & S_IFMT
        guard kind == S_IFREG || kind == S_IFDIR && (try? URL(fileURLWithPath: path).resourceValues(forKeys: [.isPackageKey]))?.isPackage == true else { return nil }
        let time = info.st_mtimespec
        self.init(path: path, written: Date(timeIntervalSince1970: Double(time.tv_sec) + Double(time.tv_nsec) / 1e9), size: Int64(info.st_size))
    }

    /// `address`: what the window says it shows, which can also be a web page.
    init?(address: Any?) {
        guard let url = address as? URL ?? (address as? String).flatMap(URL.init(string:)), url.isFileURL else { return nil }
        self.init(path: url.path)
    }

    /// Whether this file was saved since the model looked. `then`: how it lay on disk at that moment. A file that was not
    /// open then, such as one that has only just got its name, was saved when it is newer than the look.
    func isSaved(since then: OpenDocument?, lookedAt: Date) -> Bool {
        then?.path == path ? then != self : written >= lookedAt
    }
}
