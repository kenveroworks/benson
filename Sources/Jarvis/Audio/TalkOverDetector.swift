import Accelerate
import Foundation

/// Tells a person from what is left of Benson's own voice. It looks at what `EchoPathFilter` made of each 16 ms block:
/// how much of the microphone Benson's voice explains, frequency band by frequency band, and what is left. Out come
/// how likely somebody is speaking, and how much of each band to keep so that mostly the person remains.
///
/// A small recurrent network learned both from speech-like sound made by code (`Tests/JarvisTests/TalkOverSpeech.swift`)
/// in made-up rooms: nobody's voice is in it. The same numbers run on Windows and Linux:
/// `Resources/Shared/talk-over.json`.
struct TalkOverDetector {
    static let fileName = "talk-over.json"
    static let bands = 32
    static let inputs = bands * 5 + 4
    /// Edges of the bands in bins of 31.25 Hz: 60 Hz to 7.5 kHz.
    static let edges = [
        2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 23, 26, 29, 32, 36, 40, 45, 50, 56, 62, 69, 77, 86, 96, 107, 119, 132, 147, 163, 181, 200, 220, 240
    ]

    struct Result {
        /// Over the last 100 ms: above 0, more likely than not that somebody speaks.
        var score: Float
        /// How much of each band to keep, 0 to 1, of the block `Weights.ahead` before this one.
        var gains: [Float]
    }

    struct Weights: Sendable {
        var middle = 0
        var memory = 0
        /// The gains of one block are for the block this many before it.
        var ahead = 0
        var inWeights: [Float] = [], inBias: [Float] = []
        var gateInput: [Float] = [], gateMemory: [Float] = []
        var gateInputBias: [Float] = [], gateMemoryBias: [Float] = []
        var scoreWeights: [Float] = [], scoreBias: [Float] = []
        var gainWeights: [Float] = [], gainBias: [Float] = []

        /// Nil for a file with the wrong shape.
        init?(_ data: Data) {
            guard let file = try? JSONDecoder().decode(File.self, from: data), file.bands == TalkOverDetector.bands else { return nil }
            middle = file.middle
            memory = file.memory
            ahead = file.ahead
            guard (0...8).contains(ahead) else { return nil }
            let n = file.middle, k = file.memory, bands = file.bands
            let shapes: [(String, Int, WritableKeyPath<Weights, [Float]>)] = [
                ("inWeights", n * TalkOverDetector.inputs, \.inWeights), ("inBias", n, \.inBias),
                ("gateInput", 3 * k * n, \.gateInput), ("gateMemory", 3 * k * k, \.gateMemory),
                ("gateInputBias", 3 * k, \.gateInputBias), ("gateMemoryBias", 3 * k, \.gateMemoryBias),
                ("scoreWeights", k, \.scoreWeights), ("scoreBias", 1, \.scoreBias),
                ("gainWeights", bands * k, \.gainWeights), ("gainBias", bands, \.gainBias)
            ]
            for (name, count, place) in shapes {
                guard let array = file.arrays[name], let bytes = Data(base64Encoded: array.values).map([UInt8].init),
                      bytes.count == 2 * count, count > 0 else { return nil }
                self[keyPath: place] = (0..<count).map { i -> Float in
                    let bits = UInt16(bytes[2 * i]) | UInt16(bytes[2 * i + 1]) << 8
                    return Float(Int16(bitPattern: bits)) * array.scale
                }
            }
        }

        private struct File: Decodable {
            struct Array: Decodable {
                /// Value of one step of the 16-bit numbers in `values` (little-endian, base64).
                var scale: Float
                var values: String
            }
            var bands, middle, memory, ahead: Int
            var arrays: [String: Array]
        }
    }

    /// The numbers that come with the app. Nil when the file is missing: Benson then stays deaf while it speaks.
    static let bundled: Weights? = VoiceLexicon.sharedResourceDirectories().lazy
        .compactMap { try? Data(contentsOf: $0.appendingPathComponent(fileName)) }
        .compactMap(Weights.init).first

    private let w: Weights
    private var state: [Float]
    private var lastEcho = [Float](repeating: 0, count: bands)
    private var quiet = [Float](repeating: 0, count: bands)
    private var recent = [Float](repeating: 0, count: 6)
    private var blocks = 0

    init(_ weights: Weights) {
        w = weights
        state = [Float](repeating: 0, count: weights.memory)
    }

    /// What the network last saw, for training it.
    private(set) var lastInputs: [Float] = []

    /// One block. `mic` is the power of the raw microphone per bin, `learned` how many samples of Benson's voice the
    /// filter has learned from.
    mutating func judge(mic: [Float], _ b: EchoPathFilter.Block, learned: Int) -> Result {
        let m = Self.levels(mic), e = Self.levels(b.cleanPower), h = Self.levels(b.echoPower), missed = Self.levels(b.missedPower)
        var x = [Float](repeating: 0, count: Self.inputs)
        for i in 0..<Self.bands {
            // Echo that lingers in the room, and what is there in the quiet moments.
            lastEcho[i] = blocks == 0 ? h[i] : max(h[i], lastEcho[i] - 0.065)
            quiet[i] = blocks == 0 ? e[i] : min(e[i], quiet[i] + 0.004)
            x[i] = e[i] - m[i]
            x[Self.bands + i] = e[i] - lastEcho[i]
            x[2 * Self.bands + i] = h[i] - m[i]
            x[3 * Self.bands + i] = missed[i] - e[i]
            x[4 * Self.bands + i] = e[i] - quiet[i] - 1
        }
        let n = 5 * Self.bands
        for i in 0..<n { x[i] = min(4, max(-4, x[i] * 0.7)) }
        // How far the filter has got, and how loud everything is.
        x[n] = 2 * min(1, Float(learned) / 48_000) - 1
        x[n + 1] = Self.loudness(mic)
        x[n + 2] = Self.loudness(b.cleanPower)
        x[n + 3] = Self.loudness(b.echoPower)
        lastInputs = x
        step(x)
        recent[blocks % recent.count] = Self.times(w.scoreWeights, state, plus: w.scoreBias)[0]
        blocks += 1
        return Result(score: recent.reduce(0, +) / Float(recent.count),
                      gains: Self.times(w.gainWeights, state, plus: w.gainBias).map(Self.squash))
    }

    private static func loudness(_ power: [Float]) -> Float {
        min(4, max(-4, 0.7 * log10(power[edges[0]..<edges[bands]].reduce(0, +) + 1e-6)))
    }

    private static func levels(_ power: [Float]) -> [Float] {
        (0..<bands).map { b in
            var sum: Float = 0
            for i in edges[b]..<edges[b + 1] { sum += power[i] }
            return log10(sum / Float(edges[b + 1] - edges[b]) + 1e-8)
        }
    }

    /// One step of the network: a layer, then a gated recurrent unit.
    private mutating func step(_ x: [Float]) {
        let k = w.memory
        let z = Self.times(w.inWeights, x, plus: w.inBias).map { tanh($0) }
        let a = Self.times(w.gateInput, z, plus: w.gateInputBias), b = Self.times(w.gateMemory, state, plus: w.gateMemoryBias)
        for i in 0..<k {
            let reset = Self.squash(a[i] + b[i]), keep = Self.squash(a[k + i] + b[k + i])
            state[i] = (1 - keep) * tanh(a[2 * k + i] + reset * b[2 * k + i]) + keep * state[i]
        }
    }

    private static func squash(_ v: Float) -> Float { 1 / (1 + exp(-v)) }

    /// A matrix, row by row, times a vector.
    private static func times(_ matrix: [Float], _ v: [Float], plus bias: [Float]) -> [Float] {
        var out = [Float](repeating: 0, count: bias.count)
        vDSP_mmul(matrix, 1, v, 1, &out, 1, vDSP_Length(bias.count), 1, vDSP_Length(v.count))
        vDSP_vadd(out, 1, bias, 1, &out, 1, vDSP_Length(bias.count))
        return out
    }
}

/// Turns down the bands `TalkOverDetector` says are Benson's. The result runs one block (16 ms) behind.
struct TalkOverMask {
    private static let window: [Float] = (0..<EchoPathFilter.size).map { sin(.pi * (Float($0) + 0.5) / Float(EchoPathFilter.size)) }
    /// For each bin, the band below its place, and how far it is on the way to the next one.
    private static let places: [(band: Int, part: Float)] = {
        let e = TalkOverDetector.edges, last = TalkOverDetector.bands - 1
        let middle = (0...last).map { Float(e[$0] + e[$0 + 1] - 1) / 2 }
        return (0..<EchoPathFilter.bins).map { bin in
            guard let next = middle.firstIndex(where: { $0 > Float(bin) }) else { return (last, 0) }
            guard next > 0 else { return (0, 0) }
            return (next - 1, (Float(bin) - middle[next - 1]) / (middle[next] - middle[next - 1]))
        }
    }()

    private var before = [Float](repeating: 0, count: EchoPathFilter.block)
    private var overlap = [Float](repeating: 0, count: EchoPathFilter.block)

    mutating func apply(_ gains: [Float], to clean: [Float], using filter: EchoPathFilter) -> [Float] {
        let n = EchoPathFilter.block
        var s = filter.forward(zip(before + clean, Self.window).map { $0 * $1 })
        for i in 1..<EchoPathFilter.bins {
            let p = Self.places[i]
            let g = p.part == 0 ? gains[p.band] : gains[p.band] * (1 - p.part) + gains[p.band + 1] * p.part
            s.re[i] *= g
            s.im[i] *= g
        }
        let y = zip(filter.inverse(s), Self.window).map { $0 * $1 }
        let out = (0..<n).map { y[$0] + overlap[$0] }
        overlap = Array(y[n...])
        before = clean
        return out
    }
}
