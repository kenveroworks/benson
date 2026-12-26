import SwiftUI

/// The rows of the ChatGPT plan under Provider: signing in and out, usage, and the model.
struct ChatGPTPlanRows: View {
    @ObservedObject var appState: AppState
    @ObservedObject var signIn: ChatGPTSignInController

    var body: some View {
        Group {
            if appState.hasChatGPTSignIn {
                signedInRow
                modelRow
            } else {
                signedOutRow
            }
        }
        .task(id: appState.hasChatGPTSignIn) {
            signIn.refreshAccount()
            await signIn.loadModels()
        }
        .alert("You\u{2019}re using your ChatGPT plan", isPresented: $signIn.showsWelcome) {
            Button("Got It") {}
            Button("Manage Usage") { openUsage() }
        } message: {
            Text("What Benson asks the model now counts toward your ChatGPT plan, not an API key. You can see and limit it in your ChatGPT settings.")
        }
    }

    private func openUsage() {
        NSWorkspace.shared.open(ChatGPTOAuth.usageURL)
    }

    // MARK: - Account

    private var signedInRow: some View {
        SettingsRow(
            title: "Using ChatGPT plan",
            detail: signIn.failureMessage ?? signIn.email.map { "Signed in as \($0)." } ?? "Signed in.",
            detailTint: signIn.failureMessage != nil ? .orange : nil,
            entry: SettingsIndex.chatGPTSignIn
        ) {
            Button("Manage Usage") { openUsage() }
                .help("Opens your ChatGPT settings, where you see what Benson has used and can limit it.")
            Button("Sign Out") { signIn.signOut() }
                .disabled(signIn.phase == .signingOut)
        }
    }

    private var signedOutRow: some View {
        SettingsRow(
            title: "Use your ChatGPT plan",
            detail: signIn.failureMessage ?? (signIn.isWaiting
                ? "Approve Benson in your browser. The sign-in goes to your Keychain."
                : "Runs Benson on your ChatGPT Plus or Pro plan instead of an API key. Opens ChatGPT in your browser."),
            detailTint: signIn.failureMessage != nil ? .orange : nil,
            entry: SettingsIndex.chatGPTSignIn
        ) {
            if signIn.isWaiting {
                ProgressView()
                    .controlSize(.small)
                    .accessibilityLabel("Waiting for the browser")
                Button("Cancel") { signIn.cancel() }
            } else {
                VStack(alignment: .trailing, spacing: 6) {
                    Button("Continue with ChatGPT") { signIn.start() }
                        .buttonStyle(.borderedProminent)
                        .disabled(signIn.phase == .signingOut)
                    // OpenAI ties Benson's registration to one account, so another one needs a new registration.
                    if signIn.knowsAccount {
                        Button("Use Another Account") { signIn.start(asNewAccount: true) }
                            .buttonStyle(.link)
                            .font(.subheadline)
                            .disabled(signIn.phase == .signingOut)
                            .help(signIn.email.map { "Benson knows \($0). This lets you pick another ChatGPT account." } ?? "Lets you pick any ChatGPT account.")
                    }
                }
            }
        }
    }

    // MARK: - Model

    private var modelRow: some View {
        LabeledContent {
            HStack(spacing: 8) {
                Picker("ChatGPT model", selection: $appState.chatGPTModelID) {
                    ForEach(models) { model in
                        Text(model.name).tag(model.id)
                    }
                }
                .labelsHidden()
                .fixedSize()
                .accessibilityLabel("ChatGPT model")
                if signIn.isLoadingModels {
                    ProgressView()
                        .controlSize(.small)
                        .accessibilityLabel("Loading models")
                } else {
                    Button {
                        Task { await signIn.loadModels() }
                    } label: {
                        Image(systemName: "arrow.clockwise")
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel("Refresh ChatGPT models")
                    .help("Refresh ChatGPT models")
                }
            }
        } label: {
            SettingLabel(
                title: "Model",
                detail: signIn.modelsFailed
                    ? "Couldn\u{2019}t refresh the models on your plan. Showing the last saved list."
                    : "The models your plan lets Benson use. Larger ones use it up faster.",
                detailTint: signIn.modelsFailed ? .orange : nil
            )
        }
        .settingAnchor(SettingsIndex.chatGPTModel)
    }

    /// Before the first list has arrived, the model in use stands alone.
    private var models: [ChatGPTPlanModel] {
        appState.chatGPTModel == nil
            ? [ChatGPTPlanModel(id: appState.chatGPTModelID, name: MenuBarPanelContent.displayName(forModelID: appState.chatGPTModelID))] + appState.chatGPTModels
            : appState.chatGPTModels
    }
}

/// How long the ChatGPT model thinks, by OpenAI's own names, and its fast mode.
struct ChatGPTThinkingRows: View {
    @ObservedObject var appState: AppState
    let model: ChatGPTPlanModel

    var body: some View {
        Picker(selection: Binding(get: { appState.chatGPTEffortInUse }, set: { appState.chooseChatGPTEffort($0) })) {
            ForEach(model.efforts, id: \.self) { effort in
                Text(ChatGPTEffort.title(effort)).tag(effort)
            }
        } label: {
            SettingLabel(title: "Effort", detail: "How long \(model.name) thinks before every step. More is better for hard tasks, but slower, and uses more of your plan.")
        }
        .accessibilityLabel("Effort")
        .help("You can also say \u{201C}thorough effort\u{201D}, or pick Fast, Balanced or Thorough in the menu bar.")
        .settingAnchor(SettingsIndex.effort)

        if model.offersFastMode {
            SettingsToggle(
                title: "Fast mode",
                detail: "\(model.name) answers sooner and uses your plan faster.",
                isOn: $appState.chatGPTFastMode,
                entry: SettingsIndex.chatGPTFastMode
            )
        }
    }
}
