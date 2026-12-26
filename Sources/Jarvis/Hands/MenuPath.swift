import Foundation

/// The way to a menu item, such as "File > Export > PDF".
enum MenuPath {
    static func lastItem(of path: String) -> String {
        path.split(separator: ">").last.map { $0.trimmingCharacters(in: .whitespacesAndNewlines) } ?? path
    }
}
