import CoreGraphics
import Foundation

/// One command in an app's menus: what the model is told about it, and how it is found again by name.
public struct MenuCommand: Sendable, Equatable {
    /// "File", "Export", "PDF…"
    public let path: [String]
    public let isEnabled: Bool
    /// As `hotkey` takes it: "cmd+shift+s".
    public let shortcut: String?
    /// What the app calls the action behind it.
    public let action: String?
    /// It has a mark, so it is on or chosen now. False says nothing: some apps find out only when the menu opens.
    public let isOn: Bool

    /// Stands behind a command that is on.
    static let onMark = " (on)"

    public init(path: [String], isEnabled: Bool = true, shortcut: String? = nil, action: String? = nil, isOn: Bool = false) {
        self.path = path
        self.isEnabled = isEnabled
        self.shortcut = shortcut
        self.action = action
        self.isOn = isOn
    }

    public var fullPath: String { path.joined(separator: " > ") }

    // MARK: Shortcuts

    private static let keyNames: [Int: String] = [
        36: "return", 48: "tab", 49: "space", 51: "delete", 53: "escape", 115: "home", 116: "pageup", 117: "forwarddelete", 119: "end",
        121: "pagedown", 123: "left", 124: "right", 125: "down", 126: "up"
    ]
    private static let characterNames: [Character: String] = [
        "\r": "return", "\t": "tab", " ": "space", "\u{8}": "delete", "\u{7F}": "delete", "\u{1B}": "escape",
        "\u{F700}": "up", "\u{F701}": "down", "\u{F702}": "left", "\u{F703}": "right", "\u{F729}": "home", "\u{F72B}": "end",
        "\u{F72C}": "pageup", "\u{F72D}": "pagedown"
    ]

    /// `modifiers` as macOS gives them: 1 shift, 2 option, 4 control, 8 without command. Others (the globe key) cannot
    /// be typed by Benson, and nor can a key it has no name for.
    static func shortcut(character: String?, modifiers: Int, virtualKey: Int?) -> String? {
        guard (0..<16).contains(modifiers) else { return nil }
        let typed = character?.first.map { characterNames[$0] ?? String($0).lowercased() }
        guard let key = typed ?? virtualKey.flatMap({ keyNames[$0] }), InputInjector.ansiKeyCode(for: key) != nil else { return nil }
        let held = [(8, "cmd", false), (4, "ctrl", true), (2, "option", true), (1, "shift", true)].filter { (modifiers & $0.0 != 0) == $0.2 }.map(\.1)
        return held.isEmpty ? nil : (held + [key]).joined(separator: "+")
    }

    // MARK: The text for the model

    /// About 2,000 tokens, once per app in a task.
    public static let textLimit = 8_000
    private static let longestName = 60

    /// The commands, one line for each menu. When not all fit, those right in a menu come before those in a submenu, and
    /// those with a shortcut before the others. Left out: what is greyed out, files, windows and other things that a menu
    /// lists (they are no commands), and what is deeper than one submenu.
    static func text(_ commands: [MenuCommand], windowTitles: [String] = [], limit: Int = textLimit) -> String? {
        let menus = Set(commands.lazy.filter { $0.path.count > 1 }.map { Array($0.path.dropLast()) }), lists = thingLists(commands)
        var known: Set<String> = []
        let told = commands.indices.filter { i in
            let command = commands[i], name = command.path.last ?? ""
            return command.isEnabled && (2...3).contains(command.path.count) && (1...longestName).contains(name.count) && !menus.contains(command.path)
                && !isThing(name, windowTitles: windowTitles) && !lists.contains(group(command)) && known.insert(command.fullPath).inserted
        }
        func words(_ command: MenuCommand) -> String { asTold(command, command.path.dropFirst().joined(separator: " > ")) }
        var kept: Set<Int> = [], opened: Set<String> = [], length = 0
        for i in told.sorted(by: { (commands[$0].path.count, commands[$0].shortcut == nil ? 1 : 0, $0) < (commands[$1].path.count, commands[$1].shortcut == nil ? 1 : 0, $1) }) {
            let more = words(commands[i]).count + 2 + (opened.contains(commands[i].path[0]) ? 0 : commands[i].path[0].count + 2)
            guard length + more <= limit else { continue }
            length += more
            kept.insert(i)
            opened.insert(commands[i].path[0])
        }
        guard !kept.isEmpty else { return nil }
        var lines: [(menu: String, commands: [String])] = []
        for i in kept.sorted() {
            if lines.last?.menu != commands[i].path[0] { lines.append((commands[i].path[0], [])) }
            lines[lines.count - 1].commands.append(words(commands[i]))
        }
        return lines.map { "\($0.menu): \($0.commands.joined(separator: "; "))" }.joined(separator: "\n")
    }

    private static func asTold(_ command: MenuCommand, _ name: String) -> String { name + (command.isOn ? onMark : "") + (command.shortcut.map { " " + $0 } ?? "") }

    /// A file or a window that a menu offers to open, told by how it is written: "report.odt", "~/notes", the title of a window.
    private static func isThing(_ name: String, windowTitles: [String]) -> Bool {
        windowTitles.contains { !$0.isEmpty && name.contains($0) } || name.range(of: fileEnding, options: .regularExpression) != nil
            || name.contains("://") || name.hasPrefix("~/") || name.hasPrefix("/")
    }

    /// "report.odt" and "holiday.png-1.0", but not "1.5" and not ".csv".
    private static let fileEnding = "[\\p{L}\\p{N}]\\.(?=[0-9]*[A-Za-z])[A-Za-z0-9]{1,5}(?![A-Za-z0-9])"

    /// macOS also tells which action is behind a command. Three or more in one menu with the same one, none of them with a
    /// shortcut or all numbered in a submenu, are things (pages of the history, favourites). Not when that action has a
    /// shortcut elsewhere: some apps send all their commands through one.
    private static func thingLists(_ commands: [MenuCommand]) -> Set<String> {
        func isNumbered(_ command: MenuCommand) -> Bool { command.path.count > 2 && command.shortcut?.last?.isNumber == true }
        let ofCommands = Set(commands.lazy.filter { $0.shortcut != nil && !isNumbered($0) }.compactMap(\.action))
        return Set(Dictionary(grouping: commands.filter { $0.action?.isEmpty == false && !ofCommands.contains($0.action ?? "") }, by: group).filter { $0.value.count >= 3 }.keys)
    }

    private static func group(_ command: MenuCommand) -> String { "\(command.path.dropLast())|\(command.action ?? "")" }

    // MARK: Finding one by name

    enum Found: Equatable {
        case one(Int)
        case refused(String)
    }

    private static let arrows = ">\u{2192}\u{25B8}\u{203A}"

    /// The command called `asked`: its name, or its menu and name ("File > Export > PDF"). Only that very name (rule 2.5):
    /// the safety check has judged the name that was asked for.
    static func find(_ asked: String, in commands: [MenuCommand]) -> Found {
        func parts(_ separators: String) -> [String] {
            asked.split(whereSeparator: separators.contains).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        }
        func called(_ way: [String]) -> [Int] {
            commands.indices.filter { i in
                // As it stands in the list that the model gets, with the shortcut or "(on)" behind the name, is right as well.
                guard NameMatching.fit(way.last, commands[i].path.last) == .same || way.last?.lowercased() == asTold(commands[i], commands[i].path.last ?? "").lowercased() else { return false }
                // The menus it names have to be on the way to it, in that order.
                var rest = commands[i].path.dropLast()[...]
                for menu in way.dropLast() {
                    guard let at = rest.firstIndex(where: { NameMatching.fit(menu, $0) == .same }) else { return false }
                    rest = rest[(at + 1)...]
                }
                return true
            }
        }
        var want = parts(arrows)
        guard !want.isEmpty else { return .refused("Empty menu target") }
        var all = called(want)
        // "File/Save As". Not tried first, because names have it as well: "Show/Hide".
        if all.isEmpty, case let finer = parts(arrows + "/"), finer.count > want.count {
            want = finer
            all = called(finer)
        }
        // The right item under the wrong menu ("File > Empty Trash" is under Finder), when only one has that name.
        if all.isEmpty, want.count > 1, case let same = called([want[want.count - 1]]), Set(same.map { commands[$0].path }).count == 1 { all = same }
        let name = want[want.count - 1]
        let usable = all.filter { commands[$0].isEnabled }, found = usable.isEmpty ? all : usable
        // The same name in the same menu, such as "Save As…" with one more key held: no answer could tell them apart.
        if let first = found.first, found.allSatisfy({ commands[$0].path == commands[first].path }) {
            return usable.isEmpty ? .refused(greyedOutDetail(commands[first])) : .one(first)
        }
        func list(_ some: [Int]) -> String {
            var told: Set<String> = []
            return some.map { "\"\(commands[$0].fullPath)\"" }.filter { told.insert($0).inserted }.prefix(6).joined(separator: ", ")
        }
        if found.count > 1 {
            return .refused("\(found.count) menu items are called \"\(name.prefix(60))\": \(list(found)). So \(PressTargetPolicy.refusedMark). Give the menu too.")
        }
        // A submenu, or a name that shares its words.
        let below = commands.indices.filter { commands[$0].path.dropLast().contains { NameMatching.fit(name, $0) == .same } }
        let similar = below.isEmpty ? commands.indices.filter { NameMatching.fit(name, commands[$0].path.last) != .none } : below
        return .refused("no menu item is called \"\(asked.prefix(60))\", so \(PressTargetPolicy.refusedMark)." + (similar.isEmpty ? "" : " There is: \(list(similar))."))
    }

    /// The command as it was read before. Whether it can be chosen changes with what is selected, so that has to be asked
    /// again right before; nil when only a new reading can say which one is meant.
    static func known(_ asked: String, in commands: [MenuCommand]) -> Int? {
        let enabled = commands.map { MenuCommand(path: $0.path, shortcut: $0.shortcut, action: $0.action) }
        if case .one(let index) = find(asked, in: enabled) { return index }
        return nil
    }

    /// What an item says while its menu is closed can be old.
    static func greyedOutDetail(_ command: MenuCommand) -> String {
        PressTargetPolicy.greyedOutDetail("Menu item \"\(command.fullPath)\"")
            + " Some apps only find out when the menu opens: if it should work now, `press` \"\(command.path[0])\" and then the command in it."
    }

    /// What a marked command says after it was chosen, once that is something else than before.
    static func onDetail(was: Bool, now: Bool?) -> String { now == nil || now == was ? "" : now == true ? ", it is on now" : ", it is off now" }

    /// An app that fills a menu only when it opens.
    static func closedDetail(app: String) -> String {
        "\(app.isEmpty ? "This app" : app) does not tell what is in its menus while they are closed, so \(PressTargetPolicy.refusedMark). `press` the menu first, then the command in it."
    }
}
