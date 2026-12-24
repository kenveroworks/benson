import FluidAudio
import Foundation
import XCTest
@testable import JarvisCore

@MainActor
final class ReplyVoiceSpeedTests: XCTestCase {
    func testFasterIsFasterForEveryVoice() {
        XCTAssertEqual(ReplyVoiceSpeed.normal.factor, 1)
        XCTAssertLessThan(ReplyVoiceSpeed.slower.factor, 1)
        XCTAssertGreaterThan(ReplyVoiceSpeed.faster.factor, 1)
        XCTAssertLessThan(ReplyVoiceSpeed.slower.systemRate, ReplyVoiceSpeed.faster.systemRate)
        for voice in DarianVoiceChoice.allCases.compactMap(\.paradeeVoice) {
            let speeds = ReplyVoiceSpeed.allCases.map { voice.normalSpeed * $0.factor }
            XCTAssertTrue(speeds.allSatisfy { (0.8...1.6).contains($0) }, "\(voice.rawValue): \(speeds)")
        }
    }

    /// Every voice at every speed as WAV files, with its pace. Needs the voices on this Mac.
    func testWriteSamples() async throws {
        guard let path = ProcessInfo.processInfo.environment["BENSON_VOICE_SAMPLES_DIR"], !path.isEmpty else {
            throw XCTSkip("Set BENSON_VOICE_SAMPLES_DIR to write voice samples.")
        }
        let folder = URL(fileURLWithPath: path, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let lines = [
            "Saved \u{201C}good morning\u{201D}: open x.com, then chess.com, then Terminal on the right.",
            "Your next meeting is at half past three with the design team, and it runs for forty five minutes."
        ]
        let before = AppState.shared.replyVoiceSpeed
        defer { AppState.shared.replyVoiceSpeed = before }
        for voice in DarianVoiceChoice.allCases where voice.isParadee && ParadeeVoiceSpeaker.isDownloaded(voice) {
            for speed in ReplyVoiceSpeed.allCases {
                AppState.shared.replyVoiceSpeed = speed
                var pcm = Data()
                for line in lines {
                    for await event in ParadeeVoiceSpeaker.shared.render(line, voice: voice) {
                        if case .chunk(let data) = event { pcm.append(data) }
                    }
                }
                let seconds = Double(pcm.count) / 48_000
                let words = lines.joined(separator: " ").split(separator: " ").count
                print(String(format: "VOICE %@ %@: %.1f s, %.0f words a minute", voice.rawValue, speed.rawValue, seconds, Double(words) / seconds * 60))
                try Self.wav(pcm).write(to: folder.appendingPathComponent("\(voice.rawValue)-\(speed.rawValue).wav"))
            }
        }
    }

    private static func wav(_ pcm: Data) -> Data {
        var out = Data("RIFF".utf8)
        func add<T: FixedWidthInteger>(_ value: T) { withUnsafeBytes(of: value.littleEndian) { out.append(contentsOf: $0) } }
        add(UInt32(36 + pcm.count))
        out.append(contentsOf: "WAVEfmt ".utf8)
        add(UInt32(16)); add(UInt16(1)); add(UInt16(1)); add(UInt32(24_000)); add(UInt32(48_000)); add(UInt16(2)); add(UInt16(16))
        out.append(contentsOf: "data".utf8)
        add(UInt32(pcm.count))
        return out + pcm
    }
}
