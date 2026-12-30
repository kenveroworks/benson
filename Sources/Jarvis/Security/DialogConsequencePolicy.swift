import Foundation

/// A dialog, sheet or web dialog in front: what it says, and the button Return would press in it.
public struct DialogFacts: Sendable, Equatable {
    /// Its texts, one per line, without the names of its buttons.
    public var text: String
    /// The name of the button Return presses; empty when the app does not say which one that is.
    public var defaultButton: String

    public init(text: String, defaultButton: String = "") {
        self.text = text
        self.defaultButton = defaultButton
    }
}

/// When agreeing to a dialog needs a yes. "OK" says nothing about what it does; the dialog does ("3 photos will be
/// deleted"). So the button is judged by what the dialog announces, and Benson asks unless the user just asked for
/// exactly that. The same idea as the Submit card (`OutboundSendPolicy.commandAsksToSubmit`).
public enum DialogConsequencePolicy {
    /// What a dialog can announce that is hard or impossible to take back.
    public enum Act: String, CaseIterable, Sendable {
        case remove, replace, send, pay, restart
        /// What was typed or changed and is not saved.
        case lose
        /// "This can't be undone", without saying what.
        case irreversible
    }

    public struct Announcement: Sendable, Equatable {
        public var acts: Set<Act>
        /// The sentences that say it, for the card.
        public var sentence: String

        /// "... says something will be deleted", for the reason on the card and in the log.
        public var consequence: String {
            for (act, text) in [
                (Act.pay, "costs money"), (.remove, "deletes or removes something"), (.replace, "replaces something"), (.send, "sends or shares something"),
                (.restart, "restarts, shuts down or signs out"), (.lose, "loses what was not saved")
            ] where acts.contains(act) { return text }
            return "cannot be undone"
        }
    }

    // MARK: - The button

    private static let assent: Set<String> = [
        "ok", "okay", "yes", "yep", "yeah", "sure", "continue", "confirm", "proceed", "accept", "agree", "understand",
        "ahead", "got", "do", "next", "finish", "done", "apply", "right", "alright"
    ]
    private static let assentFillers: Set<String> = [
        "i", "im", "am", "go", "it", "and", "please", "the", "this", "anyway", "button", "now", "enter", "return", "ill", "lets", "all"
    ]

    /// A button that only agrees: "OK", "Yes", "Continue", "I understand", "Yes, remove it". A button that says what it
    /// does ("Save", "Show details") or leads out ("Cancel") is not one.
    public static func isBareAssent(_ label: String) -> Bool {
        let ws = words(label)
        guard !ws.isEmpty, ws.count <= 6 else { return false }
        if ws[0] == "yes" { return true }
        return ws.contains { assent.contains($0) } && ws.allSatisfy { assent.contains($0) || assentFillers.contains($0) }
    }

    private static let waysOut: Set<String> = ["cancel", "close", "dismiss", "no", "back", "keep", "dont", "not", "never", "later", "skip", "stay", "undo"]

    /// A button that leaves the dialog without agreeing ("Cancel", "Not now", "Keep it").
    public static func leadsOut(_ label: String) -> Bool {
        let ws = words(label)
        return !ws.isEmpty && ws.count <= 6 && ws.contains(where: waysOut.contains)
    }

    private static let leaving: Set<String> = ["leave", "reload", "refresh", "close", "quit", "exit"]

    /// "Leave", "Reload", "Close Anyway". Only the dialog says whether something is lost with it.
    public static func leaves(_ label: String) -> Bool {
        let ws = words(label)
        return ws.count <= 6 && ws.contains(where: leaving.contains) && !ws.contains(where: negations.contains) && !ws.contains("save")
    }

    /// What it does, only the dialog says.
    public static func isUnclear(_ label: String) -> Bool { isBareAssent(label) || leaves(label) }

    // MARK: - Buttons that lose something

    /// "Don't Save", "Close Without Saving", "Discard Changes", "Terminate": there is no getting back what was not saved or ran.
    public static func losesWork(_ label: String) -> Bool {
        let ws = words(label)
        return ws.count <= 6 && (ws.contains("discard") || ws.contains("terminate") || dropsChanges(ws))
    }

    private static func dropsChanges(_ ws: [String]) -> Bool {
        ws.indices.contains { ["save", "saving", "saved"].contains(ws[$0]) && ws[max(0, $0 - 3)..<$0].contains { ["dont", "not", "without", "never"].contains($0) } }
    }

    /// The user said so themselves: "close it and don't save", "throw the draft away", "press Terminate". To close something is
    /// not to lose it, and to delete something in it is not either. Getting this wrong only means Benson asks.
    public static func commandLosesWork(_ command: String, button: String) -> Bool {
        let ws = words(command), pressed = words(button)
        if commandIsOnlyThisPress(ws, button: pressed) { return true }
        func says(_ verbs: Set<String>) -> Bool { ws.indices.contains { verbs.contains(ws[$0]) && !OutboundSendPolicy.isHeldBack(ws, at: $0) } }
        if pressed.contains("terminate") { return says(["terminate", "kill"]) }
        if says(["discard", "scrap"]) { return true }
        if let i = ws.firstIndex(of: "throw"), !OutboundSendPolicy.isHeldBack(ws, at: i), ws[i...].prefix(6).contains(where: { ["away", "out"].contains($0) }) { return true }
        // "Don't close it without saving" and "don't forget to save" ask for the opposite.
        return dropsChanges(ws) && ws.count { ["dont", "not", "without", "never"].contains($0) } == 1 && !ws.contains("forget")
    }

    // MARK: - Buttons nobody has looked at yet

    private static let committingVerbs: Set<String> = ["add", "book", "reserve", "save", "confirm", "cancel", "finish", "create"]
    private static let baseForms = Set(verbs.map(\.base))

    private static func committing(_ label: String) -> [String] { words(label).filter { committingVerbs.contains($0) || baseForms.contains($0) } }

    /// The button's own words say that it adds, sends, pays, saves, removes or settles something. Used only to look before
    /// pressing it on a screen the model has not seen, and to look once more before a task counts as finished.
    public static func saysItCommits(_ label: String) -> Bool { !committing(label).isEmpty }

    /// It only adds, creates or saves, so pressing it on a screen that nobody has looked at yet does no lasting harm.
    public static func canBeTakenBack(_ label: String) -> Bool { committing(label).allSatisfy { ["add", "create", "save"].contains($0) } }

    // MARK: - What the dialog announces

    private struct Verb {
        let act: Act
        /// delete, deleting, deleted, deletes, deletion
        let base: String, gerund: String, participle: String, present: String
        var noun = ""
    }

    private static let verbs: [Verb] = [
        Verb(act: .remove, base: "delete", gerund: "deleting", participle: "deleted", present: "deletes", noun: "deletion"),
        Verb(act: .remove, base: "erase", gerund: "erasing", participle: "erased", present: "erases", noun: "erasure"),
        Verb(act: .remove, base: "remove", gerund: "removing", participle: "removed", present: "removes", noun: "removal"),
        Verb(act: .remove, base: "discard", gerund: "discarding", participle: "discarded", present: "discards"),
        Verb(act: .remove, base: "uninstall", gerund: "uninstalling", participle: "uninstalled", present: "uninstalls"),
        Verb(act: .remove, base: "wipe", gerund: "wiping", participle: "wiped", present: "wipes"),
        Verb(act: .remove, base: "destroy", gerund: "destroying", participle: "destroyed", present: "destroys"),
        Verb(act: .remove, base: "clear", gerund: "clearing", participle: "cleared", present: "clears"),
        Verb(act: .remove, base: "reset", gerund: "resetting", participle: "reset", present: "resets"),
        Verb(act: .remove, base: "empty", gerund: "emptying", participle: "emptied", present: "empties"),
        Verb(act: .lose, base: "lose", gerund: "losing", participle: "lost", present: "loses"),
        Verb(act: .remove, base: "deactivate", gerund: "deactivating", participle: "deactivated", present: "deactivates", noun: "deactivation"),
        Verb(act: .remove, base: "terminate", gerund: "terminating", participle: "terminated", present: "terminates", noun: "termination"),
        Verb(act: .remove, base: "revoke", gerund: "revoking", participle: "revoked", present: "revokes"),
        Verb(act: .replace, base: "replace", gerund: "replacing", participle: "replaced", present: "replaces", noun: "replacement"),
        Verb(act: .replace, base: "overwrite", gerund: "overwriting", participle: "overwritten", present: "overwrites"),
        Verb(act: .send, base: "send", gerund: "sending", participle: "sent", present: "sends"),
        Verb(act: .send, base: "submit", gerund: "submitting", participle: "submitted", present: "submits", noun: "submission"),
        Verb(act: .send, base: "post", gerund: "posting", participle: "posted", present: "posts"),
        Verb(act: .send, base: "publish", gerund: "publishing", participle: "published", present: "publishes", noun: "publication"),
        Verb(act: .send, base: "share", gerund: "sharing", participle: "shared", present: "shares"),
        Verb(act: .send, base: "upload", gerund: "uploading", participle: "uploaded", present: "uploads"),
        Verb(act: .send, base: "email", gerund: "emailing", participle: "emailed", present: "emails"),
        Verb(act: .send, base: "forward", gerund: "forwarding", participle: "forwarded", present: "forwards"),
        Verb(act: .pay, base: "pay", gerund: "paying", participle: "paid", present: "pays", noun: "payment"),
        Verb(act: .pay, base: "buy", gerund: "buying", participle: "bought", present: "buys"),
        Verb(act: .pay, base: "purchase", gerund: "purchasing", participle: "purchased", present: "purchases", noun: "purchase"),
        Verb(act: .pay, base: "charge", gerund: "charging", participle: "charged", present: "charges"),
        Verb(act: .pay, base: "bill", gerund: "billing", participle: "billed", present: "bills"),
        Verb(act: .pay, base: "order", gerund: "ordering", participle: "ordered", present: "orders", noun: "order"),
        Verb(act: .pay, base: "transfer", gerund: "transferring", participle: "transferred", present: "transfers", noun: "transfer"),
        Verb(act: .pay, base: "withdraw", gerund: "withdrawing", participle: "withdrawn", present: "withdraws", noun: "withdrawal"),
        Verb(act: .pay, base: "donate", gerund: "donating", participle: "donated", present: "donates", noun: "donation"),
        Verb(act: .pay, base: "subscribe", gerund: "subscribing", participle: "subscribed", present: "subscribes", noun: "subscription"),
        Verb(act: .restart, base: "restart", gerund: "restarting", participle: "restarted", present: "restarts"),
        Verb(act: .restart, base: "reboot", gerund: "rebooting", participle: "rebooted", present: "reboots"),
    ]

    private static let verbForms: [String: [(verb: Verb, form: Form)]] = {
        var out: [String: [(verb: Verb, form: Form)]] = [:]
        for v in verbs {
            for (word, form) in [(v.base, Form.base), (v.gerund, .gerund), (v.participle, .participle), (v.present, .present), (v.noun, .noun)] where !word.isEmpty {
                out[word, default: []].append((v, form))
            }
        }
        return out
    }()

    private enum Form { case base, gerund, participle, present, noun }

    private static let adverbs: Set<String> = [
        "permanently", "irreversibly", "immediately", "completely", "really", "also", "now", "automatically", "then", "just",
        "definitely", "actually", "instantly", "forever", "all", "both", "first", "either"
    ]
    private static let negations: Set<String> = [
        "no", "not", "never", "nothing", "none", "without", "unable", "failed", "failure", "error", "couldnt", "cant", "cannot",
        "wont", "dont", "doesnt", "didnt", "wasnt", "werent", "isnt", "arent", "shouldnt", "wouldnt", "instead", "rather"
    ]
    /// Words that hand over to "to ...": "you want to", "about to", "click OK to".
    private static let leadsIntoTo: Set<String> = [
        "want", "wants", "like", "wish", "about", "going", "sure", "ready", "choose", "chose", "chosen", "decided", "agree",
        "attempting", "asked", "asking", "requested", "intend", "ok", "okay", "yes", "continue", "confirm", "proceed", "accept", "button", "enter", "return"
    ]
    private static let thingsDoneByAgreeing: Set<String> = ["this", "doing", "continuing", "clicking", "pressing", "choosing", "proceeding", "confirming", "accepting", "agreeing", "it", "ok"]
    /// Verbs that cost something only when a price stands with them.
    private static let pricedVerbs: Set<String> = ["upgrade", "book", "reserve", "renew", "rent", "get", "unlock", "start", "join", "continue", "add", "extend"]
    /// What "cancel ..." and "close ..." end for good. "Cancel the download" is nothing to ask about.
    private static let endedThings: Set<String> = [
        "subscription", "order", "booking", "reservation", "appointment", "membership", "plan", "meeting", "event", "account", "flight", "ticket", "policy", "contract"
    ]
    private static let ownInboxes: Set<String> = ["email", "phone", "inbox", "device", "address", "number", "account"]

    /// What the dialog says agreeing will do; nil for a dialog that only informs ("The file was deleted.") or asks
    /// something harmless.
    public static func announcement(in dialogText: String) -> Announcement? {
        var acts: Set<Act> = [], telling: [String] = []
        for sentence in sentences(dialogText) {
            let found = announcedActs(in: sentence)
            guard !found.isEmpty else { continue }
            telling.append(sentence)
            acts.formUnion(found)
        }
        // "Can't be undone" only underlines an act that was named.
        if acts.count > 1 { acts.remove(.irreversible) }
        return acts.isEmpty ? nil : Announcement(acts: acts, sentence: telling.joined(separator: " "))
    }

    private static func announcedActs(in sentence: String) -> Set<Act> {
        var found: Set<Act> = []
        let hasPrice = !amounts(in: sentence).isEmpty
        // A quoted name is a name: the file "Delete me" announces nothing.
        for clause in clauses(quotedNames(in: sentence).reduce(sentence) { $0.replacingOccurrences(of: $1, with: "x") }) {
            let ws = words(clause)
            if saysItCannotBeUndone(ws) { found.insert(.irreversible) }
            if saysItIsNotSaved(ws) { found.insert(.lose) }
            for i in ws.indices {
                if hasPrice, pricedVerbs.contains(ws[i]), governs(ws, at: i, clause: clause) { found.insert(.pay) }
                if ["cancel", "close"].contains(ws[i]), ws[(i + 1)...].prefix(5).contains(where: endedThings.contains), governs(ws, at: i, clause: clause) {
                    found.insert(.remove)
                }
                if ["shut", "log", "sign"].contains(ws[i]), i + 1 < ws.count, ["down", "out", "off"].contains(ws[i + 1]), governs(ws, at: i, clause: clause) {
                    found.insert(.restart)
                }
                for (verb, form) in verbForms[ws[i]] ?? [] where !found.contains(verb.act) {
                    if announces(verb, form, ws, at: i, clause: clause) { found.insert(verb.act) }
                }
            }
        }
        return found
    }

    private static func announces(_ verb: Verb, _ form: Form, _ ws: [String], at i: Int, clause: String) -> Bool {
        let before = Array(ws[..<i]), after = Array(ws[(i + 1)...])
        guard !before.suffix(6).contains(where: negations.contains) else { return false }
        if verb.act == .send, isSentToTheUser(after) { return false }
        switch form {
        case .base:
            // "In order to", "Send: ...", "Replace with: ...": a label or a figure of speech, not an announcement.
            if verb.base == "replace", ["with", "by"].contains(after.first ?? "") { return false }
            if after.isEmpty && !clause.contains("?") { return false }
            return governs(ws, at: i, clause: clause)
        case .participle:
            // "will be deleted", "about to be charged"; not "was deleted", "can be deleted", "needs to be replaced".
            var j = i - 1
            while j >= 0, adverbs.contains(ws[j]) { j -= 1 }
            if j >= 0, ["be", "get"].contains(ws[j]) {
                j -= 1
                while j >= 0, adverbs.contains(ws[j]) { j -= 1 }
                guard j >= 0 else { return false }
                if ws[j] == "to" { return j == 0 || !["need", "needs", "has", "have", "had", "able", "supposed"].contains(ws[j - 1]) }
                return ["will", "would", "shall", "may", "might", "ll", "itll", "youll", "theyll"].contains(ws[j])
            }
            // "will have deleted" does not occur; "changes lost" does not announce.
            return false
        case .gerund:
            if i == 0 || before.allSatisfy(adverbs.contains) {
                // "Deleting this will also ..." is about to happen. "Sending 3 files" is progress, "Deleting is easy" a tip.
                return after.contains { ["will", "cannot", "cant", "wont", "permanently", "also"].contains($0) }
            }
            return ["are", "youre", "be"].contains(before.last(where: { !adverbs.contains($0) }) ?? "") && (before.contains("you") || before.contains("youre") || before.contains("youll"))
        case .present:
            return thingsDoneByAgreeing.contains(ws[0]) && i <= 6
        case .noun:
            // "Confirm purchase", "Complete your order", "Authorize this payment".
            guard let ask = before.lastIndex(where: { ["confirm", "complete", "authorize", "authorise", "approve", "place"].contains($0) }) else { return false }
            return i - ask <= 4 && (ask == 0 || governs(ws, at: ask, clause: clause))
        }
    }

    /// Whether the verb at `i` is something that agreeing does: "Delete 3 photos?", "will delete", "want to delete",
    /// "click OK to delete", "will close the app and delete ...". Not "you can delete", "how to delete".
    private static func governs(_ ws: [String], at i: Int, clause: String) -> Bool {
        guard !ws[..<i].suffix(6).contains(where: negations.contains) else { return false }
        var j = i - 1
        while j >= 0, adverbs.contains(ws[j]) || ws[j] == "please" { j -= 1 }
        guard j >= 0 else {
            // A heading or a question that starts with the verb. "Format:" is the name of a field.
            return !clause.trimmingCharacters(in: .whitespaces).hasSuffix(":") || ws.count > 3
        }
        switch ws[j] {
        case "will", "would", "shall", "youll", "itll", "ll", "may", "might": return true
        case "to":
            guard j > 0 else {
                // "To delete the message, click OK." is, "To delete a message, swipe left." is not (see `clauses`).
                return false
            }
            return leadsIntoTo.contains(ws[j - 1])
        case "and", "or":
            // What comes before the "and" decides.
            return (0..<j).reversed().prefix(6).contains { k in
                ["will", "youll", "itll"].contains(ws[k]) || (ws[k] == "to" && k > 0 && leadsIntoTo.contains(ws[k - 1]))
            }
        default: return false
        }
    }

    private static func isSentToTheUser(_ after: [String]) -> Bool {
        if ["you", "me", "us"].contains(after.first ?? "") { return true }
        guard let to = after.firstIndex(of: "to"), to + 1 < after.count else { return false }
        if ["you", "me"].contains(after[to + 1]) { return true }
        return after[to + 1] == "your" && after[(to + 2)...].prefix(2).contains(where: ownInboxes.contains)
    }

    private static func saysItCannotBeUndone(_ ws: [String]) -> Bool {
        let flat = " " + ws.joined(separator: " ") + " "
        if flat.contains(" irreversible ") { return true }
        let takeBack = ["undone", "undo", "reversed", "recovered", "recover", "restored", "restore"]
        guard let i = ws.firstIndex(where: takeBack.contains) else { return false }
        return ws[..<i].suffix(5).contains { ["cannot", "cant", "wont", "not", "never", "unable"].contains($0) }
            // "The photo could not be recovered" reports something that has happened.
            && !ws[..<i].contains { ["could", "couldnt", "was", "were"].contains($0) }
    }

    /// "You have unsaved changes", "Changes you made may not be saved". "The file could not be saved" tells what has happened.
    private static func saysItIsNotSaved(_ ws: [String]) -> Bool {
        ws.contains("unsaved") || ws.indices.contains { i in
            let before = ws[max(0, i - 4)..<i]
            return ws[i] == "saved" && before.contains(where: negations.contains) && before.contains { ["may", "might", "will", "would", "wont", "wouldnt"].contains($0) }
        }
    }

    // MARK: - What the user asked for

    private static let removals: [[String]] = [
        ["delete"], ["deleting"], ["remove"], ["removing"], ["erase"], ["erasing"], ["discard"], ["uninstall"], ["wipe"], ["clear"], ["empty"], ["trash"], ["bin"],
        ["reset"], ["cancel"], ["close"], ["deactivate"], ["revoke"], ["scrap"], ["get", "rid", "of"], ["throw", "away"], ["throw", "out"],
    ]
    private static let askedVerbs: [Act: [[String]]] = [
        .remove: removals,
        .lose: removals + [["lose"]],
        .replace: [["replace"], ["replacing"], ["overwrite"], ["overwriting"], ["save", "over"], ["write", "over"]],
        .send: [["send"], ["sending"], ["submit"], ["submitting"], ["post"], ["posting"], ["publish"], ["publishing"], ["share"], ["sharing"], ["upload"], ["forward"],
                ["email"], ["tweet"], ["reply"]],
        .pay: [["pay"], ["paying"], ["buy"], ["buying"], ["purchase"], ["order"], ["ordering"], ["subscribe"], ["donate"], ["transfer"], ["withdraw"], ["upgrade"], ["renew"],
               ["checkout"], ["check", "out"]],
        .restart: [["restart"], ["restarting"], ["reboot"], ["shut", "down"], ["log", "out"], ["sign", "out"], ["log", "off"], ["sign", "off"]],
    ]
    private static let everything: Set<String> = ["all", "everything", "every", "entire", "whole"]
    /// Verbs that mean the whole contents: "empty the bin".
    private static let wholeVerbs: Set<String> = ["empty", "wipe", "clear", "reset"]
    private static let accounts: Set<String> = ["account", "accounts", "subscription", "membership", "profile", "workspace"]
    /// Words that point at the thing without naming it, so there is no name to compare.
    private static let pointers: Set<String> = [
        "it", "this", "that", "them", "these", "those", "the", "a", "an", "my", "selected", "current", "one", "here", "now", "please", "for", "me", "and", "then",
        "file", "files", "item", "items", "document", "folder", "photo", "photos", "picture", "pictures", "image", "images", "message", "messages", "email", "emails",
        "note", "notes", "app", "page", "tab", "thing", "things", "stuff", "all", "everything", "both", "old", "from", "in", "on", "to", "of", "with", "permanently"
    ]

    /// True when the user's own words asked for exactly what this dialog announces: they named the button to press, or
    /// the same act on the same thing. Deleting one thing is not asking to delete everything. Getting this wrong only
    /// means Benson asks.
    /// - Parameter question: What Benson has just asked the user, when the command is the answer to it.
    /// - Parameter wasThere: The dialog was in sight when they said it.
    public static func commandAsksFor(_ announced: Announcement, button: String, command: String, answering question: String = "", wasThere: Bool = false) -> Bool {
        let ws = words(command)
        guard !ws.isEmpty else { return false }
        if commandIsOnlyThisPress(ws, button: words(button)) { return true }
        let losses: Set<Act> = [.lose, .remove], loses = announced.acts.contains(.lose)
        // "Leave", with "Leave site? Changes you made may not be saved." in front of them.
        if wasThere, loses, announced.acts.isSubset(of: losses), isName(ws, of: words(button)) { return true }
        // "The page says that your changes may not be saved. Leave anyway?" "Yes." "Leave it."
        if loses, announced.acts.isSubset(of: losses), announcement(in: question)?.acts.isDisjoint(with: losses) == false, isBareAssent(command) || leaves(command) { return true }

        var ends: [Int] = []
        let wanted = announced.acts == [.irreversible] ? Set(askedVerbs.keys) : loses ? announced.acts.subtracting([.remove]) : announced.acts
        // To close something is not to lose what is in it. "Close my account" asks for what goes with that.
        let onlyCloses = loses && !ws.contains(where: endedThings.contains)
        var asked: Set<Act> = []
        for act in wanted {
            for phrase in askedVerbs[act] ?? [] where !(onlyCloses && phrase == ["close"]) {
                for i in ws.indices where i + phrase.count <= ws.count && Array(ws[i..<(i + phrase.count)]) == phrase {
                    if OutboundSendPolicy.isHeldBack(ws, at: i) { return false }
                    asked.insert(act)
                    ends.append(i + phrase.count)
                }
            }
        }
        // "Close it without saving", "throw the draft away".
        if loses, commandLosesWork(command, button: button) {
            asked.insert(.lose)
            if let i = ws.firstIndex(of: "throw") { ends.append(i + 1) }
        }
        guard announced.acts == [.irreversible] ? !asked.isEmpty : asked == wanted else { return false }

        let said = Set(ws), object = ends.flatMap { Array(ws[$0...].prefix(12)) }
        let told = words(announced.sentence)
        // More than was asked for: everything, an account, or several where the user spoke of one.
        let toldOfAll = told.indices.contains { i in
            everything.contains(told[i]) && !(told[i] == "all" && ["its", "their", "of"].contains(i + 1 < told.count ? told[i + 1] : ""))
        }
        let saidAll = !said.isDisjoint(with: everything.union(wholeVerbs))
        if toldOfAll, !saidAll { return false }
        if let account = told.first(where: accounts.contains), !said.contains(account) { return false }
        if let many = numbers(in: announced.sentence).first(where: { $0 >= 2 && $0.rounded() == $0 }), amounts(in: announced.sentence).isEmpty {
            let plural = object.contains { ["these", "those", "them", "both"].contains($0) || ($0.count > 3 && $0.hasSuffix("s") && !$0.hasSuffix("ss") && $0 != "this") }
            if !plural, !saidAll, !numbers(in: command).contains(many) { return false }
        }
        // Another sum than the user named.
        let price = amounts(in: announced.sentence), named = numbers(in: command)
        if announced.acts.contains(.pay), !price.isEmpty, !named.isEmpty, Set(price).isDisjoint(with: named) { return false }
        // Another thing than the user named.
        let names = quotedNames(in: announced.sentence).map { words($0).filter { $0.count > 2 } }.filter { !$0.isEmpty }
        if !names.isEmpty, !object.allSatisfy(pointers.contains), !names.contains(where: { !said.isDisjoint(with: $0) }) { return false }
        return true
    }

    /// True when a yes to `choice` ("Empty Trash") also answers the dialog the app shows about it: the button says the
    /// same or just agrees, and the dialog announces nothing more. A price, a message to send, a name or a number of
    /// things the user has not heard about is a new question.
    static func repeats(_ choice: String, button: String, dialogText: String) -> Bool {
        guard !words(choice).isEmpty, words(choice) == words(button) || isBareAssent(button), amounts(in: dialogText).isEmpty,
              let announced = announcement(in: dialogText),
              announced.acts.isSubset(of: [.remove, .lose, .replace, .restart, .irreversible]),
              quotedNames(in: announced.sentence).isEmpty else { return false }
        return commandAsksFor(announced, button: button, command: choice)
    }

    /// The dialog speaks of removing something and of nothing else: no name, no number, no price.
    static func onlyRemoves(_ dialogText: String) -> Bool {
        guard let announced = announcement(in: dialogText) else { return quotedNames(in: dialogText).isEmpty && !dialogText.contains(where: \.isNumber) }
        return announced.acts.isSubset(of: [.remove, .lose, .irreversible]) && quotedNames(in: dialogText).isEmpty && !dialogText.contains(where: \.isNumber)
    }

    /// Only the name of the button, for "Leave": "leave", "yes, leave it", "leave the page". "Leave it" alone can mean the opposite,
    /// and "leave site" may be the Mac reading the dialog out.
    static func isName(_ said: [String], of button: [String], wakeWord: [String] = ["benson"]) -> Bool {
        let yes = ["yes", "yeah", "yep"], around = Set(yes + ["ok", "okay", "please", "now", "just", "anyway", "hey"] + wakeWord)
        func core(_ ws: [String]) -> [String] { ws.filter { !around.contains($0) } }
        let name = core(button), short = withoutPage(name)
        var words = core(said)
        if words.count > short.count, let last = words.last, ["it", "that", "this"].contains(last), said.contains(where: yes.contains) { words.removeLast() }
        // "Leave the page" is "leave", and "leave page" is only the name of a button that says so.
        let rest = withoutPage(words)
        return !name.isEmpty && (words == name || (!short.isEmpty && (rest.count < words.count - 1 ? rest : words) == short))
    }

    /// "Leave the page" and "stay on page" without the page.
    static func withoutPage(_ ws: [String]) -> [String] {
        guard let last = ws.last, ["page", "site", "website"].contains(last) else { return ws }
        return Array(ws.dropLast().reversed().drop { ["the", "this", "that", "on"].contains($0) }.reversed())
    }

    /// "Click OK", "press continue please", "hit enter", "yes".
    private static func commandIsOnlyThisPress(_ command: [String], button: [String]) -> Bool {
        let polite: Set<String> = ["ok", "okay", "hey", "please", "now", "and", "then", "just", "can", "could", "you", "benson", "go", "ahead"]
        let presses: Set<String> = ["press", "click", "hit", "tap", "choose", "select", "push"]
        let around: Set<String> = ["the", "on", "button", "key", "there", "in", "dialog", "window", "that", "says", "for", "me", "please", "now", "it", "popup", "box"]
        if let verb = command.firstIndex(where: presses.contains), command[..<verb].allSatisfy(polite.contains) {
            let rest = command[(verb + 1)...].filter { !around.contains($0) }
            return !rest.isEmpty && (rest == button || rest == ["enter"] || rest == ["return"])
        }
        return !button.isEmpty && command.count <= 3 && isBareAssent(command.joined(separator: " ")) && command.contains { assent.contains($0) && button.contains($0) }
    }

    // MARK: - Text

    static func words(_ text: String) -> [String] {
        text.lowercased()
            .replacingOccurrences(of: "\u{2019}", with: "'")
            .replacingOccurrences(of: "'", with: "")
            .split { !$0.isLetter && !$0.isNumber }
            .map(String.init)
    }

    /// The dialog's sentences: a line each at most, and never cut inside "$9.99" or "Report.pdf". Terms and other long
    /// texts say what matters at the start or the end.
    private static func sentences(_ text: String) -> [String] {
        let text = text.count > 1_000 ? text.prefix(400) + "\n" + text.suffix(400) : text[...]
        var out: [String] = [], current = ""
        let chars = Array(text)
        for (i, c) in chars.enumerated() {
            if c.isNewline { out.append(current); current = ""; continue }
            current.append(c)
            if ".!?;".contains(c), i + 1 >= chars.count || chars[i + 1].isWhitespace { out.append(current); current = "" }
        }
        out.append(current)
        return out.map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
    }

    private static func clauses(_ sentence: String) -> [String] {
        var text = sentence
        // "To delete the message, click OK." announces it; the condition comes after the comma.
        let lower = words(sentence)
        if lower.first == "to", let click = lower.firstIndex(where: { ["click", "press", "choose", "select", "tap", "hit"].contains($0) }),
           lower[(click + 1)...].prefix(3).contains(where: assent.contains) {
            text = "want " + sentence
        }
        for word in [" but ", " because ", " if ", " when ", " unless ", " once ", " until "] {
            text = text.replacingOccurrences(of: word, with: " \u{1F}", options: .caseInsensitive)
        }
        return text.split { ",;\u{2014}\u{1F}".contains($0) }.map(String.init)
    }

    private static func quotedNames(in text: String) -> [String] {
        let pattern = "[\u{201C}\u{201E}\u{00AB}\"]([^\u{201C}\u{201D}\u{00BB}\"]{1,120})[\u{201D}\u{201C}\u{00BB}\"]|\u{2018}([^\u{2019}]{1,120})\u{2019}(?![a-z])"
        guard let regex = try? NSRegularExpression(pattern: pattern) else { return [] }
        return regex.matches(in: text, range: NSRange(text.startIndex..., in: text)).compactMap { match in
            [1, 2].lazy.compactMap { Range(match.range(at: $0), in: text) }.first.map { String(text[$0]) }
        }
    }

    private static func values(_ pattern: String, in text: String) -> [Double] {
        guard let regex = try? NSRegularExpression(pattern: pattern, options: .caseInsensitive) else { return [] }
        return regex.matches(in: text, range: NSRange(text.startIndex..., in: text)).compactMap { match in
            (1..<match.numberOfRanges).lazy.compactMap { Range(match.range(at: $0), in: text) }.first
                .flatMap { Double(text[$0].replacingOccurrences(of: ",", with: "")) }
        }
    }

    private static let number = "(\\d{1,3}(?:,\\d{3})+(?:\\.\\d+)?|\\d+(?:\\.\\d+)?)"
    /// Prices: "$9.99", "20 euros", "EUR 5".
    private static func amounts(in text: String) -> [Double] {
        values("(?:[$\u{20AC}\u{00A3}\u{00A5}]|\\b(?:usd|eur|gbp)\\s?)\\s?\(number)|\(number)\\s?(?:[\u{20AC}\u{00A3}]|(?:dollars?|euros?|pounds?|usd|eur|gbp)\\b)", in: text)
    }

    private static func numbers(in text: String) -> [Double] { values(number, in: text) }
}

/// A button or menu item the user said yes to, and what happened since.
struct AllowedChoice: Sendable, Equatable {
    let name: String
    /// Bundle identifier of the app it is in.
    let app: String
    let at: Date
    /// Steps that changed something since, the allowed one included.
    var steps = 0
    /// Where it was.
    var place: CGRect?
    /// Another button of that name was on screen as well, so the next one may be for something else.
    var hadTwin = false
    /// Buttons this yes has covered since.
    var covered = 0

    private static let removes: Set<String> = ["delete", "erase", "remove", "trash"]

    /// True when `button` goes on with the deletion the user said yes to. "Delete" in a menu often only brings a bin to click,
    /// and that a "Delete for everyone": one deletion, one question. It has to be the very next step, somewhere else on
    /// screen (a button that stays where it was is for the next thing), and what its name adds has to be in the user's words.
    func goesOn(with button: String, app: String, at place: CGRect?, said: String, dialogText: String?, now: Date = Date()) -> Bool {
        let first = DialogConsequencePolicy.words(name), next = DialogConsequencePolicy.words(button)
        guard self.app == app, steps <= 1, covered < 2, !hadTwin, now.timeIntervalSince(at) < 30,
              first.contains(where: Self.removes.contains), next.starts(with: first), let here = self.place, let place,
              hypot(here.midX - place.midX, here.midY - place.midY) > 8 else { return false }
        let added = next.dropFirst(first.count), spoken = Set(DialogConsequencePolicy.words(said))
        guard added.allSatisfy(spoken.contains) else { return false }
        guard let dialogText else { return true }
        return added.isEmpty ? DialogConsequencePolicy.repeats(name, button: button, dialogText: dialogText)
            : DialogConsequencePolicy.onlyRemoves(dialogText)
    }

    /// Whether a button called `name` is among `nodes` apart from the one at `place`.
    static func hasTwin(_ name: String, at place: CGRect?, in nodes: [(title: String, frame: CGRect)]) -> Bool {
        let words = DialogConsequencePolicy.words(name)
        return nodes.contains { node in
            DialogConsequencePolicy.words(node.title) == words
                && !(place.map { hypot($0.midX - node.frame.midX, $0.midY - node.frame.midY) <= 8 } ?? false)
        }
    }

    /// True when pressing `button` only answers the app's own question about this choice, asked right after it.
    func answers(_ button: String, app: String, dialogText: String, now: Date = Date()) -> Bool {
        self.app == app && steps <= 1 && now.timeIntervalSince(at) < 30
            && DialogConsequencePolicy.repeats(name, button: button, dialogText: dialogText)
    }
}
