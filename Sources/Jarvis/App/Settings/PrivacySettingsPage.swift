import AVFoundation
import Speech
import SwiftUI

/// What Benson may do, when it asks first and what it never looks at. Privacy Shield is always on: the list of hidden apps and
/// sites is the control people need, and bank and password manager sites are always hidden.
struct PrivacySettingsPage: View {
    @ObservedObject var appState: AppState
    @ObservedObject private var alwaysAllowed = SafetyGate.shared.alwaysAllowed
    @ObservedObject private var sendPermissions = SafetyGate.shared.sendPermissions

    @State private var isAdding = false
    @State private var newHidden = ""
    @FocusState private var isFocused: Bool

    var body: some View {
        SettingsCardPage(page: .privacy) {
            StalePermissions(appState: appState)
            CardHeading("What it can do")
            permissionCards
            CardHeading("When it asks")
            questionCards
            withoutAsking
            CardHeading("What it never looks at")
            hiddenCard
            CardGrid(minimum: 200) {
                SettingsCard(icon: "share", title: "Hide in screen shares", detail: "The others don\u{2019}t see \(AssistantName.current).", entry: SettingsIndex.stealthOnScreenShare) {
                    CardSwitch("Hide in screen shares", isOn: $appState.stealthOnScreenShare)
                        .help("Keeps the bar and drawings out of Zoom, Meet and Discord shares.")
                }
                SettingsCard(icon: "keep", title: "Remember our talks", detail: "Carries on after a restart. Kept on this Mac.", entry: SettingsIndex.remembersConversation) {
                    CardSwitch("Remember our talks", isOn: $appState.remembersConversation)
                        .help("Your last 200 requests and what \(AssistantName.current) did, as text. \u{201C}New session\u{201D} clears them.")
                }
            }
        }
    }

    // MARK: - What it can do

    private var permissionCards: some View {
        CardGrid(minimum: 158) {
            PermissionCard(icon: "mic", title: "Hear you", detail: appState.effectiveTranscriptionMode == .local ? "It stays on this Mac." : "For what you say to it.", name: "Microphone", isAllowed: appState.permissions.microphone,
                           opensSettings: [.denied, .restricted].contains(AVCaptureDevice.authorizationStatus(for: .audio)), pane: .microphone,
                           entry: SettingsIndex.micPermission) { SettingsActions.requestMicrophone(appState) }
            PermissionCard(icon: "see", title: "See your screen", detail: "Only when a task needs it.", name: "Screen Recording", isAllowed: appState.permissions.screenRecording,
                           pane: .screenRecording, entry: SettingsIndex.screenRecordingPermission) { SettingsActions.requestScreenRecording(appState) }
            PermissionCard(icon: "click", title: "Click and type", detail: appState.permissions.accessibility ? "For you, in your apps." : ControlPermission.thisMac.detail(usual: "For you, in your apps."), name: ControlPermission.thisMac.title,
                           isAllowed: appState.permissions.accessibility, pane: .accessibility, entry: SettingsIndex.accessibilityPermission) { SettingsActions.requestAccessibility(appState) }
            PermissionCard(icon: "keys", title: "Keyboard shortcuts", detail: "Esc twice, and push to talk.", name: "Input Monitoring", isAllowed: appState.permissions.inputMonitoring,
                           pane: .inputMonitoring, entry: SettingsIndex.inputMonitoringPermission) { SettingsActions.requestInputMonitoring(appState) }
            if SettingsActions.needsSpeechPermission(appState) {
                PermissionCard(icon: "voice", title: "Understand you", detail: "With Apple\u{2019}s speech recognition.", name: "Speech Recognition", isAllowed: appState.permissions.speechRecognition,
                               opensSettings: [.denied, .restricted].contains(SFSpeechRecognizer.authorizationStatus()), pane: .speechRecognition,
                               entry: SettingsIndex.speechPermission) { SettingsActions.requestSpeechRecognition(appState) }
            }
        }
    }

    // MARK: - When it asks

    private var questionCards: some View {
        CardGrid(minimum: 300) {
            HStack(spacing: 14) {
                QuestionPicture()
                VStack(alignment: .leading, spacing: 7) {
                    CardSwitch("Ask me first", isOn: $appState.requireVoiceConfirmation)
                        .help("You allow it with a click, or say \u{201C}go ahead\u{201D}. After reading a page or a message it also asks before opening a site you did not name.")
                    CardWords(title: "Ask me first", detail: "Before it sends, deletes or runs commands.")
                }
                Spacer(minLength: 0)
            }
            .settingsCard(SettingsIndex.confirmRiskyActions)
        }
    }

    /// What the user said it need not ask about any more, each with the way back.
    @ViewBuilder
    private var withoutAsking: some View {
        if !alwaysAllowed.items.isEmpty || !sendPermissions.items.isEmpty {
            VStack(alignment: .leading, spacing: 9) {
                CardWords(title: "You told it not to ask")
                ForEach(alwaysAllowed.items) { item in
                    exception(item.title, "Always") { alwaysAllowed.remove(id: item.id) }
                }
                ForEach(sendPermissions.items) { place in
                    exception("Sending in \(place.name)", place.howLong) { sendPermissions.askBeforeSending(to: place.id) }
                }
            }
            .settingsCard()
            .fixedSize(horizontal: false, vertical: true)
        }
    }

    private func exception(_ name: String, _ howLong: String, askAgain: @escaping () -> Void) -> some View {
        HStack(spacing: 8) {
            Text(name).lineLimit(1).truncationMode(.middle)
            Text(howLong).foregroundStyle(.secondary).lineLimit(1)
            Spacer(minLength: 8)
            Button(SendPermission.takeBack, action: askAgain).controlSize(.small).accessibilityLabel("Ask again: \(name)")
        }
        .font(.system(size: 12.5))
    }

    // MARK: - What it never looks at

    private var hiddenCard: some View {
        VStack(alignment: .leading, spacing: 10) {
            FlowLayout(spacing: 10) {
                ForEach(appState.excludedAppNamesList(), id: \.self) { name in
                    HiddenThing(name: name) { appState.removeExcludedApp(name) }
                }
                Button { isAdding = true } label: {
                    VStack(spacing: 5) {
                        RoundedRectangle(cornerRadius: 9, style: .continuous)
                            .strokeBorder(Color.primary.opacity(0.3), style: StrokeStyle(lineWidth: 1.3, dash: [4, 3]))
                            .overlay { Image(systemName: "plus").font(.system(size: 15, weight: .medium)) }
                            .padding(2)
                            .frame(width: 38, height: 38)
                        Text("Add\u{2026}").font(.system(size: 11.5))
                    }
                    .foregroundStyle(.secondary)
                    .frame(width: 78)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityLabel("Hide another app or website")
                .popover(isPresented: $isAdding, arrowEdge: .bottom) {
                    HStack(spacing: 7) {
                        TextField("App or website", text: $newHidden, prompt: Text("WhatsApp, or mybank.com"))
                            .textFieldStyle(.roundedBorder)
                            .labelsHidden()
                            .frame(width: 210)
                            .focused($isFocused)
                            .onSubmit(hide)
                            .accessibilityLabel("App or website to hide")
                        Button("Hide", action: hide).disabled(newHidden.trimmingCharacters(in: .whitespaces).isEmpty)
                    }
                    .padding(12)
                    .onAppear { isFocused = true }
                }
            }
            Text("Banks and password sites are hidden already. Keys, card numbers and password fields are covered before a picture of the screen leaves this Mac.")
                .font(.system(size: 12))
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        .settingsCard(SettingsIndex.hiddenApps)
        .fixedSize(horizontal: false, vertical: true)
        .help(appState.lastRedactionCount > 0 ? "\(appState.lastRedactionCount) covered in the last picture." : "")
    }

    private func hide() {
        let name = newHidden.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return }
        appState.addExcludedApp(name)
        newHidden = ""
        isAdding = false
    }
}

/// Lays chips out in rows that wrap, left to right.
struct FlowLayout: Layout {
    var spacing: CGFloat = 6

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let maxWidth = proposal.width ?? .infinity
        var x: CGFloat = 0
        var y: CGFloat = 0
        var rowHeight: CGFloat = 0
        var widest: CGFloat = 0
        for subview in subviews {
            let size = subview.sizeThatFits(.unspecified)
            if x > 0 && x + size.width > maxWidth {
                y += rowHeight + spacing
                x = 0
                rowHeight = 0
            }
            x += size.width + spacing
            rowHeight = max(rowHeight, size.height)
            widest = max(widest, x - spacing)
        }
        return CGSize(width: proposal.width ?? widest, height: y + rowHeight)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var x = bounds.minX
        var y = bounds.minY
        var rowHeight: CGFloat = 0
        for subview in subviews {
            let size = subview.sizeThatFits(.unspecified)
            if x > bounds.minX && x + size.width > bounds.maxX {
                y += rowHeight + spacing
                x = bounds.minX
                rowHeight = 0
            }
            subview.place(at: CGPoint(x: x, y: y), proposal: ProposedViewSize(size))
            x += size.width + spacing
            rowHeight = max(rowHeight, size.height)
        }
    }
}
