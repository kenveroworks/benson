import Foundation
import os

/// The user's own Tailscale, when they have it: it brings the phone here from anywhere, over an https address only their own
/// devices reach. Benson asks it for one address of its own and gives that one back. It never signs in or changes anything else.
struct Tailscale: Sendable {
    /// What there is of it on this Mac.
    struct State: Equatable, Sendable {
        var isThere: Bool
        /// This Mac's name in it, as "desk.tail1234.ts.net". Nil while it is off or signed out.
        var name: String?
    }

    /// Runs its command line tool: the exit code and what it wrote. Nil when it is not on this Mac.
    var run: @Sendable ([String]) async -> (exit: Int32, text: String)?

    static let onThisMac = Tailscale(run: Self.tool)

    func look() async -> State {
        guard let (_, text) = await run(["status", "--json"]) else { return State(isThere: false) }
        struct Status: Decodable {
            struct Device: Decodable { var DNSName: String? }
            var BackendState: String?, `Self`: Device?
        }
        guard let status = try? JSONDecoder().decode(Status.self, from: Data(text.utf8)), status.BackendState == "Running",
              let name = status.`Self`?.DNSName?.trimmingCharacters(in: CharacterSet(charactersIn: ".")), !name.isEmpty else { return State(isThere: true) }
        return State(isThere: true, name: name)
    }

    /// Brings the phone from "https://name:port" to that port of this Mac. What went wrong, in Tailscale's words, or nil.
    func open(port: UInt16) async -> String? {
        guard let (exit, text) = await run(["serve", "--bg", "--https=\(port)", "http://127.0.0.1:\(port)"]) else { return "It isn\u{2019}t on this Mac." }
        let said = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return exit == 0 ? nil : said.isEmpty ? "Tailscale did not answer." : said
    }

    func close(port: UInt16) async { _ = await run(["serve", "--https=\(port)", "off"]) }

    private static let places = ["/usr/local/bin/tailscale", "/opt/homebrew/bin/tailscale", "/Applications/Tailscale.app/Contents/MacOS/Tailscale"]

    @Sendable private static func tool(_ arguments: [String]) async -> (exit: Int32, text: String)? {
        guard let place = places.first(where: FileManager.default.isExecutableFile(atPath:)) else { return nil }
        return await withCheckedContinuation { done in
            DispatchQueue.global(qos: .userInitiated).async {
                let process = Process(), out = Pipe(), said = OSAllocatedUnfairLock(initialState: Data())
                process.executableURL = URL(fileURLWithPath: place)
                process.arguments = arguments
                // The app is the tool too, when it is told so.
                process.environment = ProcessInfo.processInfo.environment.merging(["TAILSCALE_BE_CLI": "1"]) { $1 }
                process.standardInput = FileHandle.nullDevice
                process.standardOutput = out
                // Its answer to "status" is read, and a warning beside it must not get in between.
                process.standardError = arguments.first == "status" ? FileHandle.nullDevice : out
                out.fileHandleForReading.readabilityHandler = { from in
                    let more = from.availableData
                    if more.isEmpty { from.readabilityHandler = nil } else { said.withLock { $0.append(more) } }
                }
                guard (try? process.run()) != nil else { return done.resume(returning: nil) }
                // Without https switched on in the account it prints an address to visit and waits for that.
                let limit = DispatchWorkItem { process.terminate() }
                DispatchQueue.global().asyncAfter(deadline: .now() + 12, execute: limit)
                process.waitUntilExit()
                limit.cancel()
                // The last of it may still be on its way.
                Thread.sleep(forTimeInterval: 0.05)
                done.resume(returning: (process.terminationStatus, String(decoding: said.withLock { $0 }, as: UTF8.self)))
            }
        }
    }
}
