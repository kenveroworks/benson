import SwiftUI

// What the pages of Settings are made of: cards with an icon, a name, one short line and one control. What is rarely
// needed stands behind the Advanced card, as rows (`SettingsForm`).

/// Cards beside each other, those of one row equally high.
struct CardGrid: Layout {
    /// No card gets narrower than this. There are fewer beside each other then, and the rows still come out even.
    var minimum: CGFloat = 146
    var spacing: CGFloat = 11

    static func columns(_ count: Int, width: CGFloat, minimum: CGFloat, spacing: CGFloat) -> Int {
        guard width.isFinite, count > 0 else { return max(1, count) }
        let fit = max(1, Int((width + spacing) / (minimum + spacing)))
        if count <= fit { return count }
        let even = (1...fit).last { count % $0 == 0 } ?? 1
        return even == 1 ? fit : even
    }

    private func rows(_ width: CGFloat, _ cards: Subviews) -> (card: CGFloat, columns: Int, heights: [CGFloat]) {
        let columns = Self.columns(cards.count, width: width, minimum: minimum, spacing: spacing)
        let card = (width - CGFloat(columns - 1) * spacing) / CGFloat(columns)
        let heights = stride(from: 0, to: cards.count, by: columns).map { first in
            (first..<min(first + columns, cards.count)).map { cards[$0].sizeThatFits(ProposedViewSize(width: card, height: nil)).height }.max() ?? 0
        }
        return (card, columns, heights)
    }

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let width = proposal.width.map { $0.isFinite ? $0 : 660 } ?? 660
        guard !subviews.isEmpty else { return CGSize(width: width, height: 0) }
        let heights = rows(width, subviews).heights
        return CGSize(width: width, height: heights.reduce(0, +) + CGFloat(heights.count - 1) * spacing)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        let (card, columns, heights) = rows(bounds.width, subviews)
        for (index, view) in subviews.enumerated() {
            let row = index / columns
            let y = bounds.minY + heights[..<row].reduce(0, +) + CGFloat(row) * spacing
            view.place(at: CGPoint(x: bounds.minX + CGFloat(index % columns) * (card + spacing), y: y),
                       proposal: ProposedViewSize(width: card, height: heights[row]))
        }
    }
}

/// The ground a card stands on. The one a search leads to gets a blue edge for a moment.
private struct CardGround: ViewModifier {
    var entry: SettingsSearchEntry?
    var isChosen = false, isPointedAt = false, padding: CGFloat = 12
    @EnvironmentObject private var navigator: SettingsNavigator
    @Environment(\.colorScheme) private var colorScheme

    static let radius: CGFloat = 12

    func body(content: Content) -> some View {
        let shape = RoundedRectangle(cornerRadius: Self.radius, style: .continuous)
        let isDark = colorScheme == .dark
        let isFound = entry != nil && navigator.highlightedID == entry?.id
        let card = content
            .padding(padding)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .background {
                shape.fill(isDark ? Color.white.opacity(isPointedAt ? 0.085 : 0.055) : .white)
                if isChosen || isFound { shape.fill(Color.accentColor.opacity(isDark ? 0.14 : 0.05)) }
            }
            .overlay {
                if isChosen || isFound {
                    shape.strokeBorder(Color.accentColor, lineWidth: 2)
                } else {
                    shape.strokeBorder(Color.primary.opacity(isPointedAt ? 0.2 : isDark ? 0.12 : 0.09), lineWidth: 0.8)
                }
            }
            .contentShape(shape)
        if let entry { card.id(entry.id) } else { card }
    }
}

extension View {
    func settingsCard(_ entry: SettingsSearchEntry? = nil, isChosen: Bool = false, isPointedAt: Bool = false, padding: CGFloat = 12) -> some View {
        modifier(CardGround(entry: entry, isChosen: isChosen, isPointedAt: isPointedAt, padding: padding))
    }
}

/// The name on a card and the line below it.
struct CardWords: View {
    let title: String
    var badge: String?
    var badgeTint: Color = .green
    var detail: String = ""
    var detailTint: Color?

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack(spacing: 6) {
                Text(title).font(.system(size: 13.5, weight: .semibold)).lineLimit(1)
                if let badge {
                    Text(badge)
                        .font(.system(size: 10.5, weight: .bold))
                        .foregroundStyle(badgeTint)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 2)
                        .background(Capsule().fill(badgeTint.opacity(0.13)))
                        .fixedSize()
                }
            }
            if !detail.isEmpty {
                Text(detail)
                    .font(.system(size: 12))
                    .foregroundStyle(detailTint ?? .secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .multilineTextAlignment(.leading)
        .accessibilityElement(children: .combine)
    }
}

/// An icon, a name, one short line, and the control at the top right. `more` stands below the words.
struct SettingsCard<Control: View, More: View>: View {
    let icon: String
    let title: String
    var badge: String?
    var badgeTint: Color = .green
    var detail: String = ""
    var detailTint: Color?
    var entry: SettingsSearchEntry?
    @ViewBuilder var control: () -> Control
    @ViewBuilder var more: () -> More

    var body: some View {
        VStack(alignment: .leading, spacing: 9) {
            HStack(alignment: .top, spacing: 8) {
                SettingsIcon(id: icon, size: 36)
                Spacer(minLength: 0)
                control()
            }
            CardWords(title: title, badge: badge, badgeTint: badgeTint, detail: detail, detailTint: detailTint)
            more()
        }
        .settingsCard(entry)
    }
}

extension SettingsCard where More == EmptyView {
    init(icon: String, title: String, badge: String? = nil, badgeTint: Color = .green, detail: String = "", detailTint: Color? = nil,
         entry: SettingsSearchEntry? = nil, @ViewBuilder control: @escaping () -> Control) {
        self.init(icon: icon, title: title, badge: badge, badgeTint: badgeTint, detail: detail, detailTint: detailTint, entry: entry,
                  control: control, more: { EmptyView() })
    }
}

/// Only the switch: the words beside it are on the card.
struct CardSwitch: View {
    let title: String
    @Binding var isOn: Bool

    init(_ title: String, isOn: Binding<Bool>) {
        self.title = title
        _isOn = isOn
    }

    var body: some View {
        Toggle(title, isOn: $isOn)
            .toggleStyle(BensonSwitchStyle())
            .labelsHidden()
            .fixedSize()
            .accessibilityLabel(title)
    }
}

/// One of a few to choose from: a dot at the top right and a blue edge when it is the one in use.
struct PickCard<Picture: View>: View {
    let title: String
    var badge: String?
    let detail: String
    let isChosen: Bool
    var entry: SettingsSearchEntry?
    let onChoose: () -> Void
    @ViewBuilder var picture: () -> Picture
    @State private var isPointedAt = false

    var body: some View {
        Button(action: onChoose) {
            VStack(alignment: .leading, spacing: 9) {
                HStack(alignment: .top, spacing: 10) {
                    picture()
                    Spacer(minLength: 0)
                    ZStack {
                        Circle().strokeBorder(isChosen ? Color.accentColor : Color.primary.opacity(0.22), lineWidth: isChosen ? 5.5 : 1.5)
                        if isChosen { Circle().fill(.white).padding(5) }
                    }
                    .frame(width: 17, height: 17)
                }
                CardWords(title: title, badge: badge, detail: detail)
            }
            .settingsCard(entry, isChosen: isChosen, isPointedAt: isPointedAt)
        }
        .buttonStyle(.plain)
        .onHover { isPointedAt = $0 }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel([title, badge, detail].compactMap { $0 }.joined(separator: ". "))
        .accessibilityAddTraits(isChosen ? [.isButton, .isSelected] : .isButton)
        .accessibilityAction(.default, onChoose)
    }
}

/// How much of five.
struct FiveBars: View {
    let title: String, filled: Int, tint: Color

    var body: some View {
        HStack(spacing: 6) {
            Text(title).font(.system(size: 11)).foregroundStyle(.secondary).frame(width: 36, alignment: .leading)
            HStack(spacing: 3) {
                ForEach(0..<5, id: \.self) { index in
                    Capsule().fill(index < filled ? tint : Color.primary.opacity(0.1)).frame(maxWidth: 28).frame(height: 7)
                }
            }
        }
    }
}

/// The keys of a shortcut, drawn as keys.
struct KeyCaps: View {
    let caps: [String]

    var body: some View {
        HStack(spacing: 6) {
            ForEach(Array(caps.enumerated()), id: \.offset) { _, cap in
                Text(cap)
                    .font(.system(size: cap.count > 1 ? 12.5 : 15, weight: .semibold))
                    .lineLimit(1)
                    .fixedSize()
                    .padding(.horizontal, cap.count > 1 ? 13 : 5)
                    .frame(minWidth: 36, minHeight: 34)
                    .background { KeyCapGround() }
            }
        }
        .padding(.bottom, 2)
    }
}

private struct KeyCapGround: View {
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 8, style: .continuous), isDark = colorScheme == .dark
        shape.fill(isDark ? Color(white: 0.1) : Color(white: 0.8)).offset(y: 2)
        shape.fill(LinearGradient(colors: isDark ? [Color(white: 0.34), Color(white: 0.27)] : [.white, Color(white: 0.955)], startPoint: .top, endPoint: .bottom))
        shape.strokeBorder(Color.primary.opacity(isDark ? 0.18 : 0.13), lineWidth: 0.8)
    }
}

/// Small grey words over a group of cards.
struct CardHeading: View {
    let text: String
    init(_ text: String) { self.text = text }

    var body: some View {
        Text(text)
            .font(.system(size: 12.5, weight: .semibold))
            .foregroundStyle(.secondary)
            .padding(.top, 8)
            .padding(.bottom, -2)
            .accessibilityAddTraits(.isHeader)
    }
}

/// The way to what is rarely needed, with what is in there.
struct AdvancedCard: View {
    let page: SettingsPage
    @EnvironmentObject private var navigator: SettingsNavigator
    @State private var isPointedAt = false

    var body: some View {
        Button { navigator.setAdvancedExpanded(page, true) } label: {
            HStack {
                CardWords(title: "Advanced", detail: page.advanced)
                Spacer(minLength: 8)
                Image(systemName: "chevron.right").font(.system(size: 12, weight: .semibold)).foregroundStyle(.tertiary)
            }
            .settingsCard(isPointedAt: isPointedAt)
        }
        .buttonStyle(.plain)
        .onHover { isPointedAt = $0 }
        .fixedSize(horizontal: false, vertical: true)
        .padding(.top, 4)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("Advanced. \(page.advanced)")
        .accessibilityAddTraits(.isButton)
        .accessibilityAction { navigator.setAdvancedExpanded(page, true) }
    }
}

/// A page of cards. The words at its top stand in the same column and scroll with it.
struct SettingsCardPage<Content: View>: View {
    let page: SettingsPage
    @ViewBuilder var content: () -> Content

    var body: some View {
        ScrollViewReader { proxy in
            ScrollView {
                VStack(alignment: .leading, spacing: 11) {
                    SettingsPageHeader(title: page.title, summary: page.summary).padding(.bottom, 3)
                    content()
                }
                .padding(EdgeInsets(top: 12, leading: 20, bottom: 24, trailing: 20))
                .frame(maxWidth: 744)
                .frame(maxWidth: .infinity)
            }
            .scrollsToSetting(proxy) { $0.page == page && $0.feature == nil && !$0.isAdvanced }
        }
        .navigationTitle(page.title)
    }
}

/// Scrolls to what a search found, once.
private struct ScrollsToSetting: ViewModifier {
    let proxy: ScrollViewProxy
    let isHere: (SettingsSearchEntry) -> Bool
    @EnvironmentObject private var navigator: SettingsNavigator

    func body(content: Content) -> some View {
        content
            .onAppear(perform: scroll)
            .onChange(of: navigator.scrollTarget) { _, _ in scroll() }
    }

    private func scroll() {
        guard let target = navigator.scrollTarget, let entry = SettingsIndex.entry(withID: target), isHere(entry) else { return }
        Task { @MainActor in
            // Let a page that just opened lay out first.
            try? await Task.sleep(nanoseconds: 120_000_000)
            withAnimation(.easeInOut(duration: 0.25)) { proxy.scrollTo(target, anchor: .center) }
            if navigator.scrollTarget == target { navigator.scrollTarget = nil }
        }
    }
}

extension View {
    func scrollsToSetting(_ proxy: ScrollViewProxy, isHere: @escaping (SettingsSearchEntry) -> Bool) -> some View {
        modifier(ScrollsToSetting(proxy: proxy, isHere: isHere))
    }
}
