import Foundation
import os

/// The actions a model is told about. One that is switched off, or has nothing to work with, is left out: while it was
/// offered it was tried, turned down, and cost the user a turn.
enum OfferedActions {
    private static let state = OSAllocatedUnfairLock(initialState: (hasServers: false, texts: [Set<String>: String]()))

    /// Whether any local MCP server is set up, as of the last look at its file.
    static var hasServers: Bool {
        get { state.withLock { $0.hasServers } }
        set { state.withLock { $0.hasServers = newValue } }
    }

    static func switchedOff(commandsAreOn: Bool, browserScriptsAreOn: Bool, hasServers: Bool) -> Set<String> {
        var off: Set<String> = []
        if !commandsAreOn { off.formUnion(["shell", "applescript"]) }
        if !browserScriptsAreOn { off.insert("cdp_eval") }
        if !hasServers { off.insert("mcp_call") }
        return off
    }

    static func switchedOff(in defaults: UserDefaults = .standard) -> Set<String> {
        switchedOff(
            commandsAreOn: defaults.object(forKey: "jarvis.allowShellCommands") as? Bool ?? true,
            browserScriptsAreOn: defaults.object(forKey: "jarvis.enableCDP") as? Bool ?? false,
            hasServers: hasServers
        )
    }

    /// The schema as it goes out. Built once for each set of switches, so it stays the same from request to request.
    static func schemaJSON(without off: Set<String>) -> String {
        if let text = state.withLock({ $0.texts[off] }) { return text }
        let text = JarvisPrompts.orderedPlanSchemaJSON(JarvisPrompts.executeBatchSchema(without: off))
        state.withLock { $0.texts[off] = text }
        return text
    }

    /// The same for the switches as they are now.
    static func schemaJSON() -> String {
        schemaJSON(without: switchedOff())
    }

    /// "`a`, `b` and `c`", without those in `off`.
    static func named(_ ops: [String], without off: Set<String>, last: String = " and ") -> String {
        let names = ops.filter { !off.contains($0) }.map { "`\($0)`" }
        guard names.count > 1 else { return names.first ?? "" }
        return names.dropLast().joined(separator: ", ") + last + names[names.count - 1]
    }

    /// Fields that only these actions have.
    private static let fields: [(name: String, of: Set<String>)] = [
        ("command", ["shell"]), ("script", ["applescript", "cdp_eval"]), ("server", ["mcp_call"]), ("tool", ["mcp_call"])
    ]

    static func trimmed(_ schema: [String: Any], without off: Set<String>) -> [String: Any] {
        guard !off.isEmpty,
              var plan = schema["properties"] as? [String: Any], var actions = plan["actions"] as? [String: Any],
              var step = actions["items"] as? [String: Any], var fields = step["properties"] as? [String: Any],
              var op = fields["op"] as? [String: Any], let ops = op["enum"] as? [String] else { return schema }
        op["enum"] = ops.filter { !off.contains($0) }
        fields["op"] = op
        for field in Self.fields where field.of.isSubset(of: off) { fields[field.name] = nil }
        step["properties"] = fields
        actions["items"] = step
        plan["actions"] = actions
        var schema = schema
        schema["properties"] = plan
        return schema
    }
}
