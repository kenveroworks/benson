import SwiftUI
import UniformTypeIdentifiers

/// The sizes of an image's card, apart from the views so that the window knows them first.
enum ImageLayout {
    static let width: CGFloat = 424
    static let inset: CGFloat = 12
    /// Between the small card and the bar.
    static let gap: CGFloat = 12
    static let header: CGFloat = 46
    static let field: CGFloat = 36
    /// The words box and the line under it, with the gaps around them.
    static let footer: CGFloat = 10 + field + 8 + 15 + 12
    static let corner: CGFloat = 26
    /// While there is no image yet.
    static let waiting = CGSize(width: 4, height: 3)

    /// As large as fits in `room`, with the proportions of `size`.
    static func fit(_ size: CGSize, in room: CGSize) -> CGSize {
        guard size.width > 0, size.height > 0, room.width > 0, room.height > 0 else { return room }
        let scale = min(room.width / size.width, room.height / size.height)
        return CGSize(width: (size.width * scale).rounded(), height: (size.height * scale).rounded())
    }

    /// The card under the bar.
    static func small(_ size: CGSize?) -> CGSize {
        let picture = fit(size ?? waiting, in: CGSize(width: width - 2 * inset, height: 380))
        return CGSize(width: width, height: header + picture.height + footer)
    }

    /// In the middle of the display, with room to see what lies around it.
    static func large(_ size: CGSize?, on visible: CGRect) -> CGRect {
        let room = CGSize(width: visible.width * 0.78 - 2 * inset, height: visible.height * 0.86 - header - footer)
        let picture = fit(size ?? waiting, in: room)
        let card = CGSize(width: max(520, picture.width + 2 * inset), height: header + picture.height + footer)
        return CGRect(x: (visible.midX - card.width / 2).rounded(), y: (visible.midY - card.height / 2).rounded(), width: card.width, height: card.height)
    }
}

/// The image with what can be done with it: small under the bar, large, or over the whole screen.
struct ImageCard: View {
    @ObservedObject var desk: ImageDesk
    /// Off in the pictures that tests take.
    var isAlive = true
    @State private var words = ""
    @State private var isPointedAt = false
    @FocusState private var isWriting: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private static let grey = Color.white.opacity(0.55)
    private static let shape = RoundedRectangle(cornerRadius: ImageLayout.corner, style: .continuous)

    var body: some View {
        Group {
            if desk.form == .full { full } else { card }
        }
        .environment(\.colorScheme, .dark)
        .onExitCommand { leave() }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(title)
    }

    // MARK: - The card

    private var card: some View {
        VStack(spacing: 0) {
            header
                .frame(height: ImageLayout.header)
            picture
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            VStack(spacing: 8) {
                field
                note.frame(height: 15)
            }
            .padding(.top, 10)
            .padding(.bottom, 12)
        }
        .padding(.horizontal, ImageLayout.inset)
        .background(Self.shape.fill(.black).overlay(Self.shape.strokeBorder(.white.opacity(0.13), lineWidth: 1)))
        .clipShape(Self.shape)
    }

    private var header: some View {
        ZStack {
            Text(title)
                .font(.system(size: 13, weight: .medium))
                .foregroundStyle(.white.opacity(0.72))
                .lineLimit(1)
                .padding(.horizontal, desk.form == .large ? 108 : 74)
            HStack(spacing: 6) {
                round("xmark", "Close") { desk.close() }
                if !desk.earlier.isEmpty { round("arrow.uturn.backward", "The one before") { desk.back() } }
                Spacer(minLength: 0)
                if desk.visible != nil, !desk.isMaking { download }
                if desk.form == .large { round("arrow.down.right.and.arrow.up.left", "Smaller") { desk.shrink() } }
                if desk.visible != nil {
                    round(desk.form == .small ? "arrow.up.left.and.arrow.down.right" : "arrow.up.left.and.arrow.down.right.rectangle", desk.form == .small ? "Bigger" : "Full screen") {
                        desk.show(desk.form == .small ? .large : .full)
                    }
                }
            }
        }
    }

    // MARK: - Over the whole screen

    private var full: some View {
        ZStack {
            Color.black
            picture
            VStack {
                HStack(spacing: 8) {
                    round("xmark", "Close") { desk.close() }
                    if !desk.earlier.isEmpty { round("arrow.uturn.backward", "The one before") { desk.back() } }
                    round("arrow.down.right.and.arrow.up.left", "Smaller") { desk.shrink() }
                    Spacer()
                    if desk.visible != nil, !desk.isMaking { download }
                }
                Spacer()
                VStack(spacing: 8) {
                    field.background(.black.opacity(0.62), in: Capsule())
                    note
                }
                .frame(width: 480)
            }
            .padding(.horizontal, 22)
            .padding(.vertical, 20)
            .opacity(isPointedAt || isWriting || desk.isMaking || desk.problem != nil ? 1 : 0)
            .animation(.easeOut(duration: 0.18), value: isPointedAt)
        }
        .onHover { isPointedAt = $0 }
    }

    // MARK: - The parts

    private var title: String {
        if desk.isMaking, desk.visible != nil { return "Changing it" }
        let words = (desk.isMaking ? desk.making.last { !$0.isChange }?.words : desk.picture?.asked) ?? "Image"
        return words.prefix(1).uppercased() + words.dropFirst()
    }

    @ViewBuilder
    private var picture: some View {
        let radius: CGFloat = desk.form == .full ? 0 : 14
        ZStack {
            if let shown = desk.visible {
                Image(nsImage: shown.image)
                    .resizable()
                    .interpolation(.high)
                    .aspectRatio(contentMode: .fit)
                    .clipShape(RoundedRectangle(cornerRadius: radius, style: .continuous))
                    .opacity(desk.isMaking ? 0.45 : 1)
                    .overlay { if desk.isMaking { ImageShimmer(isAlive: isAlive && !reduceMotion).clipShape(RoundedRectangle(cornerRadius: radius, style: .continuous)) } }
                    .contentShape(Rectangle())
                    .onTapGesture { desk.show(desk.form == .small ? .large : desk.form == .large ? .full : .large) }
                    .onDrag { NSItemProvider(object: shown.file as NSURL) }
                    .accessibilityLabel(shown.asked)
                    .accessibilityAddTraits(.isImage)
                    .transition(.opacity)
                    .id(shown.id)
            } else {
                RoundedRectangle(cornerRadius: radius, style: .continuous).fill(.white.opacity(0.06))
                if desk.isMaking {
                    ImageShimmer(isAlive: isAlive && !reduceMotion).clipShape(RoundedRectangle(cornerRadius: radius, style: .continuous))
                    BensonMark(size: 40, motion: .breathing).accessibilityHidden(true)
                }
            }
            if let problem = desk.problem, !desk.isMaking {
                VStack(spacing: 12) {
                    Text(problem)
                        .font(.system(size: 14, weight: .medium))
                        .foregroundStyle(.white)
                        .multilineTextAlignment(.center)
                        .fixedSize(horizontal: false, vertical: true)
                    Button("Try again") { desk.tryAgain() }
                        .buttonStyle(ConfirmCardButton(fill: ConfirmCard.blue, isSmall: true))
                }
                .padding(18)
                .frame(maxWidth: 300)
                .background(.black.opacity(0.78), in: RoundedRectangle(cornerRadius: 16, style: .continuous))
            }
        }
        .animation(.easeOut(duration: 0.22), value: desk.picture?.id)
    }

    /// Into Downloads, and then to the file.
    private var download: some View {
        let isSaved = desk.picture?.savedAs != nil
        return round(isSaved ? "folder" : "arrow.down.to.line", isSaved ? "Show in Finder" : "Save to Downloads") {
            guard let file = desk.save(), isSaved else { return }
            NSWorkspace.shared.activateFileViewerSelecting([file])
        }
    }

    private var field: some View {
        HStack(spacing: 8) {
            TextField("", text: $words, prompt: Text(desk.picture == nil && !desk.isMaking ? "What should it show?" : "What should be different?").foregroundColor(.white.opacity(0.42)))
                .textFieldStyle(.plain)
                .font(.system(size: 13.5))
                .foregroundStyle(.white)
                .focused($isWriting)
                .onSubmit(send)
            Button(action: send) {
                Image(systemName: "arrow.up")
                    .font(.system(size: 12, weight: .bold))
                    .foregroundStyle(.white.opacity(hasWords ? 1 : 0.45))
                    .frame(width: 24, height: 24)
                    .background(hasWords ? ConfirmCard.blue : ConfirmCard.quiet, in: Circle())
                    .contentShape(Circle())
            }
            .buttonStyle(.plain)
            .disabled(!hasWords)
            .accessibilityLabel("Change it")
        }
        .padding(.leading, 14)
        .padding(.trailing, 6)
        .frame(height: ImageLayout.field)
        .background(.white.opacity(0.09), in: Capsule())
        .contentShape(Capsule())
        .onTapGesture { isWriting = true }
    }

    @ViewBuilder
    private var note: some View {
        if desk.visible != nil {
            Text(desk.goneNote).font(.system(size: 11)).foregroundStyle(Self.grey)
        } else {
            Text(desk.isMaking ? (desk.makingNote ?? "This can take half a minute") : " ").font(.system(size: 11)).foregroundStyle(Self.grey)
        }
    }

    private func round(_ symbol: String, _ name: String, _ action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol)
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(.white.opacity(0.8))
                .frame(width: 28, height: 28)
                .background(desk.form == .full ? Color.black.opacity(0.62) : .white.opacity(0.1), in: Circle())
                .contentShape(Circle())
        }
        .buttonStyle(.plain)
        .help(name)
        .accessibilityLabel(name)
    }

    private var hasWords: Bool { words.contains { !$0.isWhitespace } }

    private func send() {
        guard hasWords else { return }
        desk.change(words)
        words = ""
    }

    /// Escape: first what is being written, then one size smaller.
    private func leave() {
        if hasWords { words = "" } else { desk.shrink() }
    }
}

/// A light that wanders over what is being made.
struct ImageShimmer: View {
    var isAlive = true
    @State private var isOver = false

    var body: some View {
        GeometryReader { room in
            LinearGradient(colors: [.white.opacity(0), .white.opacity(0.13), .white.opacity(0)], startPoint: .leading, endPoint: .trailing)
                .frame(width: room.size.width * 0.7)
                .offset(x: isOver ? room.size.width * 1.1 : -room.size.width * 0.8)
                .onAppear {
                    guard isAlive else { return }
                    withAnimation(.easeInOut(duration: 1.7).repeatForever(autoreverses: false)) { isOver = true }
                }
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
    }
}
