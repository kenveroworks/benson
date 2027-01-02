import Foundation
import os

/// Finds the option of a list that is the same date or time as the one asked for, when it is written another way:
/// "January 12" for "12 January 2027", "15:00" for "3:00 PM". Only asked when no option fits by its name, and only an
/// option that can mean nothing else is chosen. Every word of both has to belong to the date or time.
/// Windows and Linux have the same rule (`ListDates.cs`), and both run `Tests/Shared/list-dates.json`.
enum ListDates {
    private enum Same { case no, perhaps, yes }

    /// How the numbers of a date like 03/04 are meant.
    private struct Order: OptionSet {
        let rawValue: Int
        static let dayFirst = Order(rawValue: 1), monthFirst = Order(rawValue: 2), unknown: Order = [.dayFirst, .monthFirst]
    }

    private struct Moment {
        var year: Int?, month: Int?, day: Int?, hour: Int?, minute: Int?
        /// 0 is Sunday.
        var weekday: Int?
        /// Two numbers of which either can be the month. `month` and `day` are empty then.
        var numbers: (first: Int, second: Int)?
        /// An hour from 1 to 12 with nothing that says which half of the day.
        var isEitherHalf = false
        /// The hour alone says that this one counts to 24.
        var countsTo24 = false
        /// "09:00". Somebody who writes that and no half of the day counts to 24.
        var beginsWithZero = false

        var hasDate: Bool { numbers != nil || month != nil || day != nil }
        var isEmpty: Bool { !hasDate && hour == nil && weekday == nil }

        /// The ways its two numbers can be read.
        var orders: Order {
            guard let numbers else { return .unknown }
            return (numbers.second <= 12 ? Order.dayFirst : []).union(numbers.first <= 12 ? .monthFirst : [])
        }

        func read(_ order: Order) -> Moment {
            guard let numbers else { return self }
            var read = self
            read.numbers = nil
            (read.day, read.month) = order == .dayFirst ? (numbers.first, numbers.second) : (numbers.second, numbers.first)
            return read
        }
    }

    /// The only option that is the date or time asked for. nil when none is, or when it cannot be told. `isCertain`: false when
    /// another entry further down the list could be meant as well, so the whole list has to be known first.
    /// `languages`: whose names of months and days are known. English and the ones of this Mac, unless given.
    static func choose(_ wanted: String, from options: [String], languages: [String]? = nil) -> (index: Int, isCertain: Bool)? {
        guard wanted.contains(where: \.isNumber) || wanted.count >= 3 else { return nil }
        let names = Names.of(languages ?? ["en_US_POSIX", Locale.current.identifier] + Locale.preferredLanguages.prefix(1))
        guard var asked = read(wanted, names) else { return nil }
        // The model writes 03/04 the way it knows it, and the list does not say which way that is.
        if let numbers = asked.numbers {
            let way = asked.orders
            if way == .unknown, numbers.first != numbers.second { return nil }
            asked = asked.read(way == .monthFirst ? .monthFirst : .dayFirst)
        }
        if asked.beginsWithZero { asked.isEitherHalf = false }

        let offered = options.map { read($0, names) }
        let order = offered.reduce(Order.unknown) { known, option in option.flatMap { $0.numbers == nil ? nil : known.intersection($0.orders) } ?? known }
        let to24 = offered.contains { $0?.countsTo24 == true }

        var only: (index: Int, isCertain: Bool)?
        for (i, option) in offered.enumerated() {
            guard let option else { continue }
            let same = compare(asked, option, order, to24: to24)
            if same == .no { continue }
            // One that may be it is no answer, and no other one is either as long as that is not settled.
            if same == .perhaps { return nil }
            if let only, options[only.index] != options[i] { return nil }
            let isOpen = asked.year == nil && option.year != nil || asked.isEitherHalf
            only = only ?? (i, !isOpen)
        }
        return only
    }

    private static func compare(_ asked: Moment, _ option: Moment, _ order: Order, to24: Bool) -> Same {
        let readings = option.numbers == nil ? [option] : [Order.dayFirst, .monthFirst].filter(order.contains).map(option.read)
        // In a list where some are 15/01 and some 01/15 nothing can be told.
        let fits = readings.filter { isSameDay(asked, $0) }.count
        guard fits > 0 else { return .no }
        let time = compareTime(asked, option, to24: to24)
        return time == .no ? .no : fits < readings.count ? .perhaps : time
    }

    private static func isSameDay(_ asked: Moment, _ option: Moment) -> Bool {
        guard asked.month == option.month, asked.day == option.day else { return false }
        // A year that the list leaves out may be left out, one that differs may not.
        if let a = asked.year, let b = option.year, a != b { return false }
        if !asked.hasDate { return asked.weekday == option.weekday && asked.year == option.year }
        if let a = asked.weekday, let b = option.weekday, a != b { return false }
        // "Monday, January 12" is not the twelfth of a year in which that is a Tuesday.
        if let year = asked.year ?? option.year, let month = asked.month, let day = asked.day, let said = asked.weekday ?? option.weekday {
            return day <= days(in: month, of: year) && weekday(year, month, day) == said
        }
        return true
    }

    private static func compareTime(_ asked: Moment, _ option: Moment, to24: Bool) -> Same {
        guard let a = asked.hour, let b = option.hour else { return asked.hour == nil && option.hour == nil ? .yes : .no }
        guard asked.minute == option.minute else { return .no }
        let isOpen = option.isEitherHalf && !to24
        if asked.isEitherHalf || isOpen {
            guard a % 12 == b % 12 else { return .no }
            // Asked for "3:00": both 03:00 and 15:00 are that, and two are never chosen from. An option that only says
            // "3:00" is either as well, and may have its half of the day in another list beside it.
            return isOpen ? .perhaps : .yes
        }
        return a == b ? .yes : .no
    }

    private static func days(in month: Int, of year: Int) -> Int {
        month == 2 ? (year % 4 == 0 && year % 100 != 0 || year % 400 == 0 ? 29 : 28) : [4, 6, 9, 11].contains(month) ? 30 : 31
    }

    /// 0 is Sunday.
    private static func weekday(_ year: Int, _ month: Int, _ day: Int) -> Int {
        let y = month < 3 ? year - 1 : year
        return (y + y / 4 - y / 100 + y / 400 + [0, 3, 2, 5, 0, 3, 5, 1, 4, 6, 2, 4][month - 1] + day) % 7
    }

    // MARK: - Reading

    /// What a date or time is made of. The first that fits counts.
    private static let pieces: [NSRegularExpression] = [
        #"(?<y>\d{4})(?<s>[-/.])(?<m>\d{1,2})\k<s>(?<d>\d{1,2})(?!\d)"#,
        #"(?<a>\d{1,2})(?<s>[-/.])(?<b>\d{1,2})\k<s>(?<y>\d{4}|\d{2})(?!\d)"#,
        #"(?<h>\d{1,2}):(?<min>\d{2})(?::(?<sec>\d{2}))?(?!\d)(?:\s*(?<half>[ap])\.?\s?m\b\.?)?"#,
        #"(?<h>\d{1,2})(?:\.(?<min>\d{2}))?\s*(?<half>[ap])\.?\s?m\b\.?"#,
        #"(?<h>\d{1,2})\s?h(?:\s?(?<min>\d{2}))?(?![\p{L}\d])"#,
        #"(?<m>\d{1,2})/(?<y>\d{4})(?!\d)"#,
        #"(?<a>\d{1,2})/(?<b>\d{1,2})(?![\d/])"#,
        #"(?<y>\d{4})(?!\d)"#,
        #"(?<d>\d{1,2})(?!\d)(?:\p{L}{1,2}(?!\p{L})|[.ºª])?"#,
        #"(?<word>\p{L}+)\.?"#,
        #"(?<sign>[\s,.()·|–—-]+)"#,
    ].map { try! NSRegularExpression(pattern: $0, options: .caseInsensitive) }

    /// nil when it is no date or time, or says anything besides.
    private static func read(_ text: String, _ names: Names) -> Moment? {
        let text = text.trimmingCharacters(in: .whitespacesAndNewlines) as NSString
        guard text.length > 0, text.length <= 60 else { return nil }
        var read = Moment(), at = 0
        while at < text.length {
            let rest = NSRange(location: at, length: text.length - at)
            guard let piece = pieces.lazy.compactMap({ $0.firstMatch(in: text as String, options: .anchored, range: rest) }).first, piece.range.length > 0 else { return nil }
            at += piece.range.length
            func part(_ name: String) -> String? {
                let range = piece.range(withName: name)
                return range.location == NSNotFound ? nil : text.substring(with: range)
            }
            if part("sign") != nil { continue }
            guard part("word").map({ names.take($0, &read) }) ?? takeNumbers(part, &read) else { return nil }
        }
        if read.isEmpty || read.day != nil && read.month == nil { return nil }
        // A month with a time and no day is none.
        if read.month != nil, read.day == nil, read.year == nil, read.hour != nil { return nil }
        if let month = read.month, let day = read.day, day > days(in: month, of: read.year ?? 2028) { return nil }
        return read
    }

    private static func takeNumbers(_ part: (String) -> String?, _ read: inout Moment) -> Bool {
        func number(_ name: String) -> Int? { part(name).flatMap { Int($0) } }
        if var hour = number("h") {
            let minute = number("min") ?? 0
            guard read.hour == nil, minute <= 59, (number("sec") ?? 0) == 0 else { return false }
            if let half = part("half") {
                guard (1...12).contains(hour) else { return false }
                hour = hour % 12 + (half.lowercased() == "p" ? 12 : 0)
            } else {
                guard hour <= 23 else { return false }
                read.countsTo24 = hour == 0 || hour > 12
                read.isEitherHalf = !read.countsTo24
                read.beginsWithZero = part("h")?.first == "0"
            }
            (read.hour, read.minute) = (hour, minute)
            return true
        }
        if var year = number("y") {
            if part("y")?.count == 2 { year += 2000 }
            guard read.year == nil, (1900...2199).contains(year) else { return false }
            read.year = year
        }
        if let a = number("a"), let b = number("b") {
            guard !read.hasDate, (1...31).contains(a), (1...31).contains(b), a <= 12 || b <= 12 else { return false }
            read.numbers = (a, b)
            return true
        }
        if let month = number("m") {
            guard !read.hasDate, (1...12).contains(month) else { return false }
            read.month = month
        }
        if let day = number("d") {
            guard read.day == nil, read.numbers == nil, (1...31).contains(day) else { return false }
            read.day = day
        }
        return true
    }

    // MARK: - Names of months and days

    private struct Names: Sendable {
        /// Months are 1 to 12, days of the week 100 to 106.
        private var called: [String: Set<Int>] = [:]
        private var full: [(name: String, means: Int)] = []

        private static let known = OSAllocatedUnfairLock<[[String]: Names]>(initialState: [:])

        static func of(_ languages: [String]) -> Names {
            known.withLock { known in
                if let names = known[languages] { return names }
                let names = Names(languages)
                known[languages] = names
                return names
            }
        }

        private init(_ languages: [String]) {
            for language in Set(languages) {
                var calendar = Calendar(identifier: .gregorian)
                calendar.locale = Locale(identifier: language)
                for (months, isFull) in [(calendar.monthSymbols, true), (calendar.standaloneMonthSymbols, true), (calendar.shortMonthSymbols, false), (calendar.shortStandaloneMonthSymbols, false)] {
                    for (i, name) in months.enumerated() { add(name, i + 1, isFull) }
                }
                for (days, isFull) in [(calendar.weekdaySymbols, true), (calendar.standaloneWeekdaySymbols, true), (calendar.shortWeekdaySymbols, false), (calendar.shortStandaloneWeekdaySymbols, false)] {
                    for (i, name) in days.enumerated() { add(name, 100 + i, isFull) }
                }
            }
        }

        private mutating func add(_ name: String, _ means: Int, _ isFull: Bool) {
            let name = name.trimmingCharacters(in: CharacterSet(charactersIn: ".").union(.whitespaces)).lowercased()
            guard !name.isEmpty, name.allSatisfy(\.isLetter) else { return }
            called[name, default: []].insert(means)
            if isFull { full.append((name, means)) }
        }

        /// A month or a day of the week, also cut short ("Sept", "Thur"). Words of up to two letters join dates together
        /// ("at", "of").
        func take(_ word: String, _ read: inout Moment) -> Bool {
            let word = word.lowercased()
            let means = called[word] ?? (word.count < 3 ? [] : Set(full.filter { $0.name.hasPrefix(word) }.map(\.means)))
            // "Tue AM" says more than the day.
            guard let one = means.first else { return word.count <= 2 && word != "am" && word != "pm" }
            guard means.count == 1 else { return false }
            if one >= 100 {
                guard read.weekday == nil else { return false }
                read.weekday = one - 100
                return true
            }
            guard read.month == nil, read.numbers == nil else { return false }
            read.month = one
            return true
        }
    }
}
