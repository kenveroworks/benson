import SwiftUI

/// The small sign at the front of the bar that says what Benson is listening for: sound bars for Live, a pencil for notes.
/// Green like the microphone that hears the user, and grey when nothing is heard.
struct BarIcon: View {
    let name: String
    let isOn: Bool
    let isMoving: Bool
    @Environment(\.accessibilityReduceMotion) private var reducesMotion

    init(_ name: String, isOn: Bool, isMoving: Bool = false) { (self.name, self.isOn, self.isMoving) = (name, isOn, isMoving) }

    var body: some View {
        Image(systemName: name)
            .font(.system(size: 12, weight: .bold))
            .foregroundStyle(isOn ? Color(red: 0.36, green: 0.88, blue: 0.54) : Color.white.opacity(0.5))
            .symbolEffect(.variableColor.iterative.reversing, options: .repeating, isActive: isMoving && !reducesMotion)
            .frame(width: 16)
            .accessibilityHidden(true)
    }
}
