import Foundation
@testable import JarvisCore

/// One reply in a made-up room, and what else the microphone hears while Benson speaks. Benson's voice can be turned
/// down or off on the way, as the app does when somebody speaks: the microphone hears less of it from then on.
struct TalkOverScene {
    enum Kind: String, CaseIterable { case said, own, bystander, noise }

    /// From the decision to turn the voice down until the samples on their way out are quieter.
    var reaction = 512

    var id: String
    var kind: Kind
    /// What was said over the reply.
    var said: String
    /// What Benson plays, at the volume it had at each moment.
    private(set) var played: [Float]
    /// Where the reply under test starts, and where the person starts and ends. Samples at 16 kHz.
    var replyAt: Int
    var start: Int
    var end: Int
    var room: TalkOverRoom
    /// Levels in dB below full scale.
    var overLevel: Double

    private let full: [Float]
    private let gain: Float
    /// Everything but Benson.
    private(set) var others: [Float]
    private var echo: [Float]
    private var volume: Float = 1

    var count: Int { played.count }

    /// `before`: a reply Benson gave earlier, so that it knows the room. Nil: the first one of the day.
    init(_ id: String, kind: Kind, before: [Float]?, reply: [Float], over: [Float]?, said: String = "", distance: Double = 0.5,
         level: Double? = nil, at fraction: Double? = nil, room given: TalkOverRoom? = nil) {
        var r = SeededRandom("scene:" + id)
        let room = given ?? TalkOverRoom(id)
        let quiet = { (s: Double) in [Float](repeating: 0, count: Int(s * 16_000)) }
        var p = quiet(0.5)
        if let before { p += before + quiet(0.75) }
        replyAt = p.count
        p += reply
        start = 0
        end = 0
        if let over {
            start = replyAt + Int((fraction ?? r.uniform(0.1, 0.8)) * Double(reply.count))
            end = start + over.count
            p += [Float](repeating: 0, count: max(0, end - p.count))
        }
        p += quiet(1.5)
        echo = room.echo(of: p)
        gain = TalkOverRoom.fromDB(room.echoLevel) / max(1e-7, TalkOverRoom.loudness(echo))
        others = room.noise(p.count, name: id)
        overLevel = level ?? room.personLevel
        if let over {
            let near = TalkOverRoom.atLevel(room.person(over, distance: distance, name: id), TalkOverRoom.fromDB(overLevel))
            for i in 0..<near.count where start + i < others.count { others[start + i] += near[i] }
        }
        self.id = id
        self.kind = kind
        self.said = said
        self.room = room
        full = p
        played = p
    }

    func mic(_ range: Range<Int>) -> [Float] { range.map { max(-1, min(1, echo[$0] * gain + others[$0])) } }

    /// Benson's voice is at `new` times its usual volume from a moment after `now` on.
    mutating func setVolume(_ new: Float, at now: Int) {
        let from = now + reaction, old = volume
        volume = new
        guard from < played.count, new != old else { return }
        for i in from..<played.count { played[i] = full[i] * (new + (old - new) * max(0, 1 - Float(i - from) / 320)) }
        echo = room.echo(of: played)
    }
}
