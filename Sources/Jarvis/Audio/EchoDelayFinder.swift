import Accelerate
import Foundation

/// How far the microphone runs behind what the Mac plays: the speaker's own latency (up to a quarter of a second over
/// Bluetooth), the air, and whatever the two streams' clocks disagree about. By the phase of the two signals, over a
/// second or two of sound, so volume and room matter little.
enum EchoDelayFinder {
    struct Found: Equatable {
        /// Samples at 16 kHz.
        var lag: Int
        /// The peak against the average of the rest. A chance peak stays below about 8.
        var sharpness: Float
    }

    /// The most samples it uses of each signal: two seconds.
    static let window = 32_768
    private static let size = 65_536
    private static let log2n = vDSP_Length(16)
    /// Only read once made.
    private nonisolated(unsafe) static let setup: FFTSetup = vDSP_create_fftsetup(log2n, FFTRadix(kFFTRadix2))!

    /// `mic` and `played` cover the same stretch of time. Looks for lags from 0 to `maxLag`.
    static func find(mic: [Float], played: [Float], maxLag: Int = 6_400) -> Found? {
        guard mic.count >= 8_000, mic.count == played.count else { return nil }
        let m = spectrum(mic), p = spectrum(played)
        let half = size / 2
        var re = [Float](repeating: 0, count: half), im = re
        // 200 Hz to 6 kHz: a laptop speaker plays little below, and there is little speech above.
        for i in (200 * size / 16_000)..<(6_000 * size / 16_000) {
            let r = m.re[i] * p.re[i] + m.im[i] * p.im[i]
            let q = m.im[i] * p.re[i] - m.re[i] * p.im[i]
            // Mostly the phase, a little of the level.
            let w = pow(r * r + q * q, 0.4) + 1e-12
            re[i] = r / w
            im[i] = q / w
        }
        var time = [Float](repeating: 0, count: size)
        re.withUnsafeMutableBufferPointer { a in
            im.withUnsafeMutableBufferPointer { b in
                var split = DSPSplitComplex(realp: a.baseAddress!, imagp: b.baseAddress!)
                vDSP_fft_zrip(setup, &split, 1, log2n, FFTDirection(FFT_INVERSE))
                time.withUnsafeMutableBufferPointer { t in
                    t.baseAddress!.withMemoryRebound(to: DSPComplex.self, capacity: half) { vDSP_ztoc(&split, 1, $0, 2, vDSP_Length(half)) }
                }
            }
        }
        var top: Float = 0, at: vDSP_Length = 0, mean: Float = 0
        vDSP_maxmgvi(time, 1, &top, &at, vDSP_Length(maxLag))
        vDSP_meamgv(time, 1, &mean, vDSP_Length(maxLag))
        guard mean > 0 else { return nil }
        return Found(lag: Int(at), sharpness: top / mean)
    }

    private static func spectrum(_ x: [Float]) -> (re: [Float], im: [Float]) {
        let half = size / 2
        let padded = Array(x.suffix(window)) + [Float](repeating: 0, count: size - min(window, x.count))
        var re = [Float](repeating: 0, count: half), im = re
        re.withUnsafeMutableBufferPointer { a in
            im.withUnsafeMutableBufferPointer { b in
                var split = DSPSplitComplex(realp: a.baseAddress!, imagp: b.baseAddress!)
                padded.withUnsafeBufferPointer { p in
                    p.baseAddress!.withMemoryRebound(to: DSPComplex.self, capacity: half) { vDSP_ctoz($0, 2, &split, 1, vDSP_Length(half)) }
                }
                vDSP_fft_zrip(setup, &split, 1, log2n, FFTDirection(FFT_FORWARD))
            }
        }
        re[0] = 0
        im[0] = 0
        return (re, im)
    }
}
