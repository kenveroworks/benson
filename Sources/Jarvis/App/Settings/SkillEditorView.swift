import SwiftUI

/// Writing a skill by hand: its name and its steps, which can be added, changed, moved and removed.
struct SkillEditorView: View {
    private let store: SkillStore
    private let onClose: () -> Void
    @State private var draft: SkillDraft
    @State private var problem: SkillDraft.Problem?
    @FocusState private var focus: Focus?

    private enum Focus: Hashable {
        case name
        case step(UUID)
    }

    init(_ draft: SkillDraft, store: SkillStore = .shared, onClose: @escaping () -> Void) {
        self.store = store
        self.onClose = onClose
        _draft = State(initialValue: draft)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(draft.id == nil ? "New Skill" : "Edit Skill").font(.headline)
            HStack(spacing: 10) {
                Text("Name")
                TextField("Name", text: $draft.name, prompt: Text("Morning setup"))
                    .labelsHidden()
                    .textFieldStyle(.roundedBorder)
                    .focused($focus, equals: .name)
            }
            steps
            HStack(alignment: .firstTextBaseline) {
                Menu("Add Step") {
                    ForEach(SkillDraft.Kind.choices, id: \.self) { kind in
                        Button(kind.title) { add(kind) }
                    }
                }
                .fixedSize()
                .disabled(draft.isFull)
                Spacer(minLength: 16)
                Text("Steps in your words use your AI model. The others run by themselves.")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.trailing)
                    .fixedSize(horizontal: false, vertical: true)
            }
            if let problem { SettingsNote(text: problem.text, systemImage: "exclamationmark.triangle", tint: .orange) }
            HStack {
                Spacer()
                Button("Cancel", role: .cancel, action: onClose).keyboardShortcut(.cancelAction)
                Button("Save", action: save).keyboardShortcut(.defaultAction)
            }
            .controlSize(.large)
        }
        .padding(20)
        .frame(width: 580)
        .onAppear { focus = draft.id == nil ? .name : nil }
        .onChange(of: draft) { _, _ in problem = nil }
        .onReceive(NotificationCenter.default.publisher(for: .bensonSettingsWindowClosed)) { _ in onClose() }
    }

    private var steps: some View {
        let elsewhere = draft.elsewhere(browser: Self.browser, appName: Self.realName)
        return ScrollViewReader { proxy in
            List {
                ForEach($draft.steps) { $step in
                    row($step, number: (draft.steps.firstIndex { $0.id == step.id } ?? 0) + 1, app: elsewhere[step.id])
                }
                .onMove { draft.steps.move(fromOffsets: $0, toOffset: $1) }
            }
            .listStyle(.bordered)
            .alternatingRowBackgrounds(.disabled)
            .frame(height: min(400, max(130, CGFloat(draft.steps.count) * 40 + 24)))
            .overlay {
                if draft.steps.isEmpty { Text("No steps yet").foregroundStyle(.secondary) }
            }
            .onChange(of: focus) { _, now in
                if case .step(let id) = now { withAnimation { proxy.scrollTo(id) } }
            }
        }
    }

    private func row(_ step: Binding<SkillDraft.Step>, number: Int, app: String?) -> some View {
        let value = step.wrappedValue
        return HStack(alignment: .firstTextBaseline, spacing: 8) {
            Text("\(number)")
                .monospacedDigit()
                .foregroundStyle(problem?.step == value.id ? Color.orange : Color.secondary)
                .frame(width: 20, alignment: .trailing)
            if value.kind == .fixed, let saved = value.saved {
                Text(SkillText.describe(saved))
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: .infinity, alignment: .leading)
            } else {
                kindPicker(step)
                if value.kind.hasText {
                    TextField(value.kind.title, text: step.text, prompt: Text(prompt(value)), axis: value.kind.isLong ? .vertical : .horizontal)
                        .labelsHidden()
                        .textFieldStyle(.roundedBorder)
                        .lineLimit(value.kind.isLong ? 1...4 : 1...1)
                        .focused($focus, equals: .step(value.id))
                        .accessibilityLabel("Step \(number), \(value.kind.title)")
                }
                if value.kind == .openSite || value.kind == .arrange { placePicker(step) }
                if value.kind == .arrange { Spacer(minLength: 0) }
            }
            if let app {
                Text("in \(app)").font(.subheadline).foregroundStyle(.secondary).lineLimit(1).fixedSize()
            }
            Button { remove(value.id) } label: { Image(systemName: "minus.circle") }
                .buttonStyle(.borderless)
                .help("Remove this step")
                .accessibilityLabel("Remove step \(number)")
            Image(systemName: "line.3.horizontal")
                .foregroundStyle(.tertiary)
                .help("Drag to move this step")
                .accessibilityHidden(true)
        }
        .padding(.vertical, 3)
        .contextMenu {
            Button("Move Up") { draft.move(value.id, by: -1) }.disabled(number == 1)
            Button("Move Down") { draft.move(value.id, by: 1) }.disabled(number == draft.steps.count)
            Divider()
            Button("Remove", role: .destructive) { remove(value.id) }
        }
        .accessibilityAction(named: "Move up") { draft.move(value.id, by: -1) }
        .accessibilityAction(named: "Move down") { draft.move(value.id, by: 1) }
    }

    private func kindPicker(_ step: Binding<SkillDraft.Step>) -> some View {
        let own = step.wrappedValue.savedKind
        let kinds = SkillDraft.Kind.choices + [own, step.wrappedValue.kind].compactMap { $0 }
            .reduce(into: []) { if !SkillDraft.Kind.choices.contains($1), $1 != .fixed, !$0.contains($1) { $0.append($1) } }
        return Picker("What to do", selection: Binding(get: { step.wrappedValue.kind }, set: { step.wrappedValue.become($0) })) {
            ForEach(kinds, id: \.self) { Text($0.title).tag($0) }
        }
        .labelsHidden()
        .frame(width: 142)
    }

    private func placePicker(_ step: Binding<SkillDraft.Step>) -> some View {
        let isSite = step.wrappedValue.kind == .openSite
        return Picker("Where", selection: step.place) {
            if isSite { Text("in a tab").tag(SkillDraft.Place.tab) }
            Text(isSite ? "own window, left" : "on the left").tag(SkillDraft.Place.left)
            Text(isSite ? "own window, right" : "on the right").tag(SkillDraft.Place.right)
            Text(isSite ? "own window, full" : "across the screen").tag(SkillDraft.Place.full)
        }
        .labelsHidden()
        .fixedSize()
    }

    /// For a step Benson could not repeat, the empty field says why.
    private func prompt(_ step: SkillDraft.Step) -> String {
        guard step.kind == .words, let why = step.saved?.note else { return step.kind.example }
        return "Say what to do here: \(why)"
    }

    // MARK: - Changing

    private func add(_ kind: SkillDraft.Kind) {
        let step = SkillDraft.Step(kind)
        draft.steps.append(step)
        // The row has to be there before it can take the keyboard.
        DispatchQueue.main.async { focus = .step(step.id) }
    }

    private func remove(_ id: UUID) { draft.steps.removeAll { $0.id == id } }

    private func save() {
        let name = draft.name.trimmingCharacters(in: .whitespacesAndNewlines)
        func wrongName(_ text: String) {
            problem = .init(step: nil, text: text)
            focus = .name
        }
        guard !name.isEmpty else { return wrongName("Give it a name. You say it to run the skill.") }
        let was = draft.id.flatMap { id in store.allSkills().first { $0.id == id }?.name }
        if was.map(SkillStore.normalizeName) != SkillStore.normalizeName(name),
           let found = SkillNamePolicy.problem(
               with: name, wakeWord: AppState.shared.wakeWord, shortcutTriggers: JarvisShortcutStore.shared.allShortcuts().map(\.trigger)
           ) {
            return wrongName(found.message(for: name))
        }
        switch draft.built(browser: Self.browser, appName: Self.realName, hasApp: Self.hasApp) {
        case .failure(let found):
            problem = found
            if let id = found.step { focus = .step(id) }
        case .success(let steps):
            switch store.keep(id: draft.id, name: name, steps: steps) {
            case .saved: onClose()
            case .nameTaken: wrongName("You already have a skill with that name.")
            case .full: problem = .init(step: nil, text: "You have \(SkillStore.maxSkills) skills, the most there can be. Delete one first.")
            case .failed: problem = .init(step: nil, text: "This could not be saved. Try again.")
            }
        }
    }

    // MARK: - This Mac

    private static var browser: String { SystemToolsEngine.preferredBrowserName() }

    /// "vs code" as the app calls itself, so its steps are recognised when it is in front.
    private static func realName(_ said: String) -> String {
        let name = JarvisOrchestrator.canonicalAppName(said)
        return SystemToolsEngine.resolveTrustedAppURL(named: name).map { $0.deletingPathExtension().lastPathComponent } ?? name
    }

    private static func hasApp(_ name: String) -> Bool {
        DesktopCommand.isDesktopTarget(name) || SystemToolsEngine.resolveTrustedAppURL(named: name) != nil
    }
}
