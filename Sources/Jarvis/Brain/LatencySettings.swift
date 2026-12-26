import Foundation

/// The "send less when it is safe" rules. They used to be switches under Model & Keys > Show advanced; each is
/// always on now (see `AutomaticBehaviour.swift`). Kept as one place nonisolated prompt code can read.
public enum LatencySettings {
    /// First turn of "open <site or app> and ..." goes without a screenshot of the screen it is about to leave.
    public static let skipNavigationScreenshot = true

    /// A new command drops the screenshots of earlier commands from the history (their text stays).
    public static let dropEarlierCommandScreenshots = true
}
