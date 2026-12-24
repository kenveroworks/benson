import Accelerate
import Foundation

/// Made-up rooms for the talk-over tests: what a computer's microphone hears of its own speakers and of somebody
/// speaking near it. Everything comes from a name, so the same name always gives the same room. 16 kHz.
struct SeededRandom: RandomNumberGenerator {
    private var state: UInt64

    init(_ name: String) {
        state = name.utf8.reduce(0xCBF2_9CE4_8422_2325) { ($0 ^ UInt64($1)) &* 0x100_0000_01B3 }
    }

    mutating func next() -> UInt64 {
        state &+= 0x9E37_79B9_7F4A_7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
        z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
        return z ^ (z >> 31)
    }

    mutating func uniform(_ a: Double, _ b: Double) -> Double { Double.random(in: a...b, using: &self) }
    mutating func normal() -> Double {
        (-2 * log(Double.random(in: 1e-12...1, using: &self))).squareRoot() * cos(2 * .pi * Double.random(in: 0...1, using: &self))
    }
    mutating func pick<T>(_ from: [T]) -> T { from[Int(next() % UInt64(from.count))] }
}

struct TalkOverRoom {
    static let rate = 16_000.0

    /// From the speakers to the microphone, both speakers together: they play the same.
    var speakerPath: [Float]
    /// The speaker itself: small, uneven, a little distorted, perhaps with a limiter; how loud it is driven.
    var filters: [Biquad]
    var drive: Float
    var gain: Float
    var hasLimiter: Bool
    /// The microphone runs this much behind what Benson plays, and drifts by this many parts per million.
    var lag: Int
    var drift: Double
    /// Levels in dB below full scale: Benson's voice at the microphone, a person at the computer, the room's noise.
    var echoLevel: Double
    var personLevel: Double
    var noiseLevel: Double
    var size: [Double]
    var microphone: [Double]
    var reverberation: Double

    init(_ name: String, echoLevel: Double? = nil, personLevel: Double? = nil, longestLagMs: Double = 120) {
        var r = SeededRandom("room:" + name)
        size = [r.uniform(2.6, 6), r.uniform(2.4, 5), r.uniform(2.3, 3)]
        reverberation = r.uniform(0.18, 0.65)
        microphone = [size[0] * r.uniform(0.3, 0.7), size[1] * r.uniform(0.3, 0.7), 0.85]
        let isLaptop = r.pick([true, true, true, false])
        let spread = isLaptop ? 0.14 : r.uniform(0.35, 0.6), away = isLaptop ? 0.05 : r.uniform(0.2, 0.7)
        speakerPath = []
        for side in [-1.0, 1.0] {
            let at = [microphone[0] + side * spread, min(size[1] - 0.1, microphone[1] + away), microphone[2] + 0.02]
            let h = Self.response(&r, size: size, from: at, to: microphone, reverberation: reverberation)
            speakerPath = speakerPath.isEmpty ? h : zip(speakerPath, h).map { $0 + $1 }
        }
        filters = [
            .highPass(r.uniform(120, 260)), .peak(r.uniform(900, 3_500), gain: r.uniform(-4, 6)),
            .peak(r.uniform(300, 900), gain: r.uniform(-5, 3))
        ]
        drive = Float(r.pick([0.3, 1, 2, 4]))
        gain = Self.fromDB(r.uniform(-8, 6))
        hasLimiter = r.pick([false, true])
        lag = Int(r.uniform(5, longestLagMs) * 16)
        drift = r.pick([0, 0, 20, -40, 80])
        let echo = r.uniform(-45, -18), person = r.uniform(-38, -26)
        self.echoLevel = echoLevel ?? echo
        self.personLevel = personLevel ?? person
        noiseLevel = r.uniform(-72, -58)
    }

    /// What the microphone hears of `played` (Benson's voice at its usual level: 0.1 in the loud parts).
    func echo(of played: [Float]) -> [Float] {
        var y = Self.resampled(played.map { $0 * gain }, driftPPM: drift)
        for f in filters { y = f.run(y) }
        if hasLimiter {
            var envelope: Float = 0
            for i in 0..<y.count {
                let a = abs(y[i])
                envelope += (a - envelope) * (a > envelope ? 0.02 : 0.0004)
                y[i] /= 1 + 3 * max(0, envelope - 0.08)
            }
        }
        y = y.map { v in
            let u = v * drive
            return (tanh(u) + (abs(u) < 1 ? 0.03 * drive * u * u : 0)) / drive
        }
        return [Float](repeating: 0, count: lag) + Self.convolve(y, speakerPath).dropLast(lag)
    }

    /// Somebody in the room: `distance` metres from the microphone.
    func person(_ clip: [Float], distance: Double, name: String) -> [Float] {
        var r = SeededRandom("person:" + name)
        let angle = r.uniform(0.2, .pi - 0.2)
        let at = [
            min(size[0] - 0.1, max(0.1, microphone[0] + distance * cos(angle))),
            min(size[1] - 0.1, max(0.1, microphone[1] - distance * sin(angle))), 1.15
        ]
        return Self.convolve(clip, Self.response(&r, size: size, from: at, to: microphone, reverberation: reverberation))
    }

    func noise(_ count: Int, name: String) -> [Float] {
        var r = SeededRandom("noise:" + name)
        let level = Self.fromDB(noiseLevel)
        var pink: Float = 0
        return (0..<count).map { _ in
            pink = 0.92 * pink + Float(r.normal()) * 0.4
            return pink * level
        }
    }

    // MARK: - Pieces

    static func fromDB(_ v: Double) -> Float { Float(pow(10, v / 20)) }

    /// The level of the loud parts: 20 ms pieces within 20 dB of the loudest.
    static func loudness(_ x: [Float]) -> Float {
        var p: [Float] = []
        var i = 0
        while i + 320 <= x.count {
            p.append(x[i..<i + 320].reduce(0) { $0 + $1 * $1 } / 320)
            i += 320
        }
        guard let top = p.sorted().dropLast(p.count / 50).last, top > 0 else { return 0 }
        let loud = p.filter { $0 > top / 100 }
        return (loud.reduce(0, +) / Float(max(1, loud.count))).squareRoot()
    }

    static func atLevel(_ x: [Float], _ level: Float) -> [Float] {
        let g = level / max(1e-7, loudness(x))
        return x.map { $0 * g }
    }

    static func convolve(_ x: [Float], _ h: [Float]) -> [Float] {
        let padded = [Float](repeating: 0, count: h.count - 1) + x + [Float](repeating: 0, count: 8)
        let backwards = Array(h.reversed())
        var out = [Float](repeating: 0, count: x.count)
        vDSP_conv(padded, 1, backwards, 1, &out, 1, vDSP_Length(x.count), vDSP_Length(h.count))
        return out
    }

    /// A box by mirror images, with a little scatter so that it does not ring like one.
    static func response(_ r: inout SeededRandom, size: [Double], from s: [Double], to m: [Double], reverberation: Double) -> [Float] {
        let speed = 343.0, volume = size[0] * size[1] * size[2]
        let walls = 2 * (size[0] * size[1] + size[1] * size[2] + size[0] * size[2])
        let keeps = (1 - min(0.95, 0.161 * volume / (walls * reverberation))).squareRoot()
        let n = Int(min(0.6, reverberation * 0.9 + 0.05) * rate)
        var h = [Float](repeating: 0, count: n + 2)
        let reach = size.map { Int((Double(n) / rate * speed / (2 * $0)).rounded(.up)) }
        for x in -reach[0]...reach[0] {
            for y in -reach[1]...reach[1] {
                for z in -reach[2]...reach[2] {
                    for q in 0..<8 {
                        let side = [q & 1, (q >> 1) & 1, (q >> 2) & 1], cell = [x, y, z]
                        let isDirect = x == 0 && y == 0 && z == 0 && q == 0
                        var square = 0.0, bounces = 0
                        for k in 0..<3 {
                            let scatter = isDirect ? 0 : r.uniform(-0.04, 0.04)
                            let d = (1 - 2 * Double(side[k])) * s[k] + 2 * Double(cell[k]) * size[k] - m[k] + scatter
                            square += d * d
                            bounces += abs(cell[k] - side[k]) + abs(cell[k])
                        }
                        let distance = max(0.05, square.squareRoot()), t = distance / speed * rate
                        guard t < Double(n) else { continue }
                        let a = Float(pow(keeps, Double(bounces)) / distance), i = Int(t), f = Float(t - Double(i))
                        h[i] += a * (1 - f)
                        h[i + 1] += a * f
                    }
                }
            }
        }
        return h
    }

    private static func resampled(_ x: [Float], driftPPM: Double) -> [Float] {
        guard driftPPM != 0 else { return x }
        return (0..<x.count).map { i in
            let t = Double(i) * (1 + driftPPM * 1e-6), k = Int(t), f = Float(t - Double(k))
            guard k >= 1, k + 2 < x.count else { return k < x.count ? x[k] : 0 }
            let a = x[k - 1], b = x[k], c = x[k + 1], d = x[k + 2]
            return b + 0.5 * f * (c - a + f * (2 * a - 5 * b + 4 * c - d + f * (3 * (b - c) + d - a)))
        }
    }

    struct Biquad {
        var b0 = 1.0, b1 = 0.0, b2 = 0.0, a1 = 0.0, a2 = 0.0

        static func highPass(_ f: Double, q: Double = 0.7) -> Biquad {
            let w = 2 * .pi * f / rate, a = sin(w) / (2 * q), c = cos(w), n = 1 + a
            return Biquad(b0: (1 + c) / 2 / n, b1: -(1 + c) / n, b2: (1 + c) / 2 / n, a1: -2 * c / n, a2: (1 - a) / n)
        }

        static func peak(_ f: Double, gain: Double, q: Double = 1) -> Biquad {
            let g = pow(10, gain / 40), w = 2 * .pi * f / rate, a = sin(w) / (2 * q), c = cos(w), n = 1 + a / g
            return Biquad(b0: (1 + a * g) / n, b1: -2 * c / n, b2: (1 - a * g) / n, a1: -2 * c / n, a2: (1 - a / g) / n)
        }

        func run(_ x: [Float]) -> [Float] {
            var z1 = 0.0, z2 = 0.0
            return x.map { v in
                let v = Double(v), y = b0 * v + z1
                z1 = b1 * v - a1 * y + z2
                z2 = b2 * v - a2 * y
                return Float(y)
            }
        }
    }
}

/// Sounds with no words in them, made up: coughs, knocks, claps, keys, a chair, a hum.
enum TalkOverNoise {
    static let kinds = ["cough", "two coughs", "clap", "door", "keys", "chair", "laugh", "hum", "cup"]

    static func make(_ kind: String, name: String) -> [Float] {
        var r = SeededRandom("sound:" + kind + name)
        func burst(_ seconds: Double, attack: Double, decay: Double, bands: [(Double, Double)]) -> [Float] {
            let n = Int(seconds * TalkOverRoom.rate)
            let white = (0..<n).map { i -> Float in
                let t = Double(i) / TalkOverRoom.rate
                return Float(r.normal() * min(1, t / attack) * exp(-t / decay))
            }
            return bands.reduce([Float](repeating: 0, count: n)) { sum, band in
                let f = TalkOverRoom.Biquad.peak(band.0, gain: band.1, q: 2).run(white)
                return zip(sum, f).map { $0 + $1 }
            }
        }
        func silence(_ seconds: Double) -> [Float] { [Float](repeating: 0, count: Int(seconds * TalkOverRoom.rate)) }
        /// A voice without words: a buzz through two resonances.
        func voiced(_ seconds: Double, pitch: Double, _ f1: Double, _ f2: Double) -> [Float] {
            var phase = 0.0
            let n = Int(seconds * TalkOverRoom.rate)
            let buzz = (0..<n).map { i -> Float in
                let t = Double(i) / TalkOverRoom.rate
                phase += pitch * (1 - 0.2 * t / seconds) / TalkOverRoom.rate
                return Float((phase - phase.rounded(.down) - 0.5) * sin(.pi * min(1, t / seconds)) + r.normal() * 0.05)
            }
            return TalkOverRoom.Biquad.peak(f2, gain: 18, q: 4).run(TalkOverRoom.Biquad.peak(f1, gain: 22, q: 4).run(buzz))
        }
        func cough() -> [Float] {
            let pop = burst(0.06, attack: 0.002, decay: 0.03, bands: [(700, 12), (1_500, 14), (3_000, 8)])
            let tail = voiced(r.uniform(0.12, 0.25), pitch: r.uniform(110, 220), r.uniform(550, 800), r.uniform(1_200, 1_700))
            let air = burst(tail.count > 0 ? Double(tail.count) / TalkOverRoom.rate : 0.2, attack: 0.01, decay: 0.12, bands: [(900, 10), (1_800, 12)])
            return pop + zip(tail, air).map { $0 * 0.5 + $1 * 0.7 }
        }
        switch kind {
        case "cough": return cough()
        case "two coughs": return cough() + silence(0.18) + cough()
        case "clap": return burst(0.12, attack: 0.001, decay: 0.02, bands: [(1_200, 10), (2_500, 8)])
        case "door": return burst(0.5, attack: 0.003, decay: 0.09, bands: [(120, 20), (300, 12)])
        case "keys":
            return (0..<12).flatMap { _ in
                burst(0.04, attack: 0.001, decay: 0.008, bands: [(2_500, 10), (4_500, 12)]) + silence(r.uniform(0.05, 0.16))
            }
        case "chair": return burst(0.7, attack: 0.15, decay: 0.4, bands: [(450, 24), (900, 20)])
        case "laugh":
            return (0..<5).flatMap { i in
                voiced(0.11, pitch: 260 - Double(i) * 12, 700, 1_300) + silence(0.07)
            }
        case "hum": return voiced(1.6, pitch: 130, 280, 900)
        default: return burst(0.25, attack: 0.001, decay: 0.05, bands: [(2_200, 26), (3_700, 22)])
        }
    }
}
