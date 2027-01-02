import CryptoKit
import Foundation

/// Everything between the phone and this Mac is sealed with a key that only the two of them have, because a page from the own
/// wifi has no lock of its own. ChaCha20-Poly1305: 12 random bytes, then the sealed text with its tag. What the seal is for
/// ("ask:id", "answer:id:number") is part of it, so one cannot be passed off as another. The page does the same in phone.html.
enum PhoneSeal {
    static let keyBytes = 32

    static func seal(_ text: Data, with key: Data, about: String, nonce: ChaChaPoly.Nonce = ChaChaPoly.Nonce()) -> Data? {
        try? ChaChaPoly.seal(text, using: SymmetricKey(data: key), nonce: nonce, authenticating: Data(about.utf8)).combined
    }

    /// Nil when it was sealed with another key, for something else, or changed on the way.
    static func open(_ packed: Data, with key: Data, about: String) -> Data? {
        guard let box = try? ChaChaPoly.SealedBox(combined: packed) else { return nil }
        return try? ChaChaPoly.open(box, using: SymmetricKey(data: key), authenticating: Data(about.utf8))
    }

    static func random(_ count: Int) -> Data {
        var generator = SystemRandomNumberGenerator()
        return Data((0..<count).map { _ in UInt8.random(in: .min ... .max, using: &generator) })
    }

    static func text(_ bytes: Data) -> String {
        bytes.base64EncodedString().replacingOccurrences(of: "+", with: "-").replacingOccurrences(of: "/", with: "_").replacingOccurrences(of: "=", with: "")
    }

    static func bytes(_ text: String?) -> Data? {
        guard let text else { return nil }
        let plain = text.replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/")
        return Data(base64Encoded: plain + String(repeating: "=", count: (4 - plain.utf8.count % 4) % 4))
    }
}
