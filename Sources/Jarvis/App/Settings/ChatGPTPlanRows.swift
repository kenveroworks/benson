import SwiftUI

/// The rows of OpenAI on the ChatGPT plan: signing in and out, usage, and the model.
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
            detailTint: signIn.failureMessage != nil ? .orange : nil
        ) {
            Button("Manage Usage") { openUsage() }
                .help("Opens your ChatGPT settings, where you see what Benson has used and can limit it.")
            Button("Sign Out") { signIn.signOut() }
                .disabled(signIn.phase == .signingOut)
        }
    }

    private var signedOutRow: some View {
        SettingsRow(
            title: "ChatGPT account",
            detail: signIn.failureMessage ?? (signIn.isWaiting
                ? signIn.waitingHint ?? "Approve Benson in your browser. The sign-in goes to your Keychain."
                : "Signs in with your browser."),
            detailTint: signIn.failureMessage != nil ? .orange : nil
        ) {
            VStack(alignment: .trailing, spacing: 6) {
                if signIn.isWaiting {
                    HStack(spacing: 8) {
                        ProgressView()
                            .controlSize(.small)
                            .accessibilityLabel("Waiting for the browser")
                        Button("Cancel") { signIn.cancel() }
                    }
                } else {
                    Button("Continue with ChatGPT") { signIn.start() }
                        .buttonStyle(.borderedProminent)
                        .disabled(signIn.phase == .signingOut)
                }
                // OpenAI ties Benson's registration to one account, so another one needs a new registration.
                if signIn.offersAnotherAccount {
                    Button("Use Another Account") { signIn.start(asNewAccount: true) }
                        .buttonStyle(.link)
                        .font(.subheadline)
                        .disabled(signIn.phase == .signingOut)
                        .help(signIn.email.map { "Benson knows \($0). This lets you pick another ChatGPT account or workspace." } ?? "Lets you pick any ChatGPT account.")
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
