import AppKit

extension NSWindow {
    /// False while tests run: the screen belongs to whoever runs them, so there Benson's windows are see-through and take no
    /// clicks. The tests that take pictures of them turn it on.
    static var showsBenson = NSClassFromString("XCTestCase") == nil

    /// To the front. Without the keyboard nothing else changes for the app in front.
    func comeForward(withKeyboard: Bool = false) {
        if !Self.showsBenson { alphaValue = 0 }
        if withKeyboard { makeKeyAndOrderFront(nil) } else { orderFrontRegardless() }
    }
}
