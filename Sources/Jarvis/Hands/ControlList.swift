import Foundation

/// What the model hears of a window that has more controls than fit in its list.
enum ControlList {
    /// So many controls get a line of their own: what it is, what it holds and where it is.
    static let lines = 120
    /// So many controls are read, and a step can press each of them by its name.
    static let most = 500

    enum Rank: Int {
        /// What the next step is about: an open menu, or what has the keyboard.
        case onTop
        /// What can be written in or chosen from. In a picture an empty box says nothing about itself, and it often sits deep
        /// in a window and so comes last.
        case field
        case usable
        /// One more button of a tool bar that has many already.
        case tool
        /// What cannot be used now goes first.
        case greyedOut
    }

    static func rank(_ node: AXNodeSnapshot, inPopup: Bool, isTool: Bool) -> Rank {
        if (inPopup && node.isEnabled != false) || node.isFocused { return .onTop }
        if TargetResolver.holdsAChoice(role: node.role, value: nil) { return .field }
        return node.isEnabled == false ? .greyedOut : isTool ? .tool : .usable
    }

    /// The controls that get a line of their own, in the order they were in.
    static func fit<T>(_ all: [T], _ most: Int, rank: (T) -> Rank) -> [T] {
        guard all.count > most else { return all }
        let ranked = all.indices.map { (at: $0, rank: rank(all[$0]).rawValue) }.sorted { ($0.rank, $0.at) < ($1.rank, $1.at) }
        return ranked.prefix(most).map(\.at).sorted().map { all[$0] }
    }
}
