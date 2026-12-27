import Foundation

/// The isolated worker has its own macOS app identity and Chromium data directory.
actor DedicatedHelium {
    static let shared = DedicatedHelium()
    static let preferenceKey = "jarvis.useDedicatedHelium"
    static let displayName = "Benson’s Helium profile"
    static let personalBundleID = "net.imput.helium"
    static let workerBundleID = "com.kenveroworks.benson.browser"

    private static let support = FileManager.default.homeDirectoryForCurrentUser
        .appendingPathComponent("Library/Application Support/Benson", isDirectory: true)
    private static let installedWorker = support.appendingPathComponent("Benson Browser.app", isDirectory: true)
    private static let installedProfile = support.appendingPathComponent("Helium", isDirectory: true)

    nonisolated static var isEnabled: Bool { UserDefaults.standard.bool(forKey: preferenceKey) }
    nonisolated static var portHint: Int? { endpoint(in: installedProfile)?.port }

    nonisolated static func matches(appName: String, bundleIdentifier: String = "") -> Bool {
        let names = ["helium", "helium.app", "/applications/helium.app", personalBundleID, displayName.lowercased()]
        return bundleIdentifier.caseInsensitiveCompare(personalBundleID) == .orderedSame
            || names.contains(appName.trimmingCharacters(in: .whitespacesAndNewlines).lowercased())
    }

    private struct Endpoint {
        let port: Int
        let browserPath: String
    }

    private struct Version: Decodable {
        let webSocketDebuggerUrl: URL
    }

    private let worker: URL
    private let profile: URL
    private let session: URLSession
    private var startup: Task<Int?, Never>?
    private var process: Process?
    private var verified: (port: Int, at: ContinuousClock.Instant)?

    init(worker: URL = installedWorker, profile: URL = installedProfile) {
        self.worker = worker
        self.profile = profile
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 0.6
        config.timeoutIntervalForResource = 1
        session = URLSession(configuration: config, delegate: LocalCDPNoRedirectDelegate(), delegateQueue: nil)
    }

    private nonisolated static func endpoint(in profile: URL) -> Endpoint? {
        let file = profile.appendingPathComponent("DevToolsActivePort")
        guard let data = try? String(contentsOf: file, encoding: .utf8) else { return nil }
        let lines = data.split(whereSeparator: \.isNewline)
        let prefix = "/devtools/browser/"
        guard lines.count == 2, let port = Int(lines[0]), (1024...65535).contains(port),
              lines[1].hasPrefix(prefix), UUID(uuidString: String(lines[1].dropFirst(prefix.count))) != nil else { return nil }
        return Endpoint(port: port, browserPath: String(lines[1]))
    }

    private func livePort() async -> Int? {
        guard let endpoint = Self.endpoint(in: profile),
              let url = URL(string: "http://127.0.0.1:\(endpoint.port)/json/version"),
              let (data, response) = try? await session.data(from: url),
              let http = response as? HTTPURLResponse, http.statusCode == 200,
              let version = try? JSONDecoder().decode(Version.self, from: data),
              version.webSocketDebuggerUrl.scheme == "ws", version.webSocketDebuggerUrl.host == "127.0.0.1",
              version.webSocketDebuggerUrl.port == endpoint.port,
              version.webSocketDebuggerUrl.path == endpoint.browserPath else { return nil }
        return endpoint.port
    }

    func port() async -> Int? {
        if process?.isRunning == true, let verified,
           verified.at.duration(to: .now) < .seconds(1), Self.endpoint(in: profile)?.port == verified.port {
            return verified.port
        }
        if let startup { return await startup.value }
        let job = Task { await self.connect() }
        startup = job
        defer { startup = nil }
        return await job.value
    }

    private func connect() async -> Int? {
        if process?.isRunning != true {
            verified = nil
            // Never adopt another process, including a worker left by an older build.
            guard await livePort() == nil,
                  let bundle = Bundle(url: worker.resolvingSymlinksInPath()),
                  bundle.bundleIdentifier == Self.workerBundleID,
                  let executable = bundle.executableURL,
                  executable.resolvingSymlinksInPath().deletingLastPathComponent()
                    == bundle.bundleURL.appendingPathComponent("Contents/MacOS", isDirectory: true) else { return nil }
            do {
                try FileManager.default.createDirectory(at: profile, withIntermediateDirectories: true,
                                                        attributes: [.posixPermissions: 0o700])
                let browser = Process()
                // Chromium shuts down when its DevTools pipe reaches EOF, even if Benson is killed.
                // Keep using the loopback endpoint for CDP. The pipe only carries process lifetime.
                browser.executableURL = URL(fileURLWithPath: "/bin/sh")
                browser.arguments = [
                    "-c", "exec 3<&0 4>&1; exec \"$@\" </dev/null >/dev/null", "benson-browser",
                    executable.path, "--headless=new", "--user-data-dir=\(profile.path)",
                    "--remote-debugging-address=127.0.0.1", "--remote-debugging-port=0",
                    "--remote-debugging-pipe", "--no-first-run", "--no-default-browser-check", "about:blank"
                ]
                browser.standardInput = Pipe()
                browser.standardOutput = FileHandle.nullDevice
                browser.standardError = FileHandle.nullDevice
                try browser.run()
                process = browser
            } catch { return nil }
        }
        for _ in 0..<30 {
            guard process?.isRunning == true else { return nil }
            if let port = await livePort(), process?.isRunning == true {
                verified = (port, .now)
                return port
            }
            try? await Task.sleep(for: .milliseconds(120))
        }
        return nil
    }
}
