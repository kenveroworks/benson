import Foundation

/// How far a background task may go: as long as it still gets to see something new, up to a point. The user waits for none
/// of it, so a long way round is better than no answer, and going in circles is worth nothing.
struct ErrandReach {
    /// So many looks in any case.
    static let sure = 40
    /// So many more after the last one that showed something new.
    static let withoutNews = 15
    /// And never more than this.
    static let most = 120

    /// What it is told at its last look, so that what it has found is not lost.
    static let lastWords = "\n\nTHIS IS YOUR LAST TURN. Answer with `done` now: what you have found so far, and what is still missing."

    private var looks = 0
    private var newest = 0
    private var seen: Set<Int> = []
    private var text = ""

    /// To be asked at every look, once.
    mutating func isLast(_ look: ErrandLook) -> Bool {
        looks += 1
        if let text = look.text { self.text = text }
        if let page = look.snapshot, seen.insert(Self.mark(of: page, text: text, from: look.textFrom)).inserted { newest = looks }
        return looks >= min(Self.most, max(Self.sure, newest + Self.withoutNews))
    }

    /// The same for the same page in the same place. A clock or a counter that moves on makes no new page.
    private static func mark(of page: ErrandLook.Snapshot, text: String, from: Int) -> Int {
        func words(_ text: String) -> String { String(text.unicodeScalars.filter { !("0"..."9").contains($0) }) }
        var mark = Hasher()
        mark.combine(page.url.prefix { $0 != "#" })
        mark.combine(from)
        mark.combine(words(text))
        for control in page.elements { mark.combine(words(control.name)) }
        return mark.finalize()
    }
}
