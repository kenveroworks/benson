import Accelerate
import Foundation

/// Takes what the Mac plays out of what the microphone hears, by learning the way from the speakers to the microphone
/// (delay, volume, room). Linear, so the user's own words are left as they are. A partitioned-block Kalman filter in
/// the frequency domain: it keeps learning while the user talks over the sound, and says how much it explains.
///
/// 16 kHz, in blocks of 256 samples (16 ms). The reference may be stereo; the microphone hears both speakers, each
/// through its own path.
struct EchoPathFilter {
    static let block = 256
    static let size = 512
    static let bins = 256
    private static let log2n = vDSP_Length(9)

    /// How many blocks of the past the path may reach into: 0.32 s, for a room and what is left of the delay.
    let partitions: Int
    let channels: Int

    /// A complex spectrum, packed as vDSP does; the first bin (DC and Nyquist together) is always zero.
    struct Spectrum {
        var re = [Float](repeating: 0, count: EchoPathFilter.bins)
        var im = [Float](repeating: 0, count: EchoPathFilter.bins)
    }

    /// What one block came to.
    struct Block {
        /// The microphone without the speakers.
        var clean: [Float]
        /// The part of the microphone the filter says came from the speakers.
        var echo: [Float]
        /// Power per bin of the cleaned block, of the echo, and of the echo the filter expects to have missed.
        var cleanPower: [Float]
        var echoPower: [Float]
        var missedPower: [Float]
    }

    private let fft: FFTSetup
    private var history: [[Spectrum]]     // [channel][age]
    private var weights: [[Spectrum]]     // [channel][partition]
    private var doubt: [[[Float]]]        // [channel][partition][bin]: variance of each weight
    private var nearPower = [Float](repeating: 1e-6, count: EchoPathFilter.bins)
    private var lastInput: [[Float]]

    /// How fast the path may change. Closer to 1: steadier; lower: quicker after the volume or the lid moves.
    var memory: Float = 0.997
    /// How loud the first guess at the path is allowed to be, against the microphone's own level.
    var firstDoubt: Float = 1
    /// The levels of the first quarter second of sound, which set the scale of the path: a quiet speaker must not be
    /// taken for a loud one, or the filter starts by adding sound.
    private var started = false
    private var warmBlocks = 0
    private var micLevel = [Float](repeating: 0, count: EchoPathFilter.bins)
    private var playedLevel = [Float](repeating: 0, count: EchoPathFilter.bins)

    init(channels: Int = 2, partitions: Int = 20) {
        self.channels = channels
        self.partitions = partitions
        fft = EchoPathFilter.sharedSetup
        history = Array(repeating: Array(repeating: Spectrum(), count: partitions), count: channels)
        weights = Array(repeating: Array(repeating: Spectrum(), count: partitions), count: channels)
        doubt = Array(repeating: Array(repeating: [Float](repeating: 0, count: EchoPathFilter.bins), count: partitions), count: channels)
        lastInput = Array(repeating: [Float](repeating: 0, count: EchoPathFilter.block), count: channels)
    }

    /// Only read once made.
    private nonisolated(unsafe) static let sharedSetup: FFTSetup = vDSP_create_fftsetup(EchoPathFilter.log2n, FFTRadix(kFFTRadix2))!

    /// One block of the microphone, and of each channel of what was played.
    mutating func process(mic: [Float], played: [[Float]]) -> Block {
        let n = Self.block, k = Self.bins
        for c in 0..<channels {
            let now = c < played.count ? played[c] : played[0]
            history[c].removeLast()
            history[c].insert(forward(lastInput[c] + now), at: 0)
            lastInput[c] = now
        }

        if !started { start(mic: mic) }

        // The echo as the filter knows it.
        var estimate = Spectrum()
        for c in 0..<channels {
            for p in 0..<partitions { Self.multiplyAdd(history[c][p], weights[c][p], into: &estimate) }
        }
        let echo = Array(inverse(estimate)[n...])
        var clean = [Float](repeating: 0, count: n)
        vDSP_vsub(echo, 1, mic, 1, &clean, 1, vDSP_Length(n))

        let error = forward([Float](repeating: 0, count: n) + clean)
        let errorPower = Self.power(error)

        // How much echo is still expected in there, from how unsure each weight is.
        var missed = [Float](repeating: 0, count: k)
        for c in 0..<channels {
            for p in 0..<partitions {
                let x = Self.power(history[c][p])
                vDSP_vma(x, 1, doubt[c][p], 1, missed, 1, &missed, 1, vDSP_Length(k))
            }
        }
        // Whatever the expected echo does not account for is the room and the user: the filter learns less then.
        for i in 1..<k { nearPower[i] = 0.8 * nearPower[i] + 0.2 * errorPower[i] }

        var gain = [Float](repeating: 0, count: k)
        for i in 1..<k { gain[i] = 1 / (0.5 * missed[i] + nearPower[i] + 1e-9) }
        for c in 0..<channels {
            for p in 0..<partitions {
                let x = history[c][p]
                var step = Spectrum()
                for i in 1..<k {
                    let g = doubt[c][p][i] * gain[i]
                    step.re[i] = g * (x.re[i] * error.re[i] + x.im[i] * error.im[i])
                    step.im[i] = g * (x.re[i] * error.im[i] - x.im[i] * error.re[i])
                }
                // Only a response that starts in this partition and is over within it.
                var time = inverse(step)
                for i in n..<Self.size { time[i] = 0 }
                let kept = forward(time)
                let decay = memory * memory
                for i in 1..<k {
                    let wr = weights[c][p].re[i] + kept.re[i], wi = weights[c][p].im[i] + kept.im[i]
                    weights[c][p].re[i] = wr
                    weights[c][p].im[i] = wi
                    let xx = x.re[i] * x.re[i] + x.im[i] * x.im[i]
                    let left = doubt[c][p][i] * (1 - 0.5 * doubt[c][p][i] * gain[i] * xx)
                    doubt[c][p][i] = decay * max(left, 0) + (1 - decay) * (wr * wr + wi * wi) + 1e-9
                }
            }
        }
        return Block(clean: clean, echo: echo, cleanPower: errorPower,
                     echoPower: Self.power(forward([Float](repeating: 0, count: n) + echo)), missedPower: missed)
    }

    /// Waits for a little sound to have been played, then sets how unsure the filter is of a path it knows nothing of.
    private mutating func start(mic: [Float]) {
        let heard = Self.power(forward([Float](repeating: 0, count: Self.block) + mic))
        var played = [Float](repeating: 0, count: Self.bins)
        for c in 0..<channels {
            let p = Self.power(history[c][0])
            vDSP_vadd(p, 1, played, 1, &played, 1, vDSP_Length(Self.bins))
        }
        guard played.reduce(0, +) > 1e-3 else { return }
        for i in 1..<Self.bins { micLevel[i] += heard[i]; playedLevel[i] += played[i] }
        warmBlocks += 1
        guard warmBlocks >= 16 else { return }
        started = true
        for i in 1..<Self.bins {
            // Neighbouring bins together: one bin of a quarter second says little.
            let lo = max(1, i - 6), hi = min(Self.bins - 1, i + 6)
            let ratio = micLevel[lo...hi].reduce(0, +) / (playedLevel[lo...hi].reduce(0, +) + 1e-9)
            for c in 0..<channels {
                // Early parts of a room's response are the strong ones.
                for p in 0..<partitions { doubt[c][p][i] = firstDoubt * ratio * (0.35 * pow(0.7, Float(p)) + 0.001) }
            }
        }
    }

    // MARK: - Spectra

    func forward(_ x: [Float]) -> Spectrum {
        var s = Spectrum()
        s.re.withUnsafeMutableBufferPointer { re in
            s.im.withUnsafeMutableBufferPointer { im in
                var split = DSPSplitComplex(realp: re.baseAddress!, imagp: im.baseAddress!)
                x.withUnsafeBufferPointer { p in
                    p.baseAddress!.withMemoryRebound(to: DSPComplex.self, capacity: Self.bins) {
                        vDSP_ctoz($0, 2, &split, 1, vDSP_Length(Self.bins))
                    }
                }
                vDSP_fft_zrip(fft, &split, 1, Self.log2n, FFTDirection(FFT_FORWARD))
                var half: Float = 0.5
                vDSP_vsmul(split.realp, 1, &half, split.realp, 1, vDSP_Length(Self.bins))
                vDSP_vsmul(split.imagp, 1, &half, split.imagp, 1, vDSP_Length(Self.bins))
            }
        }
        s.re[0] = 0
        s.im[0] = 0
        return s
    }

    func inverse(_ spectrum: Spectrum) -> [Float] {
        var s = spectrum
        var out = [Float](repeating: 0, count: Self.size)
        s.re.withUnsafeMutableBufferPointer { re in
            s.im.withUnsafeMutableBufferPointer { im in
                var split = DSPSplitComplex(realp: re.baseAddress!, imagp: im.baseAddress!)
                vDSP_fft_zrip(fft, &split, 1, Self.log2n, FFTDirection(FFT_INVERSE))
                out.withUnsafeMutableBufferPointer { o in
                    o.baseAddress!.withMemoryRebound(to: DSPComplex.self, capacity: Self.bins) {
                        vDSP_ztoc(&split, 1, $0, 2, vDSP_Length(Self.bins))
                    }
                }
            }
        }
        var scale = 1 / Float(Self.size)
        vDSP_vsmul(out, 1, &scale, &out, 1, vDSP_Length(Self.size))
        return out
    }

    private static func power(_ s: Spectrum) -> [Float] {
        var out = [Float](repeating: 0, count: bins)
        for i in 1..<bins { out[i] = s.re[i] * s.re[i] + s.im[i] * s.im[i] }
        return out
    }

    private static func multiplyAdd(_ a: Spectrum, _ b: Spectrum, into out: inout Spectrum) {
        for i in 1..<bins {
            out.re[i] += a.re[i] * b.re[i] - a.im[i] * b.im[i]
            out.im[i] += a.re[i] * b.im[i] + a.im[i] * b.re[i]
        }
    }
}
