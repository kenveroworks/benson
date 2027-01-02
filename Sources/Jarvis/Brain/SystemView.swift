import Foundation

/// What the system itself shows in place of the windows.
enum SystemView: Equatable, Sendable {
    case desktop
    /// Every open window at once: Mission Control, Task View, the Activities overview.
    case allWindows
}

/// "Show desktop" and "Mission Control": done on this Mac as soon as they are said, also while a task is at work, with no
/// model call. `DesktopCommand` has the words for the desktop. Windows and Linux have the same rules in `SystemView.cs`.
enum SystemViews {
    /// People take the name they know from one system to the next, so each of them works on all.
    private static let names: Set<String> = ["mission control", "task view", "activities overview", "window overview"]
    /// A name that is an ordinary word as well, so it has to be asked for.
    private static let activities = "activities"
    private static let opening = DesktopCommand.ways.union(["open", "open up", "launch", "start", "enter"])

    /// What `command`, whole, asks for.
    static func asked(_ command: String) -> SystemView? {
        if DesktopCommand.matches(command) { return .desktop }
        guard let words = DesktopCommand.bareWords(of: command), (1...7).contains(words.count) else { return nil }
        let said = words.joined(separator: " ")
        if names.contains(said) { return .allWindows }
        for name in names.union([activities]) where said.hasSuffix(" " + name) {
            var way = String(said.dropLast(name.count + 1))
            if way.hasSuffix(" the") { way = String(way.dropLast(4)) }
            if opening.contains(way) { return .allWindows }
        }
        return nil
    }

    /// What a model may name as an app to open when it means one of these.
    static func target(_ name: String) -> SystemView? {
        if DesktopCommand.isDesktopTarget(name) { return .desktop }
        let name = name.lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        return names.contains(name) || name == activities ? .allWindows : nil
    }

    // MARK: - A word that was heard wrong

    /// What was meant, when that is how it sounds.
    struct Guess: Equatable, Sendable {
        let view: SystemView
        /// The command that it sounds like.
        let words: String
        /// Nothing else that people say to a computer sounds so much like it. Otherwise the model is asked.
        let isSure: Bool
    }

    /// "Version control" is as close to "Mission Control" as 0.87 and "permission control" 0.89, what was meant for it began
    /// at 0.91. For the desktop no number tells them apart: "share desktop" has 0.91, "shroud desktop" 0.84.
    static let sureLikeness = 0.9, worthAsking = 0.76

    /// What a short command sounds like that is none of these as it was written down.
    static func soundsLike(_ command: String) -> Guess? {
        guard asked(command) == nil, let words = DesktopCommand.bareWords(of: command), (2...4).contains(words.count) else { return nil }
        let said = words.joined(separator: " "), joined = NameMatcher.joined(said), sounds = SoundMatch.pronunciations(of: said)
        func like(_ words: String) -> Double { NameMatcher.likeness(joined, sounds, words) }
        if like("mission control") >= sureLikeness || like("open mission control") >= sureLikeness {
            return Guess(view: .allWindows, words: "mission control", isSure: true)
        }
        return like("show desktop") >= worthAsking ? Guess(view: .desktop, words: "show desktop", isSure: false) : nil
    }
}

/// Opens Mission Control and looks whether it came. It is a switch, asked for again it closes, so a second way is only
/// tried when the screen could be read and nothing at all changed on it.
enum AllWindows {
    /// What there is to see of it: the windows that the Dock draws it with, and a coarse picture of the screen.
    struct Look: Equatable, Sendable {
        /// The Dock's windows above the ordinary ones. Nil when the list could not be read.
        var panes: Int?
        /// `ScreenVisionEngine.liveRingHash`, 0 when there is none.
        var picture: UInt64 = 0

        /// Nil: it cannot be told.
        func isOpen(after before: Look) -> Bool? {
            if let panes, let had = before.panes, panes > had { return true }
            guard picture != 0, before.picture != 0 else { return nil }
            if (picture ^ before.picture).nonzeroBitCount >= DesktopCommand.differentPictureBits { return true }
            return panes == nil || before.panes == nil ? nil : false
        }
    }

    enum Way: String, Sendable, CaseIterable {
        /// Mission Control's own app.
        case app
        /// The Dock is told directly, which needs nothing to start.
        case dock
    }

    struct Outcome: Equatable, Sendable {
        let worked: Bool
        let detail: String
        var way: Way?
    }

    static let checkSeconds = 1.3, checkEverySeconds = 0.06

    @MainActor
    static func run(on screen: any AllWindowsShowing) async -> Outcome {
        let before = await screen.look()
        for way in Way.allCases where !Task.isCancelled {
            guard await screen.show(way) else { continue }
            var isOpen: Bool?, waited = 0.0
            while waited < checkSeconds {
                isOpen = await screen.look().isOpen(after: before)
                if isOpen == true { return Outcome(worked: true, detail: "all open windows are showing now (checked)", way: way) }
                await screen.pause(seconds: checkEverySeconds)
                waited += checkEverySeconds
            }
            if isOpen == nil { return Outcome(worked: true, detail: "opened Mission Control", way: way) }
        }
        return Outcome(worked: false, detail: "Mission Control did not open")
    }
}

/// What `AllWindows.run` does to the Mac, behind a protocol so tests never open it.
@MainActor
protocol AllWindowsShowing {
    func look() async -> AllWindows.Look
    /// False when this way cannot be tried here.
    func show(_ way: AllWindows.Way) async -> Bool
    func pause(seconds: Double) async
}
