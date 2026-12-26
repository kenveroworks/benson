import Foundation

/// Tells by its name that a field holds a secret, for apps that do not mark it as a password. The same words and rule as in
/// `SensitiveFields.cs`. Only asked about fields that hold text: a button "Pin to Quick access" keeps its name.
enum SensitiveFields {
    private static let hints = ["password", "passcode", "cvv", "cvc", "otp", "secret", "api key", "private key", "token", "passphrase"]

    static func suggests(_ name: String) -> Bool {
        let name = name.lowercased()
        // "pin" is in "Shipping address" and "Shopping list" as well.
        return hints.contains { name.contains($0) } || SafetyGate.containsWholePhrase("pin", in: name)
    }
}
