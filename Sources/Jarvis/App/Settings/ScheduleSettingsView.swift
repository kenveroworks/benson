import SwiftUI

/// The list of reminders and timed commands, with a way to add, change, pause, run and delete them.
struct ScheduleSettingsView: View {
    private let scheduler: LocalScheduler
    @State private var items: [ScheduledItem]
    @State private var editing: ScheduleDraft?

    init(scheduler: LocalScheduler = .shared) {
        self.scheduler = scheduler
        _items = State(initialValue: scheduler.items)
    }

    var body: some View {
        Section {
            if items.isEmpty { SettingLabel(title: "Nothing planned", detail: "Make one here, or just say it to \(AssistantName.current).") }
            ForEach(items) { row($0) }
            HStack {
                Spacer()
                Button("New\u{2026}") { editing = ScheduleDraft() }
                    .disabled(items.count >= LocalScheduler.maxPending)
            }
            // Here because this row is always there.
            .onReceive(NotificationCenter.default.publisher(for: LocalScheduler.didChange)) { _ in items = scheduler.items }
            .sheet(item: $editing) { draft in
                ScheduleEditorView(draft, scheduler: scheduler) { editing = nil }
            }
        } header: {
            Text("Timed commands and reminders").settingAnchor(SettingsIndex.timedCommands)
        } footer: {
            SettingsFooter("They run while \(AssistantName.current) is open and your Mac is awake and unlocked. Risky steps still ask you first.")
                .foregroundStyle(.secondary)
        }
        Section("Or say it") {
            SettingLabel(title: "Once", detail: "\u{201C}At 5, get my workspace ready and open X on the left.\u{201D}")
            SettingLabel(title: "Again and again", detail: "\u{201C}Every weekday at 9, run morning setup.\u{201D}")
            SettingLabel(title: "A reminder", detail: "\u{201C}Remind me in 20 minutes to call back.\u{201D}")
        }
    }

    private func row(_ item: ScheduledItem) -> some View {
        SettingsRow(title: item.label, detail: Self.detail(item)) {
            Toggle("On", isOn: Binding(get: { !item.isPaused }, set: { scheduler.setPaused(!$0, id: item.id) }))
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.small)
                .accessibilityLabel("\(item.label) is on")
            Menu {
                Button("Edit\u{2026}") { editing = ScheduleDraft(item) }
                Button("Run Now") { JarvisOrchestrator.shared.scheduledItemIsDue(item, late: 0) }
                Divider()
                Button("Delete", role: .destructive) { scheduler.cancel(id: item.id) }
            } label: {
                Image(systemName: "ellipsis")
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.hidden)
            .fixedSize()
            .accessibilityLabel("More for \(item.label)")
        }
    }

    static func detail(_ item: ScheduledItem, now: Date = Date()) -> String {
        let when = item.when(now: now)
        let said = item.command.isEmpty ? "Reminder, \(when)" : when.prefix(1).uppercased() + when.dropFirst()
        return item.isPaused ? "Off. \(said)" : said
    }
}

/// One reminder or timed command while it is written in Settings.
struct ScheduleDraft: Equatable, Identifiable {
    enum Often: String, CaseIterable, Identifiable {
        case once, daily, weekdays, weekends, days, interval

        var id: String { rawValue }
        var title: String {
            switch self {
            case .once: return "Once"
            case .daily: return "Every day"
            case .weekdays: return "Weekdays"
            case .weekends: return "Weekends"
            case .days: return "Days you choose"
            case .interval: return "Every few minutes or hours"
            }
        }
    }

    enum Problem: Equatable {
        case nothingToDo, isPast, noDays, tooMany

        var text: String {
            switch self {
            case .nothingToDo: return "Write what \(AssistantName.current) should do or remind you of."
            case .isPast: return "Choose a time that is still to come."
            case .noDays: return "Choose at least one day."
            case .tooMany: return "There are \(LocalScheduler.maxPending) already. Delete one first."
            }
        }
    }

    static let intervals = [5, 10, 15, 30, 60, 120, 180, 240, 360, 720]

    let id = UUID()
    private(set) var item: ScheduledItem?
    var isReminder = false
    var text = ""
    var date: Date
    var often: Often = .once
    /// 1 is Sunday.
    var days: Set<Int> = [2]
    var minutes = 60

    init(now: Date = Date(), calendar: Calendar = .current) {
        date = calendar.nextDate(after: now, matching: DateComponents(minute: 0), matchingPolicy: .nextTime) ?? now
    }

    init(_ item: ScheduledItem) {
        self.item = item
        isReminder = item.command.isEmpty
        text = item.command.isEmpty ? item.label : item.command
        date = item.fireAt
        switch item.repeats {
        case nil: often = .once
        case .every(let seconds):
            often = .interval
            minutes = seconds / 60
        case .days(let chosen, _, _):
            days = Set(chosen)
            often = days == Set(1...7) ? .daily : days == [2, 3, 4, 5, 6] ? .weekdays : days == [1, 7] ? .weekends : .days
        }
    }

    /// What the menu offers, with a time that was said and is none of these.
    var offeredMinutes: [Int] { Self.intervals.contains(minutes) ? Self.intervals : (Self.intervals + [minutes]).sorted() }

    private var words: String { text.trimmingCharacters(in: .whitespacesAndNewlines) }

    func problem(now: Date = Date()) -> Problem? {
        if words.isEmpty { return .nothingToDo }
        if often == .once, date.timeIntervalSince(now) < LocalScheduler.minDelaySeconds { return .isPast }
        if often == .days, days.isEmpty { return .noDays }
        return nil
    }

    /// The finished one. Its name stays unless the words changed.
    @MainActor
    func made(now: Date = Date(), calendar: Calendar = .current, skills: SkillStore = .shared) -> ScheduledItem {
        let clock = calendar.dateComponents([.hour, .minute], from: date)
        func on(_ days: Set<Int>) -> ScheduleRepeat { .days(days.sorted(), hour: clock.hour ?? 0, minute: clock.minute ?? 0) }
        let repeats: ScheduleRepeat?
        switch often {
        case .once: repeats = nil
        case .daily: repeats = on(Set(1...7))
        case .weekdays: repeats = on([2, 3, 4, 5, 6])
        case .weekends: repeats = on([1, 7])
        case .days: repeats = on(days)
        case .interval: repeats = .every(seconds: minutes * 60)
        }
        let isSameText = item.map { ($0.command.isEmpty ? $0.label : $0.command) == words && $0.command.isEmpty == isReminder } ?? false
        let first: Date
        switch often {
        case .once: first = date
        case .interval: first = repeats == item?.repeats && date > now ? date : now.addingTimeInterval(Double(minutes) * 60)
        default: first = repeats?.next(after: now, last: now, calendar: calendar) ?? date
        }
        var made = ScheduledItem(
            id: item?.id ?? UUID(), label: isSameText ? item?.label ?? words : String(words.prefix(80)), command: isReminder ? "" : words,
            fireAt: first, repeats: repeats,
            // Written by the user, so a skill they name here starts as if they said it.
            skill: isReminder ? nil : JarvisOrchestrator.skillCall(in: words, said: [words], store: skills)
        )
        made.isPaused = item?.isPaused ?? false
        return made
    }
}

struct ScheduleEditorView: View {
    private let scheduler: LocalScheduler
    private let onClose: () -> Void
    @State private var draft: ScheduleDraft
    @State private var problem: ScheduleDraft.Problem?
    @FocusState private var isWriting: Bool

    init(_ draft: ScheduleDraft, scheduler: LocalScheduler = .shared, onClose: @escaping () -> Void) {
        self.scheduler = scheduler
        self.onClose = onClose
        _draft = State(initialValue: draft)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(draft.item == nil ? "New" : "Edit").font(.headline)
            Picker("What", selection: $draft.isReminder) {
                Text("Do something").tag(false)
                Text("Remind me").tag(true)
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            TextField("What", text: $draft.text, prompt: Text(draft.isReminder ? "Call the dentist" : "Open X on the left and Notes on the right"), axis: .vertical)
                .labelsHidden()
                .textFieldStyle(.roundedBorder)
                .lineLimit(2...5)
                .focused($isWriting)
            Grid(alignment: .leading, horizontalSpacing: 12, verticalSpacing: 12) {
                GridRow {
                    Text("Repeat").gridColumnAlignment(.trailing)
                    Picker("Repeat", selection: $draft.often) {
                        ForEach(ScheduleDraft.Often.allCases) { Text($0.title).tag($0) }
                    }
                    .labelsHidden()
                    .fixedSize()
                }
                if draft.often == .days {
                    GridRow {
                        Text("On")
                        HStack(spacing: 6) { ForEach(Self.week, id: \.self) { day($0) } }
                    }
                }
                GridRow {
                    if draft.often == .interval {
                        Text("Every")
                        Picker("Every", selection: $draft.minutes) {
                            ForEach(draft.offeredMinutes, id: \.self) { Text(LocalScheduler.describe(delay: Double($0) * 60)).tag($0) }
                        }
                        .labelsHidden()
                        .fixedSize()
                    } else {
                        Text("At")
                        DatePicker("At", selection: $draft.date, displayedComponents: draft.often == .once ? [.date, .hourAndMinute] : .hourAndMinute)
                            .labelsHidden()
                    }
                }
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
        .frame(width: 440)
        .onAppear { isWriting = draft.item == nil }
        .onChange(of: draft) { _, _ in problem = nil }
        .onReceive(NotificationCenter.default.publisher(for: .bensonSettingsWindowClosed)) { _ in onClose() }
    }

    /// The days in the order this Mac shows them.
    private static var week: [Int] {
        let first = Calendar.current.firstWeekday
        return (0..<7).map { (first - 1 + $0) % 7 + 1 }
    }

    private func day(_ number: Int) -> some View {
        Toggle(Calendar.current.shortWeekdaySymbols[number - 1], isOn: Binding(
            get: { draft.days.contains(number) },
            set: { isOn in if isOn { draft.days.insert(number) } else { draft.days.remove(number) } }
        ))
        .toggleStyle(.button)
        .controlSize(.small)
        .accessibilityLabel(Calendar.current.weekdaySymbols[number - 1])
    }

    private func save() {
        problem = draft.problem()
        guard problem == nil else { return }
        switch scheduler.change(draft.made()) {
        case .success: onClose()
        case .failure(.tooMany): problem = .tooMany
        case .failure: problem = .isPast
        }
    }
}
