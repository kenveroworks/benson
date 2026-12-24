import Foundation

/// English as people say it inside a sentence.
enum EnglishSounds {
    private static let vowels = Set("AIOQWYaeiouæɑɒɔəɛɜɪʊʌᵻɐ")

    /// "The", "a", "an" and "to" inside a sentence: "thuh window", "thee app", "uh page". The voice's word list has only
    /// the way they sound alone. A stressed one is a letter ("API") or meant so. The same on Windows and Linux (`EnglishSounds.cs`).
    static func withWeakForms(_ sounds: String) -> String {
        var said = sounds.components(separatedBy: " ")
        for i in said.indices.dropLast() {
            let next = said[i + 1].drop { "ˈˌ\"“(".contains($0) }
            let vowel = next.first.map(vowels.contains) ?? false
            switch said[i] {
            case "A": said[i] = "ɐ"
            case "æn", "an": said[i] = "ɐn"
            case "ði", "ðə": said[i] = vowel ? "ði" : "ðə"
            case "tu", "tuː": said[i] = vowel ? "tʊ" : "tə"
            default: break
            }
        }
        return said.joined(separator: " ")
    }
}
