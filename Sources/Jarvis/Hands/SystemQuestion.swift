import AppKit
import ApplicationServices

/// A question that macOS itself asks: may this app control that one, may it be opened, an administrator's password. It takes
/// the keyboard at once, whatever app was in front, and Return answers it with "Allow". Only the user may answer it, so
/// Benson sends no key while one is up. It can come in the middle of a text, also about something that Benson does.
enum SystemQuestion {
    struct Window: Equatable {
        var bundleID: String
        var layer = 0
        var isVisible = true
    }

    /// `windows`: front to back, without Benson's own. A question lies over the normal windows; one that does not has to be the
    /// first of them, because the Keychain app may stand open behind the others.
    static func isUp(_ windows: [Window], isProtected: (String) -> Bool = PrivacyAppPolicy.isSystemSecurityOrSelf) -> Bool {
        let shown = windows.filter(\.isVisible)
        return shown.contains { $0.layer > 0 && isProtected($0.bundleID) } || shown.first { $0.layer == 0 }.map { isProtected($0.bundleID) } == true
    }

    /// Whether the next key would go to it. The user may leave it open and work on in another app, and then keys are for that one.
    /// `keyboardApp`: the app that has the keyboard, nil when macOS does not say, as it is with a question that has just come.
    static func takesKeys(isUp: Bool, keyboardApp: String?, isProtected: (String) -> Bool = PrivacyAppPolicy.isSystemSecurityOrSelf) -> Bool {
        isUp && keyboardApp.map(isProtected) ?? true
    }

    static func takesKeysNow() -> Bool {
        guard isUpNow() else { return false }
        let all = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(all, 0.2)
        var app: CFTypeRef?, pid: pid_t = 0
        guard AXUIElementCopyAttributeValue(all, kAXFocusedApplicationAttribute as CFString, &app) == .success, let app,
              CFGetTypeID(app) == AXUIElementGetTypeID(), AXUIElementGetPid(app as! AXUIElement, &pid) == .success else { return true }
        return takesKeys(isUp: true, keyboardApp: NSRunningApplication(processIdentifier: pid)?.bundleIdentifier)
    }

    /// Whether the app in front is macOS's question. No step is ever meant for that.
    static func isNoStepFor(_ bundleID: String?, isOwn: Bool, isProtected: (String) -> Bool = PrivacyAppPolicy.isSystemSecurityOrSelf) -> Bool {
        !isOwn && bundleID.map(isProtected) == true
    }

    /// Asks the window server, some milliseconds. `NSWorkspace` only knows the app in front once the main thread has had a moment.
    static func isUpNow() -> Bool {
        let own = getpid(), list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] ?? []
        var hasNormal = false
        return isUp(list.compactMap { window in
            guard let pid = (window[kCGWindowOwnerPID as String] as? NSNumber)?.int32Value, pid != own else { return nil }
            let layer = (window[kCGWindowLayer as String] as? NSNumber)?.intValue ?? 0
            // Of the normal windows only the first counts.
            guard layer > 0 || (layer == 0 && !hasNormal) else { return nil }
            let isVisible = ((window[kCGWindowAlpha as String] as? NSNumber)?.doubleValue ?? 1) > 0
            if layer == 0, isVisible { hasNormal = true }
            return Window(bundleID: NSRunningApplication(processIdentifier: pid)?.bundleIdentifier ?? "", layer: layer, isVisible: isVisible)
        })
    }

    /// A key that can answer a question is looked at each time. For the letters of a text the last look will do for a moment.
    static func needsNewLook(key: Int, hasModifiers: Bool, lastLookAge: Double) -> Bool {
        hasModifiers || [36, 76, 49, 53].contains(key) || lastLookAge > 0.03
    }

    /// Keys that come this soon after one that was held back belong to the same text, in seconds.
    static let restOfTextFor = 0.3

    /// Told with each look while one is open. Without it a model presses "Allow" to get the question out of its way.
    static let noteForModel = "MACOS ASKS THE USER: a question of macOS itself is open on the screen. Only the user may answer it, so never press its buttons. "
        + "Do what works without it. If it is in the way, finish and say that it has to be answered first."

    /// The user has answered it since the picture was taken. Without this a model looks for the "Allow" that it sees there.
    static let goneNote = "THE PICTURE IS A MOMENT OLD: the question of macOS itself that it shows has been answered by now. "
        + "Go on with the request as if it were not there, and never press its buttons."

    static let answerFirst = "macOS is asking you something. Answer that first, then say it again."

    static let keysHeldBackDetail = "macOS itself is asking the user something and that question has the keyboard, so no more keys were pressed. "
        + "Only the user can answer it: tell them so."
}
