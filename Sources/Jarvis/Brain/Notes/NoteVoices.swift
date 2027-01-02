import Foundation

/// Who of the others in a call said which line, told by their voices alone. A name on the wrong line does harm and a missing
/// one does not, so a line is only somebody's where that is clear. In made-up calls out of 12 free meeting recordings, about
/// three of four lines get a person, and 97 to 98 of 100 of those the right one. One other person was never taken for two.
enum NoteVoices {
    /// Voices that differ less than this on average are one person's. 0: the same, 1: nothing in common.
    static let onePerson: Float = 0.55
    /// Whoever spoke less than this, in seconds or of everything the others said, is not told from the rest.
    static let fewestSeconds = 10.0, smallestShare = 0.05
    /// By how much more a line has to be like one person than like the next.
    static let clear: Float = 0.25
    /// A very long call is put into groups by its longest lines. The others only join them.
    static let most = 1_500

    /// The person of each line, counted from 0 in the order in which they first speak, or nil where it is not clear. With only
    /// one other person there is nobody to tell apart, and every line is nil.
    static func people(_ lines: [CallerVoice.Heard?]) -> [Int?] {
        let voices = lines.map { $0.flatMap { unit($0.voice) } }, nobody = [Int?](repeating: nil, count: lines.count)
        let seconds = lines.map { $0?.seconds ?? 0 }
        let told = Array(lines.indices.filter { voices[$0] != nil && lines[$0]?.isEnough == true }
            .sorted { (seconds[$0], $1) > (seconds[$1], $0) }.prefix(most)).sorted()
        guard told.count > 1 else { return nobody }

        let groups = Dictionary(grouping: zip(told, groups(told.compactMap { voices[$0] })), by: \.1).mapValues { $0.map(\.0) }
        let fewest = max(fewestSeconds, smallestShare * seconds.reduce(0, +))
        func middle(_ of: [Int]) -> [Float] { unit(sum(of.compactMap { i in voices[i].map { ($0, Float(seconds[i])) } })) ?? [] }
        var middles = groups.values.filter { $0.reduce(0) { $0 + seconds[$1] } >= fewest }.sorted { $0[0] < $1[0] }.map(middle)
        guard middles.count > 1 else { return nobody }

        // Everybody's clear lines once more, by whose voice they are nearest to, so that a poor start does no harm.
        for _ in 0..<2 {
            let clearly = Dictionary(grouping: told) { i in voices[i].flatMap { nearest($0, middles) } ?? -1 }
            for person in middles.indices { if let lines = clearly[person] { middles[person] = middle(lines) } }
        }
        let people = voices.map { $0.flatMap { nearest($0, middles) } }
        let order = people.reduce(into: [Int]()) { all, person in if let person, !all.contains(person) { all.append(person) } }
        return order.count < 2 ? nobody : people.map { $0.flatMap(order.firstIndex) }
    }

    /// Whose voice it is most like, where that is clear.
    private static func nearest(_ voice: [Float], _ middles: [[Float]]) -> Int? {
        let like = middles.map { likeness(voice, $0) }
        guard let best = like.indices.max(by: { like[$0] < like[$1] }) else { return nil }
        let next = like.indices.filter { $0 != best }.map { like[$0] }.max() ?? -.infinity
        return like[best] - next >= clear ? best : nil
    }

    /// Puts together the two groups that are most alike, again and again, while they are near enough on average.
    private static func groups(_ voices: [[Float]]) -> [Int] {
        let count = voices.count
        var apart = [Float](repeating: 0, count: count * count)
        for i in 0..<count {
            for k in 0..<i {
                apart[i * count + k] = 1 - likeness(voices[i], voices[k])
                apart[k * count + i] = apart[i * count + k]
            }
        }
        var group = Array(0..<count), size = [Float](repeating: 1, count: count), isLeft = [Bool](repeating: true, count: count)
        // From one group to its nearest, and on from there, until two are each other's nearest. Those two belong together,
        // whatever happens to the rest, so this finds the same groups as looking at all pairs every time.
        var way: [Int] = [], left = count
        while left > 1 {
            if way.isEmpty { way.append(isLeft.firstIndex(of: true) ?? 0) }
            let at = way[way.count - 1], before = way.count > 1 ? way[way.count - 2] : nil
            var next = before, near = before.map { apart[at * count + $0] } ?? .infinity
            for k in 0..<count where isLeft[k] && k != at && apart[at * count + k] < near { (next, near) = (k, apart[at * count + k]) }
            guard let before, next == before else {
                // There is always a next one while two are left.
                guard let next else { break }
                way.append(next)
                continue
            }
            way.removeLast(2)
            if near <= onePerson {
                let old = group[before], new = group[at]
                for k in 0..<count where group[k] == old { group[k] = new }
            }
            for k in 0..<count {
                let mean = (size[at] * apart[at * count + k] + size[before] * apart[before * count + k]) / (size[at] + size[before])
                (apart[at * count + k], apart[k * count + at]) = (mean, mean)
            }
            (size[at], isLeft[before]) = (size[at] + size[before], false)
            left -= 1
        }
        return group
    }

    private static func likeness(_ a: [Float], _ b: [Float]) -> Float {
        a.withUnsafeBufferPointer { a in
            b.withUnsafeBufferPointer { b in
                var sum: Float = 0
                for i in 0..<min(a.count, b.count) { sum += a[i] * b[i] }
                return sum
            }
        }
    }

    private static func sum(_ all: [(voice: [Float], weight: Float)]) -> [Float] {
        guard var sum = all.first.map({ [Float](repeating: 0, count: $0.voice.count) }) else { return [] }
        for (voice, weight) in all { for i in 0..<min(sum.count, voice.count) { sum[i] += voice[i] * weight } }
        return sum
    }

    private static func unit(_ voice: [Float]) -> [Float]? {
        let length = likeness(voice, voice).squareRoot()
        return length > 1e-6 ? voice.map { $0 / length } : nil
    }
}
