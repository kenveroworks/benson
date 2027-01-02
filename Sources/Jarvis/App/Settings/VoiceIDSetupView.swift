import SwiftUI

/// Recording a voice for Voice ID, one sentence at a time. Each recording lasts until the person says they are done.
@MainActor
final class VoiceIDSetup: ObservableObject, Identifiable {
    enum Step: Equatable {
        case recording, checking, finished
        case problem(String)
    }

    /// What the setup needs from the microphone and the saved voice.
    struct Tools {
        var begin: @MainActor () -> Bool
        var end: @MainActor () -> Void
        var cursor: @MainActor () -> Int64
        var audio: @MainActor (Int64) -> [Int16]
        var startOver: @MainActor () -> Void
        var forgetUnfinished: @MainActor () -> Void
        var count: @MainActor () -> Int
        var keep: @MainActor ([Int16]) async -> SpeakerVerifierController.RecordingResult
        var finished: @MainActor () -> Void
    }

    static let barCount = 32

    @Published private(set) var step: Step = .recording
    @Published private(set) var count = 0
    @Published private(set) var levels = [Double](repeating: 0, count: VoiceIDSetup.barCount)

    let wakePhrase: String
    private let tools: Tools
    private let isNew: Bool
    private var startCursor: Int64 = 0
    private var meter: Task<Void, Never>?
    private var isClosed = false

    /// `adding`: one more recording for a voice that is already set up.
    init(wakePhrase: String, adding: Bool, tools: Tools) {
        self.wakePhrase = wakePhrase
        self.tools = tools
        isNew = !adding
        if !adding { tools.startOver() }
        count = tools.count()
    }

    var needed: Int { SpeakerVerifierController.requiredEnrollmentPhrases }
    var most: Int { SpeakerVerifierController.mostRecordings }
    var isExtra: Bool { count >= needed }
    var sentence: String { VoiceIDRecording.sentence(count, wakePhrase: wakePhrase) }
    var hint: String { VoiceIDRecording.hint(count) }
    var progress: String { isExtra ? "\(count + 1) of up to \(most)" : "\(count + 1) of \(needed)" }

    func record() {
        guard !isClosed, meter == nil else { return }
        guard tools.begin() else {
            step = .problem("\(AssistantName.current) can\u{2019}t hear you. Turn on listening and allow the microphone, then try again.")
            return
        }
        levels = [Double](repeating: 0, count: Self.barCount)
        startCursor = tools.cursor()
        step = .recording
        meter = Task { [weak self] in
            let started = ProcessInfo.processInfo.systemUptime
            while !Task.isCancelled {
                try? await Task.sleep(for: .milliseconds(60))
                guard !Task.isCancelled, let self else { return }
                let now = self.tools.cursor()
                self.levels = self.levels.dropFirst() + [VoiceIDRecording.level(self.tools.audio(max(self.startCursor, now - 960)))]
                if ProcessInfo.processInfo.systemUptime - started > VoiceIDRecording.longestSeconds {
                    // This task is the meter that `said` stops, so the check runs on its own.
                    Task { await self.said() }
                    return
                }
            }
        }
    }

    /// "I've said it."
    func said() async {
        guard step == .recording, meter != nil else { return }
        stopMeter()
        step = .checking
        let recorded = tools.audio(startCursor)
        tools.end()
        guard let speech = VoiceIDRecording.speech(in: recorded) else {
            step = .problem("I didn\u{2019}t hear enough of that. Read the whole sentence, then press the button.")
            return
        }
        let result = await tools.keep(speech)
        guard !isClosed else { return tools.forgetUnfinished() }
        switch result {
        case .kept(let total):
            count = total
            if total < needed {
                record()
            } else {
                step = .finished
                if total == needed, isNew { tools.finished() }
            }
        case .differentVoice:
            step = .problem("That didn\u{2019}t sound like you. Check that nobody else is talking, then try again.")
        case .failed:
            step = .problem("That recording could not be saved. Try again.")
        }
    }

    /// The window closed, at any point. A voice that was already set up stays as it was.
    func close() {
        guard !isClosed else { return }
        isClosed = true
        let wasRecording = meter != nil
        stopMeter()
        if wasRecording { tools.end() }
        // While a recording is being checked, `said` forgets it afterwards.
        if step != .checking { tools.forgetUnfinished() }
    }

    private func stopMeter() {
        meter?.cancel()
        meter = nil
    }
}

struct VoiceIDSetupView: View {
    @ObservedObject var setup: VoiceIDSetup
    let onClose: () -> Void

    var body: some View {
        VStack(spacing: 18) {
            if setup.step == .finished { finished } else { reading }
        }
        .padding(24)
        .frame(width: 440)
        .onReceive(NotificationCenter.default.publisher(for: .bensonSettingsWindowClosed)) { _ in onClose() }
        .onDisappear { setup.close() }
    }

    private var reading: some View {
        Group {
            VStack(spacing: 4) {
                Text(setup.isExtra ? "Add a recording" : "Set up Voice ID").font(.headline)
                Text(setup.progress).font(.subheadline).foregroundStyle(.secondary)
            }
            Text("\u{201C}\(setup.sentence)\u{201D}")
                .font(.title2.weight(.medium))
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
                .frame(maxWidth: .infinity, minHeight: 64)
            meter
            Group {
                if case .problem(let message) = setup.step {
                    Text(message).foregroundStyle(.orange)
                } else {
                    Text(setup.step == .checking ? "Got it\u{2026}" : setup.hint).foregroundStyle(.secondary)
                }
            }
            .font(.callout)
            .multilineTextAlignment(.center)
            .fixedSize(horizontal: false, vertical: true)
            .frame(minHeight: 34, alignment: .top)
            HStack {
                Button("Cancel", role: .cancel, action: onClose).keyboardShortcut(.cancelAction)
                Spacer()
                if case .problem = setup.step {
                    Button("Try Again") { setup.record() }.keyboardShortcut(.defaultAction)
                } else {
                    Button("I\u{2019}ve Said It") { Task { await setup.said() } }
                        .keyboardShortcut(.defaultAction)
                        .disabled(setup.step != .recording)
                }
            }
            .controlSize(.large)
        }
    }

    private var meter: some View {
        HStack(spacing: 3) {
            ForEach(Array(setup.levels.enumerated()), id: \.offset) { _, level in
                Capsule().frame(width: 4, height: 4 + 36 * level)
            }
        }
        .foregroundStyle(setup.step == .recording ? Color.accentColor : Color.secondary.opacity(0.4))
        .frame(height: 40)
        .animation(.linear(duration: 0.06), value: setup.levels)
        .accessibilityElement()
        .accessibilityLabel(setup.step == .recording ? "Recording" : "Not recording")
    }

    private var finished: some View {
        Group {
            Image(systemName: "checkmark.circle.fill").font(.system(size: 40)).foregroundStyle(.green)
            VStack(spacing: 6) {
                Text("\(AssistantName.current) knows your voice").font(.headline)
                Text(setup.count < setup.most
                    ? "\(setup.count) of up to \(setup.most) recordings. A few more help, most of all when they sound different."
                    : "All \(setup.most) recordings are done.")
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                if setup.count < setup.most {
                    Button("Add Another") { setup.record() }
                    Spacer()
                }
                Button("Done", action: onClose).keyboardShortcut(.defaultAction)
            }
            .controlSize(.large)
        }
    }
}
