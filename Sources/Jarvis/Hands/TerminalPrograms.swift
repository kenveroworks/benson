import Darwin
import Foundation
import os

/// The programs that run in a terminal right now, by name: "claude", "vim". A window's title does not say which of its words
/// is a program and which a folder, so "go to Claude" is only taken for a terminal while one of that name runs in it.
enum TerminalPrograms {
    private static let maxAge = 2.0
    private static let last = OSAllocatedUnfairLock(initialState: (at: -Double.infinity, names: Set<String>()))
    /// What these run is the program: "node …/bin/codex".
    private static let runners: Set<String> = ["node", "bun", "deno", "python", "ruby", "perl"]

    /// As `NameMatcher.joined` writes them. Looked up again when they are older than a moment.
    static func names() -> Set<String> {
        let now = ProcessInfo.processInfo.systemUptime
        if let known = last.withLock({ now - $0.at < maxAge ? $0.names : nil }) { return known }
        let names = Set(read().map(NameMatcher.joined))
        last.withLock { $0 = (now, names) }
        return names
    }

    private static func read() -> [String] {
        var query = [CTL_KERN, KERN_PROC, KERN_PROC_UID, Int32(bitPattern: getuid())], size = 0
        guard sysctl(&query, 4, nil, &size, nil, 0) == 0, size > 0 else { return [] }
        // A few may start in between.
        var list = [kinfo_proc](repeating: kinfo_proc(), count: size / MemoryLayout<kinfo_proc>.stride + 32)
        size = list.count * MemoryLayout<kinfo_proc>.stride
        guard sysctl(&query, 4, &list, &size, nil, 0) == 0 else { return [] }
        return list.prefix(size / MemoryLayout<kinfo_proc>.stride).compactMap { process in
            // Without a terminal it is an app or a service.
            guard process.kp_eproc.e_tdev != -1 else { return nil }
            let name = withUnsafeBytes(of: process.kp_proc.p_comm) { String(decoding: $0.prefix { $0 != 0 }, as: UTF8.self) }
            let bare = String(name.lowercased().prefix(while: \.isLetter))
            return runners.contains(bare) ? script(of: process.kp_proc.p_pid) ?? name : name
        }
    }

    /// The file that a runner was started with, without its folder and ending.
    private static func script(of pid: pid_t) -> String? {
        var query = [CTL_KERN, KERN_PROCARGS2, pid], size = 0
        guard sysctl(&query, 3, nil, &size, nil, 0) == 0, size > MemoryLayout<Int32>.size else { return nil }
        var bytes = [UInt8](repeating: 0, count: size)
        guard sysctl(&query, 3, &bytes, &size, nil, 0) == 0, size > MemoryLayout<Int32>.size else { return nil }
        let count = bytes.withUnsafeBytes { Int($0.loadUnaligned(as: Int32.self)) }
        return script(inArguments: bytes[MemoryLayout<Int32>.size..<size].split(separator: 0).map { String(decoding: $0, as: UTF8.self) }, count: count)
    }

    /// `words`: the program's path, then its `count` arguments with its own name first, then its surroundings.
    static func script(inArguments words: [String], count: Int) -> String? {
        words.dropFirst(2).prefix(max(0, count - 1)).first { !$0.hasPrefix("-") }
            .map { (($0 as NSString).lastPathComponent as NSString).deletingPathExtension }
    }
}
