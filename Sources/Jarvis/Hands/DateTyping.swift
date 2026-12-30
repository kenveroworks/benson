import AppKit
import ApplicationServices
import Foundation

/// What is typed where one of the boxes of a date field has the keyboard. The same as `DateField.Typing.cs` on Windows and
/// Linux. Safari never passes the keyboard on from a full box, and it shows a number that is too large but keeps another one.
extension DateField {
    enum Typed: Equatable, Sendable {
        /// It is for all the boxes. `inOrder`: its numbers were read in the order of the boxes, and not as somebody writes a date.
        case date(WrittenDate, inOrder: Bool)
        /// A number for each box, from the one with the keyboard on. The half of the day is 0 or 1.
        case parts([Int])
        /// Why it is not typed, in words for the model.
        case refused(String)
    }

    /// How many digits fill the box.
    private static func width(_ part: DatePart) -> Int { part == .year ? 4 : 2 }

    /// The numbers that the box for `part` can have. `told`: what the box itself says. Nobody means the year 27.
    static func range(of part: DatePart, told: ClosedRange<Int>? = nil, hasHalf: Bool = false) -> ClosedRange<Int>? {
        let years = 1_000...9_999
        return switch part {
        case .year: told?.clamped(to: years) ?? years
        case .month: told ?? 1...12
        case .day: told ?? 1...31
        case .hour: told ?? (hasHalf ? 1...12 : 0...23)
        case .minute, .second: told ?? 0...59
        case .half: nil
        }
    }

    /// Numbers for one box or several: "05", "0501", "05/07/27", "02:30 PM", also with Tabs between them. `behind`: what
    /// follows from a Tab or a line break on. nil for a text that begins with anything else.
    private static func numbers(in text: String) -> (all: String, numbers: [Substring], half: Int?, behind: String)? {
        let found = text.wholeMatch(of: /(?i)\p{Zs}*(([0-9]+(?:(?:\p{Zs}?[-\/.:]\p{Zs}?|[\p{Zs}\t])[0-9]+)*)(?:\p{Zs}?[-\/.:,]|[\p{Zs}\t]?([ap])\.?\s?m\.?)?)\p{Zs}*((?:\t|\R)[\s\S]*)?/)
        return found.map { (String($0.1), $0.2.split { !("0"..."9").contains($0) }, $0.3.map { $0.lowercased() == "p" ? 1 : 0 }, String($0.4 ?? "")) }
    }

    /// A whole date, and what comes behind it. `isBoth`: the field takes a day and a time, and a Tab can stand between them.
    private static func whole(in text: String, isBoth: Bool = false) -> (date: WrittenDate, behind: String)? {
        let isEnd = { (c: Character) in c == "\t" || c.isNewline }, start = text.drop(while: \.isWhitespace)
        let line = start.prefix { !isEnd($0) }, rest = start[line.endIndex...]
        if isBoth {
            let next = rest.dropFirst().prefix { !isEnd($0) }
            if let both = WrittenDate("\(line) \(next)", order: order()), both.day != nil, both.time != nil, !next.isEmpty { return (both, String(rest[next.endIndex...])) }
        }
        return WrittenDate(String(line), order: order()).map { ($0, String(rest)) }
    }

    /// Whether `text` can be for the boxes of a date. Asked before the app is, which takes longer.
    static func mayBeTyped(_ text: String) -> Bool { numbers(in: text) != nil || whole(in: text) != nil }

    /// What `text` comes to while box `at` has the keyboard. nil when it is a text like any other. `at`: nil when the app does
    /// not say which one has it. `parts`: nil when nobody knows what the boxes are for, as in a week. `what`: the field in words.
    static func typed(_ text: String, at: Int?, boxes: [Box], parts: [DatePart]?, what: String) -> (typed: Typed, behind: String)? {
        if let (date, behind) = whole(in: text, isBoth: boxes.count > 4) { return (.date(date, inOrder: false), behind) }
        guard let (all, numbers, half, behind) = numbers(in: text) else { return nil }
        /// With Tabs between them each number is for one box. Where they are too many, one of the Tabs goes on to another field.
        func upToTheTab() -> (typed: Typed, behind: String)? {
            guard numbers.count > 1, let tab = text.dropLast(behind.count).lastIndex(of: "\t") else { return nil }
            return typed(String(text[..<tab]), at: at, boxes: boxes, parts: parts, what: what).map { ($0.typed, $0.behind + text[tab...]) }
        }
        // "25122027" is a day in every order, also where the month comes first.
        let only = WrittenDate(all, order: order(), inField: true).map { Typed.date($0, inOrder: false) }
        guard let parts else { return only.map { ($0, behind) } ?? upToTheTab() }
        let places = parts.indices.filter { parts[$0] != .half }, halfBox = parts.firstIndex(of: .half)
        /// Which number goes into which box, from box `first` on. nil when the last one does not fill its box.
        func cut(from first: Int) -> [(box: Int, digits: Substring)]? {
            let places = places.filter { $0 >= first }
            if numbers.count > 1 {
                let isFit = numbers.count <= places.count && zip(numbers, places).allSatisfy { $0.count <= width(parts[$1]) }
                return isFit ? zip(places, numbers).map { ($0, $1) } : nil
            }
            var rest = numbers[0], cut: [(box: Int, digits: Substring)] = []
            for box in places where !rest.isEmpty {
                let digits = rest.prefix(width(parts[box]))
                // Only a part that comes alone can be shorter.
                guard cut.isEmpty || digits.count == width(parts[box]) else { return nil }
                cut.append((box, digits))
                rest = rest.dropFirst(digits.count)
            }
            return rest.isEmpty ? cut : nil
        }
        func takes(_ box: Int) -> ClosedRange<Int>? { range(of: parts[box], told: box < boxes.count ? boxes[box].range : nil, hasHalf: halfBox != nil) }
        func number(_ part: DatePart, in cut: [(box: Int, digits: Substring)]) -> Int? { cut.first { parts[$0.box] == part }.flatMap { Int($0.digits) } }
        /// The date that the numbers make in their boxes, or why they make none: one is no number for its box, or there is no
        /// such day. `hours`: when the hour is written in another way than its box has it.
        func date(_ cut: [(box: Int, digits: Substring)], hours: ClosedRange<Int>? = nil) -> (date: WrittenDate?, why: Typed) {
            for (box, digits) in cut {
                guard let takes = takes(box), let number = Int(digits) else { continue }
                if !(parts[box] == .hour ? hours ?? takes : takes).contains(number) { return (nil, .refused(takesDetail(parts[box], takes, all))) }
            }
            let date = WrittenDate({ number($0, in: cut) }, half: half), isUsual = date?.day.map { (1900...2099).contains($0.year) } ?? true
            return (isUsual ? date : nil, .refused(notADateDetail(what, all)))
        }

        if let every = cut(from: 0), every.count == places.count {
            // "1430" says which half of the day it is, and "0230" does not.
            let isOpen = halfBox != nil && half == nil && number(.hour, in: every).map { (1...12).contains($0) } == true
            if !isOpen {
                let (date, why) = date(every, hours: half != nil ? 1...12 : halfBox != nil ? 0...23 : nil)
                return (date.map { .date($0, inOrder: true) } ?? only ?? why, behind)
            }
        }
        guard let at, places.contains(at) else { return only.map { ($0, behind) } ?? upToTheTab() }
        if let some = cut(from: at), let last = some.last?.box {
            let end = half == nil ? last : max(last, halfBox ?? 0)
            let pieces = (at...end).compactMap { box in box == halfBox ? half : some.first { $0.box == box }.flatMap { Int($0.digits) } }
            // The half of the day comes with all of the time.
            let isAll = half == nil || last == places.last && (at...end).contains(halfBox ?? -1)
            if isAll, pieces.count == end - at + 1 {
                let (date, why) = date(some)
                return (date == nil ? only ?? why : .parts(pieces), behind)
            }
        }
        if only == nil, let first = upToTheTab() { return first }
        // All of it would end up in this one box, or go through the others in some way.
        if numbers.count == 1, numbers[0].count <= 4, half == nil, let takes = takes(at) { return (.refused(takesDetail(parts[at], takes, all)), behind) }
        return (only ?? .refused(notADateDetail(what, all)), behind)
    }

    /// Whether `next` is for the box behind the one for `part`, into which `typed` has just gone: that one is full, or takes no
    /// number that begins like that. The same text once more is for the same box. `behind`: what the next box is for.
    static func isDone(_ typed: String, _ part: DatePart, takes: ClosedRange<Int>?, before next: String, behind: DatePart?) -> Bool {
        let next = String(next.drop { $0 == " " })
        guard next != typed else { return false }
        let digits = next.prefix { ("0"..."9").contains($0) }
        if digits.isEmpty { return behind == .half && next.first?.isLetter == true && !next.contains(where: \.isNumber) }
        guard let takes, let together = Int(typed + digits) else { return true }
        return typed.count + digits.count > width(part) || !takes.contains(together)
    }

    /// What each box is for where none tells its numbers: by the signs between them, of which ":" stands only in a time. nil when
    /// that is not certain.
    static func parts(isHalf: [Bool], signs: String, order: [DatePart]) -> [DatePart]? {
        let numbers = isHalf.count { !$0 }, hasHalf = numbers < isHalf.count, clock: [DatePart] = [.hour, .minute, .second]
        guard isHalf.count - numbers <= 1, let sign = signs.first(where: { !$0.isWhitespace }) else { return nil }
        var kinds: [DatePart]
        switch numbers {
        // Safari has no field for a month alone.
        case 2: kinds = Array(clock.prefix(2))
        case 3: kinds = hasHalf || sign == ":" ? clock : order
        case 5, 6: kinds = sign == ":" ? clock.prefix(numbers - 3) + order : order + clock.prefix(numbers - 3)
        default: return nil
        }
        return isHalf.map { $0 ? .half : kinds.removeFirst() }
    }

    /// What comes behind the date is only a line break.
    static func isBreak(_ behind: String) -> Bool { behind.contains(where: \.isNewline) && behind.allSatisfy { $0.isWhitespace && $0 != "\t" } }

    /// What comes behind a `text` that is a date as a whole, from a Tab or a line break on.
    static func behind(_ text: String) -> String {
        let end = text.lastIndex { !$0.isWhitespace }.map(text.index(after:)) ?? text.startIndex
        return String(text[end...].drop { $0 != "\t" && !$0.isNewline })
    }

    // MARK: - What is said to the model

    /// `behind`: what came behind the date. `typed`: whether that was typed as well.
    static func behindDetail(_ written: String, _ behind: String, typed: Bool) -> String {
        let what = isBreak(behind) ? "the line break behind it" : behind == "\t" ? "the Tab behind it" : "what comes behind it"
        return written + (typed ? ", and \(what) was typed" : ", but it does not have the keyboard, so \(what) was not typed")
    }

    static func name(_ part: DatePart) -> String { part == .half ? "half of the day" : "\(part)" }

    static func said(_ number: Int, _ part: DatePart) -> String { part == .half ? number == 0 ? "AM" : "PM" : digits(number, for: part) }

    static func takesDetail(_ part: DatePart, _ takes: ClosedRange<Int>, _ text: String) -> String {
        "The \(name(part)) takes \(takes.count == 1 ? "only \(takes.lowerBound)" : "\(takes.lowerBound) to \(takes.upperBound)"), so \"\(text.prefix(60))\" was not typed."
    }

    static func filledDetail(_ part: DatePart, _ text: String) -> String {
        "The \(name(part)) is filled in and still has the keyboard, so \"\(text.prefix(60))\" was not typed. Press the field it is for first."
    }

    /// "typed 05 into the month and 01 into the day"
    static func typedDetail(_ numbers: [Int], _ parts: some Collection<DatePart>) -> String {
        let all = zip(numbers, parts).map { "\(said($0, $1)) into the \(name($1))" }
        return "typed " + (all.count < 2 ? all.joined() : "\(all.dropLast().joined(separator: ", ")) and \(all[all.count - 1])")
    }
}

extension WrittenDate {
    /// The numbers of the boxes together. nil when there is no such day. `half`: 0 or 1, and nil when the hour counts to 24.
    init?(_ number: (DatePart) -> Int?, half: Int?) {
        self.init()
        if let year = number(.year), let month = number(.month) {
            guard let day = number(.day).map({ Self.existing(year, month, $0) }) ?? Self.month(year, month) else { return nil }
            self.day = day
        }
        if let hour = number(.hour) { time = Time(hour: half.map { hour % 12 + 12 * $0 } ?? hour, minute: number(.minute) ?? 0, second: number(.second) ?? 0) }
    }
}

extension AccessibilityEngine {
    /// The boxes of a date field. `parts`: what each is for, nil when that is not known. `at`: the one with the keyboard.
    private struct DateBoxes {
        let all: [AXUIElement], read: [DateField.Box], parts: [DatePart]?, at: Int?
    }

    private func dateBoxes(of field: AXUIElement) -> DateBoxes {
        let all = boxes(of: field), read = all.map(read), now = focused()
        return DateBoxes(
            all: all, read: read, parts: DateField.parts(byRange: read, order: DateField.order()) ?? parts(bySignsBetween: all, read),
            at: now.flatMap { now in all.firstIndex { CFEqual($0, now) } }
        )
    }

    /// Safari's boxes do not tell which numbers they take. It writes a day as the Mac does.
    private func parts(bySignsBetween boxes: [AXUIElement], _ read: [DateField.Box]) -> [DatePart]? {
        guard read.allSatisfy({ $0.range == nil }), let row = boxes.first.flatMap(parent(of:)) else { return nil }
        var level = [row], signs: [String] = []
        // Each can stand in a frame of its own.
        for _ in 0..<2 where signs.isEmpty {
            level = level.flatMap { el -> [AXUIElement] in
                var raw: CFTypeRef?
                return AXUIElementCopyAttributeValue(el, kAXChildrenAttribute as CFString, &raw) == .success ? Array((raw as? [AXUIElement] ?? []).prefix(12)) : []
            }.filter { el in !boxes.contains { CFEqual($0, el) } }
            for el in level { AXUIElementSetMessagingTimeout(el, 0.1) }
            signs = level.filter { stringAttr($0, kAXRoleAttribute) == kAXStaticTextRole as String }.compactMap { stringAttr($0, kAXValueAttribute) }
        }
        return DateField.parts(isHalf: read.map(\.isHalf), signs: signs.joined(), order: DateField.order())
    }

    /// What `text` comes to where the keyboard is. nil when that is no date field, or the text is for the one box that has it.
    private func meant(by text: String, isSure: Bool) -> (field: AXUIElement, what: String, boxes: DateBoxes, typed: DateField.Typed, behind: String)? {
        guard DateField.mayBeTyped(text), let field = dateFieldWithKeyboard() else { return nil }
        let boxes = dateBoxes(of: field), what = TargetResolver.describe(role: stringAttr(field, kAXRoleAttribute) ?? "", title: stringAttr(field, kAXTitleAttribute) ?? "")
        guard let (typed, behind) = DateField.typed(text, at: boxes.at, boxes: boxes.read, parts: boxes.parts, what: what) else { return nil }
        switch typed {
        case .parts(let numbers) where numbers.count == 1: return nil
        case .date where boxes.read.contains(where: \.isEmpty): break
        case .date, .parts, .refused:
            // It would be wrong in another box, or take the place of another date. And a browser can tell a moment later that a
            // Tab has moved the keyboard.
            if !isSure, let at = boxes.at, waits(DateField.keyboardMs, for: { self.focused().map { !CFEqual($0, boxes.all[at]) } ?? false }) { return meant(by: text, isSure: true) }
        }
        return (field, what, boxes, typed, behind)
    }

    /// The same, to be asked before anything is typed.
    func dateTyped(_ text: String) -> DateField.Typed? { meant(by: text, isSure: false)?.typed }

    /// Typed text that is meant for the date field with the keyboard. nil when the keyboard is elsewhere, or the text is for the
    /// one box that has it. `isSure`: it was asked before. `typed`: what went there of the text.
    func typeDate(_ text: String, isSure: Bool = false) -> (ok: Bool, detail: String, typed: String)? {
        guard let (field, what, boxes, typed, behind) = meant(by: text, isSure: isSure) else { return nil }
        let inside = String(text.dropLast(behind.count))
        var written = (ok: true, detail: "")
        switch typed {
        case .refused(let why): return (false, why, "")
        case .date(let wanted, let inOrder): written = write(wanted, inside, inOrder: inOrder ? boxes.parts : nil, in: field, what: what)
        case .parts(let numbers):
            guard let parts = boxes.parts, let at = boxes.at else { return nil }
            InputClock.noteInput()
            written.detail = DateField.typedDetail(numbers, parts[at...])
            if let box = fill(boxes.all, boxes.read, parts, from: at, with: numbers) {
                let now = read(boxes.all[box])
                written = (false, NumberText.told(DateField.said(numbers[box - at], parts[box]), "the \(DateField.name(parts[box]))", now: now.isEmpty ? "" : now.says ?? ""))
            }
        }
        guard written.ok, !behind.isEmpty else { return (written.ok, written.detail, inside) }
        let on = typeOn(behind, from: field, after: written.detail)
        return (on.ok, on.detail, on.typed ? text : inside)
    }

    /// Types what comes behind the date that the listed field `id` holds now. `written`: what is said of the date.
    func typeOn(_ behind: String, fromDateIn id: Int, after written: String) -> (ok: Bool, detail: String) {
        guard let field = lock.withLock({ elementCache[id] }) else { return (true, DateField.behindDetail(written, behind, typed: false)) }
        let on = typeOn(behind, from: field, after: written)
        return (on.ok, on.detail)
    }

    /// The date can have got into `field` without the keyboard, and in another place Return would do something else, so
    /// nothing is typed until the field has it.
    private func typeOn(_ behind: String, from field: AXUIElement, after written: String) -> (ok: Bool, detail: String, typed: Bool) {
        let isThere = { self.dateFieldWithKeyboard().map { CFEqual($0, field) } == true }
        if !isThere() { AXUIElementSetAttributeValue(boxes(of: field).last ?? field, kAXFocusedAttribute as CFString, kCFBooleanTrue) }
        guard waits(DateField.keyboardMs, for: isThere), !InputInjector.shared.isSecureInputActive() else { return (true, DateField.behindDetail(written, behind, typed: false), false) }
        if DateField.isBreak(behind) {
            forgetFilledBox()
            // As behind any other text: in a chat it is not Return alone, which sends.
            InputInjector.shared.typeText("\n")
        } else {
            let on = typeOn(behind)
            if let next = on.next { return (next.ok, "\(written). \(next.detail)", next.ok) }
            if on.isOn { return (true, "\(written). The Tab was \(StepExpectation.wentOnDetail)", true) }
        }
        return (true, DateField.behindDetail(written, behind, typed: true), true)
    }

    /// To be asked before `text` is typed where the keyboard is, by the step right behind the one that filled a box. Safari
    /// leaves the keyboard there, so it is brought to the next box when the text is for that one. Returns why the text must not
    /// be typed, in words for the model.
    func goOn(to text: String) -> String? {
        guard let filled = lock.withLock({ replySteps.filled }), !wentOn(), let field = dateFieldWithKeyboard() else { return nil }
        let boxes = dateBoxes(of: field)
        guard let parts = boxes.parts, let at = boxes.at, CFEqual(boxes.all[at], filled.box) else { return nil }
        // The same once more can be meant for another box, and nobody knows for which.
        if text.trimmingCharacters(in: .whitespaces) == filled.text { return DateField.filledDetail(parts[at], text) }
        let takes = DateField.range(of: parts[at], told: boxes.read[at].range, hasHalf: parts.contains(.half))
        guard DateField.isDone(filled.text, parts[at], takes: takes, before: text, behind: parts.dropFirst(at + 1).first) else { return nil }
        // A whole date is for all the boxes.
        if case .date? = DateField.typed(text, at: at, boxes: boxes.read, parts: parts, what: "")?.typed { return nil }
        // One that takes a single number cannot be changed.
        if let next = boxes.all.indices.first(where: { $0 > at && boxes.read[$0].range?.count != 1 }) {
            if bring(keyboardTo: boxes.all[next]) { return nil }
        } else if waits(DateField.keyboardMs, for: { self.focused().map { !CFEqual($0, filled.box) } ?? false }) { return nil }
        return DateField.filledDetail(parts[at], text)
    }
}
