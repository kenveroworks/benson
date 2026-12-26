import CoreGraphics
import Foundation
import os

/// Where a scroll goes when nothing says so. A person scrolls what the pointer is on, but by voice the pointer is often
/// left behind: on the tab Benson clicked, or in the window beside the one that was just switched to.
public enum ScrollAim {
    /// The window under the pointer is meant rather than the one in front only when the user's own hand put the pointer
    /// there after the front window was chosen.
    static func followsPointer(handMovedAt: Double, frontChosenAt: Double) -> Bool { handMovedAt > frontChosenAt }

    private static let scrolling: Set<String> = ["AXScrollArea", "AXWebArea", "AXTextArea", "AXTable", "AXOutline", "AXList", "AXBrowser"]
    /// What apps that draw their own content answer with, scrolling or not.
    private static let vague: Set<String> = ["", "AXGroup", "AXUnknown", "AXWindow", "AXSplitGroup", "AXLayoutArea", "AXImage"]

    /// Whether something under the pointer can scroll, from the roles there, innermost first. False on a tab, a toolbar or
    /// a title bar. Nil when the app does not say.
    static func canScroll(roles: [String]) -> Bool? {
        if roles.contains(where: scrolling.contains) { return true }
        guard let first = roles.first, !vague.contains(first), roles.last == "AXWindow" else { return nil }
        return false
    }

    static let nothingMoved = "nothing moved"

    /// What the model hears after a scroll: without it, the next picture looking the same is a riddle.
    static func result(moved: Bool) -> String {
        moved ? "scrolled" : "scrolled, but \(nothingMoved): it is at the end already, or nothing scrolls there"
    }

    /// Nothing but scrolling, and the view went along. Reading on takes as many scrolls as it takes.
    static func isScrollingOn(actions: [ActionStep], results: [String]) -> Bool {
        actions.contains { $0.op == "scroll" } && actions.allSatisfy { $0.op == "scroll" || WaitPolicy.onlyWaits($0.op) }
            && !results.contains { $0.contains(nothingMoved) }
    }

    /// Scrolling on for this many turns gets the hint to try another way after all.
    static let mostInARow = 8
}

/// When the user's own hand last moved the pointer. macOS keeps one time for every move, Benson's included.
final class PointerHand: Sendable {
    static let shared = PointerHand()
    private let state = OSAllocatedUnfairLock(initialState: (ownMove: -1.0, hand: 0.0))

    func noteOwnMove(at uptime: Double = ProcessInfo.processInfo.systemUptime) { state.withLock { $0.ownMove = uptime } }

    /// `lastMove`: the last move of any kind, as macOS has it.
    func movedAt(lastMove: Double = PointerHand.lastMove()) -> Double {
        state.withLock { state in
            // Benson moved it last: when the hand did is what was known before.
            if abs(lastMove - state.ownMove) > 0.05 { state.hand = max(state.hand, lastMove) }
            return state.hand
        }
    }

    static func lastMove() -> Double {
        ProcessInfo.processInfo.systemUptime - CGEventSource.secondsSinceLastEventType(.hidSystemState, eventType: .mouseMoved)
    }
}
