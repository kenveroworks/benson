import XCTest
@testable import JarvisCore

/// Writes what goes to a model, so that a change to it can be tried on made-up commands before it ships:
/// `BENSON_PROMPT_DUMP_DIR=<folder>`.
final class PromptDumpTests: XCTestCase {
    func testWriteThePromptAndTheActions() throws {
        guard let folder = ProcessInfo.processInfo.environment["BENSON_PROMPT_DUMP_DIR"] else { throw XCTSkip("only on request") }
        let url = URL(fileURLWithPath: folder, isDirectory: true)
        try JarvisPrompts.systemPrompt.write(to: url.appendingPathComponent("prompt.txt"), atomically: true, encoding: .utf8)
        try OfferedActions.schemaJSON(without: []).write(to: url.appendingPathComponent("schema-all.json"), atomically: true, encoding: .utf8)
        try OfferedActions.schemaJSON(without: OfferedActions.switchedOff(commandsAreOn: true, browserScriptsAreOn: false, hasServers: false))
            .write(to: url.appendingPathComponent("schema.json"), atomically: true, encoding: .utf8)
    }
}
