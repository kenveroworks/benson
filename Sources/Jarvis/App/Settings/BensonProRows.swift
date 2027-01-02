import SwiftUI

/// Benson Pro among the cards of the model page: what is left of the month for who has it, and one quiet card for who doesn't.
struct BensonProCard: View {
    @ObservedObject var appState: AppState
    @ObservedObject var account = BensonProAccount.shared

    var body: some View {
        HStack(spacing: 12) {
            SettingsIcon(id: "persona", size: 36)
            CardWords(title: title, detail: detail, detailTint: isTrouble ? .orange : nil)
            Spacer(minLength: 8)
            BensonProButtons(appState: appState, account: account)
        }
        .settingsCard()
        .fixedSize(horizontal: false, vertical: true)
        .task(id: appState.hasPro) { account.refresh() }
    }

    private var isTrouble: Bool { account.failure != nil || appState.hasPro && account.problem != nil }

    private var title: String { appState.usesPro && !account.isSignedOut ? "Connected through Benson Pro" : BensonPro.name }

    private var detail: String {
        if let failure = account.failure { return failure }
        if account.isWaiting { return "Go on in your browser." }
        guard appState.hasPro else { return "The AI is included: no API key, nothing to set up. $20 a month." }
        return account.problem ?? account.plan?.inWords ?? "You\u{2019}re signed in."
    }
}

/// The same under Advanced, as a row.
struct BensonProRow: View {
    @ObservedObject var appState: AppState
    @ObservedObject var account = BensonProAccount.shared

    var body: some View {
        SettingsRow(
            title: appState.hasPro ? "Your plan" : "Benson Pro account",
            detail: account.failure ?? (account.isWaiting ? "Go on in your browser. The sign-in goes to your Keychain."
                : appState.hasPro ? account.problem ?? account.plan?.inWords ?? "You\u{2019}re signed in." : "Signs in with your browser."),
            detailTint: account.failure != nil || appState.hasPro && account.problem != nil ? .orange : nil,
            entry: SettingsIndex.proAccount
        ) {
            BensonProButtons(appState: appState, account: account, canSignOut: true)
        }
        .task(id: appState.hasPro) { account.refresh() }
    }
}

struct BensonProButtons: View {
    @ObservedObject var appState: AppState
    @ObservedObject var account: BensonProAccount
    var canSignOut = false

    var body: some View {
        if account.isWaiting {
            ProgressView().controlSize(.small).accessibilityLabel("Waiting for the browser")
            Button("Cancel") { account.cancel() }
        } else if !appState.hasPro || account.isSignedOut {
            if canSignOut, appState.hasPro { signOut }
            Button(appState.hasPro ? "Sign In\u{2026}" : "Get Benson Pro\u{2026}") { account.signIn() }.help("Opens your account in the browser. If you have a plan already, sign in there.")
        } else {
            if canSignOut { signOut }
            Button("Account\u{2026}") { account.openAccount() }.help("What you used, your computers, payment and invoices.")
            if !appState.usesPro { Button("Use It") { appState.pickProvider(.pro) }.buttonStyle(.borderedProminent) }
        }
    }

    private var signOut: some View {
        Button("Sign Out") { account.signOut() }.help("Only on this Mac. Your plan goes on.")
    }
}
