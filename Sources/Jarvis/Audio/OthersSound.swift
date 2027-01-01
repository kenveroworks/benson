import Accelerate
import Foundation
import os

/// What the Mac plays besides Benson. The tap that hears the Mac's sound hears Benson in it too, which echo cancellation
/// needs. So a page that only kept a silent stream open looked as if it played something whenever Benson spoke, and
/// Benson could only be talked over by its name.
enum OthersSound {
    /// How far apart the two may be, in samples at 16 kHz: one waits in the output's buffers, the other in the tap's.
    static let reach = 3_200
    /// The two went through different converters on their way here. A short filter makes up for that.
    private static let taps = 24
    /// What is left below this share of the whole is what the filter could not take out, and too quiet beside Benson to
    /// be heard over it.
    private static let least: Float = 0.1

    /// How loud `mix` is (root mean square) without `own`, which may be in it at any volume and a little earlier or
    /// later. `own`: what Benson played from `reach` samples before `mix` begins until `reach` after it ends.
    static func level(in mix: [Float], own: [Float]) -> Float {
        let n = mix.count, whole = rms(mix)
        guard n > taps * 4, own.count == n + 2 * reach, whole > 0, rms(own) > 1e-5 else { return whole }
        // Where `own` is most alike, whichever way round and however loud.
        var product = [Float](repeating: 0, count: 2 * reach + 1)
        vDSP_conv(own, 1, mix, 1, &product, 1, vDSP_Length(product.count), vDSP_Length(n))
        var energy = Double(own[0..<n].reduce(0) { $0 + $1 * $1 }), best: Double = 0, at = reach
        for lag in 0..<product.count {
            if lag > 0 { energy += Double(own[lag + n - 1] * own[lag + n - 1] - own[lag - 1] * own[lag - 1]) }
            let likeness = Double(product[lag]) * Double(product[lag]) / max(energy, 1e-6)
            if likeness > best { (best, at) = (likeness, lag) }
        }
        let first = min(max(0, at - taps / 2), 2 * reach + 1 - taps)
        guard let filter = fit(mix, own, from: first) else { return whole }
        var rest = mix
        own.withUnsafeBufferPointer { o in
            for (k, w) in filter.enumerated() {
                var minus = -w
                vDSP_vsma(o.baseAddress! + first + k, 1, &minus, rest, 1, &rest, 1, vDSP_Length(n))
            }
        }
        let left = rms(rest)
        return left < least * whole ? 0 : left
    }

    /// The filter over `own` from `first` on that comes closest to `mix` (least squares).
    private static func fit(_ mix: [Float], _ own: [Float], from first: Int) -> [Float]? {
        let n = vDSP_Length(mix.count)
        var a = [[Double]](repeating: [Double](repeating: 0, count: taps), count: taps), b = [Double](repeating: 0, count: taps)
        own.withUnsafeBufferPointer { o in
            let base = o.baseAddress! + first
            for i in 0..<taps {
                var dot: Float = 0
                vDSP_dotpr(base + i, 1, mix, 1, &dot, n)
                b[i] = Double(dot)
                for j in 0...i {
                    vDSP_dotpr(base + i, 1, base + j, 1, &dot, n)
                    a[i][j] = Double(dot)
                }
            }
        }
        let some = (0..<taps).map { a[$0][$0] }.max() ?? 0
        guard some > 0 else { return nil }
        // Cholesky.
        for i in 0..<taps {
            a[i][i] += 1e-5 * some
            for j in 0...i {
                var sum = a[i][j]
                for k in 0..<j { sum -= a[i][k] * a[j][k] }
                if i == j {
                    guard sum > 0 else { return nil }
                    a[i][i] = sum.squareRoot()
                } else {
                    a[i][j] = sum / a[j][j]
                }
            }
        }
        for i in 0..<taps { b[i] = (b[i] - (0..<i).reduce(0) { $0 + a[i][$1] * b[$1] }) / a[i][i] }
        for i in stride(from: taps - 1, through: 0, by: -1) { b[i] = (b[i] - (i + 1..<taps).reduce(0) { $0 + a[$1][i] * b[$1] }) / a[i][i] }
        return b.map(Float.init)
    }

    private static func rms(_ x: [Float]) -> Float {
        var out: Float = 0
        vDSP_rmsqv(x, 1, &out, vDSP_Length(x.count))
        return out
    }

    // MARK: - When Benson makes a sound

    /// What is known of Benson's own sound.
    struct Own {
        private var isSpeaking = false, hasSamples = true, spokeUntil = -1.0, unknownUntil = -1.0

        mutating func speaks(_ speaks: Bool, hasSamples: Bool, now: Double) {
            if isSpeaking {
                spokeUntil = now
                if !self.hasSamples { unknownUntil = max(unknownUntil, now + 0.5) }
            }
            (isSpeaking, self.hasSamples) = (speaks, hasSamples)
        }

        mutating func chimes(until: Double) { unknownUntil = max(unknownUntil, until + 0.3) }

        func hasSpoken(since time: Double) -> Bool { isSpeaking || spokeUntil >= time }

        func isUnknown(at now: Double) -> Bool { (isSpeaking && !hasSamples) || now < unknownUntil }
    }
    private static let own = OSAllocatedUnfairLock(initialState: Own())

    /// Benson begins to speak, before its first sound, or has finished. `hasSamples`: it knows what the speakers play of
    /// that, which it does not of a voice that goes straight to them.
    static func bensonSpeaks(_ speaks: Bool, hasSamples: Bool, now: Double = ProcessInfo.processInfo.systemUptime) {
        own.withLock { $0.speaks(speaks, hasSamples: hasSamples, now: now) }
    }

    /// Benson plays a chime until then.
    static func bensonChimes(until: Double) { own.withLock { $0.chimes(until: until) } }

    static func hasBensonSpoken(since time: Double) -> Bool { own.withLock { $0.hasSpoken(since: time) } }

    /// Benson makes a sound right now that it has no samples of, so nobody can say what else is in the mix.
    static func isUnknown(at now: Double) -> Bool { own.withLock { $0.isUnknown(at: now) } }
}
