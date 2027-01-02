import Darwin
import Foundation
import JarvisCore

@main
struct JarvisEntry {
    static func main() {
        if CommandLine.arguments.contains("--mcp") {
            JarvisMCPServer.runStdio()
            exit(0)
        }
        if let idx = CommandLine.arguments.firstIndex(of: "--run"),
           idx + 1 < CommandLine.arguments.count {
            let prompt = CommandLine.arguments[(idx + 1)...].joined(separator: " ")
            let done = DispatchSemaphore(value: 0)
            var exitCode: Int32 = 0
            Task {
                let result = await JarvisMCPServer.runHeadlessTask(prompt: prompt, freshSession: true)
                print(JarvisMCPServer.formatHeadlessRunResult(result, redact: true))
                exitCode = result.ok ? 0 : 1
                done.signal()
            }
            while done.wait(timeout: .now() + 0.05) == .timedOut {
                RunLoop.main.run(mode: .default, before: Date(timeIntervalSinceNow: 0.05))
            }
            exit(exitCode)
        }
        // Headless voice regression report (no mic, no network): see VoiceRegressionHarness.
        if CommandLine.arguments.contains("--voice-regression") {
            exit(VoiceRegressionHarness.runCommandLine(arguments: CommandLine.arguments))
        }
        JarvisApp.main()
    }
}
