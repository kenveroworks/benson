import Foundation

/// Speech-like sound made from nothing but code: a made-up speaker says made-up syllables. It has the rhythm, pitch,
/// resonances and hiss of speech and no words. The talk-over detector is trained on this alone, so nobody's voice is in
/// it, and every real or system voice in the tests is new to it.
struct MadeUpSpeaker {
    private var r: SeededRandom
    private let pitch: Double
    private let tract: Double
    private let pace: Double
    private let breath: Double
    private let tilt: Double
    private let lips: Float

    init(_ name: String) {
        r = SeededRandom("speaker:" + name)
        pitch = exp(r.uniform(log(80), log(270)))
        // Higher voices come from shorter throats, mostly.
        tract = min(1.25, max(0.85, 0.75 + pitch / 600 + r.uniform(-0.08, 0.1)))
        pace = r.uniform(0.75, 1.35)
        breath = r.uniform(0.01, 0.12)
        tilt = r.uniform(0.55, 0.95)
        lips = Float(r.uniform(-0.2, 0.8))
    }

    private static let vowels: [[Double]] = [
        [280, 2_250, 2_900], [400, 2_000, 2_550], [550, 1_800, 2_500], [700, 1_700, 2_450], [730, 1_100, 2_450],
        [570, 850, 2_400], [440, 1_000, 2_250], [310, 870, 2_250], [500, 1_500, 2_500], [640, 1_200, 2_400], [490, 1_350, 1_700]
    ]
    private enum Start { case hiss, burst, hum, glide, none }

    /// About `seconds` of talk: phrases of syllables with pauses between them.
    mutating func talk(seconds: Double) -> [Float] {
        let rate = TalkOverRoom.rate
        var out: [Float] = []
        while Double(out.count) / rate < seconds {
            out += phrase(syllables: Int(r.uniform(1, 14)))
            out += [Float](repeating: 0, count: Int(r.uniform(0.05, 0.6) * rate))
        }
        return out
    }

    mutating func phrase(syllables: Int) -> [Float] {
        let rate = TalkOverRoom.rate
        var out: [Float] = []
        var from = r.pick(Self.vowels), phase = 0.0
        var states = [[Double]](repeating: [0, 0], count: 4)
        let fall = r.uniform(0.7, 1.05), top = r.uniform(1.0, 1.3)
        var smooth = 0.0
        for k in 0..<max(1, syllables) {
            let along = Double(k) / Double(max(1, syllables))
            let stress = r.uniform(0.35, 1)
            let start = r.pick([Start.hiss, .hiss, .burst, .burst, .hum, .glide, .none])
            let to = r.pick(Self.vowels)
            let voiced = r.uniform(0.07, 0.2) / pace, onset = r.uniform(0.03, 0.11) / pace
            let hissAt = r.uniform(1_800, 6_500), hissWide = r.uniform(0.6, 2.5), hissLoud = r.uniform(0.05, 0.4)
            // The consonant.
            let n0 = start == .none ? 0 : Int(onset * rate)
            var hiss = TalkOverRoom.Biquad.peak(hissAt, gain: 24, q: hissWide)
            hiss.b0 *= 0.1; hiss.b1 *= 0.1; hiss.b2 *= 0.1
            if start == .hiss || start == .burst {
                let closed = start == .burst ? Int(0.6 * Double(n0)) : 0
                let raw = (0..<n0).map { i -> Float in
                    guard i >= closed else { return 0 }
                    let t = Double(i - closed) / Double(max(1, n0 - closed))
                    let shape = start == .burst ? exp(-4 * t) : sin(.pi * min(1, 0.1 + t))
                    return Float(r.normal() * shape * hissLoud * stress)
                }
                out += hiss.run(raw)
            }
            // The vowel, gliding from the last one, with its pitch.
            let n1 = Int(voiced * rate) + (start == .hum || start == .glide ? n0 : 0)
            let bend = r.uniform(-0.12, 0.12)
            for i in 0..<n1 {
                let t = Double(i) / Double(n1)
                let f0 = pitch * (top + (fall - top) * (along + t / Double(max(1, syllables)))) * (1 + bend * t) * (1 + 0.01 * r.normal())
                phase += f0 / rate
                if phase >= 1 { phase -= 1 }
                // A glottal pulse: slow opening, quick closing.
                let pulse = phase < 0.6 ? 0.5 - 0.5 * cos(.pi * phase / 0.6) : (phase < 0.75 ? cos(0.5 * .pi * (phase - 0.6) / 0.15) : 0)
                smooth = tilt * smooth + (1 - tilt) * (pulse - 0.35 + breath * r.normal())
                let mix = min(1, t / 0.45)
                var x = pulse - 0.35 - smooth * 0.8 + breath * r.normal()
                let isHum = start == .hum && i < n0
                for f in 0..<4 {
                    let hz = min(7_200, tract * (f < 3 ? from[f] * (1 - mix) + to[f] * mix : 3_700) * (isHum && f > 0 ? 1.1 : 1) * (isHum && f == 0 ? 0.6 : 1))
                    let wide = [70.0, 100, 150, 250][f] * (isHum ? 2 : 1)
                    let radius = exp(-.pi * wide / rate), angle = 2 * .pi * hz / rate
                    let gain = 1 - 2 * radius * cos(angle) + radius * radius
                    let y = gain * x + 2 * radius * cos(angle) * states[f][0] - radius * radius * states[f][1]
                    states[f][1] = states[f][0]
                    states[f][0] = y
                    x = f == 0 ? y : y * 1.6 + x * 0.12
                }
                let shape = min(1, t / 0.12) * min(1, (1 - t) / 0.2)
                out.append(Float(x * shape * stress * (isHum ? 0.5 : 1) * 3))
            }
            from = to
            if r.next() % 5 == 0 { out += [Float](repeating: 0, count: Int(r.uniform(0.01, 0.06) * rate)) }
        }
        // How bright the voice leaves the lips.
        var last: Float = 0
        return out.map { v in
            let y = v - lips * last
            last = v
            return y
        }
    }
}
