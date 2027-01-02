import AppKit
import Carbon.HIToolbox
import CoreGraphics
import Foundation
import os

/// Tells what the user's hands do while they show Benson a task. Letting go of the mouse and turning the wheel are only listened
/// for in that time, by a tap of their own: nobody pays for them otherwise. What Benson presses itself never gets here.
///
/// `InputInjector` hands over what its own tap sees; the moves are told on the main thread, in the order they were made.
final class HandWatch: @unchecked Sendable {
    static let shared = HandWatch()

    typealias Taker = @MainActor @Sendable (HandMove) -> Void

    private struct State {
        var take: Taker?
        var teller: HandTeller?
        var wheel: Double = 0
        var tap: CFMachPort?
        var source: CFRunLoopSource?
        var loop: CFRunLoop?
    }
    private let state = OSAllocatedUnfairLock(uncheckedState: State())

    /// One line of a skill's `scroll`.
    private static let pointsPerTurn: Double = 28

    var isOn: Bool { state.withLockUnchecked { $0.take != nil } }

    /// `loop`: where the events are taken in (`InputInjector.hearingLoop`). False when macOS does not let Benson see them.
    @MainActor
    func begin(on loop: CFRunLoop, _ take: @escaping Taker) -> Bool {
        end()
        let mask: CGEventMask = (1 << CGEventType.leftMouseUp.rawValue) | (1 << CGEventType.scrollWheel.rawValue)
        guard let tap = CGEvent.tapCreate(
            tap: .cgSessionEventTap, place: .headInsertEventTap, options: .listenOnly, eventsOfInterest: mask,
            callback: { _, type, event, _ in
                HandWatch.shared.heard(type, event)
                return Unmanaged.passUnretained(event)
            },
            userInfo: nil
        ), let source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tap, 0) else { return false }
        state.withLockUnchecked {
            $0 = State(take: take, teller: HandTeller { move in Self.onMain { take(move) } }, tap: tap, source: source, loop: loop)
        }
        CFRunLoopAddSource(loop, source, .commonModes)
        CGEvent.tapEnable(tap: tap, enable: true)
        CFRunLoopWakeUp(loop)
        return true
    }

    @MainActor
    func end() {
        let old = state.withLockUnchecked { now -> State in defer { now = State() }; return now }
        guard let tap = old.tap else { return }
        CGEvent.tapEnable(tap: tap, enable: false)
        if let loop = old.loop, let source = old.source { CFRunLoopRemoveSource(loop, source, .commonModes) }
        CFMachPortInvalidate(tap)
    }

    private static func onMain(_ act: @escaping @MainActor @Sendable () -> Void) {
        DispatchQueue.main.async { MainActor.assumeIsolated(act) }
    }

    private static func now() -> Int { Int(ProcessInfo.processInfo.systemUptime * 1000) }

    private func heard(_ type: CGEventType, _ event: CGEvent) {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            if let tap = state.withLockUnchecked({ $0.tap }) { CGEvent.tapEnable(tap: tap, enable: true) }
            return
        }
        guard event.getIntegerValueField(.eventSourceUserData) != InputInjector.syntheticEventTag else { return }
        let time = Self.now()
        if type == .leftMouseUp {
            let at = event.location
            state.withLockUnchecked { $0.teller?.up(at, time: time) }
        } else if type == .scrollWheel {
            let points = event.getDoubleValueField(.scrollWheelEventPointDeltaAxis1)
            state.withLockUnchecked {
                $0.wheel += points
                let turns = ($0.wheel / Self.pointsPerTurn).rounded(.towardZero)
                guard turns != 0 else { return }
                $0.wheel -= turns * Self.pointsPerTurn
                $0.teller?.wheel(Int(turns), time: time)
            }
        }
    }

    // MARK: - From the tap that always runs

    func pressed(_ event: CGEvent, isRight: Bool) {
        let at = event.location, time = Self.now()
        state.withLockUnchecked { $0.teller?.down(at, isRight: isRight, time: time) }
    }

    private static let named: [Int: String] = [
        kVK_Return: "enter", kVK_ANSI_KeypadEnter: "enter", kVK_Tab: "tab", kVK_Escape: "escape", kVK_UpArrow: "up", kVK_DownArrow: "down",
        kVK_LeftArrow: "left", kVK_RightArrow: "right", kVK_Home: "home", kVK_End: "end", kVK_PageUp: "pageup", kVK_PageDown: "pagedown",
        kVK_ForwardDelete: "forwarddelete", kVK_F1: "f1", kVK_F2: "f2", kVK_F3: "f3", kVK_F4: "f4", kVK_F5: "f5", kVK_F6: "f6",
        kVK_F7: "f7", kVK_F8: "f8", kVK_F9: "f9", kVK_F10: "f10", kVK_F11: "f11", kVK_F12: "f12"
    ]

    func keyed(_ event: CGEvent) {
        guard let take = state.withLockUnchecked({ $0.take }) else { return }
        let key = Int(event.getIntegerValueField(.keyboardEventKeycode)), flags = event.flags, time = Self.now()
        let shift = flags.contains(.maskShift)
        var command = flags.contains(.maskCommand) ? ["cmd"] : []
        if flags.contains(.maskControl) { command.append("ctrl") }
        // Option alone writes: it is how "@" and "é" are typed on many keyboards.
        let writes = command.isEmpty
        if flags.contains(.maskAlternate) { command.append("alt") }
        if let name = Self.named[key] {
            if let move = HandMove.ofKey(name, writes: false, command: command, shift: shift, time: time) { Self.onMain { take(move) } }
        } else if writes {
            // Which key it was goes no further than this line.
            Self.onMain { take(HandMove(kind: .typed, time: time)) }
        } else {
            let held = command
            Self.onMain {
                // The keyboard's layout may only be asked for on the main thread.
                let name = key == kVK_Delete ? "delete" : key == kVK_Space ? "space" : KeyboardLayout.character(UInt16(clamping: key))?.lowercased()
                if let move = HandMove.ofKey(name, writes: true, command: held, shift: shift, time: time) { take(move) }
            }
        }
    }
}
