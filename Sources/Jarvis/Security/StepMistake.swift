import Foundation

/// A step that is never done the way it is written, although it reaches for nothing that is protected: an address that is no
/// public web page, an app by its path, a file without its whole path. That is a mistake in one step and says nothing about
/// the task. It is still not done, but the model hears what to do instead, and the task goes on.
enum StepMistake {
    static let notPublic = "not read: `fetch_url` is only for public web pages. What a page in the browser says is on the screen: scroll there, or use `read_text`"
    static let noAppName = "not opened: give only the name of the app, without a path or an option"
    static let noFilePath = "give the full path of the file, or look for it with `find_files`"

    /// What the model hears. nil for every other block, which ends the task.
    static func note(for risk: SafetyRisk, op: String) -> String? {
        if UnsafeURLRecoveryPolicy.isSchemeOnlyBlock(risk, op: op) { return UnsafeURLRecoveryPolicy.correctiveNote }
        guard risk.hardBlocked else { return nil }
        return switch (op, risk.reason) {
        case ("fetch_url", "Blocked unsafe or non-public fetch_url target"): notPublic
        case ("open_app", "Blocked unsafe app path or flag"), ("arrange_window", "Blocked unsafe app path or flag"): noAppName
        case ("read_file", "Blocked reading a file without a valid absolute path"),
             ("reveal_in_finder", "Blocked reveal_in_finder without a valid absolute path"): noFilePath
        case ("create_folder", "Blocked create_folder without a valid absolute path"): "give the full path of the new folder"
        case ("move_file", "Blocked move_file without valid absolute source and destination paths"): "give the full path of the file and of where it goes"
        default: nil
        }
    }
}
