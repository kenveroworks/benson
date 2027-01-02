import AppKit
import Foundation

// What the user's phone may do here (PhoneDesk).
extension JarvisOrchestrator {
    func handsForPhone() -> PhoneDesk.Hands {
        PhoneDesk.Hands(
            say: { [unowned self] words in
                OwnWords.shared.typed(words)
                if hasRunningTask || AppState.shared.pendingConfirmation != nil { injectSteeringNote(words, mayAllow: false) } else { handleUserCommand(words) }
            },
            stop: { [unowned self] in emergencyStop(reason: "Stopped from the phone.") },
            answer: { SafetyGate.shared.answer(approved: $0, with: "the phone") },
            picture: { await Self.pictureForOthers(maxWidth: 1_600, quality: 0.7) },
            hear: { await Self.writtenDown($0) })
    }

    /// What was said on the phone or in a call, in the language picked in Settings or with the voice pack.
    nonisolated static func writtenDown(_ sound: [Int16]) async -> String? {
        guard let picked = SpeechLanguagePlan.current.picked else { return await ParakeetLocalSTT.shared.transcribeDetailed(pcm16k: sound)?.text }
        switch await TinySpeech.shared.transcribe(pcm16k: sound, in: picked) {
        case .text(let text, _): return text
        case .emptySilence: return ""
        case .unavailable: return nil
        }
    }

    /// The screen, for the phone and for Live, with everything hidden that the AI isn't shown either. Nil while such an app is in
    /// front.
    static func pictureForOthers(maxWidth: Int, quality: CGFloat) async -> Data? {
        let state = AppState.shared
        guard !state.isListeningPausedForLock else { return nil }
        let isShielded = state.enablePrivacyShield, hidden = state.excludedAppNameSet(), front = NSWorkspace.shared.frontmostApplication
        let bundle = front?.bundleIdentifier ?? "", pid = front?.processIdentifier
        guard !PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bundle),
              !isShielded || !PrivacyAppPolicy.isPrivacyBlocked(appName: front?.localizedName ?? "", bundleID: bundle, userExcludedApps: hidden) else { return nil }
        return await Task.detached(priority: .userInitiated) {
            let secret = AccessibilityEngine.shared.captureSecureFieldRects(excludedAppNames: hidden, privacyShieldEnabled: isShielded)
            return try? await ScreenVisionEngine.shared.captureActiveContext(
                frontmostPID: pid, cursorGlobalPoint: InputInjector.shared.currentMouseLocation(), privacyShieldEnabled: isShielded,
                excludedAppNames: hidden, secureFieldGlobalRects: secret, maxWidth: maxWidth, jpegQuality: quality
            ).jpegData
        }.value
    }
}
