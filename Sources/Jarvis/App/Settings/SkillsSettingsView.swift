import SwiftUI

/// The Skills page: what a skill is, and every saved one.
struct SkillsSettingsPage: View {
    @ObservedObject var appState: AppState

    var body: some View {
        SettingsForm(page: .skills) {
            SkillsSettingsView(isOn: $appState.usesSkills, suggests: $appState.suggestsSkills)
        }
    }
}

/// Every saved skill with its steps in plain words, and a way to make, change and delete them, or let one start by itself.
struct SkillsSettingsView: View {
    @Binding private var isOn: Bool
    @Binding private var suggests: Bool
    private let store: SkillStore
    @State private var skills: [BensonSkill]
    @State private var open: Set<UUID>
    @State private var editing: Editing?

    private struct Editing: Identifiable {
        let id = UUID()
        let draft: SkillDraft
    }

    init(isOn: Binding<Bool> = .constant(true), suggests: Binding<Bool> = .constant(false), store: SkillStore = .shared, open: Set<UUID> = []) {
        _isOn = isOn
        _suggests = suggests
        self.store = store
        _skills = State(initialValue: store.allSkills())
        _open = State(initialValue: open)
    }

    @ViewBuilder var body: some View {
        Section {
            SettingsToggle(title: "Use skills", detail: detail, isOn: $isOn, entry: SettingsIndex.skills)
                // Here because this row is always there: a skill made while the page is open shows up at once.
                .onReceive(NotificationCenter.default.publisher(for: SkillStore.didChange)) { _ in reload() }
                .sheet(item: $editing) { now in
                    SkillEditorView(now.draft, store: store) {
                        editing = nil
                        reload()
                    }
                }
            SettingsToggle(
                title: "Suggest skills",
                detail: "Once you\u{2019}ve done the same thing three times, \(AssistantName.current) asks if it should be a skill.",
                isOn: $suggests,
                entry: SettingsIndex.suggestsSkills
            )
            .disabled(!isOn)
        }
        if isOn {
            Section {
                if skills.isEmpty {
                    SettingLabel(title: "No skills yet", detail: "Make one here, or by talking to \(AssistantName.current).")
                }
                ForEach(skills) { skill in
                    SkillSettingsRow(
                        skill: skill, store: store, isOpen: binding(for: skill.id), onEdit: { editing = Editing(draft: SkillDraft(skill)) }, onChange: reload
                    )
                }
                HStack {
                    Spacer()
                    Button("New Skill\u{2026}") { editing = Editing(draft: SkillDraft()) }
                }
            } header: {
                Text("Your skills")
            } footer: {
                if !skills.isEmpty {
                    Text("Say a skill\u{2019}s name to run it, or say what to change. Skills stay on your Mac, and risky steps still ask you first.")
                        .foregroundStyle(.secondary)
                }
            }
            Section("Or make one by talking") {
                SettingLabel(
                    title: "Describe it",
                    detail: "\u{201C}Make a skill called morning setup. Open Slack on the left and my calendar on the right.\u{201D}"
                )
                SettingLabel(title: "Or show it once", detail: "Do the task by voice, then say \u{201C}save that as a skill called morning setup\u{201D}.")
            }
        }
    }

    private var detail: String {
        guard isOn else {
            return skills.isEmpty ? "Off. No task is kept or saved." : "Off. Your saved skills are kept, but none of them runs."
        }
        return "A few steps under one name. Say the name and \(AssistantName.current) does them all."
    }

    private func reload() { skills = store.allSkills() }

    private func binding(for id: UUID) -> Binding<Bool> {
        Binding(get: { open.contains(id) }, set: { if $0 { open.insert(id) } else { open.remove(id) } })
    }
}

private struct SkillSettingsRow: View {
    let skill: BensonSkill
    let store: SkillStore
    @Binding var isOpen: Bool
    let onEdit: () -> Void
    let onChange: () -> Void

    @State private var asksToDelete = false
    /// Lines the controls up with the name beside the disclosure arrow.
    private static let indent: CGFloat = 11.5

    var body: some View {
        DisclosureGroup(isExpanded: $isOpen) {
            VStack(alignment: .leading, spacing: 6) {
                ForEach(Array(skill.steps.enumerated()), id: \.offset) { index, step in
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        Text("\(index + 1)")
                            .monospacedDigit()
                            .foregroundStyle(.tertiary)
                            .frame(minWidth: 18, alignment: .trailing)
                        Text(SkillText.describe(step))
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    .accessibilityElement(children: .combine)
                }
            }
            .font(.subheadline)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.vertical, 2)

            SettingsToggle(
                title: "Start by itself",
                detail: "Also runs when what you say is close to its name. Off means only when you ask for it by name.",
                isOn: Binding(get: { skill.useAutomatically }, set: { store.setUseAutomatically(name: skill.name, enabled: $0); onChange() })
            )
            .padding(.leading, Self.indent)

            HStack(spacing: 8) {
                Spacer()
                Button("Edit\u{2026}", action: onEdit)
                Button("Delete\u{2026}", role: .destructive) { asksToDelete = true }
            }
        } label: {
            SettingLabel(title: skill.name, detail: detail, detailTint: skill.flaggedNeedsReview ? .orange : nil)
                .accessibilityElement(children: .combine)
        }
        .confirmationDialog("Delete \u{201C}\(skill.name)\u{201D}?", isPresented: $asksToDelete) {
            Button("Delete", role: .destructive) {
                store.deleteSkill(name: skill.name)
                onChange()
            }
        } message: {
            Text("This can\u{2019}t be undone.")
        }
    }

    private var detail: String {
        var parts = [skill.steps.count == 1 ? "1 step" : "\(skill.steps.count) steps"]
        if skill.lookSteps > 0 { parts.append("looks at the screen for \(skill.lookSteps == 1 ? "one" : "\(skill.lookSteps)") of them") }
        if skill.useAutomatically { parts.append("starts by itself") }
        if skill.flaggedNeedsReview { parts.append("needed help the last few times, so check its steps") }
        return parts.joined(separator: ", ")
    }
}
