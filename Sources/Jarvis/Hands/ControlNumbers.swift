import CoreGraphics
import Foundation

/// The numbers in the lists for the model. A control keeps its number for the whole conversation and no other one ever
/// gets it. So a number from an earlier screen still means what it meant there, and never something else. The engine's own
/// ids count from one again with every look; `ListNumbers` leads from one to the other. The same as `ControlNumbers.cs` on
/// Windows and Linux.
struct ControlNumbers {
    struct Name: Hashable, Sendable {
        let role: String, title: String
        /// nothing to be known by
        var isEmpty: Bool { title.isEmpty || title == "(unlabeled)" }
    }

    private static let mostRemembered = 5_000

    private var given: [Int: AXNodeSnapshot] = [:]
    private var byKey: [AnyHashable: Int] = [:]
    /// Zero where several controls had that name at once, so that it does not say which one is meant.
    private var byName: [Name: Int] = [:]
    private var last = 0

    /// `keys`: what the app itself knows each control by, by the engine's id.
    mutating func number(_ controls: [AXNodeSnapshot], keys: [Int: AnyHashable]) -> ListNumbers {
        if given.count > Self.mostRemembered { forget() }
        var numbers = [Int](repeating: 0, count: controls.count), used = Set<Int>()
        for (i, control) in controls.enumerated() {
            if let same = keys[control.id].flatMap({ byKey[$0] }), given[same].map({ Self.isSame($0, control) }) == true, used.insert(same).inserted { numbers[i] = same }
        }
        // A page that is drawn anew gives everything on it a new key. What has a name of its own is still the same to the eye.
        let names = controls.map { Name(role: $0.role, title: $0.title) }
        let count = names.reduce(into: [:]) { $0[$1, default: 0] += 1 }
        for (i, control) in controls.enumerated() {
            let name = names[i], isOnlyOne = !name.isEmpty && count[name] == 1
            if numbers[i] == 0, isOnlyOne, let known = byName[name], known > 0, used.insert(known).inserted { numbers[i] = known }
            if numbers[i] == 0 {
                last += 1
                numbers[i] = last
            }
            if !name.isEmpty { byName[name] = isOnlyOne ? numbers[i] : 0 }
            given[numbers[i]] = control
            if let key = keys[control.id] { byKey[key] = numbers[i] }
        }
        return ListNumbers(
            byID: Dictionary(zip(controls.map(\.id), numbers)) { first, _ in first },
            earlier: given.compactMapValues { was in
                let name = Name(role: was.role, title: was.title)
                return name.isEmpty ? nil : name
            },
            onlyOnes: byName
        )
    }

    /// With the conversation.
    mutating func clear() {
        forget()
        last = 0
    }

    private mutating func forget() { (given, byKey, byName) = ([:], [:], [:]) }

    /// Some apps hand the key of a control that is gone to another one.
    private static func isSame(_ was: AXNodeSnapshot, _ now: AXNodeSnapshot) -> Bool {
        was.role == now.role && (was.title == now.title || abs(was.x - now.x) <= 4 && abs(was.y - now.y) <= 4)
    }
}

/// The numbers of one list for the model, and what those from earlier lists were called.
struct ListNumbers: Sendable {
    private let byID: [Int: Int]
    private let ids: [Int: Int]
    private let earlier: [Int: ControlNumbers.Name]
    private let onlyOnes: [ControlNumbers.Name: Int]

    init(byID: [Int: Int], earlier: [Int: ControlNumbers.Name], onlyOnes: [ControlNumbers.Name: Int]) {
        self.byID = byID
        self.earlier = earlier
        self.onlyOnes = onlyOnes
        ids = Dictionary(byID.map { ($0.value, $0.key) }) { first, _ in first }
    }

    func number(of id: Int) -> Int { byID[id] ?? id }

    /// The control with this number as it was last called. nil when another one had the same name, which then does not say
    /// which is meant.
    func onlyOneNamed(_ number: Int) -> ControlNumbers.Name? { earlier[number].flatMap { onlyOnes[$0] == number ? $0 : nil } }

    // MARK: From the model

    /// Steps that can go by a name as well.
    private static let goesByName: Set<String> = ["press", "ax_press", "click", "ax_set_value", "type_text"]

    /// The model's step for the engine. A control that was on an earlier screen and not on the last one goes by its name, and
    /// so it is waited for: models use such a number when the step before brings the control back. nil when nothing says
    /// which control is meant.
    func step(_ written: ActionStep) -> ActionStep? {
        var step = written
        step.ax_id = written.ax_id.flatMap { ids[$0] }
        guard let number = written.id else { return step }
        step.id = ids[number]
        if step.id != nil || step.x != nil && step.y != nil { return step }
        guard Self.goesByName.contains(step.op), let was = onlyOneNamed(number) else { return nil }
        if step.op == "ax_press" || step.op == "click" { step.op = "press" }
        (step.target, step.role, step.label, step.near) = (was.title, was.role, nil, nil)
        return step
    }

    /// The same for a drawing. A control that is not there any more is found by the words or the place.
    func drawing(_ written: PlanAnnotation) -> PlanAnnotation {
        var drawing = written
        drawing.ax_id = written.ax_id.flatMap { ids[$0] }
        return drawing
    }

    static func unknownDetail(_ number: Int) -> String { "element #\(number) is not on the screen. Use a number from the current list, a name, or x/y." }

    // MARK: To the model

    func asWritten(_ step: ActionStep) -> ActionStep {
        var written = step
        written.id = step.id.map(number(of:))
        written.ax_id = step.ax_id.map(number(of:))
        return written
    }

    /// What the engine says about the control it acted on ("Clicked #12"), with the number that the model knows it by. One
    /// that was not in the model's list is called by its name.
    func told(_ detail: String, about control: AXNodeSnapshot?, id: Int?) -> String {
        guard let id = id ?? control?.id, let at = detail.range(of: "#\(id)(?![0-9])", options: .regularExpression) else { return detail }
        let words = byID[id].map { "#\($0)" } ?? control.map { "\"\($0.title.prefix(60))\"" } ?? "it"
        return detail.replacingCharacters(in: at, with: words)
    }
}
