import SwiftUI

/// A switch that Benson draws itself. macOS 26 sometimes leaves the knob of its own switch out while another app is in
/// front, and what is left is a plain blue pill that says neither on nor off.
struct BensonSwitchStyle: ToggleStyle {
    func makeBody(configuration: Configuration) -> some View {
        LabeledContent {
            Knob(isOn: configuration.$isOn, isMixed: configuration.isMixed)
                .accessibilityHidden(true)
        } label: {
            configuration.label
        }
        .accessibilityRepresentation {
            Toggle(isOn: configuration.$isOn) { configuration.label }
        }
    }

    private struct Knob: View {
        @Binding var isOn: Bool
        let isMixed: Bool
        @Environment(\.isEnabled) private var isEnabled
        @Environment(\.accessibilityReduceMotion) private var reduceMotion
        @FocusState private var isFocused: Bool

        private static let size = CGSize(width: 38, height: 22)
        private static let inset: CGFloat = 2

        var body: some View {
            let knob = Self.size.height - 2 * Self.inset
            let travel = (Self.size.width - knob) / 2 - Self.inset
            ZStack {
                Capsule().fill(isOn ? AnyShapeStyle(.tint) : AnyShapeStyle(Color.primary.opacity(0.16)))
                Capsule().strokeBorder(Color.primary.opacity(isOn ? 0 : 0.10), lineWidth: 1)
                Circle()
                    .fill(.white)
                    .shadow(color: .black.opacity(0.28), radius: 1.5, y: 0.5)
                    .frame(width: knob, height: knob)
                    .offset(x: isMixed ? 0 : isOn ? travel : -travel)
            }
            .frame(width: Self.size.width, height: Self.size.height)
            .opacity(isEnabled ? 1 : 0.45)
            .animation(reduceMotion ? nil : .snappy(duration: 0.16), value: isOn)
            .contentShape(Capsule())
            .onTapGesture { isOn.toggle() }
            .focusable(isEnabled, interactions: .activate)
            .focused($isFocused)
            .onKeyPress(.space) {
                isOn.toggle()
                return .handled
            }
        }
    }
}
