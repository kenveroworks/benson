import Foundation

/// Whose words a message is made of (pure, testable).
///
/// Every message is typed where it goes, and then Benson asks whether to send it: a pause in the middle of a sentence must
/// not send half of it. Without a question goes only what the user said to send, and what goes to a place they let it send
/// to (`SendPlace`). A prompt to an AI assistant (Gemini, ChatGPT, Claude and the like) is plainly the user's own when:
/// - the text is the user's own words (dictated in this command or a recent one) and the site or app is one they asked
///   for; or
/// - they asked to have something passed on, and the text is that, reworded (`isUsersRequest`).
/// What Benson read on a page or on the screen is neither, and neither is a risky order the user did not give: after someone
/// else's words that is never let go.
/// The hard-block list is never affected.
public enum OutboundSendPolicy {
    /// AI assistant sites: a prompt sent there is not a message to a person. One list for the whole app.
    public static let assistantHosts: [String] = [
        "gemini.google.com", "aistudio.google.com", "notebooklm.google.com", "chatgpt.com", "chat.openai.com",
        "claude.ai", "perplexity.ai", "copilot.microsoft.com", "copilot.cloud.microsoft", "grok.com",
        "chat.deepseek.com", "poe.com", "chat.mistral.ai", "meta.ai", "chat.qwen.ai", "kimi.com", "kimi.ai",
        "huggingface.co", "you.com", "pi.ai", "phind.com", "duck.ai"
    ]

    /// Names of the same assistants as they appear in window titles and native app names.
    public static let assistantNames: [String] = [
        "gemini", "ai studio", "notebooklm", "chatgpt", "claude", "perplexity", "copilot", "grok", "deepseek",
        "poe", "le chat", "mistral", "meta ai", "qwen", "kimi", "huggingchat", "phind", "duck.ai"
    ]

    static func words(_ text: String) -> [String] {
        text.replacingOccurrences(of: "\u{2019}", with: "'")
            .lowercased()
            .split { !$0.isLetter && !$0.isNumber && $0 != "'" }
            .map { $0.replacingOccurrences(of: "'", with: "") }
            .filter { !$0.isEmpty }
    }

    private static func containsPhrase(_ phrase: String, inWords ws: [String]) -> Bool {
        let p = words(phrase)
        guard !p.isEmpty, p.count <= ws.count else { return false }
        for start in 0...(ws.count - p.count) where Array(ws[start..<(start + p.count)]) == p {
            return true
        }
        return false
    }

    /// True when the destination is an AI assistant: its host when known, otherwise its window title or app name.
    public static func isAssistantDestination(app: String, windowTitle: String, pageHost: String) -> Bool {
        let host = pageHost.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            .replacingOccurrences(of: "www.", with: "")
        let ws = words(app + " " + windowTitle)
        if !host.isEmpty {
            return isGrokOnX(windowTitle, host: host) || assistantHosts.contains { host == $0 || host.hasSuffix(".\($0)") }
        }
        return assistantNames.contains { containsPhrase($0, inWords: ws) }
    }

    /// Grok is a page of X's own site ("Grok / X"), where everything else that is sent is public.
    static func isGrokOnX(_ windowTitle: String, host: String = "") -> Bool {
        (host.isEmpty || ["x.com", "twitter.com"].contains(host)) && Array(words(windowTitle).prefix(2)) == ["grok", "x"]
    }

    /// What the field with the keyboard is for, when someone writes a message.
    public enum Field: Sendable, Equatable {
        /// Finds a person, a chat or a page: Return picks what was found.
        case search
        /// Who the message goes to, or its subject: Return moves on.
        case address
        /// The message itself, or a field that does not say.
        case message
    }

    private static let searchLabels: Set<String> = [
        "search", "find", "filter", "jump", "suche", "suchen", "rechercher", "recherche", "buscar", "zoeken", "zoek", "cerca",
        "pesquisar"
    ]
    private static let addressLabels: Set<String> = [
        "to", "cc", "bcc", "to recipients", "recipients", "add recipients", "subject", "add a subject", "an", "betreff",
        "a", "à", "para", "aan", "objet", "asunto", "onderwerp", "oggetto", "assunto"
    ]

    /// Told by the field's own name, as a whole ("To:") or by its first word ("Search or start a new chat").
    public static func field(label: String, isSearchField: Bool) -> Field {
        let ws = words(label)
        if isSearchField || searchLabels.contains(ws.first ?? "") { return .search }
        return addressLabels.contains(ws.joined(separator: " ")) ? .address : .message
    }

    private static let holdWords: Set<String> = [
        "not", "never", "without", "before", "until", "unless", "avoid", "hold", "wait", "cannot", "dont", "doesnt",
        "didnt", "cant", "couldnt", "wont", "wouldnt", "shouldnt", "isnt", "arent", "havent", "hasnt", "neednt"
    ]

    /// True when the user holds back the word at `index`: "don't press submit", "stop before you submit it", "so I can
    /// submit it", "let me check, then submit", "get it ready to submit". Getting this wrong only means Benson asks.
    static func isHeldBack(_ ws: [String], at index: Int, alsoWhenTheyDoIt: Bool = true) -> Bool {
        let before = Array(ws[max(0, index - 5)..<index])
        if before.contains(where: { holdWords.contains($0) }) || containsPhrase("let me", inWords: before) { return true }
        if alsoWhenTheyDoIt, before.suffix(2).contains(where: { ["i", "ill", "id", "we", "well"].contains($0) }) { return true }
        return before.last == "to" && ["ready", "how", "where", "when"].contains(before.dropLast().last ?? "")
    }

    /// What people call the thing they fill in, after "send the ...".
    private static let formNouns: Set<String> = [
        "form", "application", "request", "order", "booking", "registration", "entry", "response", "answers", "survey",
        "feedback", "report", "claim", "ticket", "enquiry", "inquiry", "quote", "review"
    ]

    /// True when the user's command explicitly asks to submit what is being filled in on a page: "fill this in and
    /// submit it", "click submit", "send the form off". "Send Anna a message" is not about a form.
    public static func commandAsksToSubmit(_ command: String) -> Bool {
        let ws = words(command)
        let submits = ws.indices.filter { i in
            if ["submit", "submits", "submitting"].contains(ws[i]) { return true }
            guard ws[i] == "send" else { return false }
            let next = ws[(i + 1)...].prefix(4)
            return ["it", "this", "that", "off"].contains(next.first ?? "") || next.contains { formNouns.contains($0) }
        }
        return !submits.isEmpty && !submits.contains { isHeldBack(ws, at: $0) }
    }

    /// True when the user's command is to pass words on ("tell Claude the build failed"), and they did not hold the
    /// sending back ("type it but don't send it").
    public static func commandAsksToSend(_ command: String) -> Bool {
        let ws = words(command)
        let sends = ws.indices.filter { ["send", "sends", "sending"].contains(ws[$0]) }
        if sends.contains(where: { i in ws[max(0, i - 5)..<i].contains { holdWords.contains($0) } }) { return false }
        return !sends.isEmpty || passesWordsOn(ws) && !ws.contains("type") && !ws.contains("write")
    }

    /// "Tell Claude ...", "reply that ...", "let the chat know ...". It only decides what the card about a terminal says.
    private static func passesWordsOn(_ ws: [String]) -> Bool {
        let verbs: Set<String> = [
            "say", "saying", "tell", "telling", "ask", "asking", "writing", "typing", "reply", "replying", "respond",
            "responding", "dictate", "post", "tweet"
        ]
        if ws.contains(where: verbs.contains) { return true }
        guard let lets = ws.firstIndex(of: "let") else { return false }
        return ws[lets...].contains("know")
    }

    /// Function words the model may add or drop when it types the user's words.
    private static let ignoredWords: Set<String> = [
        "a", "an", "the", "and", "or", "but", "so", "to", "of", "in", "on", "at", "for", "with", "about", "from",
        "is", "are", "was", "were", "be", "been", "being", "am", "do", "does", "did", "what", "why", "how", "who",
        "when", "where", "which", "that", "this", "these", "those", "it", "its", "i", "you", "your", "me", "my",
        "we", "our", "they", "them", "their", "he", "she", "his", "her", "please", "can", "could", "would", "will",
        "should", "um", "uh", "hey", "hi", "ok", "okay", "yes", "no", "not", "also", "just", "some", "any",
        "there", "here", "if", "then", "than", "as", "by", "up", "out", "into", "doing", "done"
    ]

    private static func stem(_ word: String) -> String {
        var w = word
        for suffix in ["ing", "ed", "es", "s", "ly"] where w.count > suffix.count + 3 && w.hasSuffix(suffix) {
            w = String(w.dropLast(suffix.count))
            break
        }
        // "estimates" and "estimate"
        return w.count > 4 && w.hasSuffix("e") ? String(w.dropLast()) : w
    }

    /// True when `typed` is made of the user's own words: every word in it that carries meaning was said in
    /// `dictated` (case, punctuation and simple word endings aside), and every number in it was said exactly.
    /// Text with nothing the user said, or with words taken from somewhere else, is not.
    public static func textIsUserDictation(_ typed: String, dictated: String) -> Bool {
        let typedWords = words(typed)
        let said = words(dictated)
        guard !typedWords.isEmpty, !said.isEmpty else { return false }
        let saidExact = Set(said)
        let saidStems = Set(said.map(stem))
        var contentWords = 0
        for word in typedWords {
            let hasDigit = word.contains(where: \.isNumber)
            if hasDigit {
                guard saidExact.contains(word) else { return false }
                contentWords += 1
                continue
            }
            if ignoredWords.contains(word) { continue }
            contentWords += 1
            if saidExact.contains(word) || saidStems.contains(stem(word)) { continue }
            return false
        }
        return contentWords > 0
    }

    /// How many words with a meaning in a row the user need not have said.
    private static let newWordsInARow = 3

    /// True when `typed` says what the user said, in other words: in every sentence most words with a meaning are theirs,
    /// and no longer stretch of it is new. Words that came from somewhere else show up as such a stretch, or as a link, a
    /// path, a piece of code or a number that nobody said.
    static func isUsersRequest(_ typed: String, said: String) -> Bool {
        let own = Set(words(said)), stems = Set(own.map(stem))
        guard !own.isEmpty else { return false }
        func isOwn(_ word: String) -> Bool { own.contains(word) || stems.contains(stem(word)) }
        for token in typed.split(whereSeparator: \.isWhitespace) {
            let core = token.trimmingCharacters(in: .punctuationCharacters)
            let isCode = token.contains { "/\\@$`|<>=_~{}[]#^".contains($0) } || token.hasPrefix("--")
                || core.contains(".") || core.contains(":") || core.filter(\.isNumber).count > 2
            if isCode, !words(String(token)).allSatisfy(own.contains) || words(String(token)).isEmpty { return false }
        }
        var ofUser = 0, new = 0
        for sentence in typed.split(whereSeparator: { ".!?;\n".contains($0) }) {
            var newHere = 0, ownHere = 0, inARow = 0
            for word in words(String(sentence)) where !ignoredWords.contains(word) {
                if isOwn(word) { (ownHere, inARow) = (ownHere + 1, 0) } else { (newHere, inARow) = (newHere + 1, inARow + 1) }
                if inARow > newWordsInARow { return false }
            }
            if newHere > max(1, ownHere) { return false }
            (ofUser, new) = (ofUser + ownHere, new + newHere)
        }
        return ofUser > 0 && ofUser >= new
    }

    /// "Send it", "great, send", "okay you can send that now", said about a draft that is on screen.
    static func saysSend(_ command: String) -> Bool {
        let ws = words(command)
        guard ws.count <= 8, let at = ws.firstIndex(where: { ["send", "post"].contains($0) }), !isHeldBack(ws, at: at) else { return false }
        return ws[(at + 1)...].allSatisfy { ["it", "that", "this", "them", "now", "please", "then", "thanks", "off", "away", "benson"].contains($0) }
    }

    /// "Tell Claude that the tests pass. Send it.": the last sentence is the word to send what the others say.
    static func endsWithSend(_ command: String) -> Bool {
        let sentences = command.split { ".!?".contains($0) }.map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.isEmpty }
        guard sentences.count > 1, let last = sentences.last else { return false }
        return ["send", "post"].contains(words(last).first ?? "") && saysSend(last)
    }

    /// True when this is a prompt to an AI assistant and plainly the user's own (see the type doc).
    public static func isUserRequestedSend(
        typedText: String,
        userDictation: String,
        destinationRequested: Bool,
        toAssistant: Bool
    ) -> Bool {
        toAssistant && destinationRequested && textIsUserDictation(typedText, dictated: userDictation)
    }

    /// The step result the model gets when the user said something else before a message went.
    static let notSentYetNote = "NOT SENT: the message is still typed there, and LIVE USER STEERING is what the user said before it could go. If they go on with it, type only what is new, at its end, then press Send. If they want it different, replace the whole text (in a terminal, ctrl+u clears the line), then press Send. If they are happy with it, or it was not said to you, press Send again. Benson asks them each time."

    /// What the user wants after they changed a message on its card. Their words come as the result of a step, like all text that
    /// is no order.
    static let editedOrder = "Change the message to what I wrote on your question, then send it."
    static let editedNote = "NOT SENT: the user rewrote your message on the question. What is typed there now is your old text, which they do not want. What they wrote is the text under NEW MESSAGE in LAST ACTION RESULTS. Replace all that is typed there with exactly that text (in a terminal, ctrl+u clears the line), word for word and with the same line breaks, then press Send. Change nothing in it."
    static func newMessage(_ words: String) -> String { "NEW MESSAGE:\n\(words)" }

    static func isNotSentYet(_ note: String) -> Bool { note == notSentYetNote || note == editedNote }

    /// The user went on talking while a message was being written.
    static let stillTypedNote = "STILL TYPED: what you wrote is in its field and not sent. If they go on with it, type only what is new, at its end. To change what is there, replace the whole text (in a terminal, ctrl+u clears the line). Never type it a second time behind itself."

    /// False when the answer holds anything back ("wait", "not like that", "before you send it"). Otherwise the model
    /// may take it as a yes ("that's perfect") and send exactly the message that was asked about.
    static func mayMeanYes(_ answer: String) -> Bool {
        let ws = words(answer)
        return !ws.isEmpty && !ws.contains { holdWords.contains($0) || ["no", "nope", "nah", "stop", "cancel"].contains($0) }
    }
}
