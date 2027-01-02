import AppKit
import SwiftUI

/// The user's to-do list, right under the bar and part of the same card. A click on a circle ticks off, the X that shows under
/// the pointer deletes, the plus takes a new one from the keyboard, and the arrow, like a click
/// anywhere on that line, folds the list to one line.
struct ToDoCard: View {
    enum Action: Equatable {
        case toggle(UUID), delete(UUID), fold(Bool), startWriting, add(String), stopWriting
    }

    /// What it draws, and so how tall it is.
    struct Content: Equatable {
        var tasks: [ToDo]
        var isFolded = false
        var isWriting = false
        var width: CGFloat

        var open: Int { tasks.count(where: { !$0.isDone }) }
    }

    let content: Content
    /// The bar's own corners. The two at the bar are square.
    var radius: CGFloat = 19
    var opensAbove = false
    var act: (Action) -> Void = { _ in }

    @State private var pointedAt: UUID?
    @State private var words = ""
    @FocusState private var isFieldFocused: Bool

    private static let side: CGFloat = 14, tickSize: CGFloat = 16

    @MainActor static func height(_ content: Content) -> CGFloat {
        ceil(NSHostingView(rootView: ToDoCard(content: content)).fittingSize.height)
    }

    var body: some View {
        let outline = UnevenRoundedRectangle(
            topLeadingRadius: opensAbove ? radius : 0, bottomLeadingRadius: opensAbove ? 0 : radius,
            bottomTrailingRadius: opensAbove ? 0 : radius, topTrailingRadius: opensAbove ? radius : 0, style: .continuous
        )
        VStack(alignment: .leading, spacing: 0) {
            if !opensAbove { line }
            if content.isFolded {
                folded
            } else {
                header
                if content.isWriting { newRow }
                ForEach(content.tasks) { row($0) }
                Color.clear.frame(height: 9)
            }
            if opensAbove { line }
        }
        .frame(width: content.width)
        .background(.black)
        // Drawn past the edge at the bar and cut off there: no line runs between the two.
        .overlay {
            outline.strokeBorder(.white.opacity(0.12), lineWidth: 0.85).padding(opensAbove ? .bottom : .top, -2).allowsHitTesting(false)
        }
        .clipShape(outline)
        .contentShape(outline)
        .task(id: content.isWriting) {
            guard content.isWriting else { return words = "" }
            try? await Task.sleep(nanoseconds: 30_000_000)
            if !Task.isCancelled { isFieldFocused = true }
        }
        .onExitCommand { if content.isWriting { act(.stopWriting) } }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("To-do list")
    }

    /// Between the bar and the list.
    private var line: some View { Rectangle().fill(.white.opacity(0.10)).frame(height: 0.7).padding(.horizontal, Self.side) }

    private var folded: some View {
        Button { act(.fold(false)) } label: {
            HStack(spacing: 6) {
                Text(content.open == 0 ? "All done" : "\(content.open) to do").font(.system(size: 11.5, weight: .medium)).foregroundStyle(.white.opacity(0.62))
                Image(systemName: opensAbove ? "chevron.up" : "chevron.down").font(.system(size: 9.5, weight: .bold)).foregroundStyle(.white.opacity(0.8))
            }
            .frame(maxWidth: .infinity)
            .frame(height: 25)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel("Show the to-do list, \(content.open) to do")
    }

    private var header: some View {
        HStack(spacing: 6) {
            Text("To do").font(.system(size: 12, weight: .semibold)).foregroundStyle(.white.opacity(0.92))
            Text("\(content.open)").font(.system(size: 12, weight: .medium)).foregroundStyle(.white.opacity(0.45))
            Spacer(minLength: 0)
            HStack(spacing: 0) {
                if content.open < ToDoList.most { sign("plus", "Add one", size: 11.5) { act(.startWriting) } }
                sign(opensAbove ? "chevron.down" : "chevron.up", "Minimise", size: 10.5) { act(.fold(true)) }
            }
        }
        .padding(.leading, Self.side)
        .padding(.trailing, Self.side - 8)
        .frame(height: 34)
        .contentShape(Rectangle())
        .onTapGesture { act(.fold(true)) }
    }

    private func sign(_ image: String, _ name: String, size: CGFloat, press: @escaping () -> Void) -> some View {
        Button(action: press) {
            Image(systemName: image)
                .font(.system(size: size, weight: .bold))
                .foregroundStyle(.white.opacity(0.88))
                .frame(width: 21, height: 21)
                .background(.white.opacity(0.13), in: Circle())
                .frame(width: 29, height: 34)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(name)
        .accessibilityLabel(name)
    }

    private func row(_ task: ToDo) -> some View {
        HStack(alignment: .top, spacing: 0) {
            Button { act(.toggle(task.id)) } label: { tick(isDone: task.isDone).padding(.trailing, 9).contentShape(Rectangle()) }
                .buttonStyle(.plain)
                .accessibilityLabel(task.isDone ? "Not done: \(task.text)" : "Done: \(task.text)")
            Text(task.text)
                .font(.system(size: 13))
                .strikethrough(task.isDone, color: .white.opacity(0.35))
                .foregroundStyle(.white.opacity(task.isDone ? 0.38 : 0.92))
                .fixedSize(horizontal: false, vertical: true)
                .frame(maxWidth: .infinity, alignment: .leading)
            Button { act(.delete(task.id)) } label: {
                Image(systemName: "xmark").font(.system(size: 9, weight: .bold)).foregroundStyle(.white.opacity(0.55)).frame(width: 20, height: 16).contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .opacity(pointedAt == task.id ? 1 : 0)
            .accessibilityLabel("Delete: \(task.text)")
        }
        .padding(.leading, Self.side)
        .padding(.trailing, Self.side - 7)
        .padding(.vertical, 5.5)
        .contentShape(Rectangle())
        .onHover { isOver in
            if isOver { pointedAt = task.id } else if pointedAt == task.id { pointedAt = nil }
        }
    }

    private var newRow: some View {
        HStack(alignment: .top, spacing: 9) {
            tick(isDone: false)
            TextField("", text: $words, prompt: Text("What is there to do?").foregroundStyle(.white.opacity(0.36)))
                .textFieldStyle(.plain)
                .font(.system(size: 13))
                .foregroundStyle(.white)
                .focused($isFieldFocused)
                .onSubmit {
                    let text = words
                    words = ""
                    isFieldFocused = true
                    act(.add(text))
                }
                .accessibilityLabel("New to-do")
        }
        .padding(.horizontal, Self.side)
        .padding(.vertical, 5.5)
    }

    private func tick(isDone: Bool) -> some View {
        ZStack {
            if isDone {
                Circle().fill(ConfirmCard.blue)
                Image(systemName: "checkmark").font(.system(size: 8.5, weight: .bold)).foregroundStyle(.white)
            } else {
                Circle().strokeBorder(.white.opacity(0.38), lineWidth: 1.4)
            }
        }
        .frame(width: Self.tickSize, height: Self.tickSize)
    }
}
