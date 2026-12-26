import AppKit
import Foundation

/// Drives "Continue with ChatGPT" for onboarding and Settings: the browser sign-in, signing out, and the list of models
/// the account has. The tokens themselves stay in `ChatGPTSession`.
@MainActor
final class ChatGPTSignInController: ObservableObject {
    enum Phase: Equatable {
        case idle
        case waitingForBrowser
        case signingOut
        case failed(String)
    }

    private static let welcomedKey = "jarvis.chatGPT.welcomed"

    @Published private(set) var phase: Phase = .idle
    @Published private(set) var isLoadingModels = false
    @Published private(set) var modelsFailed = false
    /// The first sign-in ever: say once what is used from now on.
    @Published var showsWelcome = false
    /// Who Benson is registered with, also after signing out.
    @Published private(set) var email: String?
    @Published private(set) var knowsAccount = false

    private let session: ChatGPTSession
    private var task: Task<Void, Never>?

    init(session: ChatGPTSession = .shared) {
        self.session = session
    }

    var isWaiting: Bool { phase == .waitingForBrowser }

    var failureMessage: String? {
        if case .failed(let message) = phase { return message }
        return nil
    }

    /// Reads who is signed in from the Keychain. Not in `init`: a page that is never shown must not ask for it.
    func refreshAccount() {
        guard !SettingsActions.isRenderingSnapshot else { return }
        let registration = ChatGPTVault.keychain.registration()
        email = registration?.email
        knowsAccount = registration != nil
    }

    // MARK: - Signing in and out

    /// - Parameter asNewAccount: let the user pick any account, instead of the one Benson knows.
    func start(asNewAccount: Bool = false, onSignedIn: @escaping @MainActor () -> Void = {}) {
        guard task == nil else { return }
        phase = .waitingForBrowser
        task = Task { [weak self, session] in
            do {
                try await session.signIn(asNewAccount: asNewAccount) { url in
                    await MainActor.run { NSWorkspace.shared.open(url) }
                }
                self?.finish(failure: nil)
                NSApp.activate()
                onSignedIn()
                await self?.loadModels()
            } catch {
                self?.finish(failure: error)
            }
        }
    }

    func cancel() {
        guard isWaiting else { return }
        task?.cancel()
    }

    func signOut() {
        guard task == nil else { return }
        phase = .signingOut
        task = Task { [weak self, session] in
            let confirmed = await session.signOut()
            AppState.shared.takeChatGPTModels([])
            self?.finish(failure: confirmed ? nil : Unconfirmed())
        }
    }

    private struct Unconfirmed: LocalizedError {
        var errorDescription: String? { "Signed out on this Mac. ChatGPT did not confirm it, so also disconnect Benson in your ChatGPT settings." }
    }

    private func finish(failure: Error?) {
        task = nil
        refreshAccount()
        switch failure {
        case nil:
            phase = .idle
            if AppState.shared.hasChatGPTSignIn, !UserDefaults.standard.bool(forKey: Self.welcomedKey) {
                UserDefaults.standard.set(true, forKey: Self.welcomedKey)
                showsWelcome = true
            }
        case ChatGPTOAuth.SignInError.cancelled?, is CancellationError:
            phase = .idle
        case let error?:
            phase = .failed((error as? LocalizedError)?.errorDescription ?? "Benson could not reach ChatGPT. Check your connection and try again.")
        }
    }

    // MARK: - Models

    func loadModels() async {
        guard !isLoadingModels, AppState.shared.hasChatGPTSignIn, !SettingsActions.isRenderingSnapshot else { return }
        isLoadingModels = true
        defer { isLoadingModels = false }
        let urlSession = LLMNetworking.makeHardenedSession(requestTimeout: 15, resourceTimeout: 20)
        defer { urlSession.finishTasksAndInvalidate() }
        do {
            let models = try await ChatGPTPlanCatalog.fetch(from: session, urlSession: urlSession)
            // Signed out in the meantime: the list belongs to nobody.
            guard AppState.shared.hasChatGPTSignIn else { return }
            AppState.shared.takeChatGPTModels(models)
            modelsFailed = false
        } catch {
            modelsFailed = !Task.isCancelled
        }
    }
}
