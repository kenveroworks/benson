import Foundation

/// One sentence read aloud for Voice ID: what to read, how loud it is, and the speech in what was recorded.
enum VoiceIDRecording {
    /// A recording ends when the person says so, or after this long.
    static let longestSeconds = 25.0
    static let shortestSpeechSeconds = 1.2

    private static let frame = 320 // 20 ms
    /// The click on the button lands in the last moments.
    private static let buttonSeconds = 0.1

    /// The speech without the silence around it, nil when there is too little of it.
    static func speech(in recorded: [Int16]) -> [Int16]? {
        guard let found = voice(in: Array(recorded.dropLast(Int(buttonSeconds * Double(SpeakerVerifierController.sampleRate))))),
              found.seconds >= shortestSpeechSeconds else { return nil }
        return found.samples
    }

    /// From the first sound of a voice to the last, and how much of it is speech. Nil when no voice stands out.
    static func voice(in samples: [Int16]) -> (samples: [Int16], seconds: Double)? {
        let levels = stride(from: 0, to: samples.count - frame + 1, by: frame).map { rms(samples[$0..<$0 + frame]) }
        guard !levels.isEmpty else { return nil }
        let sorted = levels.sorted()
        let loud = sorted[Int(Double(sorted.count - 1) * 0.95)], quiet = sorted[Int(Double(sorted.count - 1) * 0.05)]
        // Quieter than any voice near a Mac, or a steady noise.
        guard loud > 0.003, loud > quiet * 3 else { return nil }
        let bar = max(loud * 0.1, quiet * 2)
        // A sound shorter than 60 ms is a click, not a voice.
        let voiced = levels.indices.filter { i in
            (max(0, i - 2)...i).contains { start in
                start + 2 < levels.count && (start...start + 2).allSatisfy { levels[$0] > bar }
            }
        }
        guard let first = voiced.first, let last = voiced.last else { return nil }
        let start = max(0, (first - 5) * frame), end = min(samples.count, (last + 6) * frame)
        return (Array(samples[start..<end]), Double(voiced.count * frame) / Double(SpeakerVerifierController.sampleRate))
    }

    /// 0 for silence, 1 for a loud voice.
    static func level(_ samples: [Int16]) -> Double {
        guard !samples.isEmpty else { return 0 }
        let decibels = 20 * log10(max(rms(samples[...]), 1e-6))
        return min(1, max(0, (decibels + 55) / 40))
    }

    private static func rms(_ samples: ArraySlice<Int16>) -> Double {
        (samples.reduce(0.0) { $0 + Double($1) * Double($1) } / Double(max(1, samples.count))).squareRoot() / 32_768
    }

    /// Everyday sentences, long enough to hear a voice in. `index` counts from 0.
    static func sentence(_ index: Int, wakePhrase: String) -> String {
        let sentences = [
            "\(wakePhrase), open my calendar and show me what\u{2019}s on for Thursday.",
            "Find a quiet place to eat near the office, then text Maria the address.",
            "Turn the volume down a little and play something good for a long drive.",
            "Write a short note to my sister about dinner on Sunday evening.",
            "Look up the weather for tomorrow and tell me if I need a jacket.",
            "Close everything except the browser, then start a timer for ten minutes.",
            "Which of these flights gets me home before nine without a long stop?",
            "Move the blue folder to the desktop and give it a better name.",
            "Read me the last message from Jonah and help me answer it.",
            "Save this page for later, and remind me about it on Monday morning."
        ]
        return sentences[max(0, index) % sentences.count]
    }

    /// The later recordings help most when they sound different from the first three.
    static func hint(_ index: Int) -> String {
        let hints = [
            "Say this one a little quieter than usual.",
            "Sit back from your Mac for this one.",
            "Say this one quickly.",
            "Look away from your Mac while you say this one.",
            "Say this one as if you just woke up.",
            "Speak up for this one, as if the room is noisy.",
            "Stand a step away for this one."
        ]
        let extra = index - SpeakerVerifierController.fewestRecordings
        return hints.indices.contains(extra) ? hints[extra] : "Read this out loud in your normal voice. Take your time."
    }
}
