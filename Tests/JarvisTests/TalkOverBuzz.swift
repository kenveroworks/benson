import Foundation

/// A buzz with the rhythm of speech, for comparing the Mac app's numbers with the Windows and Linux app's:
/// `TalkOverTests.cs` makes the same one, sample for sample.
enum TalkOverBuzz {
    private struct Dice {
        private var state: UInt64

        init(_ name: String) { state = name.utf8.reduce(0xCBF2_9CE4_8422_2325) { ($0 ^ UInt64($1)) &* 0x100_0000_01B3 } }

        mutating func next(_ a: Double, _ b: Double) -> Double {
            state &+= 0x9E37_79B9_7F4A_7C15
            var z = state
            z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
            z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
            z ^= z >> 31
            return a + (b - a) * (Double(z >> 11) / 9_007_199_254_740_992)
        }
    }

    static func talk(_ name: String, count: Int, pitch: Double, level: Double) -> [Float] {
        var dice = Dice(name), out = [Float](repeating: 0, count: count), phase = 0.0, at = 0
        while at < count {
            let voiced = Int(16_000 * dice.next(0.08, 0.25)), pause = Int(16_000 * dice.next(0.02, 0.12))
            let first = dice.next(300, 800), second = dice.next(900, 2_300), strength = dice.next(0.4, 1), bend = dice.next(-0.15, 0.15)
            for i in 0..<min(voiced, count - at) {
                let t = Double(i) / Double(voiced), f0 = pitch * (1 + bend * t)
                phase += f0 / 16_000
                var sum = 0.0, h = 1.0
                while h * f0 < 6_000 {
                    let a = (h * f0 - first) / 120, b = (h * f0 - second) / 180
                    sum += (1 / (1 + a * a) + 0.5 / (1 + b * b)) * sin(2 * .pi * h * phase)
                    h += 1
                }
                out[at + i] = Float(sum * sin(.pi * t) * strength * level)
            }
            at += voiced + pause
        }
        return out
    }

    /// What a microphone hears of it: late, softer, and from a few walls.
    static func echo(_ played: [Float], lag: Int, gain: Double) -> [Float] {
        let ways: [(Int, Double)] = [(0, 1), (37, -0.45), (91, 0.3), (240, -0.22), (611, 0.15), (1_402, 0.08)]
        return played.indices.map { i in
            Float(ways.reduce(0.0) { $0 + (i - lag - $1.0 >= 0 ? $1.1 * Double(played[i - lag - $1.0]) : 0) } * gain)
        }
    }

    /// Benson speaks for eight seconds; from the fifth on a person does too.
    static func scene(_ name: String) -> (mic: [Float], played: [Float]) {
        let n = 8 * 16_000
        let played = talk(name + "-reply", count: n, pitch: 118, level: 0.12), person = talk(name + "-person", count: n, pitch: 205, level: 0.09)
        var mic = echo(played, lag: 1_130, gain: 0.2), dice = Dice(name)
        for i in 0..<n { mic[i] += Float(dice.next(-1, 1) * 0.0006) + (i >= 5 * 16_000 ? person[i] : 0) }
        return (mic, played)
    }
}
