import CryptoKit
import Foundation

/// The page the phone opens: one file, the same on every system (Resources/Shared/phone.html), and nothing from anywhere else.
enum PhonePage {
    static let page: PhoneServer.Reply? = bytes("phone.html").flatMap { String(data: $0, encoding: .utf8) }.map {
        // A browser reads every line end as \n, and the script's hash is about what it reads.
        let page = $0.replacingOccurrences(of: "\r\n", with: "\n")
        return PhoneServer.Reply(status: 200, type: "text/html; charset=utf-8", body: Data(page.utf8), policy: policy(page))
    }
    static let icon: PhoneServer.Reply? = bytes("phone-icon.png").map { PhoneServer.Reply(status: 200, type: "image/png", body: $0) }

    /// Only the script that is in the file runs, and it may talk to this Mac alone.
    static func policy(_ page: String) -> String {
        let from = page.range(of: "<script>")?.upperBound ?? page.endIndex
        let to = page.range(of: "</script>", range: from..<page.endIndex)?.lowerBound ?? page.endIndex
        let script = Data(SHA256.hash(data: Data(page[from..<to].utf8))).base64EncodedString()
        return "default-src 'none'; script-src 'sha256-\(script)'; style-src 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'"
    }

    private static func bytes(_ name: String) -> Data? {
        VoiceLexicon.sharedResourceDirectories().lazy.compactMap { try? Data(contentsOf: $0.appendingPathComponent(name)) }.first
    }
}
