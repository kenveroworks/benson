import CoreGraphics
import Foundation

/// Where the user has put the card of the background browser, and how wide it is. The place is kept as the distance from the
/// nearest corner of the screen: the card grows and shrinks with what it says, and only its far side moves then.
struct ErrandSpot: Codable, Equatable {
    static let storageKey = "backgroundBrowserCard"
    static let usualWidth: CGFloat = 312
    static let narrowest: CGFloat = 220
    static let margin: CGFloat = 16
    /// So much of it always stays on the screen when it was pushed over an edge.
    static let handle = CGSize(width: 90, height: 34)

    var width = Self.usualWidth
    var isRight = true
    var isTop = false
    /// From that corner into the screen, below zero for a card that hangs over the edge.
    var inset = CGSize(width: Self.margin, height: Self.margin)
    /// The screen it is on (`TopBarDisplay.key`). Nil: the one in use.
    var display: String?

    init() {}

    /// After the user has put it at `frame`.
    init(_ frame: CGRect, width: CGFloat, in screen: CGRect, display: String?) {
        (self.width, self.display) = (width, display)
        isRight = frame.midX > screen.midX
        isTop = frame.midY > screen.midY
        inset = CGSize(width: isRight ? screen.maxX - frame.maxX : frame.minX - screen.minX, height: isTop ? screen.maxY - frame.maxY : frame.minY - screen.minY)
    }

    /// `isWhole`: all of it has to be seen, as when it asks something.
    func frame(for size: CGSize, in screen: CGRect, isWhole: Bool = false) -> CGRect {
        func place(_ wanted: CGFloat, _ length: CGFloat, from low: CGFloat, to high: CGFloat, hangs: Bool, handle: CGFloat) -> CGFloat {
            if hangs, !isWhole { return min(max(wanted, low - length + handle), high - handle) }
            return max(min(wanted, high - length), low)
        }
        let x = isRight ? screen.maxX - inset.width - size.width : screen.minX + inset.width
        let y = isTop ? screen.maxY - inset.height - size.height : screen.minY + inset.height
        return CGRect(
            x: place(x, size.width, from: screen.minX, to: screen.maxX, hangs: inset.width < 0, handle: Self.handle.width),
            y: place(y, size.height, from: screen.minY, to: screen.maxY, hangs: inset.height < 0, handle: Self.handle.height),
            width: size.width, height: size.height
        )
    }

    // MARK: - Storage

    static func load(from defaults: UserDefaults) -> ErrandSpot {
        guard let data = defaults.data(forKey: storageKey), var spot = try? JSONDecoder().decode(ErrandSpot.self, from: data), spot.width.isFinite else { return ErrandSpot() }
        spot.width = max(narrowest, spot.width)
        return spot
    }

    func save(to defaults: UserDefaults) {
        if let data = try? JSONEncoder().encode(self) { defaults.set(data, forKey: Self.storageKey) }
    }
}

/// The sides of the card that move while the user pulls at its edge or corner.
struct ErrandEdge: OptionSet, Hashable {
    let rawValue: Int
    static let left = ErrandEdge(rawValue: 1), right = ErrandEdge(rawValue: 2), top = ErrandEdge(rawValue: 4), bottom = ErrandEdge(rawValue: 8)

    /// How far a side and a corner reach into the card. The buttons on it begin further in.
    static let thickness: CGFloat = 10, corner: CGFloat = 16
    /// So far along a side it is still the corner.
    static let reach: CGFloat = 32

    /// What the mouse takes hold of at `point`, or nothing. `size`: the card's. A corner reaches further in than a side,
    /// because the card is round there.
    static func at(_ point: CGPoint, of size: CGSize) -> ErrandEdge {
        let left = point.x, right = size.width - point.x, bottom = point.y, top = size.height - point.y
        let x = min(left, right), y = min(bottom, top)
        let isCorner = x < corner && y < corner || min(x, y) < thickness && max(x, y) < reach
        var out: ErrandEdge = []
        if isCorner || x < thickness { out.insert(left < right ? .left : .right) }
        if isCorner || y < thickness { out.insert(bottom < top ? .bottom : .top) }
        return out
    }

    /// How wide the card is while it is pulled. The picture keeps its shape: `words` is the height of everything around it,
    /// `ratio` its width for one point of height.
    func width(_ start: CGRect, pulledBy move: CGSize, words: CGFloat, ratio: CGFloat, in screen: CGRect) -> CGFloat {
        let across = contains(.right) ? move.width : contains(.left) ? -move.width : nil
        let along = contains(.top) ? move.height * ratio : contains(.bottom) ? -move.height * ratio : nil
        // A corner follows the direction that the mouse went further in.
        let more = [across, along].compactMap { $0 }.max { abs($0) < abs($1) } ?? 0
        let widest = max(ErrandSpot.narrowest, min(screen.width, (screen.height - words) * ratio))
        return min(max(start.width + more, ErrandSpot.narrowest), widest).rounded()
    }

    /// `start` in another size, with the side across from the pulled one where it was. Where neither side of a direction is
    /// pulled, the one nearer to the edge of the screen stays.
    func settled(_ start: CGRect, to size: CGSize, in screen: CGRect) -> CGRect {
        let keepsRight = contains(.left) || !contains(.right) && start.midX > screen.midX
        let keepsTop = contains(.bottom) || !contains(.top) && start.midY > screen.midY
        return CGRect(
            x: keepsRight ? start.maxX - size.width : start.minX, y: keepsTop ? start.maxY - size.height : start.minY,
            width: size.width, height: size.height
        )
    }
}

/// When the cards are only a line each. A question opens them up, and after the answer they are what the user made of them.
struct ErrandFolding {
    private(set) var isFolded = false
    /// It opened up for a question by itself.
    private var isOpenForNow = false
    /// The question that the user has put away.
    private var putAway: String?

    /// `question`: what is asked at this moment, if anything is.
    mutating func user(folds: Bool, question: String?) { (isFolded, isOpenForNow, putAway) = (folds, false, folds ? question : nil) }

    mutating func asks(_ question: String?) {
        if question == nil {
            if isOpenForNow { isFolded = true }
            (isOpenForNow, putAway) = (false, nil)
        } else if isFolded, question != putAway {
            (isFolded, isOpenForNow) = (false, true)
        }
    }
}
