import Foundation

/// How fast Benson speaks its replies.
public enum ReplyVoiceSpeed: String, CaseIterable, Identifiable, Sendable {
    case slower, normal, faster

    public var id: String { rawValue }

    public var title: String {
        switch self {
        case .slower: return "Slower"
        case .normal: return "Normal"
        case .faster: return "Faster"
        }
    }

    /// Times the normal pace.
    public var factor: Float {
        switch self {
        case .slower: return 0.85
        case .normal: return 1
        case .faster: return 1.2
        }
    }

    /// Times the default rate of the macOS voices, where a small step is already plainly faster.
    var systemRate: Float {
        switch self {
        case .slower: return 0.92
        case .normal: return 1
        case .faster: return 1.08
        }
    }
}
