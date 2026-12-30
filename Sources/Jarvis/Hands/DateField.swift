import AppKit
import ApplicationServices
import Foundation

/// A day, a time, or both, as somebody writes it.
struct WrittenDate: Equatable {
    /// Without a day it is a month, as "July 2027".
    struct Day: Equatable { var year: Int, month: Int, day: Int? }
    struct Time: Equatable { var hour: Int, minute: Int, second = 0 }
    var day: Day?
    var time: Time?

    init(day: Day? = nil, time: Time? = nil) { (self.day, self.time) = (day, time) }

    /// nil when `text` is neither, or leaves something open, such as the year. `order`: how a day is written where the field
    /// is, which tells what "05/07/2027" means. `inField`: it is meant for a date field, so it can be a short one, see `shortDay`.
    init?(_ text: String, order: [DatePart], inField: Bool = false, thisYear: Int = Calendar(identifier: .gregorian).component(.year, from: Date())) {
        var rest = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !rest.isEmpty, rest.count <= 60, let (time, range) = Self.time(in: rest) else { return nil }
        self.time = time
        if let range { rest.removeSubrange(range) }
        rest = rest.trimmingCharacters(in: .whitespaces.union(CharacterSet(charactersIn: ",;")))
        // "2027-07-05T14:30": what is left ends with the "T".
        if time != nil, rest.last == "T", rest.dropLast().last?.isNumber == true { rest.removeLast() }
        if !rest.isEmpty {
            guard let day = Self.day(in: rest, order: order) ?? (inField ? Self.shortDay(in: rest, thisYear: thisYear) : nil) else { return nil }
            self.day = day
        }
        guard day != nil || time != nil else { return nil }
    }

    /// The time in `text` and where it stands. (nil, nil) when it names none, nil when it names one that does not exist.
    private static func time(in text: String) -> (time: Time?, range: Range<String.Index>?)? {
        let half = /(?i)\b(\d{1,2})(?:[:.](\d{2}))?(?::(\d{2}))?\s*([ap])\.?\s?m\b\.?/
        if let found = text.firstMatch(of: half) {
            guard let hour = Int(found.1), (1...12).contains(hour) else { return nil }
            let isLate = found.4.lowercased() == "p"
            return checked(Time(hour: hour % 12 + (isLate ? 12 : 0), minute: found.2.flatMap { Int($0) } ?? 0, second: found.3.flatMap { Int($0) } ?? 0), found.range)
        }
        // A web page's own way of writing may end with parts of a second and the zone.
        guard let found = text.firstMatch(of: /(\d{1,2}):(\d{2})(?::(\d{2})(?:\.\d+)?)?Z?(?![\d:])/) else { return (nil, nil) }
        return checked(Time(hour: Int(found.1) ?? 99, minute: Int(found.2) ?? 99, second: found.3.flatMap { Int($0) } ?? 0), found.range)
    }

    private static func checked(_ time: Time, _ range: Range<String.Index>) -> (time: Time?, range: Range<String.Index>?)? {
        (0...23).contains(time.hour) && (0...59).contains(time.minute) && (0...59).contains(time.second) ? (time, range) : nil
    }

    private static func day(in text: String, order: [DatePart]) -> Day? {
        if let found = text.wholeMatch(of: /(\d{1,4})\s?[-\/.\s]\s?(\d{1,2})\s?[-\/.\s]\s?(\d{1,4})\.?/) {
            let (a, b, c) = (Int(found.1) ?? 0, Int(found.2) ?? 0, Int(found.3) ?? 0)
            if found.1.count == 4, found.3.count <= 2 { return existing(a, b, c) }
            guard found.3.count == 4, found.1.count <= 2 else { return nil }
            let dayFirst = (order.firstIndex(of: .day) ?? 0) < (order.firstIndex(of: .month) ?? 1)
            return dayFirst ? existing(c, b, a) ?? existing(c, a, b) : existing(c, a, b) ?? existing(c, b, a)
        }
        if let found = text.wholeMatch(of: /(\d{4})[-\/.](\d{1,2})/) { return month(Int(found.1), Int(found.2)) }
        if let found = text.wholeMatch(of: /(\d{1,2})[-\/.](\d{4})/) { return month(Int(found.2), Int(found.1)) }
        for language in [Locale.preferredLanguages.first, "en-US"].compactMap({ $0 }) {
            for format in ["LLLL yyyy", "LLL yyyy"] {
                let reader = DateFormatter()
                (reader.locale, reader.calendar, reader.timeZone, reader.dateFormat) = (Locale(identifier: language), Calendar(identifier: .gregorian), .gmt, format)
                if let date = reader.date(from: text) {
                    let parts = Calendar(identifier: .gregorian).dateComponents(in: .gmt, from: date)
                    if text.hasSuffix(String(format: "%04d", parts.year ?? 0)) { return month(parts.year, parts.month) }
                }
            }
        }
        // With the month as a word. macOS would fill in a year that is not there.
        guard text.contains(where: \.isLetter), text.contains(/\b\d{4}\b/),
              let detector = try? NSDataDetector(types: NSTextCheckingResult.CheckingType.date.rawValue),
              let found = detector.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)), let date = found.date else { return nil }
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = found.timeZone ?? .current
        let parts = calendar.dateComponents([.year, .month, .day], from: date)
        guard let year = parts.year, text.contains(String(year)), let month = parts.month, let day = parts.day, text.contains(String(day)) else { return nil }
        return existing(year, month, day)
    }

    /// "25122027" or "12/25/27". Such a day is written in different orders, so it counts only when it can be no other one:
    /// "07052027" and "05/07/27" are not clear, and "25/12/27" is also 27 December 2025.
    private static func shortDay(in text: String, thisYear: Int) -> Day? {
        func only(_ ways: [Day?]) -> Day? {
            let days = ways.compactMap { $0 }
            return days.allSatisfy { $0 == days[0] } ? days.first : nil
        }
        if let found = text.wholeMatch(of: /(\d\d)(\d\d)(\d\d)(\d\d)/) {
            let (a, b, c, d) = (Int(found.1) ?? 0, Int(found.2) ?? 0, Int(found.3) ?? 0, Int(found.4) ?? 0)
            // Nobody means the year 1213.
            return only([existing(c * 100 + d, b, a), existing(c * 100 + d, a, b), existing(a * 100 + b, c, d)].filter { (1900...2099).contains($0?.year ?? 0) })
        }
        guard let found = text.wholeMatch(of: /(\d{1,2})\s?[-\/.\s]\s?(\d{1,2})\s?[-\/.\s]\s?(\d\d)\.?/) else { return nil }
        let (a, b, c) = (Int(found.1) ?? 0, Int(found.2) ?? 0, Int(found.3) ?? 0)
        guard found.1.count == 1 || existing(2000 + a, b, c) == nil else { return nil }
        // A passport or a card runs for up to ten years. A later year could as well be one of the last century.
        return only([existing(2000 + c, b, a), existing(2000 + c, a, b)]).flatMap { $0.year <= thisYear + 10 ? $0 : nil }
    }

    static func month(_ year: Int?, _ month: Int?) -> Day? {
        guard let year, let month, year > 0, (1...12).contains(month) else { return nil }
        return Day(year: year, month: month, day: nil)
    }

    static func existing(_ year: Int, _ month: Int, _ day: Int) -> Day? {
        let parts = DateComponents(calendar: Calendar(identifier: .gregorian), year: year, month: month, day: day)
        return (1...9999).contains(year) && parts.isValidDate ? Day(year: year, month: month, day: day) : nil
    }

    /// "2027-07-05 14:30", which is also how it can be written into the field again.
    var text: String {
        [day.map { String(format: "%04d-%02d", $0.year, $0.month) + ($0.day.map { String(format: "-%02d", $0) } ?? "") }, time.map { String(format: "%02d:%02d", $0.hour, $0.minute) + ($0.second > 0 ? String(format: ":%02d", $0.second) : "") }]
            .compactMap { $0 }.joined(separator: " ")
    }
}

/// One of the small boxes that a field for a date or a time is made of.
enum DatePart: Equatable, Sendable {
    case year, month, day, hour, minute, second
    /// Morning or afternoon.
    case half
}

/// A field for a date or a time. A browser makes it of one small box for each part. In Chromium a box tells its smallest and
/// its largest number, and so what it is for. In Safari it tells that only by a name in the language of the browser.
enum DateField {
    /// Safari has one for all, Chromium two.
    static let roles: Set<String> = ["AXDateTimeArea", "AXDateField", "AXTimeField"]
    static let keyboardMs = 150, takesMs = 150, tellsMs = 400

    /// One of the small boxes, as it is now.
    struct Box: Equatable {
        var number: Int?
        var says: String?
        var range: ClosedRange<Int>?
        /// It holds a word like "PM".
        var isHalf: Bool { says?.contains(where: \.isNumber) == false }
        /// Nothing is in it: a zero of its own would be written "00" there.
        var isEmpty: Bool { number.map { $0 < (range?.lowerBound ?? 0) || $0 == 0 && says == "0" } ?? true }
    }

    static func isOne(role: String) -> Bool { role.split(separator: "/").contains { ["datetimearea", "datefield", "timefield"].contains(TargetResolver.normalizedRole(String($0))) } }

    /// What each box is for, by the numbers it takes. nil when one does not tell, or they make no date or time, such as a
    /// week. `order`: for a page that allows so few days that a day and a month look the same.
    static func parts(byRange boxes: [Box], order: [DatePart]) -> [DatePart]? {
        let ranges = boxes.compactMap(\.range)
        guard ranges.count == boxes.count, ranges.count >= 2 else { return nil }
        var parts: [DatePart] = []
        if let year = ranges.firstIndex(where: { $0.upperBound > 1_000 }) {
            guard year < 3 else { return nil }
            if ranges.count == 2 {
                guard ranges[1 - year].upperBound <= 12 else { return nil }
                return year == 0 ? [.year, .month] : [.month, .year]
            }
            let others = (0..<3).filter { $0 != year }, long = others.filter { ranges[$0].upperBound > 12 }
            let dayFirst = (order.firstIndex(of: .day) ?? 0) < (order.firstIndex(of: .month) ?? 1)
            let day = long.count == 1 ? long[0] : others[dayFirst ? 0 : 1]
            parts = (0..<3).map { $0 == year ? .year : $0 == day ? .day : .month }
        }
        let clock = ranges.indices.dropFirst(parts.count)
        guard !clock.isEmpty else { return parts }
        // In some languages the half of the day stands before the hour.
        let half = clock.count < 3 ? nil : [clock.last, clock.first].compactMap { $0 }.first { ranges[$0].count == 2 && ranges[$0].lowerBound < 2 }
        var rest: [DatePart] = [.hour, .minute, .second]
        guard (2...3).contains(clock.count - (half == nil ? 0 : 1)) else { return nil }
        return parts + clock.map { $0 == half ? .half : rest.removeFirst() }
    }

    /// What boxes that tell what they are for hold together. nil when one of them is empty.
    static func held(_ boxes: [Box], parts: [DatePart]) -> WrittenDate? {
        guard !boxes.contains(where: \.isEmpty) else { return nil }
        func number(_ part: DatePart) -> Int? { parts.firstIndex(of: part).flatMap { boxes[$0].number } }
        var held = WrittenDate()
        if let year = number(.year), let month = number(.month) { held.day = .init(year: year, month: month, day: number(.day)) }
        if let hour = number(.hour), let minute = number(.minute) {
            let half = parts.firstIndex(of: .half).map { (boxes[$0].number ?? 0) - (boxes[$0].range?.lowerBound ?? 0) }
            held.time = .init(hour: half.map { hour % 12 + $0 * 12 } ?? hour, minute: minute, second: number(.second) ?? 0)
        }
        return held
    }

    /// Whether `wanted` has something for these boxes. A day cannot be left out where there is a box for it.
    static func fits(_ wanted: WrittenDate, _ parts: [DatePart]) -> Bool {
        if parts.contains(.day), let day = wanted.day, day.day == nil { return false }
        return wanted.day != nil && parts.contains(.year) || wanted.time != nil && parts.contains(.hour)
    }

    /// How a day is written in `language`: which part comes first, second and third.
    static func order(in language: String = Locale.preferredLanguages.first ?? "en-US") -> [DatePart] {
        var order: [DatePart] = []
        for letter in DateFormatter.dateFormat(fromTemplate: "yMd", options: 0, locale: Locale(identifier: language)) ?? "" {
            let part: DatePart? = switch letter { case "y": .year; case "M", "L": .month; case "d": .day; default: nil }
            if let part, !order.contains(part) { order.append(part) }
        }
        return order.count == 3 ? order : [.month, .day, .year]
    }

    /// The orders to try, the likely one first. The browser can be in another language than the Mac.
    static func orders(likely: [DatePart]) -> [[DatePart]] {
        [likely] + [[.month, .day, .year], [.day, .month, .year], [.year, .month, .day]].filter { $0 != likely }
    }

    /// What each box is for. `isHalf`: for every box, whether it holds a word like "PM" and no number. nil when no date or
    /// time is made of such boxes, or when `wanted` has nothing for them.
    static func parts(isHalf: [Bool], wanted: WrittenDate, order: [DatePart]) -> [DatePart]? {
        let numbers = isHalf.count { !$0 }
        guard isHalf.count - numbers <= 1 else { return nil }
        let hasHalf = numbers < isHalf.count, clock: [DatePart] = [.hour, .minute, .second]
        var kinds: [DatePart]
        switch numbers {
        case 2 where wanted.time != nil: kinds = Array(clock.prefix(2))
        case 3 where !hasHalf && wanted.day?.day != nil: kinds = order
        case 3 where hasHalf && wanted.time != nil || (wanted.time?.second ?? 0) > 0: kinds = clock
        case 5...6 where wanted.day == nil || wanted.day?.day != nil: kinds = order + clock.prefix(numbers - 3)
        default: return nil
        }
        // In some languages the half of the day stands before the hour.
        return isHalf.map { $0 ? .half : kinds.removeFirst() }
    }

    /// What is typed into the box for `part`. nil when `wanted` says nothing about it. The half of the day is not typed.
    static func number(_ part: DatePart, of wanted: WrittenDate, hasHalf: Bool) -> Int? {
        switch part {
        case .year: wanted.day?.year
        case .month: wanted.day?.month
        case .day: wanted.day.flatMap(\.day)
        case .hour: wanted.time.map { hasHalf ? ($0.hour % 12 == 0 ? 12 : $0.hour % 12) : $0.hour }
        case .minute: wanted.time?.minute
        case .second: wanted.time?.second
        case .half: wanted.time.map { $0.hour < 12 ? 0 : 1 }
        }
    }

    static func digits(_ number: Int, for part: DatePart) -> String { String(format: part == .year ? "%04d" : "%02d", number) }

    /// What the field holds. An empty one says that it holds today, and only its boxes tell that nothing is in them.
    /// `boxes`: the numbers in them, without the half of the day.
    static func held(_ date: Date, boxes: [Int], zone: TimeZone = .gmt) -> WrittenDate? {
        let all = whole(date, zone: zone)
        guard let day = all.day, let time = all.time else { return nil }
        let ofDay = [day.year, day.month, day.day ?? 0], hours = [time.hour, time.hour % 12 == 0 ? 12 : time.hour % 12]
        func isTime(_ boxes: ArraySlice<Int>) -> Bool { boxes.count >= 2 && hours.contains(boxes[boxes.startIndex]) && boxes[boxes.startIndex + 1] == time.minute }
        // A time without a day belongs to the first day that computers count.
        let isTimeOnly = ofDay == [1970, 1, 1]
        switch boxes.count {
        case 3 where boxes.sorted() == ofDay.sorted(): return WrittenDate(day: day)
        case 2, 3: return isTimeOnly && isTime(boxes[...]) ? WrittenDate(time: time) : nil
        case 5, 6: return boxes.prefix(3).sorted() == ofDay.sorted() && isTime(boxes[3...]) ? WrittenDate(day: day, time: time) : nil
        default: return nil
        }
    }

    static func whole(_ date: Date, zone: TimeZone) -> WrittenDate {
        let now = Calendar(identifier: .gregorian).dateComponents(in: zone, from: date)
        return WrittenDate(
            day: .init(year: now.year ?? 0, month: now.month ?? 0, day: now.day ?? 0),
            time: .init(hour: now.hour ?? 0, minute: now.minute ?? 0, second: now.second ?? 0)
        )
    }

    static func notADateDetail(_ what: String, _ text: String) -> String {
        "\(what) takes a full date or time, such as 2027-03-04 or 14:30, so \"\(text.prefix(60))\" was not typed."
    }

    static func detail(_ what: String, wanted: WrittenDate, holds: WrittenDate?) -> (ok: Bool, detail: String) {
        guard let holds else { return (false, "\(what) is not complete after \(wanted.text). It may want a date and a time, such as 2027-03-04 14:30.") }
        // It may hold more or less than was written: a day has no time, and a time without seconds has none.
        let isDay = holds.day.flatMap { held in wanted.day.map { held.year == $0.year && held.month == $0.month && (held.day == nil || held.day == $0.day) } } ?? true
        let isTime = holds.time.flatMap { held in wanted.time.map { held.hour == $0.hour && held.minute == $0.minute && [0, $0.second].contains(held.second) } } ?? true
        let ok = isDay && isTime
        return ok ? (true, "\(what) now holds \(holds.text)") : (false, "\(what) did not take \(wanted.text): it now holds \(holds.text).")
    }
}

extension AccessibilityEngine {
    /// The small boxes of a date field, from left to right.
    func boxes(of field: AXUIElement, levels: Int = 4) -> [AXUIElement] {
        var found: [AXUIElement] = [], level = [field]
        for _ in 0..<levels where found.isEmpty && !level.isEmpty {
            level = level.flatMap { el -> [AXUIElement] in
                var raw: CFTypeRef?
                guard AXUIElementCopyAttributeValue(el, kAXChildrenAttribute as CFString, &raw) == .success else { return [] }
                return Array((raw as? [AXUIElement] ?? []).prefix(12))
            }
            for el in level { AXUIElementSetMessagingTimeout(el, 0.1) }
            found = level.filter { stringAttr($0, kAXRoleAttribute) == kAXIncrementorRole as String }
        }
        return found
    }

    private func number(in box: AXUIElement, _ attribute: String = kAXValueAttribute) -> Int? {
        var raw: CFTypeRef?
        guard AXUIElementCopyAttributeValue(box, attribute as CFString, &raw) == .success, let number = (raw as? NSNumber)?.doubleValue else { return nil }
        // Safari gives the largest number there is where it has no limit.
        return abs(number) < 1e9 ? Int(number) : nil
    }

    func read(_ box: AXUIElement) -> DateField.Box {
        let least = number(in: box, kAXMinValueAttribute), most = number(in: box, kAXMaxValueAttribute)
        let range = least.flatMap { least in most.flatMap { least < $0 || least == $0 && least > 0 ? least...$0 : nil } }
        return .init(number: number(in: box), says: stringAttr(box, kAXValueDescriptionAttribute), range: range)
    }

    private func dateValue(_ field: AXUIElement) -> Date? {
        var raw: CFTypeRef?
        guard AXUIElementCopyAttributeValue(field, kAXValueAttribute as CFString, &raw) == .success else { return nil }
        return raw as? Date
    }

    /// What a date field holds. nil when it is empty or does not tell. A page has no time zone. An app uses the Mac's, and its
    /// field has no boxes to read and is never empty.
    func dateHeld(in field: AXUIElement) -> WrittenDate? {
        let boxes = boxes(of: field).map(read)
        // Chromium tells an old date for the field as a whole after its boxes have changed.
        if let parts = DateField.parts(byRange: boxes, order: DateField.order()) { return DateField.held(boxes, parts: parts) }
        guard let date = dateValue(field) else { return nil }
        if boxes.isEmpty { return DateField.whole(date, zone: .current) }
        return DateField.held(date, boxes: boxes.filter { !$0.isHalf }.map { $0.number ?? 0 })
    }

    /// The date field that has the keyboard in one of its boxes, or as a whole.
    func dateFieldWithKeyboard() -> AXUIElement? {
        guard var el = focused() else { return nil }
        for _ in 0..<5 {
            let role = stringAttr(el, kAXRoleAttribute)
            if DateField.roles.contains(role ?? "") { return el }
            guard role == kAXIncrementorRole as String || role == kAXGroupRole as String else { return nil }
            var raw: CFTypeRef?
            guard AXUIElementCopyAttributeValue(el, kAXParentAttribute as CFString, &raw) == .success, let parent = Self.asAXElement(raw) else { return nil }
            AXUIElementSetMessagingTimeout(parent, 0.1)
            el = parent
        }
        return nil
    }

    /// Puts a date or a time into `field`, whose app is in front. The field then says itself what it holds: some say yes to
    /// a value and leave everything as it was.
    func writeDate(_ text: String, in field: AXUIElement, what: String) -> (ok: Bool, detail: String) {
        guard let wanted = WrittenDate(text, order: DateField.order(), inField: true) else { return (false, DateField.notADateDetail(what, text)) }
        return write(wanted, text, in: field, what: what)
    }

    /// `inOrder`: what each box is for, when the date was read in the order of the boxes.
    func write(_ wanted: WrittenDate, _ text: String, inOrder: [DatePart]? = nil, in field: AXUIElement, what: String) -> (ok: Bool, detail: String) {
        let likely = DateField.order()
        InputClock.noteInput()
        let boxes = boxes(of: field)
        guard !boxes.isEmpty else { return writeNativeDate(wanted, in: field, what: what) }
        let read = boxes.map(read), halves = read.map(\.isHalf), known = inOrder ?? DateField.parts(byRange: read, order: likely)
        for order in known == nil ? DateField.orders(likely: likely) : [likely] {
            guard let parts = known ?? DateField.parts(isHalf: halves, wanted: wanted, order: order), DateField.fits(wanted, parts) else { return (false, DateField.notADateDetail(what, text)) }
            let hasHalf = parts.contains(.half), isIn = fill(boxes, read, parts, with: parts.map { DateField.number($0, of: wanted, hasHalf: hasHalf) }) == nil
            if InputInjector.shared.isSecureInputActive() { return (false, "Paused: macOS Secure Input active") }
            let isRight = { DateField.detail(what, wanted: wanted, holds: self.dateHeld(in: field)).ok }
            if isIn, waits(DateField.tellsMs, for: isRight) { break }
            // It says nothing while a box is empty, so nor does it say that the order was wrong.
            if isIn, boxes.contains(where: { self.read($0).isEmpty }) { break }
            // Without a day there is no order that could be wrong.
            if known != nil || wanted.day == nil || !parts.contains(.day) { break }
        }
        return DateField.detail(what, wanted: wanted, holds: dateHeld(in: field))
    }

    /// Takes out what is in each box of `field`, whose app is in front.
    func emptyDate(in field: AXUIElement, what: String) -> (ok: Bool, detail: String) {
        let boxes = boxes(of: field)
        guard !boxes.isEmpty else { return (false, "\(what) always holds a date, so it was not emptied.") }
        InputClock.noteInput()
        // One that takes a single number cannot be changed.
        func isFull(_ box: AXUIElement) -> Bool {
            let now = read(box)
            return !now.isEmpty && now.range?.count != 1
        }
        for box in boxes {
            for _ in 0..<2 where isFull(box) && bring(keyboardTo: box) {
                if InputInjector.shared.isSecureInputActive() { return (false, "Paused: macOS Secure Input active") }
                _ = InputInjector.shared.pressKey("delete")
                _ = waits(DateField.takesMs) { !isFull(box) }
            }
        }
        guard boxes.contains(where: isFull) else { return (true, "\(what) is empty now") }
        let left = dateHeld(in: field)?.text ?? boxes.map(read).filter { !$0.isEmpty }.compactMap { $0.says ?? $0.number.map(String.init) }.joined(separator: " ")
        return (false, "\(what) still holds \(left)")
    }

    /// Types a number into each of the boxes from `first` on, and leaves those as they are for which there is none. Returns the
    /// one that did not take its number.
    func fill(_ boxes: [AXUIElement], _ was: [DateField.Box], _ parts: [DatePart], from first: Int = 0, with numbers: [Int?]) -> Int? {
        for (at, number) in zip(first..., numbers) {
            // One that takes a single number cannot be changed.
            guard let number, was[at].range?.count != 1 else { continue }
            let digits = DateField.digits(number, for: parts[at])
            guard parts[at] == .half ? choose(half: number + (was[at].range?.lowerBound ?? 0), in: boxes[at]) : type(digits, number, in: boxes[at]) else { return at }
            noteFilled(boxes[at], with: digits, mayPassOn: at + 1 < boxes.count)
        }
        return nil
    }

    func bring(keyboardTo box: AXUIElement) -> Bool {
        AXUIElementSetAttributeValue(box, kAXFocusedAttribute as CFString, kCFBooleanTrue)
        return waits(DateField.keyboardMs) { self.focused().map { CFEqual($0, box) } == true }
    }

    /// A box can lose a digit that comes while it is getting the keyboard, so it is asked, and typed into once more.
    private func type(_ digits: String, _ number: Int, in box: AXUIElement) -> Bool {
        for _ in 0..<2 {
            guard bring(keyboardTo: box) else { continue }
            // An empty box says 0 too, so with "00" the number alone would not show that the keys have arrived.
            let saidSo = self.number(in: box) == number
            InputInjector.shared.typeText(digits, keyByKey: true)
            if saidSo { usleep(30_000) }
            if waits(DateField.takesMs, for: { self.number(in: box) == number }) { return true }
        }
        return false
    }

    /// "AM" and "PM" have other names in other languages, but an arrow key always goes to the other one.
    private func choose(half: Int, in box: AXUIElement) -> Bool {
        guard bring(keyboardTo: box) else { return false }
        for _ in 0..<3 where number(in: box) != half {
            let before = number(in: box)
            _ = InputInjector.shared.pressKey("up")
            _ = waits(DateField.takesMs) { self.number(in: box) != before }
        }
        return number(in: box) == half
    }

    /// An app's own field takes the date as a whole. What was not named stays as it is.
    private func writeNativeDate(_ wanted: WrittenDate, in field: AXUIElement, what: String) -> (ok: Bool, detail: String) {
        var parts = Calendar(identifier: .gregorian).dateComponents([.year, .month, .day, .hour, .minute, .second], from: dateValue(field) ?? Date())
        if let day = wanted.day {
            guard day.day != nil else { return (false, DateField.notADateDetail(what, wanted.text)) }
            (parts.year, parts.month, parts.day) = (day.year, day.month, day.day)
        }
        if let time = wanted.time { (parts.hour, parts.minute, parts.second) = (time.hour, time.minute, time.second) }
        guard let date = Calendar(identifier: .gregorian).date(from: parts) else { return (false, DateField.notADateDetail(what, wanted.text)) }
        AXUIElementSetAttributeValue(field, kAXValueAttribute as CFString, date as CFDate)
        guard waits(DateField.takesMs, for: { self.dateValue(field).map { abs($0.timeIntervalSince(date)) < 60 } == true }) else {
            return (false, "\(what) did not take \(wanted.text). Click its parts and type them one by one.")
        }
        return (true, "\(what) now holds \(wanted.text)")
    }
}
