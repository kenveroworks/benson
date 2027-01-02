import SwiftUI

// Shared building blocks for the Settings window. Every row has the same shape: the name on the
// left with an optional one-line explanation under it, and the control on the right, inside
// grouped inset sections like System Settings.

/// The name of a setting with an optional plain explanation underneath.
struct SettingLabel: View {
    let title: String
    var detail: String? = nil
    var detailTint: Color? = nil
    /// Off where a click on the words opens something: words that can be selected would keep the click.
    var isSelectable = true

    var body: some View {
        if isSelectable { words.textSelection(.enabled) } else { words }
    }

    private var words: some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(title)
            if let detail, !detail.isEmpty {
                Text(detail)
                    .font(.subheadline)
                    .foregroundStyle(detailTint ?? Color.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }
}

/// Marks a row as the target of a search result: it can be scrolled to and briefly tints when
/// a search opens it.
private struct SettingAnchor: ViewModifier {
    let entry: SettingsSearchEntry?
    @EnvironmentObject private var navigator: SettingsNavigator

    func body(content: Content) -> some View {
        if let entry {
            content
                .background(
                    RoundedRectangle(cornerRadius: 7, style: .continuous)
                        .fill(Color.accentColor.opacity(navigator.highlightedID == entry.id ? 0.16 : 0))
                        .padding(.horizontal, -8)
                        .padding(.vertical, -5)
                        .allowsHitTesting(false)
                )
                .id(entry.id)
        } else {
            content
        }
    }
}

extension View {
    func settingAnchor(_ entry: SettingsSearchEntry?) -> some View {
        modifier(SettingAnchor(entry: entry))
    }
}

/// A switch row.
struct SettingsToggle: View {
    let title: String
    var detail: String? = nil
    var detailTint: Color? = nil
    @Binding var isOn: Bool
    var entry: SettingsSearchEntry? = nil

    var body: some View {
        Toggle(isOn: $isOn) {
            SettingLabel(title: title, detail: detail, detailTint: detailTint)
        }
        .toggleStyle(BensonSwitchStyle())
        .settingAnchor(entry)
    }
}

/// A switch row with an extra control (a download button, a field) just before the switch, so
/// the switch stays at the trailing edge like every other row.
struct SettingsToggleWithAccessory<Accessory: View>: View {
    let title: String
    var detail: String? = nil
    var detailTint: Color? = nil
    @Binding var isOn: Bool
    var isToggleEnabled: Bool = true
    var entry: SettingsSearchEntry? = nil
    @ViewBuilder var accessory: () -> Accessory

    var body: some View {
        LabeledContent {
            HStack(spacing: 10) {
                accessory()
                Toggle(title, isOn: $isOn)
                    .toggleStyle(BensonSwitchStyle())
                    .labelsHidden()
                    .disabled(!isToggleEnabled)
                    .accessibilityLabel(title)
                    .accessibilityHint(detail ?? "")
            }
        } label: {
            SettingLabel(title: title, detail: detail, detailTint: detailTint)
                .opacity(isToggleEnabled ? 1 : 0.6)
        }
        .settingAnchor(entry)
    }
}

/// A row with any trailing control (buttons, a field, a status).
struct SettingsRow<Trailing: View>: View {
    let title: String
    var detail: String? = nil
    var detailTint: Color? = nil
    var entry: SettingsSearchEntry? = nil
    @ViewBuilder var trailing: () -> Trailing

    var body: some View {
        LabeledContent {
            HStack(spacing: 8) {
                trailing()
            }
        } label: {
            SettingLabel(title: title, detail: detail, detailTint: detailTint)
        }
        .settingAnchor(entry)
    }
}

/// A one-line message inside a section (a warning, a status, a hint).
struct SettingsNote: View {
    let text: String
    var systemImage: String? = nil
    var tint: Color = .secondary

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            if let systemImage {
                Image(systemName: systemImage)
                    .foregroundStyle(tint)
                    .accessibilityHidden(true)
            }
            Text(text)
                .foregroundStyle(tint == .secondary ? Color.secondary : Color.primary)
                .fixedSize(horizontal: false, vertical: true)
                .textSelection(.enabled)
        }
        .font(.subheadline)
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .combine)
    }
}

/// A small capsule status, such as "Allowed" or "Installed".
struct SettingsStatusBadge: View {
    let text: String
    var systemImage: String? = nil
    var tint: Color = .green

    var body: some View {
        HStack(spacing: 4) {
            if let systemImage {
                Image(systemName: systemImage)
                    .font(.system(size: 10.5, weight: .semibold))
            }
            Text(text)
                .font(.system(size: 11.5, weight: .medium))
        }
        .foregroundStyle(tint)
        .padding(.horizontal, 8)
        .padding(.vertical, 3)
        .background(Capsule().fill(tint.opacity(0.13)))
        .accessibilityElement(children: .combine)
    }
}

/// The name of the page and one line about it. Behind a card also the way back to the cards, and on a feature's own page its icon.
struct SettingsPageHeader: View {
    let title: String, summary: String
    var icon: String?
    /// The page this one was opened from.
    var back: SettingsPage?
    @EnvironmentObject private var navigator: SettingsNavigator

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            if let back {
                Button { navigator.show(back) } label: {
                    Label(back.title, systemImage: "chevron.left").font(.system(size: 12.5, weight: .medium)).contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .foregroundStyle(.tint)
                .keyboardShortcut("[", modifiers: .command)
                .accessibilityLabel("Back to \(back.title)")
            }
            HStack(spacing: 13) {
                if let icon { SettingsIcon(id: icon, size: 44) }
                VStack(alignment: .leading, spacing: 3) {
                    Text(title)
                        .font(.system(size: 22, weight: .bold))
                        .foregroundStyle(Color.primary)
                    if !summary.isEmpty {
                        Text(summary)
                            .font(.system(size: 13))
                            .foregroundStyle(Color.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
            }
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(.isHeader)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}

/// Rows in groups, for what stands behind a card: a feature's own page, and Advanced. The words at the top are in the same
/// column and scroll with the rows.
struct SettingsForm<Content: View>: View {
    let page: SettingsPage
    /// Set on the page of one feature.
    var feature: SettingsFeature?
    var isAdvanced = false
    @ViewBuilder var content: () -> Content

    private var title: String { feature?.title ?? (isAdvanced ? "Advanced" : page.title) }

    var body: some View {
        ScrollViewReader { proxy in
            Form {
                Section {} header: {
                    SettingsPageHeader(title: title, summary: feature?.summary ?? (isAdvanced ? page.advanced : page.summary),
                                       icon: feature?.id, back: feature != nil ? .features : isAdvanced ? page : nil)
                        .textCase(nil)
                }
                content()
            }
            .formStyle(.grouped)
            .scrollsToSetting(proxy) { $0.page == page && $0.feature == feature && $0.isAdvanced == isAdvanced }
        }
        .navigationTitle(title)
    }
}

/// A key field that shows "Saved in Keychain" once a key is stored. Save and Remove run the
/// caller's Keychain code unchanged.
struct SettingsKeyRow<Field: Hashable>: View {
    let title: String
    var detail: String? = nil
    var detailTint: Color? = nil
    let placeholder: String
    let isSaved: Bool
    @Binding var input: String
    var focus: FocusState<Field?>.Binding
    let field: Field
    var entry: SettingsSearchEntry? = nil
    let onSave: () -> Void
    let onClear: () -> Void

    var body: some View {
        LabeledContent {
            HStack(spacing: 8) {
                if isSaved && input.isEmpty {
                    Label("Saved in Keychain", systemImage: "checkmark.circle.fill")
                        .labelStyle(SavedKeyLabelStyle())
                    Button("Remove", role: .destructive, action: onClear)
                        .accessibilityLabel("Remove \(title)")
                } else {
                    SecureField(title, text: $input, prompt: Text(placeholder))
                        .textFieldStyle(.roundedBorder)
                        .labelsHidden()
                        .multilineTextAlignment(.leading)
                        .autocorrectionDisabled()
                        .frame(minWidth: 170, idealWidth: 230, maxWidth: 260)
                        .focused(focus, equals: field)
                        .onSubmit(onSave)
                        .accessibilityLabel(title)
                    Button("Save", action: onSave)
                        .disabled(input.trimmingCharacters(in: .whitespaces).isEmpty)
                        .accessibilityLabel("Save \(title)")
                }
            }
        } label: {
            SettingLabel(title: title, detail: detail, detailTint: detailTint)
        }
        .settingAnchor(entry)
    }
}

private struct SavedKeyLabelStyle: LabelStyle {
    func makeBody(configuration: Configuration) -> some View {
        HStack(spacing: 5) {
            configuration.icon
                .foregroundStyle(.green)
            configuration.title
                .foregroundStyle(.secondary)
        }
    }
}

/// A tinted notice with an optional button, used for banners in the menu bar panel and on pages.
struct SettingsBanner: View {
    let systemImage: String
    var tint: Color = .orange
    var title: String? = nil
    let text: String
    var buttonTitle: String? = nil
    var prominent: Bool = false
    var action: (() -> Void)? = nil

    var body: some View {
        HStack(alignment: title == nil ? .center : .top, spacing: 9) {
            Image(systemName: systemImage)
                .font(.system(size: 13, weight: .semibold))
                .foregroundStyle(tint)
                .frame(width: 16)
                .padding(.top, title == nil ? 0 : 1)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                if let title {
                    Text(title)
                        .font(.system(size: 12.5, weight: .semibold))
                }
                Text(text)
                    .font(.system(size: 11.5))
                    .foregroundStyle(title == nil ? Color.primary : Color.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .textSelection(.enabled)
            Spacer(minLength: 4)
            if let buttonTitle, let action {
                if prominent {
                    Button(buttonTitle, action: action)
                        .buttonStyle(.borderedProminent)
                        .controlSize(.small)
                } else {
                    Button(buttonTitle, action: action)
                        .controlSize(.small)
                }
            }
        }
        .padding(.horizontal, 11)
        .padding(.vertical, 9)
        .background(
            RoundedRectangle(cornerRadius: 11, style: .continuous)
                .fill(tint.opacity(0.10))
        )
        .overlay(
            RoundedRectangle(cornerRadius: 11, style: .continuous)
                .strokeBorder(tint.opacity(0.22), lineWidth: 0.75)
        )
        .accessibilityElement(children: .contain)
    }
}

/// An icon tile for rows that describe a thing (a permission, a model).
struct SettingsRowIcon: View {
    let symbol: String
    var tint: Color = .accentColor

    var body: some View {
        Image(systemName: symbol)
            .font(.system(size: 13, weight: .medium))
            .foregroundStyle(tint)
            .frame(width: 28, height: 28)
            .background(
                RoundedRectangle(cornerRadius: 7, style: .continuous)
                    .fill(tint.opacity(0.13))
            )
            .accessibilityHidden(true)
    }
}

/// The words under a section. Without the frame, a form puts a second line at the right.
struct SettingsFooter: View {
    private let text: String
    init(_ text: String) { self.text = text }

    var body: some View {
        Text(text)
            .foregroundStyle(.secondary)
            .multilineTextAlignment(.leading)
            .textSelection(.enabled)
            .frame(maxWidth: .infinity, alignment: .leading)
    }
}
