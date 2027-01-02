import AppKit
import SwiftUI

/// One small line under the bar while Benson works: something it can do as well. Not a card, and never spoken.
struct TipLine: View {
    let text: String
    var button: String?
    let width: CGFloat
    var close: () -> Void = {}
    var press: () -> Void = {}
    /// "No more tips", on a right click.
    var stopAll: () -> Void = {}

    static let radius: CGFloat = 14, gap: CGFloat = 6

    @MainActor static func height(_ text: String, button: String?, width: CGFloat) -> CGFloat {
        ceil(NSHostingView(rootView: TipLine(text: text, button: button, width: width)).fittingSize.height)
    }

    var body: some View {
        let outline = RoundedRectangle(cornerRadius: Self.radius, style: .continuous)
        HStack(alignment: .top, spacing: 6) {
            // So nobody takes it for a part of the task.
            Image(systemName: "lightbulb.fill")
                .font(.system(size: 10.5))
                .foregroundStyle(Color(red: 1, green: 0.82, blue: 0.36))
                .padding(.top, 1)
                .accessibilityHidden(true)
            // Read out as one: the button is part of the line.
            (Text("Tip: ").fontWeight(.semibold).foregroundStyle(.white.opacity(0.92)) + Text(text).foregroundStyle(.white.opacity(0.66)) + Text(button.map { "  \($0)" } ?? "").foregroundStyle(Color(red: 0.45, green: 0.68, blue: 1)))
                .font(.system(size: 11.5))
                .fixedSize(horizontal: false, vertical: true)
                .frame(maxWidth: .infinity, alignment: .leading)
                .contentShape(Rectangle())
                .onTapGesture { if button != nil { press() } }
            Button(action: close) {
                Image(systemName: "xmark")
                    .font(.system(size: 8.5, weight: .bold))
                    .foregroundStyle(.white.opacity(0.6))
                    .frame(width: 22, height: 22)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .padding(.vertical, -4)
            .accessibilityLabel("Close the tip")
        }
        .padding(.leading, 12)
        .padding(.trailing, 5)
        .padding(.vertical, 8)
        .frame(width: width)
        .background(.black, in: outline)
        .overlay { outline.strokeBorder(.white.opacity(0.12), lineWidth: 0.85).allowsHitTesting(false) }
        .contextMenu { Button(Tips.stopAll, action: stopAll) }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("Tip")
    }
}
