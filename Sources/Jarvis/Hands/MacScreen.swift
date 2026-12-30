import AppKit
import Foundation

/// The Mac's screen for `ScreenWatch`: the accessibility list, the live picture, and what browsers say about their page.
@MainActor
final class MacScreen: ScreenSource {
    private var mark: SettleDetector.Mark?, earlier: SettleDetector.Mark?

    private var acted: Double { mark.map { SettleDetector.actionUptime(for: $0, fallback: $0.uptime) } ?? 0 }
    private static func ms(_ uptime: Double) -> Int { Int((uptime * 1000).rounded()) }

    var nowMs: Int { Self.ms(SettleDetector.now()) }

    func sleep(_ ms: Int) async { try? await Task.sleep(nanoseconds: UInt64(max(1, ms)) * 1_000_000) }

    func waitForMovement(_ ms: Int) async {
        let since = SettleDetector.now()
        // At least a short pause, so that a screen that never stops changing is not read back to back.
        await sleep(min(ms, 20))
        if ms > 20 { await SettleDetector.shared.waitForChange(since: since, timeoutMs: ms - 20) }
    }

    func read(limit: Int, usable: Bool) async -> DesktopContextSnapshot {
        let state = AppState.shared, privacyOn = state.enablePrivacyShield, excluded = privacyOn ? state.excludedAppNameSet() : []
        return await Task.detached(priority: .high) {
            usable
                ? AccessibilityEngine.shared.captureFrontmostSnapshot(maxElements: limit, excludedAppNames: excluded, privacyShieldEnabled: privacyOn, keepingSeen: true)
                : AccessibilityEngine.shared.lookAside(maxElements: limit, excludedAppNames: excluded, privacyShieldEnabled: privacyOn).snapshot
        }.value
    }

    func stepBegins(at point: CGPoint?) { (earlier, mark) = (mark, SettleDetector.shared.mark(actionPoint: point)) }
    func stepWasNone() { mark = earlier }
    func stepActed() { mark?.actedAt = SettleDetector.now() }

    func movedAt(awayFrom quiet: [CGRect]) -> Int? {
        mark.flatMap { SettleDetector.shared.lastPixelChange(after: $0, since: acted, quiet: quiet) }.map(Self.ms)
    }

    func seesPicture(at point: CGPoint) -> Bool { mark.map(SettleDetector.shared.wasStill(before:)) == true && SettleDetector.shared.pixelsAvailable(at: point) }
    func keyboardTakesText() async -> Bool? { await Task.detached(priority: .high) { AccessibilityEngine.shared.keyboardTakesText() }.value }

    func keyboardPlace() async -> CGRect? { await Task.detached(priority: .high) { AccessibilityEngine.shared.focusFrame() }.value }
    func textLength() async -> Int? { await Task.detached(priority: .high) { AccessibilityEngine.shared.lengthOfText() }.value }
    func enterButton() async -> EnterButton? { await Task.detached(priority: .high) { AccessibilityEngine.shared.enterButton() }.value }

    var keepsMoving: Bool { mark.map { SettleDetector.shared.keepsMoving(after: $0, since: acted) } ?? false }
    var scrolledAt: Int { Self.ms(AccessibilityEngine.shared.lastScroll()) }

    func pageLoad(of app: pid_t) async -> PageLoad {
        let since = mark?.uptime
        return await Task.detached(priority: .high) { AccessibilityEngine.shared.pageLoad(pid: app, since: since) }.value
    }

    func file(at path: String) async -> OpenDocument? { await Task.detached(priority: .high) { OpenDocument(path: path) }.value }

    /// Benson's browser extension knows best. nil when it is not there.
    func pageSettles(within ms: Int) async -> Bool? {
        guard let front = NSWorkspace.shared.frontmostApplication, BrowserBridge.shared.hasConnection(forBrowserPID: front.processIdentifier) else { return nil }
        let state = AppState.shared, privacyOn = state.enablePrivacyShield
        return await BrowserPageAgent.shared.waitForPageSettled(
            browserPID: front.processIdentifier, timeoutMs: ms, privacyShieldEnabled: privacyOn, excludedAppNames: privacyOn ? state.excludedAppNameSet() : []
        )
    }
}
