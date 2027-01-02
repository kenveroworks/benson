import CryptoKit
import Foundation

/// Face ID or the fingerprint, through the phone's browser (WebAuthn). The phone signs a number that this Mac made up for one
/// question, and it only does that after it has recognised its owner. ES256 alone, which every phone has.
enum PassKeyProof {
    private static let wasThere: UInt8 = 0x01, wasRecognised: UInt8 = 0x04

    /// What the phone sends when the key is made: a public key that can be used, made for this page and this number.
    /// - Returns: The page it belongs to, or nil.
    static func madeFor(publicKey: Data?, client: Data?, number: Data) -> String? {
        guard let publicKey, (try? P256.Signing.PublicKey(derRepresentation: publicKey)) != nil else { return nil }
        return page(in: client, kind: "webauthn.create", number: number)
    }

    /// Whether the owner of the phone has just said yes to the question this number was made for.
    static func isRight(_ phone: PairedPhone, number: Data, about: Data?, client: Data?, signature: Data?) -> Bool {
        guard let publicKey = phone.passKey, let origin = phone.passOrigin, let host = URL(string: origin)?.host,
              let about = about.map({ [UInt8]($0) }), about.count >= 37, let client, let signature,
              page(in: client, kind: "webauthn.get", number: number) == origin,
              about.prefix(32).elementsEqual(SHA256.hash(data: Data(host.utf8))),
              about[32] & (wasThere | wasRecognised) == wasThere | wasRecognised,
              let key = try? P256.Signing.PublicKey(derRepresentation: publicKey),
              let signed = try? P256.Signing.ECDSASignature(derRepresentation: signature) else { return false }
        return key.isValidSignature(signed, for: Data(about) + Data(SHA256.hash(data: client)))
    }

    /// The page in what the browser says about itself, when it is a locked one and about this number.
    private static func page(in client: Data?, kind: String, number: Data) -> String? {
        struct Said: Decodable { let type: String, challenge: String, origin: String }
        guard let client, let said = try? JSONDecoder().decode(Said.self, from: client), said.type == kind,
              PhoneSeal.bytes(said.challenge) == number, let page = URL(string: said.origin), page.scheme == "https", page.host != nil else { return nil }
        return said.origin
    }
}
