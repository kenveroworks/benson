import CoreGraphics
import Foundation

/// Reads the formulas of an animation, such as "210 + 220*sin(a)". They are only ever numbers: nothing in them can be run.
/// Windows and Linux read them the same way (InkFormula.cs).
struct InkFormula {
    /// What a formula can use: the time, the way along a curve, which one of several it is, and then the animation's values.
    typealias Number = @Sendable (_ given: [Double]) -> Double
    enum Given { static let time = 0, along = 1, index = 2, values = 3 }
    struct Unreadable: Error {}

    private enum Token: Equatable { case number(Double), name(String), sign(String) }
    private static let longest = 600, deepest = 60

    private let tokens: [Token]
    private let known: [String: Int]
    /// Values that could not be read yet: they must not be taken for something else of that name.
    private let missing: Set<String>
    private var at = 0, depth = 0

    static func read(_ text: String, known: [String: Int] = [:], missing: Set<String> = []) -> Number? {
        guard text.count <= longest, let tokens = tokens(of: text), !tokens.isEmpty else { return nil }
        var reader = InkFormula(tokens: tokens, known: known, missing: missing)
        guard let number = try? reader.choice(), reader.at == tokens.count else { return nil }
        return number
    }

    private init(tokens: [Token], known: [String: Int], missing: Set<String>) {
        (self.tokens, self.known, self.missing) = (tokens, known, missing)
    }

    private static func tokens(of text: String) -> [Token]? {
        let c = Array(text), signs = ["**", "<=", ">=", "==", "!=", "&&", "||"]
        var out: [Token] = [], i = 0
        func isDigit(_ k: Int) -> Bool { c.indices.contains(k) && c[k].isASCII && c[k].isNumber }
        func isLetter(_ k: Int) -> Bool { c.indices.contains(k) && c[k].isASCII && (c[k].isLetter || c[k] == "_") }
        while i < c.count {
            let from = i
            if c[i].isWhitespace {
                i += 1
            } else if isDigit(i) || (c[i] == "." && isDigit(i + 1)) {
                while isDigit(i) { i += 1 }
                if i < c.count, c[i] == "." { i += 1; while isDigit(i) { i += 1 } }
                if i < c.count, c[i] == "e" || c[i] == "E" {
                    let digits = c.indices.contains(i + 1) && "+-".contains(c[i + 1]) ? i + 2 : i + 1
                    if isDigit(digits) { i = digits; while isDigit(i) { i += 1 } }
                }
                guard let number = Double(String(c[from..<i]).hasSuffix(".") ? String(c[from..<i]) + "0" : String(c[from..<i])) else { return nil }
                out.append(.number(number))
            } else if isLetter(i) {
                while isLetter(i) || isDigit(i) { i += 1 }
                let name = String(c[from..<i])
                switch name.lowercased() {
                case "math" where i < c.count && c[i] == ".": i += 1
                case "and": out.append(.sign("&&"))
                case "or": out.append(.sign("||"))
                case "not": out.append(.sign("!"))
                default: out.append(.name(name))
                }
            } else {
                let two = i + 1 < c.count ? String(c[i...(i + 1)]) : ""
                if signs.contains(two) {
                    out.append(.sign(two == "**" ? "^" : two))
                    i += 2
                    continue
                }
                switch c[i] {
                case "×", "·": out.append(.sign("*"))
                case "−": out.append(.sign("-"))
                case "=": out.append(.sign("=="))
                case "π": out.append(.name("pi"))
                case let sign where "+-*/%^(),<>?:!".contains(sign): out.append(.sign(String(sign)))
                default: return nil
                }
                i += 1
            }
        }
        return out
    }

    // MARK: - From the loosest binding to the closest

    private func isNext(_ sign: String) -> Bool { at < tokens.count && tokens[at] == .sign(sign) }

    private mutating func take(_ sign: String) -> Bool {
        guard isNext(sign) else { return false }
        at += 1
        return true
    }

    private mutating func need(_ sign: String) throws { if !take(sign) { throw Unreadable() } }

    private mutating func deeper<T>(_ read: (inout Self) throws -> T) throws -> T {
        guard depth < Self.deepest else { throw Unreadable() }
        depth += 1
        defer { depth -= 1 }
        return try read(&self)
    }

    private mutating func choice() throws -> Number {
        try deeper { me in
            let test = try me.either()
            guard me.take("?") else { return test }
            let yes = try me.choice()
            try me.need(":")
            let no = try me.choice()
            return Self.choose(test, yes, no)
        }
    }

    private static func choose(_ test: @escaping Number, _ yes: @escaping Number, _ no: @escaping Number) -> Number {
        { given in
            let is_ = test(given)
            return is_.isNaN ? .nan : is_ != 0 ? yes(given) : no(given)
        }
    }

    private static func both(_ a: @escaping Number, _ b: @escaping Number, _ work: @escaping @Sendable (Double, Double) -> Double) -> Number {
        { given in
            let x = a(given), y = b(given)
            return x.isNaN || y.isNaN ? .nan : work(x, y)
        }
    }

    private mutating func either() throws -> Number {
        var a = try all()
        while take("||") { a = Self.both(a, try all()) { $0 != 0 || $1 != 0 ? 1 : 0 } }
        return a
    }

    private mutating func all() throws -> Number {
        var a = try compared()
        while take("&&") { a = Self.both(a, try compared()) { $0 != 0 && $1 != 0 ? 1 : 0 } }
        return a
    }

    private mutating func compared() throws -> Number {
        var a = try sum()
        while true {
            if take("<") { a = Self.both(a, try sum()) { $0 < $1 ? 1 : 0 } }
            else if take(">") { a = Self.both(a, try sum()) { $0 > $1 ? 1 : 0 } }
            else if take("<=") { a = Self.both(a, try sum()) { $0 <= $1 ? 1 : 0 } }
            else if take(">=") { a = Self.both(a, try sum()) { $0 >= $1 ? 1 : 0 } }
            else if take("==") { a = Self.both(a, try sum()) { $0 == $1 ? 1 : 0 } }
            else if take("!=") { a = Self.both(a, try sum()) { $0 != $1 ? 1 : 0 } }
            else { return a }
        }
    }

    private mutating func sum() throws -> Number {
        var a = try product()
        while true {
            if take("+") { a = Self.both(a, try product()) { $0 + $1 } }
            else if take("-") { a = Self.both(a, try product()) { $0 - $1 } }
            else { return a }
        }
    }

    private mutating func product() throws -> Number {
        var a = try signed()
        while true {
            if take("*") { a = Self.both(a, try signed()) { $0 * $1 } }
            else if take("/") { a = Self.both(a, try signed()) { $0 / $1 } }
            else if take("%") { a = Self.both(a, try signed(), Self.rest) }
            else if startsFactor { a = Self.both(a, try power()) { $0 * $1 } }
            else { return a }
        }
    }

    /// "2pi" and "3(t + 1)" leave the sign out.
    private var startsFactor: Bool {
        guard at < tokens.count else { return false }
        if case .sign(let sign) = tokens[at] { return sign == "(" }
        return true
    }

    private mutating func signed() throws -> Number {
        try deeper { me in
            if me.take("-") {
                let a = try me.signed()
                return { -a($0) }
            }
            if me.take("+") { return try me.signed() }
            if me.take("!") { return Self.choose(try me.signed(), { _ in 0 }, { _ in 1 }) }
            return try me.power()
        }
    }

    private mutating func power() throws -> Number {
        let a = try atom()
        guard take("^") else { return a }
        return Self.both(a, try signed()) { pow($0, $1) }
    }

    private mutating func atom() throws -> Number {
        if take("(") {
            let inside = try choice()
            try need(")")
            return inside
        }
        guard at < tokens.count else { throw Unreadable() }
        at += 1
        switch tokens[at - 1] {
        case .number(let number): return { _ in number }
        case .sign: throw Unreadable()
        case .name(let name):
            if !isNext("(") {
                if let place = known[name] { return { place < $0.count ? $0[place] : .nan } }
                if missing.contains(name) { throw Unreadable() }
            }
            switch name.lowercased() {
            case "t": return { $0[Given.time] }
            case "u": return { $0[Given.along] }
            case "i": return { $0[Given.index] }
            case "pi": return { _ in .pi }
            case "tau": return { _ in 2 * .pi }
            case "e": return { _ in M_E }
            case "true": return { _ in 1 }
            case "false": return { _ in 0 }
            case let function: return try call(function)
            }
        }
    }

    private mutating func call(_ name: String) throws -> Number {
        try need("(")
        var a = [try choice()]
        while take(",") { a.append(try choice()) }
        try need(")")
        if a.count == 1, let work = Self.simple[name] {
            let x = a[0]
            return { work(x($0)) }
        }
        let given = a
        switch (name, a.count) {
        case ("min", _): return { numbers in Self.outermost(given, numbers) { $0 < $1 } }
        case ("max", _): return { numbers in Self.outermost(given, numbers) { $0 > $1 } }
        case ("mod", 2): return Self.both(a[0], a[1], Self.rest)
        case ("pow", 2): return Self.both(a[0], a[1]) { pow($0, $1) }
        case ("atan2", 2): return Self.both(a[0], a[1]) { atan2($0, $1) }
        case ("clamp", 3): return Self.both(Self.both(a[0], a[2]) { $0 < $1 ? $0 : $1 }, a[1]) { $0 > $1 ? $0 : $1 }
        case ("if", 3): return Self.choose(a[0], a[1], a[2])
        case ("pick", 2...):
            return { numbers in
                let n = given[0](numbers)
                guard !n.isNaN else { return .nan }
                return given[1 + Int(min(max(floor(n + 1e-9), 0), Double(given.count - 2)))](numbers)
            }
        case ("ease", 2), ("smoothstep", 2), ("ease", 3), ("smoothstep", 3):
            return { numbers in
                let from = given[0](numbers), to = given[1](numbers), now = given.count > 2 ? given[2](numbers) : numbers[Given.time]
                guard !from.isNaN, !to.isNaN, !now.isNaN else { return .nan }
                if from == to { return now >= to ? 1 : 0 }
                let k = min(max((now - from) / (to - from), 0), 1)
                return k * k * (3 - 2 * k)
            }
        default: throw Unreadable()
        }
    }

    private static let rest: @Sendable (Double, Double) -> Double = { $0 - $1 * floor($0 / $1) }

    private static func outermost(_ all: [Number], _ given: [Double], _ isFurther: (Double, Double) -> Bool) -> Double {
        var best = all[0](given)
        for number in all.dropFirst() {
            let x = number(given)
            if x.isNaN || best.isNaN { return .nan }
            if isFurther(x, best) { best = x }
        }
        return best
    }

    private static let simple: [String: @Sendable (Double) -> Double] = [
        "sin": { sin($0) }, "cos": { cos($0) }, "tan": { tan($0) }, "asin": { asin($0) }, "acos": { acos($0) }, "atan": { atan($0) },
        "sqrt": { sqrt($0) }, "abs": { abs($0) }, "floor": { floor($0) }, "ceil": { ceil($0) }, "round": { floor($0 + 0.5) },
        "exp": { exp($0) }, "log": { log($0) }, "ln": { log($0) }, "sign": { $0.isNaN ? .nan : $0 > 0 ? 1 : $0 < 0 ? -1 : 0 }
    ]
}

/// A small moving picture: shapes whose places are formulas of the time. It starts again when it is through.
struct InkMotion: Equatable, Sendable {
    enum Kind: String, Sendable { case circle, box, line, arrow, curve, label }

    private struct Part: Sendable {
        let kind: Kind
        var x, y, endX, endY, width, height, show: InkFormula.Number?
        /// The words of a label, in between the numbers that it shows.
        var words: [(text: String, number: InkFormula.Number?)] = []
        let color: String?, isFilled: Bool, times: Int
    }

    /// One thing on it at some moment, in its own coordinates.
    struct Mark {
        enum Shape { case stroke(InkLine), area([CGPoint]), words(String, center: CGPoint, size: CGFloat) }
        let shape: Shape
        let color: InkColor
        /// What lies under it is dark.
        let onDark: Bool
    }

    static let mostParts = 60, mostTimes = 40, mostMarks = 240, mostValues = 60
    /// Nothing further out than this is drawn. A pen would walk along such a line for long.
    private static let furthest = 5000.0
    static let wordSize: CGFloat = 20, titleSize: CGFloat = 25
    private static let margin: CGFloat = 16, titleRoom: CGFloat = 44

    let title: String?
    let size: CGSize
    /// How long it takes until it starts again.
    let seconds: Double
    private let answer: String
    private let values: [InkFormula.Number]
    private let parts: [Part]

    static func == (a: InkMotion, b: InkMotion) -> Bool { a.answer == b.answer }

    /// The sheet it is drawn on, with its title and some room around it.
    var paper: CGSize { CGSize(width: size.width + 2 * Self.margin, height: origin.y + size.height + Self.margin) }
    /// Where the picture begins on the paper.
    var origin: CGPoint { CGPoint(x: Self.margin, y: Self.margin + (title == nil ? 0 : Self.titleRoom)) }

    // MARK: - Reading it

    /// From what the AI wrote. nil when nothing in it can be drawn.
    init?(answer: String) {
        guard let from = answer.firstIndex(of: "{"), let to = answer.lastIndex(of: "}"), from < to,
              let root = (try? JSONSerialization.jsonObject(with: Data(answer[from...to].utf8))) as? [String: Any] else { return nil }
        self.answer = String(answer[from...to])
        let name = (root["title"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        title = name.isEmpty ? nil : name
        func side(_ key: String, _ usual: Double) -> Double { min(max(Self.number(root[key]) ?? usual, 120), 1000) }
        size = CGSize(width: side("width", 420), height: side("height", 320))
        seconds = min(max(Self.number(root["seconds"]) ?? 6, 1), 60)

        // A value can use the others in any order, as long as they don't go round in a circle.
        var left = (root["values"] as? [String: Any] ?? [:]).compactMapValues(Self.text), known: [String: Int] = [:], values: [InkFormula.Number] = []
        var isNew = true
        while isNew {
            isNew = false
            for name in left.keys.sorted() where values.count < Self.mostValues {
                guard let value = InkFormula.read(left[name] ?? "", known: known, missing: Set(left.keys)) else { continue }
                known[name] = InkFormula.Given.values + values.count
                values.append(value)
                left[name] = nil
                isNew = true
            }
        }
        self.values = values
        let missing = Set(left.keys)
        parts = (root["parts"] as? [[String: Any]] ?? []).prefix(Self.mostParts).compactMap { Self.part($0, known, missing) }
        guard !parts.isEmpty else { return nil }
    }

    private static func number(_ value: Any?) -> Double? {
        let number = (value as? NSNumber)?.doubleValue ?? (value as? String).flatMap(Double.init)
        return number.flatMap { $0.isFinite ? $0 : nil }
    }

    /// A formula, which may be written as a plain number.
    private static func text(_ value: Any) -> String? { value as? String ?? number(value).map { "\($0)" } }

    private static func part(_ json: [String: Any], _ known: [String: Int], _ missing: Set<String>) -> Part? {
        let kind: Kind
        switch (json["kind"] as? String ?? "").lowercased() {
        case "circle", "oval", "ellipse", "dot": kind = .circle
        case "box", "rect", "rectangle", "square": kind = .box
        case "line": kind = .line
        case "arrow": kind = .arrow
        case "curve": kind = .curve
        case "label", "text": kind = .label
        default: return nil
        }
        var isReadable = true
        func formula(_ key: String) -> InkFormula.Number? {
            guard let text = json[key].flatMap(text), !text.trimmingCharacters(in: .whitespaces).isEmpty else { return nil }
            let number = InkFormula.read(text, known: known, missing: missing)
            if number == nil { isReadable = false }
            return number
        }
        let isFilled = json["fill"] as? Bool ?? ((json["fill"] as? String)?.lowercased() == "true")
        var part = Part(kind: kind, x: formula("x"), y: formula("y"), endX: formula("end_x"), endY: formula("end_y"), width: formula("width"), height: formula("height"),
                        show: formula("show"), color: json["color"] as? String, isFilled: isFilled, times: Int(min(max(number(json["times"]) ?? 1, 1), Double(mostTimes))))
        if kind == .label {
            var rest = Substring((json["label"] as? String ?? json["text"] as? String ?? "").replacingOccurrences(of: "{{", with: "{").replacingOccurrences(of: "}}", with: "}"))
            while let open = rest.firstIndex(of: "{"), let close = rest[open...].firstIndex(of: "}") {
                guard let number = InkFormula.read(String(rest[rest.index(after: open)..<close]), known: known, missing: missing) else { return nil }
                part.words.append((String(rest[..<open]), number))
                rest = rest[rest.index(after: close)...]
            }
            part.words.append((String(rest), nil))
        }
        return isReadable && part.x != nil && part.y != nil ? part : nil
    }

    // MARK: - One moment of it

    private func numbers(_ t: Double, along u: Double = 0, index i: Int = 0) -> [Double] {
        var given = [t, u, Double(i)]
        for value in values { given.append(value(given)) }
        return given
    }

    /// The title with a line under it, on the paper.
    func heading(id: UUID, onDark: Bool, lineSize: (String, CGFloat) -> CGSize) -> [Mark] {
        guard let title else { return [] }
        var z = lineSize(title, Self.titleSize), letters = Self.titleSize
        if z.width > size.width {
            letters *= size.width / z.width
            z = lineSize(title, letters)
        }
        let middle = CGPoint(x: paper.width / 2, y: Self.margin + 14), y = middle.y + z.height / 2 + 1, ink = InkColor.main(onDark: onDark)
        var pen = InkPen(id: id, salt: 5)
        return [Mark(shape: .words(title, center: middle, size: letters), color: ink, onDark: onDark),
                Mark(shape: .stroke(pen.underline(CGPoint(x: middle.x - z.width * 0.43, y: y), CGPoint(x: middle.x + z.width * 0.45, y: y))), color: ink, onDark: onDark)]
    }

    /// What is there after `time` seconds, what was drawn last on top. `id` gives it its hand: the lines keep their look while they move.
    /// `lineSize`: the room that words in one line take.
    func marks(at time: Double, id: UUID, onDark: Bool, lineSize: (String, CGFloat) -> CGSize) -> [Mark] {
        let t = time.truncatingRemainder(dividingBy: seconds)
        var out: [Mark] = [], areas: [(points: [CGPoint], box: CGRect, luminance: Double)] = []

        func luminance(at p: CGPoint) -> Double {
            areas.last { $0.box.contains(p) && Self.contains($0.points, p) }?.luminance ?? (onDark ? 0.08 : 0.96)
        }
        /// Ink that would not show up there is white or black instead.
        func add(_ shape: Mark.Shape, over p: CGPoint, _ asked: InkColor?) {
            let under = luminance(at: p), isDark = under < 0.55
            let color = asked.flatMap { abs($0.luminance - under) < 0.22 ? nil : $0 } ?? .main(onDark: isDark)
            out.append(Mark(shape: shape, color: color, onDark: isDark))
        }

        for (k, part) in parts.enumerated() {
            for i in 0..<part.times where out.count < Self.mostMarks {
                let given = numbers(t, index: i)
                func at(_ number: InkFormula.Number?, _ given: [Double], within most: Double = Self.furthest) -> Double? { number.map { $0(given) }.flatMap { $0.isFinite && abs($0) < most ? $0 : nil } }
                if let show = part.show, !((at(show, given, within: .infinity) ?? 0) > 0) { continue }
                let color = Self.color(part.color, onDark: onDark)
                var pen = InkPen(id: id, salt: UInt64(100 + k * Self.mostTimes + i))

                func fill(_ points: [CGPoint]) {
                    let box = points.reduce(CGRect.null) { $0.union(CGRect(origin: $1, size: .zero)) }, middle = CGPoint(x: box.midX, y: box.midY)
                    let under = luminance(at: middle), ink = color ?? .main(onDark: onDark)
                    out.append(Mark(shape: .area(points), color: ink, onDark: under < 0.55))
                    // Of nearly the color of what it lies on, it needs a line around it to be seen.
                    if abs(ink.luminance - under) < 0.12, let first = points.first {
                        out.append(Mark(shape: .stroke(pen.stroke(points + [first], drift: 0)), color: .main(onDark: under < 0.55), onDark: under < 0.55))
                    }
                    areas.append((points, box, ink.luminance))
                }

                if part.kind == .curve {
                    let points = (0...80).compactMap { step -> CGPoint? in
                        let given = numbers(t, along: Double(step) / 80, index: i)
                        guard let x = at(part.x, given), let y = at(part.y, given) else { return nil }
                        return CGPoint(x: x, y: y)
                    }
                    guard points.count > 2 else { continue }
                    if part.isFilled { fill(points) } else { add(.stroke(pen.stroke(points, drift: 0.4)), over: points[points.count / 2], color) }
                    continue
                }
                guard let x = at(part.x, given), let y = at(part.y, given) else { continue }
                let p = CGPoint(x: x, y: y)
                switch part.kind {
                case .curve: break
                case .circle:
                    let w = abs(at(part.width, given) ?? 24), h = part.height == nil ? w : abs(at(part.height, given) ?? w)
                    guard w >= 1, h >= 1 else { continue }
                    let r = CGRect(x: x - w / 2, y: y - h / 2, width: w, height: h)
                    if part.isFilled || min(w, h) < 14 { fill(Self.oval(r)) } else { add(.stroke(pen.circle(r)), over: CGPoint(x: x, y: r.maxY + 3), color) }
                case .box:
                    let w = at(part.width, given) ?? at(part.endX, given).map { $0 - x } ?? 60, h = at(part.height, given) ?? at(part.endY, given).map { $0 - y } ?? 40
                    guard abs(w) >= 1, abs(h) >= 1 else { continue }
                    let r = CGRect(x: min(x, x + w), y: min(y, y + h), width: abs(w), height: abs(h))
                    if part.isFilled { fill(Self.roundedBox(r)) } else { add(.stroke(pen.box(r)), over: CGPoint(x: r.midX, y: r.maxY + 3), color) }
                case .line, .arrow:
                    let end = CGPoint(x: at(part.endX, given) ?? x, y: at(part.endY, given) ?? y), middle = InkPen.between(p, end, 0.5)
                    guard InkPen.distance(p, end) >= 2 else { continue }
                    if part.kind == .line { add(.stroke(pen.stroke([p, end], drift: 0.5)), over: middle, color) }
                    else { for line in pen.arrow(along: [p, end]) { add(.stroke(line), over: middle, color) } }
                case .label:
                    var words = ""
                    for piece in part.words {
                        words += piece.text
                        guard let number = piece.number else { continue }
                        guard let shown = at(number, given, within: 1e15) else { words = ""; break }
                        words += Self.shown(shown)
                    }
                    words = words.trimmingCharacters(in: .whitespacesAndNewlines)
                    guard !words.isEmpty else { continue }
                    var z = lineSize(words, Self.wordSize), letters = Self.wordSize
                    if z.width > size.width - 8 {
                        letters = max(12, letters * (size.width - 8) / z.width)
                        z = lineSize(words, letters)
                    }
                    // Nobody can read what hangs over the edge.
                    let center = CGPoint(x: min(max(x, z.width / 2 + 4), max(size.width / 2, size.width - z.width / 2 - 4)),
                                         y: min(max(y, z.height / 2), max(size.height / 2, size.height - z.height / 2)))
                    add(.words(words, center: center, size: letters), over: center, color)
                }
            }
        }
        return out
    }

    /// Whether it can be drawn many times a second: formulas can take so long that Benson could do nothing else. It tries a few
    /// moments, so not on the main thread.
    func isQuick(_ most: Duration = .milliseconds(10)) -> Bool {
        let id = UUID()
        return [0, 0.23, 0.52, 0.81].allSatisfy { part in
            // Once more when it was slow, because the computer can have been busy.
            (0..<2).contains { _ in
                ContinuousClock().measure {
                    _ = marks(at: seconds * part, id: id, onDark: true) { CGSize(width: CGFloat($0.count) * $1 * 0.5, height: $1 * 1.3) }
                } < most
            }
        }
    }

    /// At most two digits after the point, and none that say nothing.
    static func shown(_ number: Double) -> String {
        let hundredths = Int64((abs(number) * 100).rounded()), whole = hundredths / 100, rest = hundredths % 100
        let digits = rest == 0 ? "" : rest % 10 == 0 ? ".\(rest / 10)" : rest < 10 ? ".0\(rest)" : ".\(rest)"
        return (number < 0 && hundredths > 0 ? "-" : "") + "\(whole)\(digits)"
    }

    /// The color as it was asked for. A name that is not one of Benson's own counts for the color in it: "steelblue" is a blue.
    static func color(_ name: String?, onDark: Bool) -> InkColor? {
        guard let name = name?.lowercased().trimmingCharacters(in: .whitespacesAndNewlines), !name.isEmpty else { return nil }
        switch name {
        case "white": return InkColor(0xFFFFFF)
        case "black": return InkColor(0x111111)
        case let hex where hex.hasPrefix("#"):
            var digits = hex.dropFirst().filter(\.isHexDigit)
            if digits.count == 3 || digits.count == 4 { digits = digits.prefix(3).map { "\($0)\($0)" }.joined() }
            return digits.count >= 6 ? UInt32(digits.prefix(6), radix: 16).map { InkColor($0) } : nil
        default:
            if let own = InkColor.named(name, onDark: onDark) { return own }
            let others: [(String, UInt32)] = [("gray", 0x8E8E93), ("grey", 0x8E8E93), ("silver", 0xC4C4C8), ("brown", 0x8B5E3C), ("teal", 0x2A9D8F), ("turquoise", 0x2A9D8F), ("navy", 0x274690)]
            let base = others.first { name.contains($0.0) }.map { InkColor($0.1) }
                ?? ["blue", "green", "orange", "yellow", "gold", "red", "purple", "violet", "pink"].first { name.contains($0) }.flatMap { InkColor.named($0, onDark: onDark) }
            guard let base else { return nil }
            return name.contains("light") || name.contains("pale") ? base.mixed(with: InkColor(0xFFFFFF), 0.5) : name.contains("dark") ? base.mixed(with: InkColor(0x000000), 0.4) : base
        }
    }

    private static func oval(_ r: CGRect) -> [CGPoint] {
        let n = min(72, max(16, Int((r.width + r.height) / 5)))
        return (0..<n).map { k in
            let u = Double(k) / Double(n) * 2 * .pi
            return CGPoint(x: r.midX + cos(u) * r.width / 2, y: r.midY + sin(u) * r.height / 2)
        }
    }

    private static func roundedBox(_ r: CGRect) -> [CGPoint] {
        let c = min(5, min(r.width, r.height) * 0.2)
        let corners = [(r.maxX - c, r.minY + c, -0.5), (r.maxX - c, r.maxY - c, 0), (r.minX + c, r.maxY - c, 0.5), (r.minX + c, r.minY + c, 1.0)]
        return corners.flatMap { x, y, from in
            (0...4).map { k in
                let u = (from + Double(k) / 8) * .pi
                return CGPoint(x: x + cos(u) * c, y: y + sin(u) * c)
            }
        }
    }

    static func contains(_ shape: [CGPoint], _ p: CGPoint) -> Bool {
        var isInside = false, j = shape.count - 1
        for i in shape.indices {
            let a = shape[i], b = shape[j]
            if (a.y > p.y) != (b.y > p.y), p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x { isInside.toggle() }
            j = i
        }
        return isInside
    }
}
