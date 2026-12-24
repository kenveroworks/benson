import Foundation

/// Where a command says to go, when the name alone does not settle it.
///
/// Two cases. "My messages" with a website in front can be that site's messages or the Messages app: only the screen
/// tells. "Go back to my claw chapter" names nothing at all: it was heard wrong, and means something that is open.
/// Neither is decided here. The model gets the one fact it cannot see and chooses.
public enum SpokenPlaces {

    // MARK: - A word that is an app and, as often, a part of the page in front

    /// Ordinary words that name an app or site here and a section of many websites.
    static let everydayWords: Set<String> = [
        "messages", "mail", "email", "calendar", "notes", "photos", "music", "news", "contacts", "reminders", "books",
        "podcasts", "maps", "files", "tasks", "stocks", "tv", "home"
    ]
    /// Verbs for going somewhere. "Open", "launch" and "start" name an app.
    private static let goingVerbs: Set<String> = [
        "go onto ", "go on ", "go to ", "head to ", "navigate to ", "take me to ", "visit ", "show me ", "get on "
    ]

    /// The word when the command goes to "my messages", "the calendar" or just "messages", as its first step. Nil for
    /// "open Notes" and "the Messages app", which name the app.
    public static func partOfPage(in command: String) -> String? {
        guard let first = steps(of: command).first else { return nil }
        let low = first.lowercased()
        guard let verb = Tier0Phrases.openPrefixes.first(where: { low.hasPrefix($0) }),
              let target = Tier0Phrases.openTarget(fromCommand: first)?.lowercased(), everydayWords.contains(target) else { return nil }
        let rest = low.dropFirst(verb.count)
        guard !rest.split(whereSeparator: { !$0.isLetter }).contains(where: { $0 == "app" || $0 == "application" }) else { return nil }
        return goingVerbs.contains(verb) || rest.hasPrefix("my ") || rest.hasPrefix("the ") ? target : nil
    }

    static func partOfPageNote(_ word: String) -> String {
        "\"\(word.uppercased())\": a website is in front. If this site has its own \(word), perhaps under another name, that is what is meant: go there. Otherwise open the app or site called that."
    }

    // MARK: - A name that is nothing

    private static let returning = [
        "go back to ", "going back to ", "get back to ", "switch back to ", "take me back to ", "bring back ", "back to ", "return to "
    ]
    /// What people put behind a name: "my Claude chat", "the GitHub tab".
    static let kinds = ["chat", "tab", "page", "window", "app", "site", "website", "conversation", "thread", "document"]
    private static let fillers = ["and ", "then ", "please ", "now ", "just ", "also ", "so ", "ok ", "okay ", "can you ", "could you "]

    /// The names a longer command goes to, as heard, without the ones that are plainly a site or an app. A command that
    /// is one name and nothing else is settled by `NameMatcher` before a model is asked.
    static func unsettledNames(in command: String, isKnown: (String) -> Bool = isKnownName) -> [String] {
        var out: [String] = []
        for step in steps(of: command) {
            guard let name = place(in: step), !out.contains(name) else { continue }
            if isKnown(name) || isKnown(withoutKind(name)) { continue }
            out.append(name)
        }
        return Array(out.prefix(2))
    }

    private static func place(in step: String) -> String? {
        let low = step.lowercased()
        var name: String
        if let lead = returning.first(where: { low.hasPrefix($0) }) {
            name = String(step.dropFirst(lead.count))
        } else if let verb = Tier0Phrases.openPrefixes.first(where: { low.hasPrefix($0) }), !["start ", "show me ", "go on "].contains(verb) {
            name = String(step.dropFirst(verb.count))
        } else {
            return nil
        }
        name = name.trimmingCharacters(in: edges)
        for article in ["the ", "my ", "that ", "our "] where name.lowercased().hasPrefix(article) { name = String(name.dropFirst(article.count)) }
        let count = name.split(separator: " ").count
        return (1...4).contains(count) && NameMatcher.joined(name).count >= 3 ? name.trimmingCharacters(in: edges) : nil
    }

    static func withoutKind(_ name: String) -> String {
        for kind in kinds where name.lowercased().hasSuffix(" " + kind) { return String(name.dropLast(kind.count + 1)) }
        return name
    }

    static func isKnownName(_ name: String) -> Bool {
        WakeAndSTTManager.resolveSiteOrAppTarget(for: name) != nil
    }

    private static let edges = CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: ".!?,;:"))

    /// The command's steps: "close that and go back to my chat" is two. The dot inside "chess.com" ends nothing.
    static func steps(of command: String) -> [String] {
        var text = " " + command + " "
        for (mark, cut) in [(". ", "\n"), ("? ", "\n"), ("! ", "\n"), (", ", "\n"), ("; ", "\n")] { text = text.replacingOccurrences(of: mark, with: cut) }
        for joint in [" and then ", " and ", " then "] { text = text.replacingOccurrences(of: joint, with: "\n", options: .caseInsensitive) }
        return text.split(separator: "\n").map { part in
            var step = part.trimmingCharacters(in: edges)
            var isTrimmed = false
            while !isTrimmed {
                isTrimmed = true
                for filler in fillers where step.lowercased().hasPrefix(filler) {
                    step = String(step.dropFirst(filler.count))
                    isTrimmed = false
                }
            }
            return step
        }.filter { !$0.isEmpty }
    }

    /// Below this nothing open sounds enough like it to be worth saying.
    static let worthSaying = 0.62

    /// What is open now and sounds most like `heard`. The word behind a name is misheard with it ("claw chapter" for
    /// "Claude chat"), so each open thing is compared with those words behind it too.
    static func closest(to heard: String, among open: [NamedThing]) -> [NamedThing] {
        let said = NameMatcher.joined(heard)
        guard !said.isEmpty, said.count <= 40 else { return [] }
        let sounds = SoundMatch.pronunciations(of: heard)
        var best: [(thing: NamedThing, score: Double)] = []
        for thing in open {
            let written = [thing.name] + kinds.map { "\(thing.name) \($0)" }
            guard let score = written.map({ NameMatcher.likeness(said, sounds, $0) }).max(), score >= worthSaying else { continue }
            if let i = best.firstIndex(where: { $0.thing.shown == thing.shown || NameMatcher.joined($0.thing.name) == NameMatcher.joined(thing.name) }) {
                if score > best[i].score { best[i] = (thing, score) }
            } else {
                best.append((thing, score))
            }
        }
        best.sort { $0.score > $1.score }
        guard let top = best.first?.score else { return [] }
        return best.filter { top - $0.score <= 0.12 }.prefix(3).map(\.thing)
    }

    static func misheardNote(_ heard: String, closest: [NamedThing]) -> String {
        "OPEN NOW AND SOUNDING LIKE \"\(heard.prefix(60))\": \(NameCatalog.list(closest)). If nothing you see is called \"\(heard.prefix(60))\", it was heard wrong and means one of these: go there. Do not search files or the web for it."
    }
}
