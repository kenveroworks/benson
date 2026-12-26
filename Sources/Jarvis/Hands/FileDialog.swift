import AppKit
import ApplicationServices
import Foundation

/// The dialogs of macOS for opening and saving. A path that is written into the name of a file is taken for a name, and the
/// file is then called ":Users:someone:Desktop:plan". For a person who types "/" the dialog opens a small sheet that takes
/// paths, so Benson does it the same way: "/", wait for the sheet, the folder, Return, and then the name.
enum FileDialog {
    enum Place: Equatable {
        /// The name of the file in a dialog for saving.
        case name
        /// The files in a dialog for opening.
        case files
        /// The sheet that takes a path.
        case path
        /// Another field of the dialog, such as the one for tags or the search.
        case other
    }

    /// The sheet comes and goes within half a second.
    static let sheetMs = 1_500
    static let backMs: UInt32 = 200
    static let nameField = "saveAsNameTextField"

    /// The whole path that a text is, with the home folder written out. nil when it is none.
    static func path(_ text: String, home: String = NSHomeDirectory()) -> String? {
        let text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        let full = text.hasPrefix("~/") ? home + text.dropFirst() : text
        return full.hasPrefix("/") && full.count > 1 && !full.contains(where: \.isNewline) ? full : nil
    }

    /// Where to go and what to write. Only a dialog for saving wants a name, and it keeps the one that it has when the path is
    /// a folder. What stands behind the last "/" is not typed into the sheet, because that offers files that begin like it.
    static func parts(of path: String, in place: Place, isFolder: (String) -> Bool) -> (folder: String, name: String?) {
        guard place == .name else { return (path, nil) }
        if path.hasSuffix("/") { return (path, nil) }
        if isFolder(path) { return (path + "/", nil) }
        let cut = path.index(after: path.lastIndex(of: "/")!)
        return (String(path[..<cut]), String(path[cut...]))
    }

    /// Told by the names that macOS gives the parts of the dialog, which are the same in every language. `trail`: from what has
    /// the keyboard up to the window.
    static func place(_ trail: [String], isText: Bool) -> Place? {
        if trail.contains("GoToWindow") { return .path }
        if trail.contains("save-panel") { return trail.first == nameField ? .name : .other }
        if trail.contains("open-panel") { return isText ? .other : .files }
        return nil
    }

    private static func short(_ folder: String, _ home: String) -> String { folder.hasPrefix(home + "/") ? "~" + folder.dropFirst(home.count) : folder }

    static func detail(folder: String, name: String?, home: String = NSHomeDirectory()) -> String {
        "the dialog is at \"\(short(folder, home))\" now" + (name.map { ", and the name is \"\($0)\"" } ?? "")
    }

    static let noSheetDetail = "the dialog took no path, so nothing was written. Write only the name, and choose the folder in the dialog."
    static func noFolderDetail(_ folder: String, home: String = NSHomeDirectory()) -> String { "the dialog does not go to \"\(short(folder, home))\", so nothing was written. Does it exist?" }
}

extension AccessibilityEngine {
    /// Where the keyboard is in a dialog for opening or saving. nil when none is open.
    func placeInFileDialog() -> FileDialog.Place? {
        guard var element = focused() else { return nil }
        var trail: [String] = []
        for _ in 0..<40 {
            trail.append(stringAttr(element, kAXIdentifierAttribute) ?? "")
            if stringAttr(element, kAXRoleAttribute) == kAXWindowRole as String { break }
            var parentObj: CFTypeRef?
            guard AXUIElementCopyAttributeValue(element, kAXParentAttribute as CFString, &parentObj) == .success, let parent = Self.asAXElement(parentObj) else { break }
            AXUIElementSetMessagingTimeout(parent, 0.1)
            element = parent
        }
        return FileDialog.place(trail, isText: isFocusedElementTextInput())
    }

    func isNameInSaveDialog(id: Int) -> Bool {
        lock.withLock { elementCache[id] }.flatMap { stringAttr($0, kAXIdentifierAttribute) } == FileDialog.nameField
    }

    /// Takes the dialog to a path. The keyboard is in it, at `place`. What came of it, and whether it worked.
    func writePath(_ path: String, in place: FileDialog.Place) -> (detail: String, worked: Bool) {
        let hands = InputInjector.shared
        let (folder, name) = FileDialog.parts(of: path, in: place) { var isFolder: ObjCBool = false; return FileManager.default.fileExists(atPath: $0, isDirectory: &isFolder) && isFolder.boolValue }
        hands.typeText("/")
        guard waits(FileDialog.sheetMs, for: { placeInFileDialog() == .path }) else {
            if place == .name { hands.pressHotkey(["cmd", "a"]); hands.pressHotkey(["delete"]) }
            return (FileDialog.noSheetDetail, false)
        }
        hands.typeText(String(folder.dropFirst()))
        _ = waits(TypedTextPolicy.showsMs, for: { focused().flatMap { stringAttr($0, kAXValueAttribute) } == folder })
        hands.pressHotkey(["return"])
        guard waits(FileDialog.sheetMs, for: { placeInFileDialog() != .path }) else {
            hands.pressHotkey(["esc"])
            _ = waits(FileDialog.sheetMs, for: { placeInFileDialog() != .path })
            return (FileDialog.noFolderDetail(folder), false)
        }
        // Until the dialog has the keyboard back, a Return would be lost. It says so a little too early, which only shows when no
        // name is typed after it: 2 of 9 were lost then.
        _ = waits(FileDialog.sheetMs, for: { placeInFileDialog() == place })
        if name == nil { usleep(FileDialog.backMs * 1_000) }
        if let name {
            hands.pressHotkey(["cmd", "a"])
            hands.typeText(name)
            _ = waits(TypedTextPolicy.showsMs, for: { focused().flatMap { stringAttr($0, kAXValueAttribute) } == name })
        }
        return (FileDialog.detail(folder: folder, name: name), true)
    }
}
