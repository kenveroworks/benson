import Foundation

/// What the shortcut does (Option + Space unless Settings says otherwise): press it to talk to Benson, again to stop,
/// twice quickly to type instead.
public enum TalkShortcut {
    public enum Act: Equatable, Sendable {
        case listen
        /// The user is done talking: send what was heard.
        case finish
        case stopListening
        case openTyping
        case closeTyping
        case nothing
    }

    public struct Situation: Equatable, Sendable {
        public var isTyping = false
        /// There is a microphone, and Benson may use it.
        public var canListen = true
        /// Benson waits for an answer to its own question, and is listening for it already.
        public var isAsking = false
        public var isSpeaking = false
        /// Words meant for Benson are being taken down, after its name, this shortcut or a click.
        public var isHearingCommand = false
        public var hasHeardWords = false
        /// Listening without its name, as the microphone on the bar shows. Not while a video holds that back.
        public var isOpenMicOn = false
        /// Benson watches the user do a task, and hears what they say about it. Only "done" ends that.
        public var isBeingShown = false
        public var secondsSinceLastPress = Double.infinity

        public init() {}
    }

    /// Two presses within this time are one double press.
    public static let doublePressSeconds = 0.4

    public static func act(_ now: Situation) -> Act {
        if now.isTyping { return .closeTyping }
        if now.secondsSinceLastPress < doublePressSeconds || !now.canListen { return .openTyping }
        if now.isAsking { return .nothing }
        if now.isHearingCommand { return now.hasHeardWords ? .finish : now.isBeingShown ? .nothing : .stopListening }
        if now.isSpeaking { return .listen }
        return !now.isOpenMicOn ? .listen : now.isBeingShown ? .nothing : .stopListening
    }
}
