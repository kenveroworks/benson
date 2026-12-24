import Foundation

/// The permission that lets Benson click and type in other apps. macOS 27.3 gave it a new name and puts
/// five warnings in front of it, so setup says so first: otherwise people look for a list that is gone.
struct ControlPermission: Equatable, Sendable {
    /// True where macOS calls it System & App Protection Override.
    let isOverride: Bool

    static let thisMac = ControlPermission(version: ProcessInfo.processInfo.operatingSystemVersion)

    init(version: OperatingSystemVersion) {
        isOverride = (version.majorVersion, version.minorVersion) >= (27, 3)
    }

    /// The name of the list in System Settings.
    var systemName: String { isOverride ? "System & App Protection Override" : "Accessibility" }

    /// What Benson's own windows call it.
    var title: String { isOverride ? "Control your Mac" : "Accessibility" }

    func detail(usual: String) -> String {
        guard isOverride else { return usual }
        return "Lets Benson click and type for you. macOS calls this \(systemName) and shows five strong warnings. "
            + "Every app that needs it gets them."
    }
}
