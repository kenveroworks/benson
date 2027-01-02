import AppKit
import Carbon.HIToolbox

/// A key with Command, Option, Control or Shift held down, or a function key alone: what the user chose for one of
/// Benson's shortcuts. Saved as text ("option+11"). The number is the key's place on the keyboard, so it stays the same key
/// whatever the layout; it is shown as what the user's own layout has there.
public struct KeyCombo: Hashable, Sendable {
    public struct Modifiers: OptionSet, Hashable, Sendable {
        public let rawValue: Int
        public init(rawValue: Int) { self.rawValue = rawValue }
        public static let control = Modifiers(rawValue: 1)
        public static let option = Modifiers(rawValue: 2)
        public static let shift = Modifiers(rawValue: 4)
        public static let command = Modifiers(rawValue: 8)

        /// In the order macOS shows them.
        static let all: [(one: Modifiers, name: String, glyph: String, word: String, carbon: Int, flag: CGEventFlags, appKit: NSEvent.ModifierFlags)] = [
            (.control, "control", "⌃", "Control", controlKey, .maskControl, .control),
            (.option, "option", "⌥", "Option", optionKey, .maskAlternate, .option),
            (.shift, "shift", "⇧", "Shift", shiftKey, .maskShift, .shift),
            (.command, "command", "⌘", "Command", cmdKey, .maskCommand, .command)
        ]

        init(_ flags: CGEventFlags) { self = Self.all.reduce([]) { flags.contains($1.flag) ? $0.union($1.one) : $0 } }
        init(_ flags: NSEvent.ModifierFlags) { self = Self.all.reduce([]) { flags.contains($1.appKit) ? $0.union($1.one) : $0 } }
    }

    public let key: UInt16
    public let modifiers: Modifiers

    public init(_ modifiers: Modifiers, _ key: Int) {
        self.key = UInt16(clamping: key)
        self.modifiers = modifiers
    }

    public static let optionSpace = KeyCombo(.option, kVK_Space)
    public static let optionEsc = KeyCombo(.option, kVK_Escape)

    // MARK: - Saved

    /// The choices of the lists there were before.
    private static let old: [String: KeyCombo] = [
        "optionSpace": optionSpace, "cmdShiftSpace": KeyCombo([.command, .shift], kVK_Space),
        "ctrlSpace": KeyCombo(.control, kVK_Space), "optionJ": KeyCombo(.option, kVK_ANSI_J),
        "optionEsc": optionEsc, "ctrlEsc": KeyCombo(.control, kVK_Escape)
    ]
    /// Saved for "no key". The second is from the old list for stopping.
    static let none = "none"
    private static let oldNone = "doubleEscOnly"

    public var text: String {
        (Modifiers.all.filter { modifiers.contains($0.one) }.map(\.name) + ["\(key)"]).joined(separator: "+")
    }

    public init?(text: String) {
        if let old = Self.old[text] {
            self = old
            return
        }
        var parts = text.split(separator: "+").map(String.init)
        guard let last = parts.popLast(), let key = UInt16(last), key < 128 else { return nil }
        var modifiers: Modifiers = []
        for part in parts {
            guard let known = Modifiers.all.first(where: { $0.name == part }) else { return nil }
            modifiers.insert(known.one)
        }
        self.init(modifiers, Int(key))
        guard isAllowed else { return nil }
    }

    /// Nil when the user wants no key for this.
    static func saved(_ text: String?, else standard: KeyCombo) -> KeyCombo? {
        guard let text else { return standard }
        return [none, oldNone].contains(text) ? nil : KeyCombo(text: text) ?? standard
    }

    // MARK: - Shown

    private static let namedKeys: [Int: String] = [
        kVK_Space: "Space", kVK_Return: "Return", kVK_Tab: "Tab", kVK_Escape: "Esc", kVK_Delete: "Delete",
        kVK_ForwardDelete: "Forward Delete", kVK_Home: "Home", kVK_End: "End", kVK_PageUp: "Page Up", kVK_PageDown: "Page Down",
        kVK_LeftArrow: "←", kVK_RightArrow: "→", kVK_UpArrow: "↑", kVK_DownArrow: "↓", kVK_ANSI_KeypadEnter: "Enter", kVK_Help: "Help",
        kVK_F1: "F1", kVK_F2: "F2", kVK_F3: "F3", kVK_F4: "F4", kVK_F5: "F5", kVK_F6: "F6", kVK_F7: "F7", kVK_F8: "F8", kVK_F9: "F9",
        kVK_F10: "F10", kVK_F11: "F11", kVK_F12: "F12", kVK_F13: "F13", kVK_F14: "F14", kVK_F15: "F15", kVK_F16: "F16", kVK_F17: "F17",
        kVK_F18: "F18", kVK_F19: "F19", kVK_F20: "F20"
    ]

    /// `layout` says what a key types; the user's own keyboard when nothing is given.
    func keyLabel(_ layout: (UInt16) -> String? = KeyboardLayout.character) -> String {
        Self.namedKeys[Int(key)] ?? layout(key)?.uppercased() ?? "Key \(key)"
    }

    /// As menus show it: "⌥B".
    var glyphs: String { glyphs(KeyboardLayout.character) }
    func glyphs(_ layout: (UInt16) -> String?) -> String {
        Modifiers.all.filter { modifiers.contains($0.one) }.map(\.glyph).joined() + keyLabel(layout)
    }
    /// One for each key: "⌥" and "B".
    var caps: [String] { Modifiers.all.filter { modifiers.contains($0.one) }.map(\.glyph) + [keyLabel()] }

    /// In words: "Option + B".
    public var name: String {
        (Modifiers.all.filter { modifiers.contains($0.one) }.map(\.word) + [keyLabel()]).joined(separator: " + ")
    }

    // MARK: - Pressed

    var carbonModifiers: UInt32 { UInt32(Modifiers.all.filter { modifiers.contains($0.one) }.reduce(0) { $0 | $1.carbon }) }

    func matches(keyCode: Int64, flags: CGEventFlags) -> Bool { keyCode == Int64(key) && Modifiers(flags) == modifiers }

    // MARK: - Allowed

    var isFunctionKey: Bool {
        [kVK_F1, kVK_F2, kVK_F3, kVK_F4, kVK_F5, kVK_F6, kVK_F7, kVK_F8, kVK_F9, kVK_F10, kVK_F11, kVK_F12, kVK_F13, kVK_F14, kVK_F15,
         kVK_F16, kVK_F17, kVK_F18, kVK_F19, kVK_F20].contains(Int(key))
    }

    /// Without one of these the key could not be typed with any more.
    var isAllowed: Bool { isFunctionKey || !modifiers.isDisjoint(with: [.command, .option, .control]) }

    /// What the shortcuts are for.
    public enum Use: String, CaseIterable, Sendable {
        case onOff, mute, voiceID, notes, talk, stop
        /// Yes and No to a question, only while it is open. These are fixed.
        case confirm, cancel

        var label: String {
            switch self {
            case .onOff: return "Turn \(AssistantName.current) on or off"
            case .mute: return "Mute the microphone"
            case .voiceID: return "Turn Voice ID on or off"
            case .notes: return "Take notes"
            case .talk: return "Talk to \(AssistantName.current)"
            case .stop: return "Stop"
            case .confirm: return "Yes to a question"
            case .cancel: return "No to a question"
            }
        }
    }

    enum Problem: Equatable {
        case needsModifier
        case used(by: Use)
        case usedBySystem
        case usedByAnotherApp

        func text(_ combo: KeyCombo) -> String {
            switch self {
            case .needsModifier: return "Hold Command, Option or Control as well, or choose a function key."
            case .used(let use): return "\(combo.glyphs) is already the key for “\(use.label)”."
            case .usedBySystem: return "macOS uses \(combo.glyphs) itself. Choose another one, or free it in System Settings > Keyboard."
            case .usedByAnotherApp: return "Another app has \(combo.glyphs). Choose another one."
            }
        }
    }

    /// Why this cannot be the key for `use`. The keys there were stay then.
    func problem(for use: Use, others: [Use: KeyCombo], isUsedBySystem: (KeyCombo) -> Bool, isFree: (KeyCombo) -> Bool) -> Problem? {
        guard isAllowed else { return .needsModifier }
        if let other = Use.allCases.first(where: { $0 != use && others[$0] == self }) { return .used(by: other) }
        if isUsedBySystem(self) { return .usedBySystem }
        return others[use] == self || isFree(self) ? nil : .usedByAnotherApp
    }

    /// Allowed, but apps have such keys themselves.
    var warning: String? {
        modifiers == .command && !isFunctionKey ? "Apps use keys like \(glyphs) themselves. They will not get this one while \(AssistantName.current) is open." : nil
    }

    /// One of the shortcuts macOS has switched on itself (Spotlight, Mission Control, the input menu ...).
    static func isUsedBySystem(_ combo: KeyCombo) -> Bool {
        var list: Unmanaged<CFArray>?
        guard CopySymbolicHotKeys(&list) == noErr, let all = list?.takeRetainedValue() as? [[String: Any]] else { return false }
        return all.contains { entry in
            (entry[kHISymbolicHotKeyEnabled as String] as? Bool) == true
                && (entry[kHISymbolicHotKeyCode as String] as? NSNumber)?.intValue == Int(combo.key)
                && (entry[kHISymbolicHotKeyModifiers as String] as? NSNumber)?.uint32Value == combo.carbonModifiers
        }
    }
}

/// What the keys type on the user's own keyboard, without anything held down.
enum KeyboardLayout {
    /// The layout for Latin letters, as menus use it: with a Russian or Greek keyboard that is the one behind it.
    static func character(_ key: UInt16) -> String? {
        guard let source = TISCopyCurrentASCIICapableKeyboardLayoutInputSource()?.takeRetainedValue(),
              let property = TISGetInputSourceProperty(source, kTISPropertyUnicodeKeyLayoutData) else { return nil }
        let data = Unmanaged<CFData>.fromOpaque(property).takeUnretainedValue() as Data
        return data.withUnsafeBytes { bytes -> String? in
            guard let layout = bytes.baseAddress?.assumingMemoryBound(to: UCKeyboardLayout.self) else { return nil }
            var dead: UInt32 = 0, length = 0, characters = [UniChar](repeating: 0, count: 4)
            let status = UCKeyTranslate(layout, key, UInt16(kUCKeyActionDisplay), 0, UInt32(LMGetKbdType()),
                                        OptionBits(kUCKeyTranslateNoDeadKeysMask), &dead, characters.count, &length, &characters)
            guard status == noErr, length > 0 else { return nil }
            let text = String(utf16CodeUnits: characters, count: length).trimmingCharacters(in: .whitespacesAndNewlines.union(.controlCharacters))
            return text.isEmpty ? nil : text
        }
    }

    /// Where a letter is on this keyboard. `standard` is where it is on a US one.
    static func key(typing letter: String, else standard: Int, _ layout: (UInt16) -> String? = character) -> Int {
        (0..<UInt16(51)).first { layout($0)?.lowercased() == letter }.map(Int.init) ?? standard
    }
}
