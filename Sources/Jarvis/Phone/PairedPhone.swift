import CommonCrypto
import CryptoKit
import Foundation
import os

/// A phone that may use Benson, and how a yes on it is proved.
struct PairedPhone: Codable, Equatable, Identifiable, Sendable {
    let id: String
    let name: String
    let pairedAt: Date
    var seenAt: Date?
    /// The PIN, hashed with a salt of its own. Typed before a yes where the phone has no lock for web pages.
    var pinSalt: Data?
    var pinHash: Data?
    var wrongPins = 0
    /// The public half of what Face ID or the fingerprint unlocks on the phone, and the page it belongs to.
    var passKey: Data?
    var passID: String?
    var passOrigin: String?

    /// After this many wrong ones in a row it takes a new pairing at the Mac.
    static let mostWrongPins = 5
    private static let rounds: UInt32 = 120_000

    var hasPin: Bool { pinHash != nil }
    var isPinLocked: Bool { wrongPins >= Self.mostWrongPins }

    /// Four to eight digits.
    static func isPin(_ pin: String?) -> Bool {
        guard let pin else { return false }
        return (4...8).contains(pin.utf8.count) && pin.utf8.allSatisfy { (48...57).contains($0) }
    }

    func with(pin: String) -> PairedPhone {
        var after = self
        let salt = PhoneSeal.random(16)
        (after.pinSalt, after.pinHash, after.wrongPins) = (salt, Self.hash(pin, salt: salt), 0)
        return after
    }

    /// Whether it is the PIN, and the phone with the try counted.
    func trying(pin: String?) -> (isRight: Bool, after: PairedPhone) {
        guard let pinHash, let pinSalt, !isPinLocked, let pin, Self.isPin(pin) else { return (false, self) }
        let made = Self.hash(pin, salt: pinSalt)
        // The time it takes says nothing about how much of it was right.
        let isRight = made.count == pinHash.count && zip(made, pinHash).reduce(UInt8(0)) { $0 | ($1.0 ^ $1.1) } == 0
        var after = self
        after.wrongPins = isRight ? 0 : wrongPins + 1
        return (isRight, after)
    }

    private static func hash(_ pin: String, salt: Data) -> Data {
        var made = [UInt8](repeating: 0, count: 32)
        let status = CCKeyDerivationPBKDF(CCPBKDFAlgorithm(kCCPBKDF2), pin, pin.utf8.count, [UInt8](salt), salt.count,
                                          CCPseudoRandomAlgorithm(kCCPRFHmacAlgSHA256), rounds, &made, made.count)
        // A hash that could not be made is one that nothing matches.
        return status == kCCSuccess ? Data(made) : PhoneSeal.random(32)
    }
}

/// Where the one secret behind all the keys is kept: in the keychain, with the API keys.
struct PhoneSecret: Sendable {
    var load: @Sendable () -> String?
    var save: @Sendable (String) -> Void

    static let keychain = PhoneSecret(load: { KeychainStore.load(.phones) }, save: { KeychainStore.save($0, for: .phones) })
}

/// The paired phones. The file says which there are. The key of each comes from one secret, which is kept where the API keys
/// are, so the file alone opens nothing.
final class PhoneStore: Sendable {
    /// More than anybody has.
    static let most = 8

    private struct State {
        var phones: [PairedPhone]?
        var secret: Data?
    }

    private let state = OSAllocatedUnfairLock(initialState: State())
    private let keeps: PhoneSecret
    private let file: URL?
    /// One was added, changed or removed. On any thread.
    private let changed: @Sendable () -> Void

    init(secret: PhoneSecret, file: URL?, changed: @escaping @Sendable () -> Void) {
        (keeps, self.file, self.changed) = (secret, file, changed)
    }

    var all: [PairedPhone] { state.withLock { loaded(&$0) } }

    func find(_ id: String?) -> PairedPhone? { state.withLock { loaded(&$0).first { $0.id == id } } }

    func key(of phone: PairedPhone) -> Data {
        state.withLock { Data(HMAC<SHA256>.authenticationCode(for: Data("phone:\(phone.id)".utf8), using: SymmetricKey(data: secret(&$0)))) }
    }

    /// False when it could not be kept. It is not paired then.
    func add(_ phone: PairedPhone) -> Bool {
        let isIn = state.withLock { state in
            let before = loaded(&state)
            guard before.count < Self.most else { return false }
            state.phones = before + [phone]
            if save(&state) { return true }
            state.phones = before
            return false
        }
        if isIn { changed() }
        return isIn
    }

    /// Changes a phone that is still there. Nil when it is not.
    @discardableResult
    func change(_ id: String, _ change: @Sendable (inout PairedPhone) -> Void) -> PairedPhone? {
        let (after, isOther) = state.withLock { state -> (PairedPhone?, Bool) in
            var phones = loaded(&state)
            guard let at = phones.firstIndex(where: { $0.id == id }) else { return (nil, false) }
            let before = phones[at]
            change(&phones[at])
            guard phones[at] != before else { return (before, false) }
            state.phones = phones
            _ = save(&state)
            return (phones[at], true)
        }
        if isOther { changed() }
        return after
    }

    func remove(_ id: String) {
        let isGone = state.withLock { state in
            let phones = loaded(&state)
            guard phones.contains(where: { $0.id == id }) else { return false }
            state.phones = phones.filter { $0.id != id }
            _ = save(&state)
            return true
        }
        if isGone { changed() }
    }

    private func loaded(_ state: inout State) -> [PairedPhone] {
        if let phones = state.phones { return phones }
        var phones: [PairedPhone] = []
        // Without the secret none of them can open anything.
        if let file, let data = try? Data(contentsOf: file), keeps.load() != nil { phones = (try? JSONDecoder().decode([PairedPhone].self, from: data)) ?? [] }
        state.phones = phones
        return phones
    }

    private func secret(_ state: inout State) -> Data {
        if let secret = state.secret { return secret }
        if let kept = PhoneSeal.bytes(keeps.load()), kept.count == PhoneSeal.keyBytes {
            state.secret = kept
            return kept
        }
        let made = PhoneSeal.random(PhoneSeal.keyBytes)
        keeps.save(PhoneSeal.text(made))
        state.secret = made
        return made
    }

    private func save(_ state: inout State) -> Bool {
        _ = secret(&state)
        guard let file else { return true }
        guard let data = try? JSONEncoder().encode(state.phones ?? []) else { return false }
        try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        guard (try? data.write(to: file, options: .atomic)) != nil else { return false }
        try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: file.path)
        return true
    }
}
