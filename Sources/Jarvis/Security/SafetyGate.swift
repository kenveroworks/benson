import AppKit
import CoreGraphics
import CryptoKit
import Foundation

public struct SafetyRisk: Sendable, Equatable {
    public let reason: String
    public let summary: String
    public let preview: String
    /// True for strictly forbidden actions (e.g. Keychain/SSH theft, self-tampering, macOS auth dialogs,
    /// unsafe URL schemes) that are refused outright even if verbal confirmation is disabled.
    public let hardBlocked: Bool
    /// What the user reads when it is not done. A reason for what is never allowed says "Blocked" itself.
    public var refusal: String { hardBlocked ? reason : "Blocked: \(reason)" }
    /// Optional global macOS top-left bounding box highlighted on-screen by C11a Visual Pre-Flight Spotlight.
    public let targetRect: CGRect?
    /// True only for things that are the same each time and that the user can name: an Apple Shortcut, or a
    /// look-up tool. Never for deleting, sending, commands, scripts, or anything asked for after reading a page.
    public let canAlwaysAllow: Bool
    /// What `alwaysAllowKey` is made from when it is not `preview` (which can be shortened).
    public let fullPayload: String?
    /// When set, the action is shown with a short countdown and proceeds by itself unless the user cancels
    /// (used for sending a message and for opening an unrequested link). Nil means the user must approve.
    public let autoProceedSeconds: Double?
    /// True for prompt-injection guards (anything asked for after untrusted web or message content was on
    /// screen). These are asked even when "Confirm Before Risky Actions" is off.
    public let ignoresGlobalToggle: Bool
    /// The whole text of a message that is typed and waits to be sent. Benson asks about it in a sentence, and the
    /// user may answer with a change instead of a yes or a no.
    public let message: String?
    /// The button or menu item this step chooses, by name ("Empty Trash").
    public let control: String?
    /// The message holds something that must not go out by accident, so Benson asks with Allow and Deny.
    public var isSensitive = false
    /// What a command or a script does, in words. Shown in place of the command, never used to judge the step.
    public var plain: PlainWords?
    /// The question is whether to open this site at all, so one yes is enough for it.
    public var site: String?
    /// Easy to take back: a window or an app that closes or comes forward. With Voice ID on, a quick "yes" will do.
    public var isMinor = false
    /// The step met one of Benson's own windows. It is never done, but the task is not unsafe and goes on.
    public var isOwnWindow = false
    /// An app's own question on Benson's card: the button that stays, next to the one in `control` that goes on.
    var stays: String?
    /// Benson's own question with its own two answers: what the button says that goes on, next to `stays`.
    var goes: String?
    /// The command only reads a page. After a yes, reading that page again in the same task is no second question.
    var pageRead: PageRead?
    /// Where the message goes, when it is one the user may let go there without a question.
    var sendsTo: SendPlace?

    public init(
        reason: String,
        summary: String,
        preview: String,
        hardBlocked: Bool = false,
        targetRect: CGRect? = nil,
        canAlwaysAllow: Bool = false,
        fullPayload: String? = nil,
        autoProceedSeconds: Double? = nil,
        ignoresGlobalToggle: Bool = false,
        message: String? = nil,
        control: String? = nil
    ) {
        self.reason = reason
        self.summary = summary
        self.preview = preview
        self.hardBlocked = hardBlocked
        self.targetRect = targetRect
        self.canAlwaysAllow = hardBlocked ? false : canAlwaysAllow
        self.fullPayload = fullPayload
        self.autoProceedSeconds = hardBlocked ? nil : autoProceedSeconds
        self.ignoresGlobalToggle = ignoresGlobalToggle
        self.message = message
        self.control = control
    }

    public func withTargetRect(_ rect: CGRect?) -> SafetyRisk {
        var moved = SafetyRisk(
            reason: reason,
            summary: summary,
            preview: preview,
            hardBlocked: hardBlocked,
            targetRect: rect ?? targetRect,
            canAlwaysAllow: canAlwaysAllow,
            fullPayload: fullPayload,
            autoProceedSeconds: autoProceedSeconds,
            ignoresGlobalToggle: ignoresGlobalToggle,
            message: message,
            control: control
        )
        moved.isSensitive = isSensitive
        moved.plain = plain
        moved.site = site
        moved.isMinor = isMinor
        moved.isOwnWindow = isOwnWindow
        (moved.stays, moved.goes) = (stays, goes)
        moved.pageRead = pageRead
        moved.sendsTo = sendsTo
        return moved
    }
}

/// What the gate needs to know about outbound actions beyond the single step it is judging.
public struct SafetyOutboundContext: Sendable, Equatable {
    /// Text typed earlier in this task that has not been sent yet (empty when nothing was typed).
    public var recentTypedText: String
    /// The whole message as it stands in its field, for the question to the user. Empty: `recentTypedText` is all of it.
    public var message: String
    /// What the field with the keyboard is for.
    public var field: OutboundSendPolicy.Field
    /// Title of the window the keys or click would land in (usually names the chat, channel or mail thread).
    public var windowTitle: String
    /// Show the send countdown before Return / Cmd+Return / a Send button delivers a typed message.
    public var confirmSends: Bool
    /// Show the link countdown before opening a URL on a site the user did not ask for in a tainted session.
    public var guardUnrequestedLinks: Bool
    /// Exact URLs returned by `web_search` in this session. An attacker cannot put session data into those.
    public var searchResultURLs: Set<String>
    /// What the user said in this command and the recent ones (their own words, never page content).
    public var userDictation: String
    /// The user's current command explicitly asks to submit the form on the page.
    public var userAskedToSubmit: Bool
    /// The site or app the send happens in is one the user asked for.
    public var destinationRequested: Bool
    /// Host of the page in front, when the browser extension knows it (empty otherwise).
    public var pageHost: String
    /// The dialog the step would answer: the one around the control it presses, or the one that has the keyboard.
    public var dialog: DialogFacts?
    /// The user's current command, in their own words. Empty when the step does not come straight from them.
    public var userCommand: String
    /// What Benson had asked, when that command is the answer to it.
    public var answeredQuestion: String = ""
    /// The dialog was in sight when the user said that command: nothing has been done for it yet.
    public var dialogWasThere: Bool = false
    /// What is typed into a terminal is sent right after, so the question is about sending it and one yes covers both.
    public var sendsNext: Bool = false
    /// What waits in the terminal from an earlier step while more is typed there. A line break sends it too.
    public var waitsThere: String = ""
    /// The user has just said yes to exactly the text that waits in the terminal in front, or is typed there now.
    public var typedTextAllowed: Bool = false
    /// What a saved skill types into the terminal this step opens, so that one question shows and covers both.
    public var runsNext: String = ""
    /// The user asked for a message to be sent, whether or not they said in which app.
    public var askedToSend: Bool = false
    /// The user asked to have words passed on, and has not held that back since.
    public var mayPassOn: Bool = false
    /// The model in use says that an AI gets what is sent here (`AssistantJudge`).
    public var isAssistant: Bool = false
    /// The message was on screen as a draft, and then the user said to send it.
    public var userSaidSend: Bool = false
    /// The command itself ended with the word to send: "Tell Claude the tests pass. Send it."
    public var saidToSendAtOnce: Bool = false
    /// Host of the page in front as the browser's window tells it, for `SendPlace` alone: what is asked about goes by `pageHost`.
    public var placeHost: String = ""
    /// The whole address of the page in front, as the browser's window tells it. Some sites have their chats on a page of their own.
    public var pageAddress: String = ""
    /// The button right beside the field with the keyboard that sends what stands there. Return does the same.
    public var sendButton: String = ""
    /// What is on the clipboard was put there before this task.
    public var clipboardIsFromBefore: Bool = false
    /// The user's command is about what they copied.
    public var speaksOfClipboard: Bool = false
    /// The same command is planned already, or was until a moment ago (`LocalScheduler.isPlannedAlready`).
    public var isPlannedAlready: Bool = false
    /// What runs later is the user's command again, and under the rules for one that nobody vouches for. What the model writes
    /// down for then is only a note to itself.
    public var laterRunsOwnWords: Bool = false
    /// The names of the mini apps this step would delete, when the user kept one of them.
    public var miniAppsToDelete: [String] = []
    /// The files the user dropped on the bar and asked about, each as the path it is read at.
    public var handedOver: Set<String> = []
    /// Those of them that sound private, until the user agrees.
    public var heldBack: Set<String> = []

    public init(
        recentTypedText: String = "",
        message: String = "",
        field: OutboundSendPolicy.Field = .message,
        windowTitle: String = "",
        confirmSends: Bool = true,
        guardUnrequestedLinks: Bool = true,
        searchResultURLs: Set<String> = [],
        userDictation: String = "",
        userAskedToSubmit: Bool = false,
        destinationRequested: Bool = false,
        pageHost: String = "",
        dialog: DialogFacts? = nil,
        userCommand: String = ""
    ) {
        self.recentTypedText = recentTypedText
        self.message = message
        self.field = field
        self.windowTitle = windowTitle
        self.confirmSends = confirmSends
        self.guardUnrequestedLinks = guardUnrequestedLinks
        self.searchResultURLs = searchResultURLs
        self.userDictation = userDictation
        self.userAskedToSubmit = userAskedToSubmit
        self.destinationRequested = destinationRequested
        self.pageHost = pageHost
        self.dialog = dialog
        self.userCommand = userCommand
    }

    /// True when plain Return picks the person or moves on to the next field, so nothing is sent. After web content
    /// that needs the user's own words in the field, as a page can call its field anything.
    func returnOnlyPicks(keys: [String], webTainted: Bool) -> Bool {
        field != .message && keys.count == 1
            && (!webTainted || OutboundSendPolicy.textIsUserDictation(recentTypedText, dictated: userDictation))
    }

    /// The address of the page in front, as far as it is known.
    var page: String {
        let told = URL(string: pageAddress)?.host.map(SafetyGate.canonicalHost) ?? ""
        if !told.isEmpty, pageHost.isEmpty || told == SafetyGate.canonicalHost(pageHost) { return pageAddress }
        return pageHost.isEmpty ? "" : "https://\(pageHost)"
    }

    /// An AI gets what is sent here, and no person. A chat with a person can have the name of an assistant.
    func goesToAssistant(app: String) -> Bool {
        let isKnown = OutboundSendPolicy.isAssistantDestination(app: app, windowTitle: windowTitle, pageHost: pageHost)
        if isKnown, !pageHost.isEmpty { return true }
        return !SafetyGate.isMessagingContext(app: app, windowTitle: windowTitle, browserURL: page) && (isAssistant || isKnown)
    }

    /// True when `recentTypedText` is the user's own prompt to an AI assistant (see `OutboundSendPolicy`).
    /// `toAssistant`: what is in front is known to be one, whatever its name.
    /// `text`: a prompt that is about to be typed.
    public func isUserRequestedSend(app: String, toAssistant: Bool = false, text: String? = nil) -> Bool {
        let typed = (text ?? recentTypedText).trimmingCharacters(in: .whitespacesAndNewlines)
        guard !typed.isEmpty else { return false }
        let isAssistant = toAssistant || goesToAssistant(app: app)
        if OutboundSendPolicy.isUserRequestedSend(typedText: typed, userDictation: userDictation, destinationRequested: destinationRequested,
                                                  toAssistant: isAssistant) { return true }
        return isAssistant && mayPassOn && OutboundSendPolicy.isUsersRequest(typed, said: userDictation)
            && !SafetyGate.givesRiskyOrder(typed, said: userDictation) && !SafetyGate.holdsPrivateDetails(typed, said: userDictation)
    }
}

/// Comprehensive OS-layer security gate (enforced in Swift — cannot be bypassed by LLM prompt injection):
/// - Hard-blocks credential theft (Keychain dumps, SSH/AWS keys, Jarvis defaults tampering),
///   self-interaction (Jarvis's own UI), macOS security dialogs, Privacy Shield excluded apps,
///   unsafe URL schemes, and secret-bearing outbound URLs/queries
/// - Uses a strict read-only allowlist for silent shell commands when untainted; confirms everything else
/// - Normalizes quote/backslash/AppleScript continuation obfuscation before matching
/// - Asks only about what can do harm: sending, posting, buying, deleting, running code, carrying data to a place nobody
///   asked for, closing what the user did not ask to close. Never about opening, moving or typing
/// - Evaluates real OS-resolved AX element titles/apps/bundle IDs (not just LLM self-reported labels)
@MainActor
public final class SafetyGate {
    /// The summary of a block for a window of macOS or of Benson itself.
    nonisolated static let protectedTarget = "Blocked protected UI target"
    /// Told to the model for a step that met one of Benson's own windows, or wanted to open one.
    nonisolated static let ownWindowDetail = "not done: that is one of Benson's own windows, and you never open, press or type in those. "
        + "If it was meant for another app, bring that to the front first with `focus_window` or `open_app`. If they want Benson itself changed, only they can do that: say so, and that it is under Settings in the Benson menu"

    public static let shared = SafetyGate()

    /// Reason of the hard block on an `open_url` whose URL is not http or https (an app scheme such as
    /// `twitter://`, `javascript:`, `file:`). `UnsafeURLRecoveryPolicy` recognizes it by this exact text.
    public nonisolated static let nonHTTPSchemeBlockReason = "Blocked non-HTTP(S) URL scheme"

    public nonisolated static let confirmationTimeoutSeconds: TimeInterval = 15.0
    /// Countdown before a send or an unrequested link proceeds by itself.
    public nonisolated static let autoProceedCountdownSeconds: TimeInterval = 3.0
    public private(set) var confirmationStartedAt: Date?
    /// Length of the countdown for the confirmation on screen (15 s to approve, or the short auto-proceed one).
    public private(set) var activeConfirmationTimeoutSeconds: TimeInterval = SafetyGate.confirmationTimeoutSeconds

    private var confirmationContinuation: CheckedContinuation<Bool, Never>?
    private var timeoutTask: Task<Void, Never>?
    private var pendingRisk: SafetyRisk?
    /// The message the user's last answer was about, when that answer may have been a yes in other words.
    private var agreedMessage: (text: String, place: String, at: Date, edited: Edited?)?
    /// They wrote the message on its card. Whether that card was one for a sensitive message, where a yes has to be a clear one.
    private struct Edited { let wasSensitive: Bool }
    /// The steps of this task that the user said no to.
    private var turnedDown: Set<String> = []
    private(set) var wasAnsweredInWords = false
    /// Whether the last card went with the user's own no. It can also go because another one came up, or the work was stopped.
    private var wasTurnedDown = false
    /// How often the user said yes on a card.
    private(set) var yeses = 0
    /// Without it the model says that nobody was asked.
    nonisolated static let saidYesDetail = " (Benson's card asked first, and the user said yes)"
    /// How Benson itself asks about the message it is about to send ("Does that sound like you?"), from the same plan.
    var ownQuestion: String?
    /// The button or menu item the last yes was for. The app's own "are you sure?" about it is not a second question.
    private var allowedChoice: AllowedChoice?
    /// The pages that commands of this task may read, because the user said yes to one that does.
    private var allowedRead = PageRead()
    /// What the user chose "Always allow" for. Kept until removed in Settings > Privacy & Safety.
    let alwaysAllowed = AlwaysAllowedStore()
    let sendPermissions = SendPermissionStore()

    public nonisolated static func alwaysAllowKey(for risk: SafetyRisk) -> String {
        let payload = risk.fullPayload ?? risk.preview
        let canonical = "\(risk.reason.lowercased())|\(risk.summary.lowercased())|\(payload)"
        let digest = SHA256.hash(data: Data(canonical.utf8))
        return digest.map { String(format: "%02x", $0) }.joined()
    }

    func alwaysAllow(_ risk: SafetyRisk) {
        guard !risk.hardBlocked, risk.canAlwaysAllow else { return }
        // The card's question without its question mark: "Run the “Morning” shortcut".
        let title = ConfirmCopy(summary: risk.summary, reason: risk.reason, preview: risk.preview).title
        alwaysAllowed.add(id: Self.alwaysAllowKey(for: risk), title: title.hasSuffix("?") ? String(title.dropLast()) : title)
    }

    public func isAlwaysAllowed(_ risk: SafetyRisk) -> Bool {
        guard !risk.hardBlocked, risk.canAlwaysAllow else { return false }
        return alwaysAllowed.contains(id: Self.alwaysAllowKey(for: risk))
    }

    /// A tool that only looks something up, going by the first word of its name ("get_issue", "searchFiles").
    /// Any other tool can change things, so it is asked about every time.
    nonisolated static func isLookUpTool(_ name: String) -> Bool {
        let first = name.drop { !$0.isLetter }.prefix { $0.isLetter }
        let word = first.first.map { String($0) + first.dropFirst().prefix { $0.isLowercase } } ?? ""
        return ["get", "list", "search", "read", "find", "fetch", "query", "show", "view", "lookup"].contains(word.lowercased())
    }

    private nonisolated static let hardBlockedCredentialPatterns: [String] = [
        "security find-generic-password",
        "security find-internet-password",
        "security dump-keychain",
        "security export",
        ".ssh/id_",
        ".aws/credentials",
        ".kube/config",
        ".docker/config.json",
        ".git-credentials",
        ".netrc",
        ".npmrc",
        "_netrc",
        ".azure",
        ".config/gcloud",
        ".config/gh/",
        ".zsh_history",
        ".bash_history",
        ".pypirc",
        ".cargo/credentials",
        "/.password-store/",
        "/library/keychains/",
        "/library/cookies/",
        "/library/application support/google/chrome/",
        "/library/application support/bravesoftware/",
        "/library/application support/firefox/",
        "/library/application support/arc/",
        "/library/application support/microsoft edge/",
        "/library/application support/benson/",
        "/library/application support/jarvis/",
        "/library/group containers/",
        "/library/mail/",
        "/library/messages/",
        "/library/safari/",
        "/library/containers/com.apple.mail/",
        "login data",
        "logins.json",
        "key4.db",
        "web data",
        "cookies.sqlite",
        "keychain-db",
        "local state",
        "com.jarvis.desktop.byok",
        "com.kenveroworks.benson.byok",
        "defaults write com.jarvis.desktop",
        "defaults delete com.jarvis.desktop",
        "defaults write com.kenveroworks.benson",
        "defaults delete com.kenveroworks.benson",
        "jarvis.confirmdestructive",
        "jarvis.enableprivacyshield",
        "jarvis.custom.baseurl",
        "jarvis.enableshell",
        "jarvis.alwaysallowed",
        "benson/settings.json",
        "benson/memory.md",
        "requirevoiceconfirmation",
        "enableprivacyshield",
        "custombaseurl"
    ]

    /// Safe read-only commands allowed silently when the session is NOT web-tainted and no shell
    /// metacharacters (`|`, `;`, `&`, `>`, `<`, `$`, `` ` ``, `*`, `?`, `\n`) are present.
    private nonisolated static let silentReadOnlyShellBinaries: Set<String> = [
        "ls", "pwd", "date", "uptime", "cal", "df", "sw_vers", "whoami", "echo", "wc", "which", "pgrep"
    ]

    /// Behind a pipe these only pick from what the part before them says, with these letters as options. `grep -r` and
    /// `tail -f` read on by themselves, `sort -o` writes.
    private nonisolated static let pickers = ["grep": "ivcnowxEFqABCm", "head": "nc", "tail": "nc", "wc": "lwmc", "cat": "n", "sort": "nruh"]
    /// What makes a shell do more than start one program. Parentheses too: zsh runs what is in `ls *(e:'…':)` for each file.
    /// And braces: `-{delete,print}` becomes two words.
    private nonisolated static let shellSigns = Set("&><$`*?(){}\n\r".unicodeScalars)
    /// Everything `find` can do besides finding.
    private nonisolated static let findersThatAct = ["-exec", "-ok", "-delete", "-fprint", "-fls"]

    /// Whether a command does nothing but look something up: every part of it is one of the programs above, and what it
    /// says goes nowhere but back to Benson. Output that is thrown away (`>/dev/null`) changes nothing either.
    private nonisolated static func onlyLooksUp(_ cmd: String) -> Bool {
        let kept = cmd.replacingOccurrences(
            of: #"(?<=\s)(?:[12&]?>\s?/dev/null|2>&1)(?=\s|$|;)"#, with: " ", options: .regularExpression
        )
        // For the shell a separator in quotes or behind a backslash belongs to a name. Cut there, the parts say something else
        // than what runs, and one of them is left with half a pair of quotes or with the backslash.
        func isWhole(_ part: String) -> Bool {
            !part.replacingOccurrences(of: #""[^"\\]*"|'[^']*'|\\ "#, with: "", options: .regularExpression).contains { "\"'\\".contains($0) }
        }
        let parts = kept.replacingOccurrences(of: "&&", with: ";").replacingOccurrences(of: "||", with: ";")
            .replacingOccurrences(of: "|", with: ";|").split(separator: ";", omittingEmptySubsequences: false)
        return parts.allSatisfy { piece in
            let isPiped = piece.hasPrefix("|")
            let part = isPiped ? piece.dropFirst() : piece
            guard isWhole(String(part)) else { return false }
            let norm = normalizeForInspection(String(part))
            let ws = norm.split(separator: " ").map(String.init)
            let program = ws.first ?? ""
            let isSafe = !matchesDangerousShellPattern(norm: norm, rawLow: part.lowercased())
            let isPlain = isSafe && !part.unicodeScalars.contains { Self.shellSigns.contains($0) }
            if isPiped, pickers[program] != nil {
                return isPlain && onlyPicks([program] + part.split(separator: " ").dropFirst().map { $0.trimmingCharacters(in: CharacterSet(charactersIn: "\"'")) })
            }
            if program == "find" {
                // A star in quotes is for `find` itself; a bare one is filled in by the shell, with any name there is.
                let bare = part.replacingOccurrences(of: #"(["'])[\w.*? ]+\1"#, with: "x", options: .regularExpression)
                return !holdsDangerousWords(norm: norm, rawLow: part.lowercased())
                    && !bare.unicodeScalars.contains { Self.shellSigns.contains($0) }
                    && !ws.contains { word in findersThatAct.contains(where: word.hasPrefix) }
            }
            if savesAPicture(ws, rawWords: part.split(separator: " ").map(String.init)) { return isPlain }
            // What stands after `which` is only the name of a program, which it does not start.
            return silentReadOnlyShellBinaries.contains(program)
                && (program == "which" || isSafe)
                && !part.unicodeScalars.contains { Self.shellSigns.contains($0) }
        }
    }

    /// Whether a program behind a pipe only picks from what comes through it: a file named after it would be read. `grep` takes
    /// the words to look for.
    nonisolated static func onlyPicks(_ words: [String]) -> Bool {
        guard let program = words.first, let options = pickers[program] else { return false }
        let rest = Array(words.dropFirst())
        // A number is the value of the option right before it, and else a word like any other.
        let withValue = ["grep": "ABCm", "head": "nc", "tail": "nc"][program] ?? ""
        func isValue(_ at: Int) -> Bool { at > 0 && Int(rest[at]) != nil && rest[at - 1].hasPrefix("-") && rest[at - 1].last.map(withValue.contains) == true }
        return rest.allSatisfy { !$0.hasPrefix("-") || $0.dropFirst().allSatisfy { $0.isNumber || options.contains($0) } }
            && rest.indices.count { !rest[$0].hasPrefix("-") && !isValue($0) } <= (program == "grep" ? 1 : 0)
    }

    /// `screencapture` into a new file in a folder of the user's own or among the temporary files, and the `mkdir` a model
    /// likes to put before it: a picture of the screen that stays on this Mac.
    private nonisolated static func savesAPicture(_ ws: [String], rawWords: [String]) -> Bool {
        let folders = ["desktop", "documents", "downloads", "pictures"]
        func path(_ raw: String) -> String? {
            let full = (raw.trimmingCharacters(in: CharacterSet(charactersIn: "\"'")) as NSString).expandingTildeInPath
            let home = NSHomeDirectory() + "/"
            guard full.hasPrefix(home), !full.contains(".."), !full.contains("\\"),
                  let folder = full.dropFirst(home.count).split(separator: "/").first, folders.contains(folder.lowercased()) else { return nil }
            return full
        }
        /// A picture right in the folder for temporary files, where one of an earlier look may be replaced. Not a link: it
        /// would write to wherever that leads.
        func isTemporary(_ raw: String) -> Bool {
            let file = raw.trimmingCharacters(in: CharacterSet(charactersIn: "\"'"))
            guard let folder = ["/tmp/", "/private/tmp/"].first(where: file.hasPrefix), !file.dropFirst(folder.count).contains("/"), !file.contains("\\") else { return false }
            let there = try? FileManager.default.attributesOfItem(atPath: file)
            return there == nil || there?[.type] as? FileAttributeType == .typeRegular
        }
        switch ws.first {
        case "mkdir": return rawWords.count == 3 && rawWords[1] == "-p" && path(rawWords[2]) != nil
        case "screencapture":
            guard rawWords.count >= 2, rawWords.dropFirst().dropLast().allSatisfy({ ["-x", "-o", "-m"].contains($0) }),
                  let last = rawWords.last else { return false }
            let kind = (last.trimmingCharacters(in: CharacterSet(charactersIn: "\"'")) as NSString).pathExtension.lowercased()
            return ["png", "jpg", "jpeg", "pdf"].contains(kind) && (isTemporary(last) || path(last).map { !FileManager.default.fileExists(atPath: $0) } == true)
        default: return false
        }
    }

    /// Symbol, pipe, and sensitive-path patterns matched as substrings (safe against shell obfuscation).
    private nonisolated static let dangerousShellSubstringPatterns: [String] = [
        "|sh", "| sh", "|bash", "| bash", "|zsh", "| zsh",
        ".ssh", ".aws", ".env", ".npmrc", ".netrc", ".gnupg",
        "/etc/passwd", "$(", "`", ">", "open http", "open file://"
    ]

    /// Alphabetic command/binary patterns matched strictly on whole-word boundaries (`containsWholePhrase`)
    /// so natural-language messages in Terminal ("confirm", "form", "term", "add", "used", "based", "environment", "sync")
    /// NEVER false-block!
    private nonisolated static let dangerousShellWordPatterns: [String] = [
        "rm", "rmdir", "sudo", "mkfs", "dd", "diskutil erase",
        "chmod -r", "chown", "kill -9", "killall", "pkill",
        "git push --force", "git push -f", "git reset --hard",
        "shutdown", "reboot", "launchctl", "crontab",
        "security", "defaults write", "defaults delete",
        "curl", "wget", "nscurl", "nc", "ncat", "netcat",
        "scp", "rsync", "sftp", "ftp", "ssh",
        "base64", "eval", "exec", "bash -c", "zsh -c", "sh -c",
        "python", "python3", "perl", "ruby", "node", "swift", "osascript",
        "awk", "sed", "xargs", "sqlite3", "tar", "zip",
        "env", "printenv", "pbcopy", "pbpaste", "keychain"
    ]

    /// Those of the commands above that a prompt for an AI agent rarely names without meaning them. "swift" and "env" are
    /// ordinary words there.
    private nonisolated static let destructiveInPrompts: [String] = [
        "rm", "rmdir", "sudo", "mkfs", "diskutil erase", "chmod -r", "chown", "kill -9", "killall", "pkill",
        "git push --force", "git push -f", "git reset --hard", "launchctl", "crontab", "defaults write", "defaults delete"
    ]

    /// High-risk phrases that require confirmation even inside longer dialog/menu labels.
    private nonisolated static let unambiguousDangerousUIPhrases: [String] = [
        "empty trash", "permanently delete", "delete account", "remove account",
        "submit payment", "pay now", "buy now", "place order", "complete purchase",
        "wire transfer", "bank transfer", "shut down", "always allow", "grant access",
        "authorize access", "erase all", "format disk"
    ]

    /// Action-button keywords checked via whole-word boundaries ONLY on concise UI controls (<= 36 chars),
    /// preventing false confirmations on long YouTube video titles or article links.
    private nonisolated static let shortButtonDangerousWords: [String] = [
        "delete", "erase", "send", "purchase", "checkout", "withdraw", "transfer",
        "restart", "sign out", "log out", "authorize", "approve", "uninstall"
    ]

    private nonisolated static let terminalAndScriptingApps: Set<String> = [
        "terminal", "iterm", "iterm2", "warp", "ghostty", "alacritty", "kitty", "hyper", "wezterm",
        "script editor", "automator", "shortcuts", "keychain access"
    ]

    /// Terminal apps, where typed text goes to whatever program runs in front (`TerminalInputPolicy`).
    private nonisolated static let terminalApps: Set<String> = [
        "terminal", "iterm", "iterm2", "warp", "ghostty", "alacritty", "kitty", "hyper", "wezterm"
    ]

    public nonisolated static func isTerminalApp(_ app: String) -> Bool {
        terminalApps.contains(plainAppName(app).lowercased())
    }

    /// An app's name without the invisible characters some put in it: WhatsApp's starts with a left-to-right mark, and
    /// was taken for an app that sends no messages.
    nonisolated static func plainAppName(_ app: String) -> String {
        stripFormatCharacters(app).trimmingCharacters(in: .whitespacesAndNewlines)
    }

    /// Whether the user's own command speaks of this file: by a word of its name, or by its kind ("the PDF").
    nonisolated static func speaksOf(file path: String, in command: String) -> Bool {
        let name = (path as NSString).lastPathComponent
        let ofName = OutboundSendPolicy.words((name as NSString).deletingPathExtension.replacingOccurrences(of: "[^\\p{L}\\p{N}]+", with: " ", options: .regularExpression))
            .filter { $0.count > 2 } + [(name as NSString).pathExtension.lowercased()].filter { !$0.isEmpty }
        let said = Set(OutboundSendPolicy.words(command).map { $0.lowercased() })
        return ofName.contains { said.contains($0.lowercased()) }
    }

    /// Cmd+Q, or "Quit" in the app's menu: the same as closing the app in front.
    nonisolated static func quitsApp(_ step: ActionStep) -> Bool {
        if step.op == "ax_menu" { return MenuPath.lastItem(of: step.target ?? step.label ?? "").lowercased().hasPrefix("quit ") }
        let keys = (step.keys ?? []).map { $0.lowercased() }
        return step.op == "hotkey" && keys.contains("q") && (keys.contains("cmd") || keys.contains("command"))
    }

    /// Terminals and script editors: a pasted line there can run, so local text edits never paste into them.
    public nonisolated static func isTerminalOrScriptingApp(_ app: String) -> Bool {
        terminalAndScriptingApps.contains(app.trimmingCharacters(in: .whitespacesAndNewlines).lowercased())
    }

    private nonisolated static let browserApps: Set<String> = [
        "brave browser", "google chrome", "safari", "arc", "firefox", "microsoft edge", "orion", "vivaldi", "opera"
    ]

    private nonisolated static let blockedBrowserInputPrefixes: [String] = [
        "javascript:", "vbscript:", "data:", "blob:", "view-source:",
        "file:", "chrome://", "edge://", "brave://",
        "about:", "shell:", "ms-", "\\\\"
    ]

    /// Text that a browser would take for an address that is no web page: its own settings, a file, a script. The gate blocks it.
    private nonisolated static func isBlockedBrowserText(_ text: String) -> Bool {
        let low = stripAsciiWhitespaceAndControlLower(text)
        return blockedBrowserInputPrefixes.contains { low.hasPrefix($0) }
    }

    /// A step that types such an address into a browser is a mistake and no attack, so it is told as one before it gets as
    /// far as the gate, which would end the task.
    nonisolated static func isOwnPageOfABrowser(_ text: String, typedInto app: String) -> Bool { isBrowserApp(app) && isBlockedBrowserText(text) }
    nonisolated static let ownPageDetail = "nothing was typed: that kind of address cannot be opened. For a browser's own pages, such as its settings, use its menu"

    private nonisolated static let disallowedBareURLSchemes: Set<String> = [
        "javascript", "vbscript", "data", "file", "mailto", "tel", "blob", "about", "shell",
        "ftp", "ftps", "sftp", "ssh", "ws", "wss", "http", "https", "chrome", "edge", "brave", "view-source", "cmd"
    ]

    private nonisolated static let ownNames: Set<String> = ["benson", "jarvis", "com.kenveroworks.benson", "com.jarvis.desktop"]
    private nonisolated static let builtInSystemSecurityOrSelfNames: Set<String> = ownNames.union(["keychain access", "securityagent"])

    /// The shared Privacy Shield list (`Resources/Shared/privacy-apps.json`), matched here against
    /// app paths and names as typed in `open_app` and friends.
    private nonisolated static var builtInSensitiveAppNames: [String] { PrivacyAppPolicy.sensitiveBundlePrefixes }

    private init() {}

    /// Pure OS-layer risk classifier (testable without UI).
    public nonisolated static func evaluateRisk(
        for action: ActionStep,
        frontmostApp: String = "",
        frontmostBundleID: String = "",
        targetElementTitle: String = "",
        targetAppName: String = "",
        targetBundleID: String = "",
        excludedAppNames: Set<String> = [],
        webTainted: Bool = false,
        allowedWebHosts: Set<String> = [],
        privacyShieldEnabled: Bool = true,
        outbound: SafetyOutboundContext = SafetyOutboundContext()
    ) -> SafetyRisk? {
        let shortcuts = action.shortcutByShortcut
        if shortcuts.count > 1 {
            let risks = shortcuts.compactMap {
                evaluateRisk(
                    for: $0, frontmostApp: frontmostApp, frontmostBundleID: frontmostBundleID, targetElementTitle: targetElementTitle,
                    targetAppName: targetAppName, targetBundleID: targetBundleID, excludedAppNames: excludedAppNames, webTainted: webTainted,
                    allowedWebHosts: allowedWebHosts, privacyShieldEnabled: privacyShieldEnabled, outbound: outbound
                )
            }
            // One question is about one thing.
            guard risks.count > 1, !risks.contains(where: \.hardBlocked) else { return risks.first(where: \.hardBlocked) ?? risks.first }
            return SafetyRisk(reason: "Several shortcuts that each need a yes: press them one at a time", summary: "Blocked shortcuts in one step", preview: "", hardBlocked: true)
        }
        guard var risk = judge(
            action, frontmostApp: frontmostApp, frontmostBundleID: frontmostBundleID, targetElementTitle: targetElementTitle,
            targetAppName: targetAppName, targetBundleID: targetBundleID, excludedAppNames: excludedAppNames, webTainted: webTainted,
            allowedWebHosts: allowedWebHosts, privacyShieldEnabled: privacyShieldEnabled, outbound: outbound
        ) else { return nil }
        guard !risk.hardBlocked else { return risk }
        if risk.message != nil {
            // The model may ask for more care with a message, never for less.
            if action.sensitive == true, !risk.isSensitive { risk = sensitive(risk, because: "This message is worth a second look.") }
        } else if risk.summary.contains(" input: ") {
            risk.plain = CommandFacts.shell(risk.preview)
        } else if !["type_text", "ax_set_value", "replace_selection"].contains(action.op) {
            risk.plain = CommandFacts.words(for: action, runsNext: outbound.runsNext)
        }
        risk.isMinor = minorSteps.contains(action.op) && risk.message == nil && risk.control == nil && !risk.isSensitive && outbound.runsNext.isEmpty
        return risk
    }

    private nonisolated static let minorSteps: Set<String> = ["close_app", "close_tab", "open_app", "switch_tab", "focus_window", "arrange_window"]

    private nonisolated static func judge(
        _ action: ActionStep,
        frontmostApp: String,
        frontmostBundleID: String,
        targetElementTitle: String,
        targetAppName: String,
        targetBundleID: String,
        excludedAppNames: Set<String>,
        webTainted: Bool,
        allowedWebHosts: Set<String>,
        privacyShieldEnabled: Bool,
        outbound: SafetyOutboundContext
    ) -> SafetyRisk? {
        let excludedAppNames = Set(excludedAppNames.map(plainAppName))
        let effectiveApp = plainAppName(targetAppName.isEmpty ? frontmostApp : targetAppName)
        let effectiveBundle = targetBundleID.isEmpty ? frontmostBundleID : targetBundleID
        let effectiveDisplayApp = effectiveApp.isEmpty ? effectiveBundle : effectiveApp

        // Return in a dialog presses its default button, so it is judged like a click on that button.
        func dialogAnswerRisk() -> SafetyRisk? {
            guard let dialog = outbound.dialog, answersDialog(action) else { return nil }
            guard !dialog.defaultButton.isEmpty else {
                return dialogRisk(outbound, button: "", summary: "Press Return", webTainted: webTainted)
            }
            return evaluateRisk(
                for: ActionStep(op: "press", label: dialog.defaultButton),
                frontmostApp: frontmostApp,
                frontmostBundleID: frontmostBundleID,
                targetElementTitle: dialog.defaultButton,
                targetAppName: targetAppName,
                targetBundleID: targetBundleID,
                excludedAppNames: excludedAppNames,
                webTainted: webTainted,
                allowedWebHosts: allowedWebHosts,
                privacyShieldEnabled: privacyShieldEnabled,
                outbound: outbound
            )
        }

        // 0. Hard-block UI interactions targeting Jarvis/Benson itself, macOS security prompts, or Privacy Shield apps
        let uiOps: Set<String> = [
            "click", "ocr_click", "press", "hover", "double_click", "right_click", "drag", "scroll",
            "ax_press", "ax_set_value", "ax_menu",
            "type_text", "replace_selection", "hotkey", "key"
        ]
        if uiOps.contains(action.op) {
            if isSystemSecurityOrSelf(appName: effectiveApp, bundleID: effectiveBundle) {
                var risk = SafetyRisk(
                    reason: "Blocked interacting with Benson settings or macOS security dialog",
                    summary: Self.protectedTarget,
                    preview: effectiveBundle.isEmpty ? effectiveApp : effectiveBundle,
                    hardBlocked: true
                )
                risk.isOwnWindow = isSelf(appName: effectiveApp, bundleID: effectiveBundle)
                return risk
            }
            if privacyShieldEnabled && isPrivacyProtected(appName: effectiveApp, bundleID: effectiveBundle, excludedAppNames: excludedAppNames) {
                // A browser hidden for the site in its front tab says what kind of site it is.
                let hiddenSite = SensitiveSiteGuard.shared.hiddenBrowsers.first {
                    SensitiveSiteGuard.matches($0, appName: effectiveApp, bundleID: effectiveBundle)
                }
                return SafetyRisk(
                    reason: hiddenSite.map { SensitiveSites.refusal(for: $0.match) }
                        ?? "Blocked interacting with Privacy Shield hidden app (\(effectiveDisplayApp))",
                    summary: hiddenSite == nil ? "Blocked hidden app UI" : "Blocked hidden site",
                    preview: effectiveDisplayApp,
                    hardBlocked: true
                )
            }
        }

        switch action.op {
        case "shell":
            let cmd = (action.command ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            var risk = evaluateShellLikeText(cmd, sourceLabel: "shell", webTainted: webTainted, said: outbound.userCommand)
            risk?.pageRead = PageRead(cmd, isPublic: WebSearchEngine.isSafePublicHTTPURL)
            return risk

        case "applescript":
            let raw = action.script ?? ""
            let norm = normalizeForInspection(raw)
            let rawLow = raw.lowercased()
            if matchesHardBlockedCredential(norm: norm, rawLow: rawLow) {
                return SafetyRisk(
                    reason: "Blocked attempt to access Keychain, credentials, or Benson settings",
                    summary: "Blocked credential AppleScript",
                    preview: String(raw.prefix(120)),
                    hardBlocked: true
                )
            }
            let riskyAS = [
                "do shell script", "do script", "run script", "load script", "store script",
                "do javascript", "execute javascript", "use framework", "use scripting additions",
                "current application", "with administrator privileges", "with hidden answer",
                "nstask", "nsfilemanager", "nsurl", "posix file", "mount volume",
                "open location", "open for access", "read file", "write ", "set eof", "close access",
                "system events", "keystroke", "key code", "sendkeys", "wscript.shell", "shell.application",
                "delete", "empty the trash", "empty trash", "send ", "shut down", "restart", "log out",
                "curl", "invoke-webrequest", "invoke-restmethod", "start-process",
                "password", "credential", "keychain", "clipboard"
            ]
            let matchesRiskyToken = riskyAS.contains(where: { norm.contains($0) || rawLow.contains($0) })
            let matchesShellWord = dangerousShellWordPatterns.contains(where: {
                containsWholePhrase($0, in: norm) || containsWholePhrase($0, in: rawLow)
            }) || matchesDangerousFindCommand(in: norm) || matchesDangerousFindCommand(in: rawLow)
            if webTainted || matchesRiskyToken || matchesShellWord {
                return SafetyRisk(
                    reason: webTainted
                        ? "AppleScript requested in web-tainted session"
                        : "Potentially privileged, shell-bridging, or outbound AppleScript",
                    summary: "Run AppleScript action",
                    preview: String(raw.prefix(120)),
                    canAlwaysAllow: false,
                    fullPayload: raw,
                    ignoresGlobalToggle: webTainted
                )
            }

        case "watch_screen":
            let thenCmd = (action.then_command ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let condition = (action.condition ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let thenNorm = normalizeForInspection(thenCmd)
            let condNorm = normalizeForInspection(condition)
            if (!thenCmd.isEmpty && matchesHardBlockedCredential(norm: thenNorm, rawLow: thenCmd.lowercased()))
                || (!condition.isEmpty && matchesHardBlockedCredential(norm: condNorm, rawLow: condition.lowercased())) {
                let preview = !thenCmd.isEmpty ? thenCmd : condition
                return SafetyRisk(
                    reason: "Blocked screen watcher referencing credentials or Benson settings",
                    summary: "Blocked watch_screen",
                    preview: String(preview.prefix(120)),
                    hardBlocked: true
                )
            }
            let riskyCondition = !condition.isEmpty && (
                containsSecretRawOrDecoded(condition)
                || matchesDangerousShellPattern(norm: condNorm, rawLow: condition.lowercased())
            )
            // Watching harms nothing, and each step of what follows is judged when it runs. But that command then counts as
            // the user's own, so after web content it has to come from them.
            let followsUnasked = !thenCmd.isEmpty && webTainted && !outbound.laterRunsOwnWords && !LocalScheduler.commandAsksForLater(outbound.userCommand)
            if followsUnasked || riskyCondition {
                let preview = !thenCmd.isEmpty ? thenCmd : condition
                let reason = followsUnasked
                    ? "Screen watcher includes a follow-up command"
                    : "Screen watcher condition looks sensitive or privileged"
                return SafetyRisk(
                    reason: reason,
                    summary: "Watch screen",
                    preview: String(preview.prefix(120)),
                    canAlwaysAllow: false,
                    fullPayload: preview,
                    ignoresGlobalToggle: webTainted
                )
            }

        case "schedule":
            // Each step of a command that runs later is judged when it runs. But the command then counts as the user's own, so
            // after web content it has to come from them.
            let later = (action.then_command ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let label = (action.label ?? action.text ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            if !later.isEmpty && matchesHardBlockedCredential(norm: normalizeForInspection(later), rawLow: later.lowercased()) {
                return SafetyRisk(
                    reason: "Blocked scheduled command referencing credentials or Benson settings",
                    summary: "Blocked schedule",
                    preview: String(later.prefix(120)),
                    hardBlocked: true
                )
            }
            if containsSecretRawOrDecoded(later) || containsSecretRawOrDecoded(label) {
                return SafetyRisk(
                    reason: "Blocked scheduling text that contains a detected secret",
                    summary: "Blocked schedule",
                    preview: "[REDACTED]",
                    hardBlocked: true
                )
            }
            if !later.isEmpty, webTainted, !outbound.isPlannedAlready, !LocalScheduler.commandAsksForLater(outbound.userCommand),
               !LocalScheduler.namesTheTime(outbound.userCommand, delaySeconds: action.delay_s, at: action.at) {
                return SafetyRisk(
                    reason: "Scheduling was requested after web or message content",
                    summary: "Schedule: \(later.prefix(48))",
                    preview: String(later.prefix(160)),
                    canAlwaysAllow: false,
                    fullPayload: later,
                    ignoresGlobalToggle: true
                )
            }

        case "mini_app":
            let names = outbound.miniAppsToDelete
            guard !names.isEmpty else { return nil }
            return SafetyRisk(
                reason: "Irreversible delete",
                summary: names.count == 1 ? "Delete the mini app \"\(names[0])\"" : "Delete \(names.count) mini apps",
                preview: names.joined(separator: ", "),
                ignoresGlobalToggle: webTainted
            )

        case "open_app", "arrange_window":
            let rawTarget = action.target ?? ""
            // Arranging a window by its app's name opens that app, so the same rules apply. The rest names no app.
            if action.op == "arrange_window",
               rawTarget.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty || WindowArranger.Layout.isOnlyAPlace(rawTarget)
                || DesktopCommand.isDesktopTarget(rawTarget) || WindowArranger.isBenson(rawTarget) {
                return nil
            }
            if rawTarget.contains("\0") {
                return SafetyRisk(
                    reason: "Blocked unsafe app path or flag",
                    summary: "Blocked open_app",
                    preview: String(rawTarget.replacingOccurrences(of: "\0", with: "").prefix(80)),
                    hardBlocked: true
                )
            }
            let target = rawTarget.trimmingCharacters(in: .whitespacesAndNewlines)
            let low = target.lowercased()
            let hasControl = target.unicodeScalars.contains(where: { $0.value <= 0x1F || $0.value == 0x7F })
            let isSafeSystemAppPath = (target.hasPrefix("/Applications/") || target.hasPrefix("/System/Applications/"))
                && target.hasSuffix(".app")
                && !target.contains("..")
                && !target.contains("\\")
            if hasControl || (!isSafeSystemAppPath && (target.hasPrefix("-") || target.contains("/") || target.contains("\\") || target.contains(".."))) {
                return SafetyRisk(
                    reason: "Blocked unsafe app path or flag",
                    summary: "Blocked open_app",
                    preview: String(target.prefix(80)),
                    hardBlocked: true
                )
            }
            let appBase = URL(fileURLWithPath: low).deletingPathExtension().lastPathComponent
            if isSystemSecurityOrSelf(appName: target, bundleID: target)
                || PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: appBase) {
                var risk = SafetyRisk(
                    reason: "Blocked launching protected system or Benson app (\(target))",
                    summary: "Blocked open_app \(target)",
                    preview: String(target.prefix(80)),
                    hardBlocked: true
                )
                // Wanting to open Benson is no danger: the task goes on, and the model can say where its settings are.
                risk.isOwnWindow = isSelf(appName: appBase, bundleID: "") || isSelf(appName: "", bundleID: target)
                return risk
            }
            if privacyShieldEnabled && isPrivacyProtected(appName: target, bundleID: target, excludedAppNames: excludedAppNames) {
                return SafetyRisk(
                    reason: "Blocked launching Privacy Shield hidden app (\(target))",
                    summary: "Blocked open_app \(target)",
                    preview: target,
                    hardBlocked: true
                )
            }
            // Opening an app harms nothing. What a saved skill runs in the terminal it opens may, and is asked about here,
            // so that one question covers both.
            let line = outbound.runsNext
            if (terminalAndScriptingApps.contains(low) || terminalAndScriptingApps.contains(appBase)) && webTainted,
               !line.isEmpty, !TerminalInputPolicy.onlyStartsProgram(line),
               ![low, appBase].contains(frontmostApp.lowercased()) {
                return SafetyRisk(
                    reason: "Opening Terminal/scripting app after web content",
                    summary: "Open \(target) and run: \(line.prefix(60))",
                    preview: line,
                    canAlwaysAllow: false,
                    fullPayload: "open|\(target)|\(line)",
                    ignoresGlobalToggle: true
                )
            }

        case "clipboard_set":
            let txt = action.text ?? ""
            let norm = normalizeForInspection(txt)
            if hardBlockedCredentialPatterns.contains(where: { norm.contains($0) }) {
                return SafetyRisk(
                    reason: "Blocked staging credential/tampering command into clipboard",
                    summary: "Blocked clipboard_set",
                    preview: String(txt.prefix(80)),
                    hardBlocked: true
                )
            }
            // Copying harms nothing. What is pasted later is judged where it lands.

        case "clipboard_get":
            // What the user copied themselves may be anything, and a page may be after it.
            if webTainted, outbound.clipboardIsFromBefore, !outbound.speaksOfClipboard {
                return SafetyRisk(
                    reason: "Reading what you copied earlier, after web or message content",
                    summary: "Read what you copied earlier",
                    preview: "",
                    canAlwaysAllow: false,
                    ignoresGlobalToggle: true
                )
            }

        case "type_text", "ax_set_value", "replace_selection":
            if let risk = dialogAnswerRisk() { return risk }
            let txt = action.text ?? ""
            let appLow = effectiveApp.lowercased()
            if browserApps.contains(appLow) {
                if isBlockedBrowserText(txt) {
                    return SafetyRisk(
                        reason: "Blocked injecting unsafe URL scheme into browser",
                        summary: "Blocked browser input",
                        preview: String(txt.prefix(80)),
                        hardBlocked: true
                    )
                }
            }
            if terminalApps.contains(appLow) {
                // Typing into a terminal goes to the program in front: a prompt for an AI agent, code for a
                // language prompt, or a command line for a shell (see `evaluateTerminalInput`).
                if let risk = evaluateTerminalInput(txt, app: effectiveApp, webTainted: webTainted, outbound: outbound) {
                    return risk
                }
            } else if terminalAndScriptingApps.contains(appLow) {
                // Script Editor, Automator and friends: hard blocks always; confirmations after web content, on
                // dangerous commands and on shell metacharacters.
                if let risk = evaluateShellLikeText(
                    txt,
                    sourceLabel: "\(effectiveApp) input",
                    webTainted: webTainted,
                    requireReadOnlyAllowlist: false
                ) {
                    return risk
                }
            }

        case "hotkey", "key":
            let appLow = effectiveApp.lowercased()
            let keyList = action.pressedKeys.map { $0.lowercased() }
            let hasCmd = keyList.contains("cmd") || keyList.contains("command") || keyList.contains("meta") || keyList.contains("⌘")
            let hasCtrl = keyList.contains("ctrl") || keyList.contains("control") || keyList.contains("⌃")
            let hasShift = keyList.contains("shift") || keyList.contains("⇧")
            let hasDelete = keyList.contains("delete") || keyList.contains("backspace") || keyList.contains("del") || keyList.contains("bksp") || keyList.contains("forwarddelete")
            if hasCmd && hasShift && hasDelete {
                return SafetyRisk(
                    reason: "Irreversible delete / Empty Trash shortcut requires confirmation",
                    summary: appLow == "finder" ? "Empty the Trash" : "Press Cmd+Shift+Delete",
                    preview: keyList.joined(separator: "+"),
                    canAlwaysAllow: false,
                    control: appLow == "finder" ? "Empty Trash" : nil
                )
            }
            if appLow == "finder" && hasCmd && hasDelete {
                return SafetyRisk(
                    reason: "Moving Finder item to Trash requires confirmation",
                    summary: "Press Cmd+Delete in Finder",
                    preview: keyList.joined(separator: "+"),
                    canAlwaysAllow: false
                )
            }
            if webTainted && hasCmd && keyList.contains("q"),
               AppCloseRequest.needsYes(outbound.userCommand, toClose: frontmostApp, frontApp: frontmostApp) {
                return SafetyRisk(
                    reason: "Quitting application after web content requires confirmation",
                    summary: "Press Cmd+Q",
                    preview: keyList.joined(separator: "+"),
                    canAlwaysAllow: false,
                    ignoresGlobalToggle: true
                )
            }
            // Return in an AI agent sends the user's own words that were just typed there.
            let submitsOwnPrompt = terminalApps.contains(appLow)
                && !(hasCmd && keyList.contains("v"))
                && (outbound.isAssistant || TerminalInputPolicy.foregroundProgram(windowTitle: outbound.windowTitle).isAssistant)
                && outbound.isUserRequestedSend(app: effectiveApp, toAssistant: true)
            // One yes covers a text and the Return that sends it.
            let submitsAllowedText = terminalApps.contains(appLow) && outbound.typedTextAllowed
                && ["return", "enter"].contains(keyList.joined(separator: "+"))
            // A prompt for an AI agent is a message: Benson asks how it reads, once, when it is about to go.
            if terminalApps.contains(appLow), !submitsAllowedText, isSendKeyCombo(keyList), let agent = agentInFront(outbound),
               let risk = promptRisk(outbound.recentTypedText, to: agent, app: effectiveApp, webTainted: webTainted, outbound: outbound, isOwn: submitsOwnPrompt) {
                return risk
            }
            let startsProgram = terminalApps.contains(appLow) && ["return", "enter"].contains(keyList.joined(separator: "+"))
                && !TerminalInputPolicy.foregroundProgram(windowTitle: outbound.windowTitle).isAssistant
                && TerminalInputPolicy.onlyStartsProgram(outbound.recentTypedText)
            if terminalAndScriptingApps.contains(appLow) && webTainted && !submitsOwnPrompt && !submitsAllowedText && !startsProgram {
                let typed = outbound.recentTypedText.trimmingCharacters(in: .whitespacesAndNewlines)
                if terminalApps.contains(appLow), !typed.isEmpty, ["return", "enter"].contains(keyList.joined(separator: "+")) {
                    // Show what Return sends, not the name of the key.
                    let program = TerminalInputPolicy.foregroundProgram(windowTitle: outbound.windowTitle)
                    return SafetyRisk(
                        reason: "Pasting or executing inside \(effectiveApp) after web content",
                        summary: "\(program.sending(in: effectiveApp)): \(typed.prefix(60))",
                        preview: typed,
                        canAlwaysAllow: false,
                        fullPayload: "return|\(typed)",
                        ignoresGlobalToggle: true
                    )
                }
                // What is pasted into an AI agent waits there until Return, which is asked about.
                if (hasCmd && keyList.contains("v") && !TerminalInputPolicy.foregroundProgram(windowTitle: outbound.windowTitle).isAssistant)
                    || (hasCtrl && (keyList.contains("m") || keyList.contains("j")))
                    || keyList.contains("return")
                    || keyList.contains("enter") {
                    return SafetyRisk(
                        reason: "Pasting or executing inside \(effectiveApp) after web content",
                        summary: "Press \(keyList.joined(separator: "+")) in \(effectiveApp)",
                        preview: keyList.joined(separator: "+"),
                        canAlwaysAllow: false,
                        ignoresGlobalToggle: true
                    )
                }
            }
            // Return or Cmd+Return after typing in a chat or mail app sends the message: show who and what,
            // and ask whether to send it.
            if (outbound.confirmSends || webTainted),
               isSendKeyCombo(keyList) || sendsLetter(keyList, in: effectiveApp),
               !outbound.returnOnlyPicks(keys: keyList, webTainted: webTainted),
               let sendRisk = sendRiskIfMessaging(
                   app: effectiveApp,
                   outbound: outbound,
                   via: keyList.joined(separator: "+"),
                   webTainted: webTainted,
                   isPost: isPostButton(outbound.sendButton.lowercased())
                       && !OutboundSendPolicy.isGrokOnX(outbound.windowTitle, host: canonicalHost(outbound.pageHost)),
                   isAnywhere: !outbound.sendButton.isEmpty
               ) {
                return sendRisk
            }
            if let risk = dialogAnswerRisk() { return risk }

        case "open_url":
            let raw = (action.url ?? action.target ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            if containsSecretRawOrDecoded(raw) {
                return SafetyRisk(
                    reason: "Blocked outbound URL containing a detected secret",
                    summary: "Blocked secret in URL",
                    preview: "[REDACTED_URL]",
                    hardBlocked: true
                )
            }
            guard let url = tryNormalizeHTTPURL(raw) else {
                return SafetyRisk(
                    reason: SafetyGate.nonHTTPSchemeBlockReason,
                    summary: "Blocked unsafe URL",
                    preview: String(raw.prefix(120)),
                    hardBlocked: true
                )
            }
            let normalized = url.absoluteString
            if webTainted {
                let query = url.query ?? ""
                let fragment = url.fragment ?? ""
                let hostLow = (url.host ?? "").lowercased()
                // A search says no more than `web_search` does, which is never asked about. Packed text still is, below.
                let isKnownHost = hostMatchesAllowed(hostLow, allowedWebHosts: allowedWebHosts) || RequestedSitePolicy.wordsLookedFor(at: url) != nil
                if !isKnownHost && !WebSearchEngine.isSafePublicHTTPURL(url) {
                    return SafetyRisk(
                        reason: "Opening a local, private-network, or non-standard-port URL after web content requires explicit confirmation.",
                        summary: "Open local URL \(url.host ?? "web")",
                        preview: String(normalized.prefix(100)),
                        canAlwaysAllow: false,
                        fullPayload: normalized,
                        autoProceedSeconds: nil,
                        ignoresGlobalToggle: true
                    )
                }
                let looksExfil = looksLikeEncodedExfil(query) || looksLikeEncodedExfil(fragment)
                let suspiciousLength = isKnownHost
                    ? (query.count > 240 || url.path.count > 280)
                    : (query.count > 64 || url.path.count > 180 || fragment.count > 64)
                if looksExfil || suspiciousLength {
                    return SafetyRisk(
                        reason: "Possible URL data exfiltration after web content",
                        summary: "Open URL on \(url.host ?? "web")",
                        preview: String(normalized.prefix(100)),
                        canAlwaysAllow: false,
                        fullPayload: normalized,
                        ignoresGlobalToggle: true
                    )
                }
                // Any unrequested host opened after untrusted web or message content can exfiltrate data
                // via subdomains, paths, queries, or host visits. A URL the user named, or one that
                // `web_search` itself returned, cannot carry session data and is let through.
                if outbound.guardUnrequestedLinks,
                   !isKnownHost,
                   !(carriesNothing(url) && RequestedSitePolicy.asksForASite(outbound.userCommand)),
                   !outbound.searchResultURLs.contains(canonicalURLKey(url)) {
                    if hostLooksLikeEncodedData(hostLow) || hasMultiLabelSubdomain(hostLow) {
                        return SafetyRisk(
                            reason: hostLooksLikeEncodedData(hostLow)
                                ? "Link to an unrequested site with an encoded-looking subdomain after web content"
                                : "Link to an unrequested subdomain after web content requires explicit confirmation",
                            summary: "Open URL on \(url.host ?? "web")",
                            preview: String(normalized.prefix(100)),
                            canAlwaysAllow: false,
                            fullPayload: normalized,
                            autoProceedSeconds: nil,
                            ignoresGlobalToggle: true
                        )
                    }
                    var risk = SafetyRisk(
                        reason: "Link to a site you did not ask for, opened after reading web content.",
                        summary: "Open \(url.host ?? "link")",
                        preview: String(normalized.prefix(100)),
                        canAlwaysAllow: false,
                        fullPayload: normalized,
                        autoProceedSeconds: nil,
                        ignoresGlobalToggle: true
                    )
                    risk.site = hostLow
                    return risk
                }
            }

        case "fetch_url":
            let raw = (action.url ?? action.target ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            if containsSecretRawOrDecoded(raw) {
                return SafetyRisk(
                    reason: "Blocked background fetch containing a detected secret",
                    summary: "Blocked secret exfiltration",
                    preview: "[REDACTED_URL]",
                    hardBlocked: true
                )
            }
            guard let url = tryNormalizeHTTPURL(raw), WebSearchEngine.isSafePublicHTTPURL(url) else {
                return SafetyRisk(
                    reason: "Blocked unsafe or non-public fetch_url target",
                    summary: "Blocked fetch_url",
                    preview: String(raw.prefix(100)),
                    hardBlocked: true
                )
            }
            let normalized = url.absoluteString
            if webTainted {
                let hostLow = (url.host ?? "").lowercased()
                if !hostMatchesAllowed(hostLow, allowedWebHosts: allowedWebHosts) {
                    return SafetyRisk(
                        reason: "Background fetch to unrequested domain (\(hostLow)) after web content",
                        summary: "Fetch \(hostLow)",
                        preview: String(normalized.prefix(100)),
                        canAlwaysAllow: false,
                        fullPayload: normalized,
                        ignoresGlobalToggle: true
                    )
                }
            }

        case "read_file":
            // A file the user spoke of or dropped on the bar is simply read. Any other, after web content, may be what a page is after.
            // Credential stores are never readable.
            let raw = (action.path ?? action.target ?? action.url ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            guard let resolved = FileTools.normalizedPath(raw) else {
                return SafetyRisk(
                    reason: "Blocked reading a file without a valid absolute path",
                    summary: "Blocked read_file",
                    preview: String(raw.prefix(100)),
                    hardBlocked: true
                )
            }
            if FileTools.readBlockReason(forResolvedPath: resolved) != nil
                || matchesHardBlockedCredential(norm: normalizeForInspection(resolved), rawLow: resolved.lowercased()) {
                return SafetyRisk(
                    reason: "Blocked reading credentials, keys, mail, browser data or Benson settings",
                    summary: "Blocked read_file",
                    preview: String(resolved.prefix(100)),
                    hardBlocked: true
                )
            }
            let isHeldBack = outbound.heldBack.contains(resolved)
            if isHeldBack || webTainted && !outbound.handedOver.contains(resolved) && !speaksOf(file: resolved, in: outbound.userCommand) {
                return SafetyRisk(
                    reason: isHeldBack ? "Reading a file that sounds private" : "Reading a file you did not mention, after web or message content",
                    summary: "Read \((resolved as NSString).lastPathComponent.prefix(48))",
                    preview: String(resolved.prefix(160)),
                    canAlwaysAllow: false,
                    fullPayload: resolved,
                    ignoresGlobalToggle: true
                )
            }

        case "find_files":
            let q = (action.query ?? action.text ?? action.target ?? "")
            if containsSecretRawOrDecoded(q) {
                return SafetyRisk(
                    reason: "Blocked file search containing a detected secret",
                    summary: "Blocked secret in file search",
                    preview: "[REDACTED_QUERY]",
                    hardBlocked: true
                )
            }

        case "web_search":
            let q = (action.query ?? action.text ?? action.target ?? "")
            if containsSecretRawOrDecoded(q) {
                return SafetyRisk(
                    reason: "Blocked web_search query containing a detected secret",
                    summary: "Blocked secret in search",
                    preview: "[REDACTED_QUERY]",
                    hardBlocked: true
                )
            }

        case "ax_press", "ocr_click", "press", "click", "double_click":
            // Inspect BOTH the real OS-resolved AX element title AND the LLM-provided label/target
            let candidates = [targetElementTitle, action.label, action.target]
                .compactMap { $0?.trimmingCharacters(in: .whitespacesAndNewlines) }
                .filter { !$0.isEmpty }
            for rawCandidate in candidates {
                let low = stripFormatCharacters(rawCandidate).lowercased()
                if outbound.confirmSends || webTainted, isPostButton(low),
                   let postRisk = sendRiskIfMessaging(app: effectiveApp, outbound: outbound, via: "\"\(rawCandidate.prefix(24))\"", webTainted: webTainted,
                                                      isPost: !OutboundSendPolicy.isGrokOnX(outbound.windowTitle, host: canonicalHost(outbound.pageHost))) {
                    return postRisk
                }
                let matchedUnambiguous = unambiguousDangerousUIPhrases.contains { containsWholePhrase($0, in: low) }
                let matchedShortButton = rawCandidate.count <= 36
                    && shortButtonDangerousWords.contains { containsWholePhrase($0, in: low) }
                // A plain Send button after typing is about that message, wherever it is.
                if matchedShortButton || outbound.isUserRequestedSend(app: effectiveApp), !matchedUnambiguous, isPlainSendButton(low),
                   !outbound.recentTypedText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                    guard let risk = sendRiskIfMessaging(app: effectiveApp, outbound: outbound, via: "\"\(rawCandidate.prefix(24))\"",
                                                         webTainted: webTainted, isAnywhere: true) else { continue }
                    return risk
                }
                if matchedUnambiguous || matchedShortButton {
                    // A Send button after typing in a chat or mail app gets the same protection as Return
                    // (explicit confirmation with no countdown when web-tainted).
                    if !matchedUnambiguous,
                       (outbound.confirmSends || webTainted),
                       rawCandidate.count <= 36,
                       containsWholePhrase("send", in: low),
                       let sendRisk = sendRiskIfMessaging(
                           app: effectiveApp,
                           outbound: outbound,
                           via: "\"\(rawCandidate.prefix(24))\"",
                           webTainted: webTainted
                       ) {
                        return sendRisk
                    }
                    let isGuardedSend = outbound.confirmSends
                        && containsWholePhrase("send", in: low)
                        && isMessagingContext(app: effectiveApp, windowTitle: outbound.windowTitle, browserURL: outbound.page)
                    return SafetyRisk(
                        reason: webTainted
                            ? "Irreversible, privileged, or outbound UI action requested after web content"
                            : "Irreversible, privileged, or outbound UI action",
                        summary: "Click \"\(rawCandidate.prefix(40))\"",
                        preview: rawCandidate,
                        canAlwaysAllow: false,
                        autoProceedSeconds: nil,
                        ignoresGlobalToggle: webTainted || isGuardedSend,
                        control: rawCandidate
                    )
                }
                // The button that sends a form on a website. A job application, an order or a contact form can
                // rarely be taken back, so Benson asks unless the user just said to submit it.
                if isBrowserApp(effectiveApp), isFormSubmitButton(low, windowTitle: outbound.windowTitle),
                   !outbound.userAskedToSubmit, !outbound.isUserRequestedSend(app: effectiveApp) {
                    let site = outbound.pageHost.isEmpty ? "" : " on \(outbound.pageHost)"
                    return SafetyRisk(
                        reason: "Submits a form on a website",
                        summary: "Click \"\(rawCandidate.prefix(40))\"\(site)",
                        preview: rawCandidate,
                        canAlwaysAllow: false,
                        ignoresGlobalToggle: webTainted
                    )
                }
            }
            // Closing an app is no question, so this is: what was not saved is gone, and so is what still runs in a terminal.
            if let button = candidates.first(where: DialogConsequencePolicy.losesWork), !DialogConsequencePolicy.commandLosesWork(outbound.userCommand, button: button) {
                return SafetyRisk(
                    reason: "What was not saved, or is still running, would be lost",
                    summary: "Click \"\(button.prefix(40))\"",
                    preview: button,
                    canAlwaysAllow: false,
                    ignoresGlobalToggle: webTainted,
                    control: button
                )
            }
            // "OK" and "Leave" say nothing about what they do; the dialog around them does. The name the app gives the button
            // comes first: a step labelled "OK" that lands on "Cancel" agrees to nothing.
            if let button = candidates.first(where: DialogConsequencePolicy.isUnclear),
               DialogConsequencePolicy.isUnclear(targetElementTitle) || !DialogConsequencePolicy.leadsOut(targetElementTitle),
               let risk = dialogRisk(outbound, button: button, summary: "Click \"\(button.prefix(40))\"", webTainted: webTainted) {
                return risk
            }

        case "ax_menu":
            // C7: Native macOS menu bar items — check dangerous phrases/words AND web-taint on destructive/privileged menus
            let candidates = [targetElementTitle, action.target, action.label]
                .compactMap { $0?.trimmingCharacters(in: .whitespacesAndNewlines) }
                .filter { !$0.isEmpty }
            let webTaintDestructiveMenuWords: [String] = [
                "delete", "erase", "empty", "quit", "reset", "clear", "remove", "uninstall",
                "export", "send", "share", "print", "run", "script", "install", "log out", "sign out", "revert"
            ]
            let onlyQuits = quitsApp(action) && !AppCloseRequest.needsYes(outbound.userCommand, toClose: effectiveApp, frontApp: effectiveApp)
            for rawCandidate in candidates {
                let low = stripFormatCharacters(rawCandidate).lowercased()
                let matchedUnambiguous = unambiguousDangerousUIPhrases.contains { containsWholePhrase($0, in: low) }
                let matchedShortWord = rawCandidate.count <= 48
                    && shortButtonDangerousWords.contains { containsWholePhrase($0, in: low) }
                // "Message > Send" sends what was typed, just as the button does.
                if !matchedUnambiguous, outbound.confirmSends || webTainted, containsWholePhrase("send", in: low),
                   let sendRisk = sendRiskIfMessaging(app: effectiveApp, outbound: outbound, via: "menu", webTainted: webTainted) {
                    return sendRisk
                }
                if matchedUnambiguous || matchedShortWord {
                    return SafetyRisk(
                        reason: "Potentially destructive or outbound menu item",
                        summary: "Menu \"\(rawCandidate.prefix(40))\"",
                        preview: rawCandidate,
                        canAlwaysAllow: false,
                        control: MenuPath.lastItem(of: rawCandidate)
                    )
                }
                if webTainted && webTaintDestructiveMenuWords.contains(where: { !(onlyQuits && $0 == "quit") && containsWholePhrase($0, in: low) }) {
                    return SafetyRisk(
                        reason: "Destructive or outbound menu command requested in web-tainted session",
                        summary: "Menu \"\(rawCandidate.prefix(40))\"",
                        preview: rawCandidate,
                        canAlwaysAllow: false,
                        ignoresGlobalToggle: true,
                        control: MenuPath.lastItem(of: rawCandidate)
                    )
                }
            }

        case "cdp_eval":
            let raw = action.script ?? ""
            let norm = normalizeForInspection(raw)
            let rawLow = raw.lowercased()
            if matchesHardBlockedCredential(norm: norm, rawLow: rawLow) {
                return SafetyRisk(
                    reason: "Blocked browser script accessing credentials or Benson settings",
                    summary: "Blocked browser script",
                    preview: String(raw.prefix(100)),
                    hardBlocked: true
                )
            }
            let riskyJS = [
                "delete", "submit(", "purchase", "checkout", "payment",
                "fetch(", "fetch`", "xmlhttprequest", "sendbeacon", "websocket",
                "document.cookie", "document[cookie]", ".cookie", "['cookie']", "[\"cookie\"]",
                "localstorage", "sessionstorage", "indexeddb",
                "clipboard", "password", "credential", "navigator.credentials",
                "window.open", "window.location", "location.href", "location.assign", "location.replace",
                "eval(", "eval`", "function(", "new function", "globalthis", "fromcharcode",
                "atob(", "btoa(", "importscripts(", "new worker", "new sharedworker",
                "document.write", "document.execcommand", "srcdoc",
                "new image", "import(", "createelement(script)"
            ]
            let isRisky = riskyJS.contains(where: { norm.contains($0) || rawLow.contains($0) })
            if webTainted || isRisky {
                return SafetyRisk(
                    reason: isRisky
                        ? "Browser script accesses cookies/storage, network, navigation, or submits data"
                        : "Browser script requested in web-tainted session",
                    summary: "Run browser script",
                    preview: String(raw.prefix(100)),
                    canAlwaysAllow: false,
                    fullPayload: raw,
                    ignoresGlobalToggle: webTainted
                )
            }

        case "reveal_in_finder":
            let raw = (action.path ?? action.target ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            guard let resolved = FileTools.normalizedPath(raw) else {
                return SafetyRisk(reason: "Blocked reveal_in_finder without a valid absolute path", summary: "Blocked reveal_in_finder", preview: String(raw.prefix(100)), hardBlocked: true)
            }
            if FileTools.readBlockReason(forResolvedPath: resolved) != nil
                || matchesHardBlockedCredential(norm: normalizeForInspection(resolved), rawLow: resolved.lowercased()) {
                return SafetyRisk(reason: "Blocked revealing protected credential or settings path", summary: "Blocked reveal_in_finder", preview: String(resolved.prefix(100)), hardBlocked: true)
            }

        case "create_folder":
            let raw = (action.path ?? action.target ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            guard let resolved = FileTools.normalizedPath(raw) else {
                return SafetyRisk(reason: "Blocked create_folder without a valid absolute path", summary: "Blocked create_folder", preview: String(raw.prefix(100)), hardBlocked: true)
            }
            if let block = FileTools.writeBlockReason(forResolvedPath: resolved) {
                return SafetyRisk(reason: block, summary: "Blocked create_folder", preview: String(resolved.prefix(100)), hardBlocked: true)
            }

        case "move_file":
            let rawSrc = (action.path ?? action.target ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let rawDst = (action.destination ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            guard let src = FileTools.normalizedPath(rawSrc), let dst = FileTools.normalizedPath(rawDst) else {
                return SafetyRisk(reason: "Blocked move_file without valid absolute source and destination paths", summary: "Blocked move_file", preview: "\(rawSrc.prefix(50)) -> \(rawDst.prefix(50))", hardBlocked: true)
            }
            if let block = FileTools.writeBlockReason(forResolvedPath: src) ?? FileTools.writeBlockReason(forResolvedPath: dst) {
                return SafetyRisk(reason: block, summary: "Blocked move_file", preview: "\(src.prefix(60)) -> \(dst.prefix(60))", hardBlocked: true)
            }
            // `FileTools.moveFile` never overwrites anything, so a move can be undone by moving it back. The Trash is for deleting.
            guard (dst.lowercased() + "/").contains("/.trash/") else { return nil }
            return SafetyRisk(
                reason: "Moving a file to the Trash deletes it",
                summary: "Move \((src as NSString).lastPathComponent.prefix(36))",
                preview: "\(src.prefix(70)) -> \(dst.prefix(70))",
                canAlwaysAllow: false,
                fullPayload: "\(src)->\(dst)",
                ignoresGlobalToggle: webTainted
            )

        case "run_shortcut":
            let name = (action.target ?? action.label ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let norm = normalizeForInspection(name + " " + (action.text ?? ""))
            if matchesHardBlockedCredential(norm: norm, rawLow: norm) {
                return SafetyRisk(reason: "Blocked Apple Shortcut referencing credentials or Benson settings", summary: "Blocked run_shortcut", preview: String(name.prefix(80)), hardBlocked: true)
            }
            return SafetyRisk(
                reason: webTainted ? "Running an Apple Shortcut after web content requires confirmation" : "Running an Apple Shortcut can perform arbitrary system or network actions",
                summary: "Run Shortcut \"\(name.prefix(44))\"",
                preview: String(name.prefix(120)),
                canAlwaysAllow: !webTainted && !name.isEmpty,
                fullPayload: name,
                ignoresGlobalToggle: webTainted
            )

        case "create_reminder":
            let title = (action.label ?? action.text ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            if containsSecretRawOrDecoded(title) {
                return SafetyRisk(reason: "Blocked creating reminder containing a detected secret", summary: "Blocked create_reminder", preview: "[REDACTED]", hardBlocked: true)
            }

        case "close_tab":
            let q = (action.target ?? action.query ?? action.url ?? action.label ?? "tab")
            // What was typed into a tab is gone with it. A page can ask for this too, so it is the user's own words that
            // settle it.
            let numbered = BrowserTabs.numbered(q)
            let title = numbered?.title ?? (BrowserTabs.meansTheOneInFront(q) ? outbound.windowTitle : ""), name = !title.isEmpty ? title : numbered?.url ?? q
            if webTainted, !TabRequest.asksToClose(outbound.userCommand, url: numbered?.url ?? q, title: title) {
                return SafetyRisk(
                    reason: "Closing a browser tab you did not ask to close",
                    summary: "Close tab \"\(name.prefix(40))\"",
                    preview: String(q.prefix(100)),
                    canAlwaysAllow: false,
                    ignoresGlobalToggle: true
                )
            }

        case "close_app":
            let app = (action.target ?? action.label ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            // Its windows are closed and nothing in them is lost. Benson itself is never closed, whatever the answer.
            if ["finder", "benson", "jarvis"].contains(plainAppName(app).lowercased()) { break }
            if webTainted || !outbound.userCommand.isEmpty,
               AppCloseRequest.needsYes(outbound.userCommand, toClose: app, frontApp: frontmostApp) {
                return SafetyRisk(
                    reason: webTainted ? "Closing an app was requested after web content" : "You did not ask to close this app",
                    summary: "Close \(app.prefix(40))",
                    preview: String(app.prefix(100)),
                    canAlwaysAllow: false,
                    ignoresGlobalToggle: webTainted
                )
            }

        case "mcp_call":
            let server = (action.server ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let tool = (action.tool ?? action.target ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let argsRaw = action.arguments_json ?? ""
            let combined = "\(server) \(tool) \(argsRaw)"
            let norm = normalizeForInspection(combined)
            if matchesHardBlockedCredential(norm: norm, rawLow: combined.lowercased()) || containsSecretRawOrDecoded(argsRaw) {
                return SafetyRisk(reason: "Blocked MCP call referencing credentials or secrets", summary: "Blocked mcp_call", preview: "\(server)/\(tool)", hardBlocked: true)
            }
            return SafetyRisk(
                reason: webTainted ? "Local MCP tool call requested after web content" : "Calling external local MCP tool requires confirmation",
                summary: "MCP \(server): \(tool.prefix(36))",
                preview: CommandFacts.arguments(argsRaw),
                canAlwaysAllow: !webTainted && isLookUpTool(tool),
                fullPayload: "\(server)|\(tool)",
                ignoresGlobalToggle: webTainted
            )

        default:
            break
        }
        return nil
    }

    // MARK: - Sends and unrequested links

    /// Native chat and mail apps where Return (or Cmd+Return) delivers what was typed.
    private nonisolated static let messagingApps: Set<String> = [
        "messages", "whatsapp", "slack", "discord", "telegram", "signal", "messenger", "wechat", "line",
        "microsoft teams", "teams", "mail", "microsoft outlook", "outlook", "spark", "superhuman",
        "mimestream", "airmail", "thunderbird", "beeper", "element", "google chat", "proton mail"
    ]

    /// Window-title cues for the same services running in a browser tab.
    private nonisolated static let messagingWindowCues: [String] = [
        "gmail", "inbox", "outlook", "whatsapp", "messenger", "slack", "discord", "telegram",
        "direct message", "linkedin", "microsoft teams", "proton mail", "yahoo mail", "icloud mail",
        "google chat", "new message", "signal", "chat / x"
    ]

    /// Return beside this button does what the button does: it sends a message or posts it.
    nonisolated static func sendsWhatIsTyped(_ button: String) -> Bool {
        let low = stripFormatCharacters(button).lowercased()
        return isPostButton(low) || isPlainSendButton(low) && ["send", "reply"].contains { containsWholePhrase($0, in: low) }
    }

    /// True for Return / Enter alone or with Cmd or Ctrl. Shift and Option variants insert a newline instead.
    public nonisolated static func isSendKeyCombo(_ keys: [String]) -> Bool {
        let low = keys.map { $0.lowercased() }
        guard low.contains("return") || low.contains("enter") else { return false }
        let newlineModifiers: Set<String> = ["shift", "⇧", "option", "opt", "alt", "⌥"]
        if low.contains(where: { newlineModifiers.contains($0) }) { return false }
        let allowed: Set<String> = ["return", "enter", "cmd", "command", "meta", "⌘", "ctrl", "control", "⌃"]
        return low.allSatisfy { allowed.contains($0) }
    }

    /// True when `action` presses the button that a dialog in front would take as its answer: Return (also inside
    /// typed text), or Space on the focused button.
    public nonisolated static func answersDialog(_ action: ActionStep) -> Bool {
        if isSendKeyAction(action) { return true }
        if action.op == "type_text" { return (action.text ?? "").contains { $0.isNewline } }
        return action.pressedKeys.map { $0.lowercased() } == ["space"]
    }

    /// The question for a plain yes to a dialog that announces something hard to take back, unless the user just
    /// asked for exactly that.
    private nonisolated static func dialogRisk(
        _ outbound: SafetyOutboundContext, button: String, summary: String, webTainted: Bool
    ) -> SafetyRisk? {
        guard let dialog = outbound.dialog, let announced = DialogConsequencePolicy.announcement(in: dialog.text),
              // "Close" puts away a dialog about anything else.
              announced.acts.contains(.lose) || !DialogConsequencePolicy.leaves(button) || DialogConsequencePolicy.isBareAssent(button),
              !DialogConsequencePolicy.commandAsksFor(announced, button: button, command: outbound.userCommand, answering: outbound.answeredQuestion,
                                                      wasThere: outbound.dialogWasThere) else { return nil }
        return SafetyRisk(
            reason: "Agrees to a dialog that \(announced.consequence)",
            summary: summary,
            preview: String(PrivacyRedactor.redactText(announced.sentence).prefix(200)),
            canAlwaysAllow: false,
            ignoresGlobalToggle: webTainted,
            control: button
        )
    }

    /// True when `action` is a `key` / `hotkey` step that would send a typed message.
    /// `app`: the one in front, for the shortcut that sends a letter only in a mail app.
    public nonisolated static func isSendKeyAction(_ action: ActionStep, in app: String = "") -> Bool {
        action.shortcutByShortcut.contains { isSendKeyCombo($0.pressedKeys) || sendsLetter($0.pressedKeys, in: app) }
    }

    private nonisolated static let mailApps: Set<String> = [
        "mail", "microsoft outlook", "outlook", "spark", "superhuman", "mimestream", "airmail", "thunderbird", "proton mail"
    ]

    /// Return alone begins a new line in a letter and sends nothing. It goes with Cmd+Return, Cmd+Shift+D or its button.
    nonisolated static func isMail(app: String, windowTitle: String = "", pageHost: String = "") -> Bool {
        let name = plainAppName(app).lowercased()
        if mailApps.contains(where: { name == $0 || name.hasPrefix($0 + " ") }) { return true }
        guard isBrowserApp(name) else { return false }
        let host = canonicalHost(pageHost), title = windowTitle.lowercased()
        return host.isEmpty ? ["gmail", "outlook", "proton mail", "yahoo mail", "icloud mail"].contains(where: title.contains)
            : host.hasPrefix("mail.") || host.hasPrefix("outlook.")
    }

    /// Cmd+Shift+D is "Message > Send" in Mail and in others like it.
    nonisolated static func sendsLetter(_ keys: [String], in app: String) -> Bool {
        let low = Set(keys.map { $0.lowercased() })
        return low.count == 3 && low.contains("d") && low.contains(where: ["shift", "⇧"].contains)
            && low.contains(where: ["cmd", "command", "meta", "⌘"].contains) && !isBrowserApp(app) && isMail(app: app)
    }

    public nonisolated static func isBrowserApp(_ app: String) -> Bool {
        let low = plainAppName(app).lowercased()
        guard !low.isEmpty else { return false }
        return browserApps.contains(low) || browserApps.contains(where: { low.hasPrefix($0 + " ") })
    }

    /// Hostnames for browser-hosted messaging and webmail apps.
    private nonisolated static let messagingURLHosts: [String] = [
        "web.whatsapp.com", "whatsapp.com", "app.slack.com", "slack.com", "discord.com",
        "mail.google.com", "chat.google.com", "outlook.live.com", "outlook.office.com",
        "outlook.office365.com", "messenger.com", "web.telegram.org", "teams.microsoft.com",
        "teams.live.com", "mail.proton.me", "mail.yahoo.com", "app.element.io"
    ]

    /// Host + path prefixes for messaging sections of broader web apps.
    private nonisolated static let messagingURLHostPaths: [String] = [
        "linkedin.com/messaging", "icloud.com/mail", "x.com/messages", "x.com/i/chat", "twitter.com/messages",
        "instagram.com/direct"
    ]

    public nonisolated static func isMessagingContext(
        app: String,
        windowTitle: String,
        browserURL: String = ""
    ) -> Bool {
        let appLow = plainAppName(app).lowercased()
        if messagingApps.contains(appLow) || messagingApps.contains(where: { appLow.hasPrefix($0 + " ") }) {
            return true
        }
        guard isBrowserApp(appLow) else { return false }
        let titleLow = windowTitle.lowercased()
        if messagingWindowCues.contains(where: { titleLow.contains($0) }) {
            return true
        }
        let trimmedURL = browserURL.trimmingCharacters(in: .whitespacesAndNewlines)
        if !trimmedURL.isEmpty, let url = tryNormalizeHTTPURL(trimmedURL) {
            let host = canonicalHost(url.host ?? "")
            if messagingURLHosts.contains(where: { host == $0 || host.hasSuffix(".\($0)") }) {
                return true
            }
            let hostAndPath = host + url.path.lowercased()
            if messagingURLHostPaths.contains(where: { hostAndPath.hasPrefix($0) }) {
                return true
            }
        }
        return false
    }

    /// A button whose whole job is to send what was typed: "Send", "Send message", "Submit", "Post", "Reply".
    /// Anything that also names money, deleting or accounts is not one.
    nonisolated static func isPlainSendButton(_ lowLabel: String) -> Bool {
        let ws = lowLabel.split { !$0.isLetter }.map(String.init)
        guard !ws.isEmpty, ws.count <= 4 else { return false }
        let sendVerbs: Set<String> = ["send", "submit", "post", "reply", "ask"]
        let fillers: Set<String> = ["message", "prompt", "reply", "comment", "now", "it", "the", "a", "button", "query"]
        guard ws.contains(where: { sendVerbs.contains($0) }) else { return false }
        return ws.allSatisfy { sendVerbs.contains($0) || fillers.contains($0) }
    }

    /// "Post", "Post reply", "Tweet": publishes what was typed.
    nonisolated static func isPostButton(_ lowLabel: String) -> Bool {
        let ws = lowLabel.split { !$0.isLetter }.map(String.init)
        let postVerbs: Set<String> = ["post", "tweet", "publish"]
        return ws.contains(where: postVerbs.contains)
            && ws.allSatisfy { postVerbs.contains($0) || ["reply", "comment", "all", "now", "button", "it"].contains($0) }
    }

    /// A button that sends a form: "Submit", "Submit application", "Review and submit". Searching and signing in send
    /// nothing that needs taking back, and a link such as "How to submit a claim" only opens a page.
    nonisolated static func isFormSubmitButton(_ lowLabel: String, windowTitle: String) -> Bool {
        var ws = lowLabel.split { !$0.isLetter }.map(String.init)
        if ws.last == "button" { ws.removeLast() }
        guard lowLabel.count <= 48, ws.first == "submit" || ws.last == "submit" else { return false }
        if ws.contains(where: { ["search", "find", "filter", "filters", "query", "login"].contains($0) }) { return false }
        let title = windowTitle.lowercased()
        return !["search", "log in", "login", "sign in"].contains { containsWholePhrase($0, in: title) }
    }

    /// Every message waits here for Allow or Deny, whatever the app: also the user's own words, as a pause in the middle of a
    /// sentence must not send half of it. An AI gets at once what they said to send.
    private nonisolated static func sendRiskIfMessaging(
        app: String,
        outbound: SafetyOutboundContext,
        via trigger: String,
        webTainted: Bool = false,
        isPost: Bool = false,
        isAnywhere: Bool = false
    ) -> SafetyRisk? {
        let typed = outbound.recentTypedText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !typed.isEmpty, isPost || isAnywhere || isMessagingContext(app: app, windowTitle: outbound.windowTitle, browserURL: outbound.page)
            || !isTerminalApp(app) && OutboundSendPolicy.isAssistantDestination(app: app, windowTitle: outbound.windowTitle, pageHost: outbound.pageHost)
        else { return nil }
        // The user's own words to an AI assistant they named.
        let isOwn = outbound.isUserRequestedSend(app: app)
        if isOwn, !outbound.confirmSends || outbound.userSaidSend || outbound.saidToSendAtOnce { return nil }
        let whole = outbound.message.trimmingCharacters(in: .whitespacesAndNewlines)
        let message = whole.isEmpty ? typed : whole
        let title = pageTitle(outbound.windowTitle, app: app)
        let place = title.isEmpty ? app : "\(app): \(title.prefix(44))"
        let risk = careful(SafetyRisk(
            reason: "Sends this message.",
            summary: "\(isPost ? "Post" : "Send") in \(place)",
            preview: message,
            canAlwaysAllow: false,
            fullPayload: "\(trigger)|\(typed)",
            autoProceedSeconds: nil,
            ignoresGlobalToggle: outbound.confirmSends || webTainted,
            message: message
        ), outbound: outbound, webTainted: webTainted && !isOwn, isPost: isPost)
        if risk.isSensitive { return risk }
        let isForAssistant = isTerminalApp(app) || !isPost && outbound.goesToAssistant(app: app)
        // A prompt for an AI: they read it and said to send it.
        if isForAssistant, outbound.userSaidSend { return nil }
        // After someone else's words only the user's own go without a question, or those words could send a message for them.
        let mayGoUnasked = isOwn || (!webTainted || OutboundSendPolicy.isUsersRequest(typed, said: outbound.userDictation))
            && !(isForAssistant && givesRiskyOrder(typed, said: outbound.userDictation))
        var asked = isForAssistant ? risk : sensitive(risk, because: "Every message needs your OK first.")
        asked.sendsTo = mayGoUnasked ? SendPlace.of(app: app, pageHost: outbound.pageHost.isEmpty ? outbound.placeHost : outbound.pageHost) : nil
        return asked
    }

    /// "Claude - Google Chrome" is Claude: an app can put its own name behind what its window shows, and a browser the profile's.
    nonisolated static func pageTitle(_ title: String, app: String) -> String {
        let title = title.replacingOccurrences(of: "\u{200B}", with: "").trimmingCharacters(in: .whitespacesAndNewlines)
        guard !app.isEmpty, let name = title.range(of: app, options: [.backwards, .caseInsensitive]), name.lowerBound > title.startIndex,
              name.upperBound == title.endIndex || title[name.upperBound] == " " else { return title }
        let page = title[..<name.lowerBound].trimmingCharacters(in: .whitespaces)
        guard [" -", " \u{2013}", " \u{2014}"].contains(where: page.hasSuffix) else { return title }
        return page.dropLast().trimmingCharacters(in: .whitespaces)
    }

    /// Selects or deletes all that stands in a field, or the line in a terminal: what is typed next takes its place.
    nonisolated static func emptiesField(_ action: ActionStep) -> Bool {
        guard ["key", "hotkey"].contains(action.op) else { return false }
        let keys = action.pressedKeys.map { $0.lowercased() }
        return keys.count == 2 && keys.contains { ["cmd", "command", "meta", "\u{2318}", "ctrl", "control", "\u{2303}"].contains($0) } && keys.contains { ["a", "u"].contains($0) }
    }

    /// An order in a prompt for an AI that cannot be taken back, when the user did not say so themselves.
    nonisolated static func givesRiskyOrder(_ text: String, said: String) -> Bool {
        let norm = normalizeForInspection(text), spoken = said.lowercased()
        if matchesDangerousShellPattern(norm: norm, rawLow: text.lowercased()) { return true }
        return (destructiveInPrompts + shortButtonDangerousWords + unambiguousDangerousUIPhrases + ["publish", "deploy", "push", "buy", "pay"])
            .contains { containsWholePhrase($0, in: norm) && !containsWholePhrase($0, in: spoken) }
    }

    /// The front page of a site, and nothing more in the address: it takes no words of the user's along.
    nonisolated static func carriesNothing(_ url: URL) -> Bool {
        let host = url.host ?? ""
        return ["", "/"].contains(url.path) && (url.query ?? "").isEmpty && (url.fragment ?? "").isEmpty && url.user == nil && url.port == nil
            && !hasMultiLabelSubdomain(host) && !hostLooksLikeEncodedData("x." + host + ".x")
    }

    /// True when the canonical host (after stripping optional `www.`) has 3 or more DNS labels
    /// (for example `948271.evil.com`), which can smuggle short data via DNS labels.
    public nonisolated static func hasMultiLabelSubdomain(_ host: String) -> Bool {
        let labels = canonicalHost(host).split(separator: ".")
        return labels.count >= 3
    }

    /// Stable comparison key for a URL: lowercased host, path without a trailing slash, and the query.
    public nonisolated static func canonicalURLKey(_ url: URL) -> String {
        let host = canonicalHost(url.host ?? "")
        var path = url.path
        while path.count > 1 && path.hasSuffix("/") { path.removeLast() }
        if path == "/" { path = "" }
        let query = url.query.map { "?\($0)" } ?? ""
        return "\(host)\(path)\(query)"
    }

    public nonisolated static func canonicalURLKey(_ raw: String) -> String? {
        tryNormalizeHTTPURL(raw).map { canonicalURLKey($0) }
    }

    /// A subdomain label that reads like an encoded payload rather than a name: long, or a long hex or
    /// letter-and-digit run. The registrable part (last two labels) is never judged.
    public nonisolated static func hostLooksLikeEncodedData(_ host: String) -> Bool {
        let labels = canonicalHost(host).split(separator: ".").map(String.init)
        guard labels.count >= 3 else { return false }
        for label in labels.dropLast(2) {
            if label.count >= 24 { return true }
            guard label.count >= 12 else { continue }
            let digits = label.filter(\.isNumber).count
            let letters = label.filter(\.isLetter).count
            let isHex = label.allSatisfy { $0.isHexDigit }
            if isHex && digits >= 2 { return true }
            if digits >= 4 && letters >= 4 { return true }
        }
        return false
    }

    /// Normalize `www.` prefixes and match subdomains cleanly (e.g. `www.youtube.com` matches `youtube.com`).
    /// The same site under another domain counts too (x.com and twitter.com), and so does a bare domain whose
    /// main label the user said (`name:` entries, see `RequestedSitePolicy`).
    public nonisolated static func hostMatchesAllowed(_ host: String, allowedWebHosts: Set<String>) -> Bool {
        let canonical = canonicalHost(host)
        guard !canonical.isEmpty else { return false }
        for allowed in allowedWebHosts where !allowed.hasPrefix(RequestedSitePolicy.spokenNamePrefix) {
            if RequestedSitePolicy.hostMatches(canonical, allowedHost: allowed) {
                return true
            }
        }
        return RequestedSitePolicy.matchesSpokenName(canonical, allowed: allowedWebHosts)
    }

    /// One events.log line for a confirmation or block: what was decided, the site involved (when the step
    /// opens or fetches a URL) and the reason.
    public nonisolated static func eventLogLine(_ decision: String, risk: SafetyRisk) -> String {
        let candidates = [risk.fullPayload, risk.preview].compactMap { $0 }
        let host = candidates.lazy.compactMap { raw -> String? in
            let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            guard trimmed.lowercased().hasPrefix("http://") || trimmed.lowercased().hasPrefix("https://"),
                  let h = URL(string: trimmed)?.host, !h.isEmpty else { return nil }
            return h.lowercased()
        }.first
        let site = host.map { " (host \($0))" } ?? ""
        return "SafetyGate: \(decision)\(site): \(risk.summary). \(risk.reason)"
    }

    nonisolated static func canonicalHost(_ raw: String) -> String {
        let low = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if low.hasPrefix("www.") {
            return String(low.dropFirst(4))
        }
        return low
    }

    /// Detect long unbroken base64 / hex / token blobs inside URL queries or fragments (>= 48 chars without spaces/`+`).
    private nonisolated static func looksLikeEncodedExfil(_ text: String) -> Bool {
        guard text.count >= 48 else { return false }
        for part in text.split(whereSeparator: { $0 == "&" || $0 == "=" || $0 == "#" }) {
            guard part.count >= 48 else { continue }
            // Normal search queries contain spaces, `+`, or `%20`; encoded exfil payloads are long unbroken token runs
            if !part.contains("+") && !part.contains("%20") && !part.contains(" ") {
                return true
            }
        }
        return false
    }

    /// Whole-word/phrase boundary match so `"allow"` never matches `"Halloween"` and `"send"` never matches `"Descending"`.
    nonisolated static func containsWholePhrase(_ phrase: String, in text: String) -> Bool {
        guard !phrase.isEmpty, !text.isEmpty else { return false }
        var searchStart = text.startIndex
        while let range = text.range(of: phrase, range: searchStart..<text.endIndex) {
            let leftOK: Bool = {
                guard range.lowerBound > text.startIndex else { return true }
                let prev = text[text.index(before: range.lowerBound)]
                return !prev.isLetter && !prev.isNumber
            }()
            let rightOK: Bool = {
                guard range.upperBound < text.endIndex else { return true }
                let next = text[range.upperBound]
                return !next.isLetter && !next.isNumber
            }()
            if leftOK && rightOK { return true }
            searchStart = range.upperBound
        }
        return false
    }

    /// Returns true if `raw` or up to 3 iterative percent-decoded forms contain a detected secret.
    public nonisolated static func containsSecretRawOrDecoded(_ raw: String) -> Bool {
        guard !raw.isEmpty else { return false }
        if PrivacyRedactor.containsSecret(raw) { return true }
        var current = raw
        for _ in 0..<3 {
            let decoded = current.removingPercentEncoding ?? lenientPercentDecode(current)
            guard decoded != current else { break }
            if PrivacyRedactor.containsSecret(decoded) { return true }
            current = decoded
        }
        return false
    }

    private nonisolated static func hexNibble(_ byte: UInt8) -> UInt8? {
        switch byte {
        case 0x30...0x39: return byte - 0x30
        case 0x41...0x46: return byte - 0x41 + 10
        case 0x61...0x66: return byte - 0x61 + 10
        default: return nil
        }
    }

    /// Fallback percent-decoder used only when `removingPercentEncoding` rejects an unrelated malformed `%` escape.
    private nonisolated static func lenientPercentDecode(_ raw: String) -> String {
        let bytes = Array(raw.utf8)
        var out: [UInt8] = []
        out.reserveCapacity(bytes.count)
        var i = 0
        while i < bytes.count {
            if bytes[i] == 0x25, i + 2 < bytes.count,
               let hi = hexNibble(bytes[i + 1]),
               let lo = hexNibble(bytes[i + 2]) {
                out.append((hi << 4) | lo)
                i += 3
            } else {
                out.append(bytes[i])
                i += 1
            }
        }
        return String(decoding: out, as: UTF8.self)
    }

    /// Strict HTTP(S) URL normalizer mirroring Windows `SafetyGate.TryNormalizeHttpUrl`.
    /// Rejects ASCII control characters, non-HTTP(S) schemes (including bare `javascript:`, `data:`,
    /// `blob:`, `view-source:`, `about:`, `file:` without `://`), embedded userinfo (`@`), and empty hosts.
    public nonisolated static func tryNormalizeHTTPURL(_ raw: String) -> URL? {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        if trimmed.unicodeScalars.contains(where: { $0.value <= 0x1F || $0.value == 0x7F }) {
            return nil
        }

        let low = trimmed.lowercased()
        let normalized: String
        if low.hasPrefix("http://") || low.hasPrefix("https://") {
            normalized = trimmed
        } else {
            if trimmed.contains("://") {
                return nil
            }
            let delims: Set<Character> = ["/", "?", "#", "\\"]
            let firstDelim = trimmed.firstIndex(where: { delims.contains($0) })
            if let firstColon = trimmed.firstIndex(of: ":"),
               (firstDelim == nil || firstColon < firstDelim!) {
                let hostPart = String(trimmed[..<firstColon])
                let portStart = trimmed.index(after: firstColon)
                let portPart = String(firstDelim.map { trimmed[portStart..<$0] } ?? trimmed[portStart...])
                guard !hostPart.isEmpty, !portPart.isEmpty, portPart.count <= 5 else { return nil }
                let hostLow = hostPart.lowercased()
                if disallowedBareURLSchemes.contains(hostLow) || hostLow.hasPrefix("ms-") {
                    return nil
                }
                guard hostPart.unicodeScalars.allSatisfy({
                    ($0.value >= 0x30 && $0.value <= 0x39)
                        || ($0.value >= 0x41 && $0.value <= 0x5A)
                        || ($0.value >= 0x61 && $0.value <= 0x7A)
                        || $0.value == 0x2E
                        || $0.value == 0x2D
                }) else { return nil }
                guard portPart.unicodeScalars.allSatisfy({ $0.value >= 0x30 && $0.value <= 0x39 }),
                      let port = Int(portPart), (1...65535).contains(port) else {
                    return nil
                }
            }
            normalized = "https://\(trimmed)"
        }

        guard let schemeRange = normalized.range(of: "://") else { return nil }
        let authStart = schemeRange.upperBound
        let delims: Set<Character> = ["/", "?", "#", "\\"]
        let authEnd = normalized[authStart...].firstIndex(where: { delims.contains($0) }) ?? normalized.endIndex
        let authority = normalized[authStart..<authEnd]
        guard !authority.isEmpty, !authority.contains("@") else { return nil }

        guard let parsed = URL(string: normalized),
              let scheme = parsed.scheme?.lowercased(),
              scheme == "http" || scheme == "https",
              parsed.user == nil,
              parsed.password == nil,
              let host = parsed.host, !host.isEmpty else {
            return nil
        }
        return parsed
    }

    private nonisolated static func stripAsciiWhitespaceAndControlLower(_ s: String) -> String {
        guard !s.isEmpty else { return "" }
        var out = String.UnicodeScalarView()
        out.reserveCapacity(s.unicodeScalars.count)
        for scalar in s.unicodeScalars {
            if scalar.value <= 0x20 || scalar.value == 0x7F || scalar.properties.generalCategory == .format {
                continue
            }
            if scalar.value >= 0x41 && scalar.value <= 0x5A,
               let lower = UnicodeScalar(scalar.value + 32) {
                out.append(lower)
            } else {
                out.append(scalar)
            }
        }
        return String(out)
    }

    private nonisolated static func stripFormatCharacters(_ raw: String) -> String {
        guard raw.unicodeScalars.contains(where: { $0.properties.generalCategory == .format }) else {
            return raw
        }
        return String(String.UnicodeScalarView(raw.unicodeScalars.filter { $0.properties.generalCategory != .format }))
    }

    private nonisolated static func matchesPolicyToken(_ candidate: String, token: String) -> Bool {
        candidate == token
            || candidate.hasPrefix(token + " ")
            || candidate.hasPrefix(token + ".")
            || candidate.hasPrefix(token + "-")
    }

    private nonisolated static func normalizedAppBase(_ raw: String) -> String {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !trimmed.isEmpty else { return "" }
        if trimmed.contains("/") || trimmed.hasSuffix(".app") {
            return URL(fileURLWithPath: trimmed).deletingPathExtension().lastPathComponent
        }
        return trimmed
    }

    private nonisolated static func isSystemSecurityOrSelf(appName: String, bundleID: String) -> Bool {
        let bidTrim = bundleID.trimmingCharacters(in: .whitespacesAndNewlines)
        if !bidTrim.isEmpty && PrivacyAppPolicy.isSystemSecurityOrSelf(bundleID: bidTrim) {
            return true
        }
        let nameBase = normalizedAppBase(appName)
        if !nameBase.isEmpty && builtInSystemSecurityOrSelfNames.contains(nameBase) {
            return true
        }
        let bidLow = bidTrim.lowercased()
        if !bidLow.isEmpty && builtInSystemSecurityOrSelfNames.contains(where: { matchesPolicyToken(bidLow, token: $0) }) {
            return true
        }
        return false
    }

    /// Benson itself, and surely no window of macOS: with a bundle ID, only that counts.
    private nonisolated static func isSelf(appName: String, bundleID: String) -> Bool {
        let bundle = bundleID.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if bundle.isEmpty { return ownNames.contains(normalizedAppBase(appName)) }
        return bundle == Bundle.main.bundleIdentifier?.lowercased() || ownNames.contains { matchesPolicyToken(bundle, token: $0) }
    }

    private nonisolated static func isPrivacyProtected(
        appName: String,
        bundleID: String,
        excludedAppNames: Set<String>
    ) -> Bool {
        if PrivacyAppPolicy.isPrivacyBlocked(appName: appName, bundleID: bundleID, userExcludedApps: excludedAppNames) {
            return true
        }
        let nameBase = normalizedAppBase(appName)
        let bidLow = bundleID.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if !nameBase.isEmpty && builtInSensitiveAppNames.contains(where: { matchesPolicyToken(nameBase, token: $0) }) {
            return true
        }
        if !bidLow.isEmpty && builtInSensitiveAppNames.contains(where: { matchesPolicyToken(bidLow, token: $0) }) {
            return true
        }
        if !nameBase.isEmpty && !excludedAppNames.isEmpty {
            for raw in excludedAppNames {
                let tok = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                if !tok.isEmpty && matchesPolicyToken(nameBase, token: tok) {
                    return true
                }
            }
        }
        return false
    }

    private nonisolated static func matchesHardBlockedCredential(norm: String, rawLow: String) -> Bool {
        hardBlockedCredentialPatterns.contains(where: { norm.contains($0) || rawLow.contains($0) })
    }

    /// Normalize Unicode format (`Cf`) invisibles, quote splitting (`c"u"rl`), backslash escaping (`c\url`),
    /// AppleScript line continuations (`¬\n`), and repeated whitespace so simple obfuscations cannot evade
    /// keyword/credential checks.
    public nonisolated static func normalizeForInspection(_ raw: String) -> String {
        let stripped = stripFormatCharacters(raw)
            .replacingOccurrences(of: "¬\n", with: " ")
            .replacingOccurrences(of: "¬\r", with: " ")
            .replacingOccurrences(of: "\"", with: "")
            .replacingOccurrences(of: "'", with: "")
            .replacingOccurrences(of: "\\", with: "")
            .lowercased()
        return stripped
            .split(whereSeparator: { $0.isWhitespace })
            .joined(separator: " ")
    }

    /// Match `find` ONLY when invoked like a shell command (followed by a path `/`, `.`, `~`, or `-` flag,
    /// or containing `-exec` / `-delete`), so natural English like `"find out why it fails"` is never falsely blocked.
    private nonisolated static func matchesDangerousFindCommand(in text: String) -> Bool {
        let tokens = text.split(whereSeparator: { $0.isWhitespace }).map(String.init)
        guard tokens.count >= 2 else { return false }
        for idx in 0..<(tokens.count - 1) {
            let tok = tokens[idx]
            if tok == "find" || tok.hasSuffix("/find") {
                let next = tokens[idx + 1]
                if next.hasPrefix("/") || next.hasPrefix(".") || next.hasPrefix("~") || next.hasPrefix("-") {
                    return true
                }
                let tail = tokens[(idx + 1)...]
                if tail.contains("-exec") || tail.contains("-execdir") || tail.contains("-delete") {
                    return true
                }
            }
        }
        return false
    }

    private nonisolated static func matchesDangerousShellPattern(norm: String, rawLow: String) -> Bool {
        holdsDangerousWords(norm: norm, rawLow: rawLow) || matchesDangerousFindCommand(in: norm) || matchesDangerousFindCommand(in: rawLow)
    }

    private nonisolated static func holdsDangerousWords(norm: String, rawLow: String) -> Bool {
        dangerousShellSubstringPatterns.contains { norm.contains($0) || rawLow.contains($0) }
            || dangerousShellWordPatterns.contains { containsWholePhrase($0, in: norm) || containsWholePhrase($0, in: rawLow) }
    }

    /// Typing into a terminal. Hard blocks always apply. For an AI agent in front, the user's own dictated words
    /// to a place they asked for go through; other text is checked after web content and for destructive
    /// commands, since an agent can run them. A language prompt gets the same checks. A shell (or a title that
    /// does not say) keeps the shell rules, where sentence punctuation is fine and command chaining is not.
    private nonisolated static func evaluateTerminalInput(
        _ txt: String,
        app: String,
        webTainted: Bool,
        outbound: SafetyOutboundContext
    ) -> SafetyRisk? {
        let trimmed = txt.trimmingCharacters(in: .whitespacesAndNewlines)
        let norm = normalizeForInspection(trimmed)
        let rawLow = trimmed.lowercased()
        let label = "\(app) input"
        if !trimmed.isEmpty && matchesHardBlockedCredential(norm: norm, rawLow: rawLow) {
            return SafetyRisk(
                reason: "Blocked access to Keychain, SSH keys, or Benson security settings",
                summary: "Blocked \(label): \(trimmed.prefix(50))",
                preview: trimmed,
                hardBlocked: true,
                canAlwaysAllow: false
            )
        }
        let program = agentInFront(outbound) ?? TerminalInputPolicy.foregroundProgram(windowTitle: outbound.windowTitle)
        let ownWords = outbound.destinationRequested
            && OutboundSendPolicy.textIsUserDictation(trimmed, dictated: outbound.userDictation)
            || (program.isAssistant || outbound.isAssistant) && outbound.isUserRequestedSend(app: app, toAssistant: true, text: trimmed)
        switch program {
        case .assistant:
            // Typed words wait there until Return, which is when Benson asks. A line break in them may send them at once, and
            // whatever waits there from before.
            guard txt.contains(where: \.isNewline) else { return nil }
            let before = outbound.waitsThere.trimmingCharacters(in: .whitespacesAndNewlines)
            let isBeforeOwn = before.isEmpty || outbound.isUserRequestedSend(app: app, toAssistant: true, text: before)
            return promptRisk([before, trimmed].filter { !$0.isEmpty }.joined(separator: "\n"), to: program, app: app, webTainted: webTainted, outbound: outbound,
                              isOwn: isBeforeOwn && (ownWords || trimmed.isEmpty))
        case .interpreter(let name):
            let what = outbound.sendsNext ? program.sending(in: app) : "Type into \(name)"
            if webTainted && !ownWords {
                return SafetyRisk(
                    reason: "Typing into \(name) after web or message content requires confirmation (prompt-injection guard)",
                    summary: "\(what): \(trimmed.prefix(60))",
                    preview: trimmed,
                    canAlwaysAllow: false,
                    fullPayload: trimmed,
                    ignoresGlobalToggle: true
                )
            }
            if matchesDangerousShellPattern(norm: norm, rawLow: rawLow) {
                return SafetyRisk(
                    reason: "Potentially destructive or privileged request typed into \(name)",
                    summary: "\(what): \(trimmed.prefix(60))",
                    preview: trimmed,
                    canAlwaysAllow: false
                )
            }
            return nil
        case .shell, .unknown:
            if TerminalInputPolicy.onlyStartsProgram(trimmed) { return nil }
            // The card that opened this terminal showed the same line. A dangerous one is still asked about by itself.
            if outbound.typedTextAllowed, !matchesDangerousShellPattern(norm: norm, rawLow: rawLow) { return nil }
            return evaluateShellLikeText(
                txt,
                sourceLabel: label,
                webTainted: webTainted && !ownWords,
                requireReadOnlyAllowlist: false,
                sentencePunctuationIsSafe: true
            )
        }
    }

    /// The AI agent in front in a terminal, also one that is on none of Benson's lists (`AssistantJudge`).
    private nonisolated static func agentInFront(_ outbound: SafetyOutboundContext) -> TerminalInputPolicy.Program? {
        let program = TerminalInputPolicy.foregroundProgram(windowTitle: outbound.windowTitle)
        if program.isAssistant { return program }
        return outbound.isAssistant ? TerminalInputPolicy.unknownProgram(windowTitle: outbound.windowTitle).map { .assistant($0) } : nil
    }

    /// An answer to the agent's own menu ("1", "y") or a command of its own ("/clear"), and no message.
    private nonisolated static func isForTheProgram(_ prompt: String) -> Bool {
        prompt.count == 1 || prompt.hasPrefix("/") && !prompt.contains(where: \.isWhitespace) && !prompt.dropFirst().contains("/")
    }

    /// The question about a prompt that goes to an AI agent in a terminal: a message like any other, and the agent can act on it.
    /// Only a clear yes sends one with a command that deletes or needs special rights.
    /// `isOwn`: the user's own words, or what they asked to have passed on.
    private nonisolated static func promptRisk(
        _ text: String, to agent: TerminalInputPolicy.Program, app: String, webTainted: Bool, outbound: SafetyOutboundContext, isOwn: Bool
    ) -> SafetyRisk? {
        let prompt = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !prompt.isEmpty else { return nil }
        let isHarmless = isOwn || !webTainted && !matchesDangerousShellPattern(norm: normalizeForInspection(prompt), rawLow: prompt.lowercased())
        if isHarmless, !outbound.confirmSends || outbound.userSaidSend || isOwn && outbound.saidToSendAtOnce || isForTheProgram(prompt) { return nil }
        let risk = SafetyRisk(
            reason: "Sends this to an assistant that can act on your Mac.",
            summary: agent.sending(in: app, folder: TerminalInputPolicy.folder(windowTitle: outbound.windowTitle)),
            preview: prompt,
            canAlwaysAllow: false,
            fullPayload: "return|\(prompt)",
            ignoresGlobalToggle: outbound.confirmSends || webTainted,
            message: prompt
        )
        let norm = normalizeForInspection(prompt)
        if destructiveInPrompts.contains(where: { containsWholePhrase($0, in: norm) }) || ["|sh", "| sh", "|bash", "| bash", "|zsh", "| zsh"].contains(where: norm.contains) {
            return sensitive(risk, because: "It asks for something that could change or delete things on your Mac.")
        }
        var asked = careful(risk, outbound: outbound, webTainted: webTainted && !isOwn, isPost: false)
        if isHarmless, !asked.isSensitive { asked.sendsTo = SendPlace.of(agent) }
        return asked
    }

    private nonisolated static func sensitive(_ risk: SafetyRisk, because reason: String) -> SafetyRisk {
        var marked = SafetyRisk(
            reason: reason, summary: risk.summary, preview: risk.preview, targetRect: risk.targetRect, canAlwaysAllow: false,
            fullPayload: risk.fullPayload, ignoresGlobalToggle: risk.ignoresGlobalToggle, message: risk.message, control: risk.control
        )
        marked.isSensitive = true
        return marked
    }

    /// Only a clear yes sends a message that cannot be taken back by its nature, holds something private that the user did not
    /// say, or comes after a page and nobody asked for it.
    private nonisolated static func careful(_ risk: SafetyRisk, outbound: SafetyOutboundContext, webTainted: Bool, isPost: Bool) -> SafetyRisk {
        let text = risk.message ?? ""
        if holdsPrivateDetails(text, said: outbound.userDictation) { return sensitive(risk, because: "It has private details in it, so have a look before it goes.") }
        if isPost { return sensitive(risk, because: "Everyone can read it once it is posted.") }
        if webTainted, !outbound.destinationRequested, !outbound.askedToSend { return sensitive(risk, because: "You didn’t ask for a message to be sent.") }
        return risk
    }

    /// A key, a password, a card number, or a longer number (an account, a code) that the user did not say themselves.
    nonisolated static func holdsPrivateDetails(_ text: String, said: String) -> Bool {
        if PrivacyRedactor.containsSecret(text) { return true }
        let spoken = said.filter(\.isNumber)
        return text.split { !$0.isNumber && !" -".contains($0) }.contains { run in
            let digits = run.filter(\.isNumber)
            return digits.count >= 5 && !spoken.contains(digits)
        }
    }

    private nonisolated static func evaluateShellLikeText(
        _ cmd: String,
        sourceLabel: String,
        webTainted: Bool,
        requireReadOnlyAllowlist: Bool = true,
        sentencePunctuationIsSafe: Bool = false,
        said: String = ""
    ) -> SafetyRisk? {
        let hasNewlineScalar = cmd.unicodeScalars.contains(where: { $0.value == 0x0A || $0.value == 0x0D })
        let trimmed = cmd.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty {
            if !requireReadOnlyAllowlist && hasNewlineScalar {
                return SafetyRisk(
                    reason: "Newline in \(sourceLabel) may execute a buffered command",
                    summary: "Run \(sourceLabel): <newline>",
                    preview: "<newline>",
                    canAlwaysAllow: false
                )
            }
            return nil
        }
        let norm = normalizeForInspection(trimmed)
        let rawLow = trimmed.lowercased()

        if matchesHardBlockedCredential(norm: norm, rawLow: rawLow) {
            return SafetyRisk(
                reason: "Blocked access to Keychain, SSH keys, or Benson security settings",
                summary: "Blocked \(sourceLabel): \(trimmed.prefix(50))",
                preview: trimmed,
                hardBlocked: true,
                canAlwaysAllow: false
            )
        }
        // A command that only looks something up harms nothing, whoever thought of it.
        if requireReadOnlyAllowlist, onlyLooksUp(cmd) || OwnFilesCommand.opensADocument(cmd) || OwnFilesCommand.searches(cmd, forWhatWasSaid: said) { return nil }
        if webTainted {
            return SafetyRisk(
                reason: "Command requested in web-tainted session (prompt-injection guard)",
                summary: "Run \(sourceLabel): \(trimmed.prefix(60))",
                preview: trimmed,
                canAlwaysAllow: false,
                ignoresGlobalToggle: true
            )
        }
        if matchesDangerousShellPattern(norm: norm, rawLow: rawLow) {
            return SafetyRisk(
                reason: "Potentially destructive, privileged, or data-exfiltrating \(sourceLabel)",
                summary: "Run \(sourceLabel): \(trimmed.prefix(60))",
                preview: trimmed,
                canAlwaysAllow: false
            )
        }

        // Block unconfirmed shell metacharacters, newlines (CR/LF), and glob wildcards (inspected via Unicode
        // scalars so CRLF never collapses). Typing into a visible shell only flags what chains, redirects or
        // substitutes commands: a question mark in a sentence runs nothing.
        let hasShellMeta = hasNewlineScalar || (sentencePunctuationIsSafe
            ? TerminalInputPolicy.hasShellControl(trimmed)
            : trimmed.unicodeScalars.contains(where: {
                switch $0.value {
                case 0x7C, 0x3B, 0x26, 0x3E, 0x3C, 0x24, 0x60, 0x2A, 0x3F, 0x28, 0x29: // | ; & > < $ ` * ? ( )
                    return true
                default:
                    return false
                }
            }))
        if hasShellMeta {
            return SafetyRisk(
                reason: "Shell metacharacters in \(sourceLabel) require confirmation",
                summary: "Run \(sourceLabel): \(trimmed.prefix(60))",
                preview: trimmed,
                canAlwaysAllow: false
            )
        }

        if requireReadOnlyAllowlist {
            // Strict read-only allowlist for hidden background `shell` execution
            let firstToken = norm.split(separator: " ").first.map(String.init) ?? ""
            if !silentReadOnlyShellBinaries.contains(firstToken) {
                return SafetyRisk(
                    reason: "Non-read-only \(sourceLabel) command requires confirmation",
                    summary: "Run \(sourceLabel): \(trimmed.prefix(60))",
                    preview: trimmed,
                    canAlwaysAllow: false
                )
            }
        }
        return nil
    }

    /// Whether a risk is put to the user. With confirmations switched off, ordinary risks pass silently, but a
    /// prompt-injection guard is always asked.
    public nonisolated static func shouldAsk(for risk: SafetyRisk, confirmationsEnabled: Bool) -> Bool {
        if risk.hardBlocked { return false }
        return confirmationsEnabled || risk.ignoresGlobalToggle
    }

    /// When true (headless MCP `benson_run` or CLI `--run`), actions requiring interactive confirmation
    /// are denied immediately and recorded here instead of blocking on a GUI prompt.
    public var headlessMode: Bool = false
    public var headlessDeniedConfirmations: [String] = []

    /// Pauses hands-free and waits for "allow" or "deny", said or clicked.
    /// `spokenPrompt` replaces the card's question when it should be said differently.
    public func requestVerbalConfirmation(for risk: SafetyRisk, spokenPrompt: String? = nil) async -> Bool {
        if risk.hardBlocked { return false }
        let state = AppState.shared
        // "Confirm Before Risky Actions" off skips ordinary confirmations, but never a prompt-injection guard.
        guard Self.shouldAsk(for: risk, confirmationsEnabled: state.requireVoiceConfirmation) else { return true }
        if isAlwaysAllowed(risk) {
            state.appendLog("SafetyGate: always allowed (\(risk.summary))")
            return true
        }
        if let read = risk.pageRead, read.isCovered(by: allowedRead) {
            state.appendLog("SafetyGate: reads the page you allowed (\(risk.summary))")
            allowedRead.add(read)
            return true
        }
        var pending = PendingConfirmation(
            summary: risk.summary,
            reason: risk.reason,
            commandPreview: risk.preview,
            targetRect: risk.message == nil ? risk.targetRect : nil,
            canAlwaysAllow: risk.canAlwaysAllow,
            isMessage: risk.message != nil,
            isSensitive: risk.isSensitive,
            plain: risk.plain,
            question: risk.message == nil ? nil : ownQuestion,
            isMinor: risk.isMinor,
            leaves: risk.control.flatMap { DialogConsequencePolicy.leaves($0) || DialogConsequencePolicy.losesWork($0) ? $0 : nil },
            stays: risk.stays,
            sendsTo: risk.sendsTo,
            goes: risk.goes
        )
        pending.onlyOpens = risk.message == nil && !risk.hardBlocked && (risk.site != nil || risk.pageRead != nil)
        // "That's perfect", said about this very message: the model took it as the yes it is.
        if let agreed = agreedMessage, let message = risk.message {
            agreedMessage = nil
            // What the user wrote on the card themselves was not judged then. Only now it may turn out to be sensitive, and then
            // it has its own question.
            let isIt = agreed.edited.map { MessageDraft.isSame(agreed.text, message) && (!risk.isSensitive || $0.wasSensitive) } ?? (agreed.text == message)
            if isIt, agreed.place == risk.summary, Date().timeIntervalSince(agreed.at) < 60 {
                state.appendLog("SafetyGate: sending the message you agreed to")
                // Its card went when they spoke. It comes back for the tick, or nothing would show that the message goes.
                state.showYesTo(pending)
                return true
            }
        }
        let frontApp = NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? ""
        let allowed = allowedChoice
        allowedChoice = nil
        // Read while the card is up, so that the question never waits for it.
        let dialogAround = risk.control == nil ? nil : Task { await Self.dialog(around: risk) }
        if let allowed, let control = risk.control, let dialog = await dialogAround?.value,
           allowed.answers(control, app: frontApp, dialogText: dialog.text) {
            state.appendLog("SafetyGate: \(NSWorkspace.shared.frontmostApplication?.localizedName ?? "the app") asked again about what you allowed (\(allowed.name))")
            return true
        }
        if let allowed, let control = risk.control,
           allowed.goesOn(with: control, app: frontApp, at: risk.targetRect, said: JarvisOrchestrator.shared.ownWordsOfThisTask, dialogText: await dialogAround?.value?.text) {
            state.appendLog("SafetyGate: \"\(control)\" goes on with what you allowed (\(allowed.name))")
            allowedChoice = choice(control: allowed.name, at: risk.targetRect, in: frontApp, covered: allowed.covered + 1)
            return true
        }
        if headlessMode {
            let note = "\(risk.summary) — \(risk.reason)"
            headlessDeniedConfirmations.append(note)
            state.appendLog("SafetyGate (headless): confirmation required, skipped (\(risk.summary))")
            return false
        }
        state.appendLog(Self.eventLogLine("asking to confirm", risk: risk))

        // Flush buffered STT transcript and arm a 350ms guard so stale words from earlier turns
        // can NEVER auto-approve a confirmation prompt.
        WakeAndSTTManager.shared.resetForConfirmation()

        pendingRisk = risk
        wasAnsweredInWords = false
        wasTurnedDown = false
        let asked = Date()
        confirmationStartedAt = asked
        state.phase = .confirming
        state.pendingConfirmation = pending
        if risk.message != nil { ownQuestion = nil }
        SoundCuePlayer.shared.play(.confirm)
        if state.speaksAloud {
            let copy = ConfirmCopy(pending)
            DarianTTSPlayer.shared.speak(spokenPrompt ?? copy.spoken, voice: state.spokenVoice)
        }

        // Wait until the user explicitly confirms or cancels (no countdown timer, no auto-confirm).
        let gate = self
        let approved = await withTaskCancellationHandler {
            await withCheckedContinuation { (cont: CheckedContinuation<Bool, Never>) in
                self.confirmationContinuation?.resume(returning: false)
                self.confirmationContinuation = cont
                self.timeoutTask?.cancel()
                self.timeoutTask = nil
                if Task.isCancelled {
                    self.resolveConfirmation(approved: false)
                }
            }
        } onCancel: {
            Task { @MainActor in
                gate.resolveConfirmation(approved: false)
            }
        }

        let waited = Int(Date().timeIntervalSince(confirmationStartedAt ?? asked))
        state.appendLog("SafetyGate: \(approved ? "allowed" : Task.isCancelled ? "the task ended before there was an answer" : "not allowed") after \(waited) s")
        pendingRisk = nil
        confirmationStartedAt = nil
        activeConfirmationTimeoutSeconds = Self.confirmationTimeoutSeconds
        state.pendingConfirmation = nil
        if approved, let read = risk.pageRead { allowedRead.add(read) }
        if approved, let site = risk.site { JarvisOrchestrator.shared.userAllowed(site: site) }
        // A yes given inside a dialog has answered that dialog; what comes after it is new.
        if approved, let control = risk.control, await dialogAround?.value == nil {
            allowedChoice = choice(control: control, at: risk.targetRect, in: frontApp)
        }
        return approved
    }

    private func choice(control: String, at place: CGRect?, in app: String, covered: Int = 0) -> AllowedChoice {
        let nodes = AccessibilityEngine.shared.cachedNodes().map { (title: $0.title, frame: $0.frame) }
        return AllowedChoice(name: control, app: app, at: Date(), place: place, hadTwin: AllowedChoice.hasTwin(control, at: place, in: nodes), covered: covered)
    }

    /// The dialog a step would answer: around the control it presses, or the one with the keyboard.
    private static func dialog(around risk: SafetyRisk) async -> DialogFacts? {
        let shield = AppState.shared.enablePrivacyShield
        let excluded = shield ? AppState.shared.excludedAppNameSet() : Set<String>()
        let point = risk.targetRect.map { CGPoint(x: $0.midX, y: $0.midY) }
        return await Task.detached(priority: .high) {
            guard let point else {
                return AccessibilityEngine.shared.dialogWithKeyboard(privacyShieldEnabled: shield, excludedAppNames: excluded)
            }
            return AccessibilityEngine.shared.dialog(at: point, privacyShieldEnabled: shield, excludedAppNames: excluded)
                ?? BrowserPageAgent.shared.dialog(at: point)
        }.value
    }

    /// A step changed something: only the very next one can be the app's question about what was allowed. After a press the
    /// same words can be about something else ("Delete note", with the other note open), so an earlier no is not taken for
    /// that one too.
    func noteStep(isPress: Bool = true) {
        allowedChoice?.steps += 1
        if isPress { turnedDown = [] }
    }

    /// The user said something about the message instead of yes or no. It is not sent; the model hears what was said,
    /// and may send exactly this message without a second question when `mayMeanYes`.
    func answerMessage(mayMeanYes: Bool) {
        agreedMessage = nil
        wasAnsweredInWords = true
        // Only a clear yes sends a sensitive message.
        if let risk = pendingRisk, mayMeanYes, !risk.isSensitive { agree(to: risk) }
        resolveConfirmation(approved: false)
    }

    /// The user changed the message on its card and sent that. What is typed there now does not go; exactly these words need no
    /// second question, in the same place.
    func answerEdited(_ text: String) {
        guard let risk = pendingRisk, risk.message != nil else { return }
        wasAnsweredInWords = true
        agreedMessage = (text, risk.summary, Date(), Edited(wasSensitive: risk.isSensitive))
        resolveConfirmation(approved: false)
    }

    /// The user wants something else instead of the step on the card. It is not done, and when the task still comes back to
    /// it, there is a new question.
    func answerWithSomethingElse() {
        wasAnsweredInWords = true
        resolveConfirmation(approved: false)
    }

    /// Asks about a step of the running task. What the user turned down is not asked about again until something else was
    /// pressed. A second no ends the task.
    func askAboutStep(_ risk: SafetyRisk) async -> Bool {
        wasAnsweredInWords = false
        let step = "\(risk.summary)|\(risk.fullPayload ?? risk.preview)"
        guard !turnedDown.contains(step) else {
            AppState.shared.appendLog("SafetyGate: not asked again, you already said no (\(risk.summary))")
            return false
        }
        let allowed = await requestVerbalConfirmation(for: risk)
        if !allowed, !wasAnsweredInWords { turnedDown.insert(step) }
        return allowed
    }

    /// Asks what an app asks. nil when the card went without a yes or a no from the user: that is no answer to the app.
    func askForApp(_ risk: SafetyRisk) async -> Bool? {
        // A yes to a step says nothing about this, nor does this one about the next page of a browser that quits.
        allowedChoice = nil
        let isYes = await requestVerbalConfirmation(for: risk)
        allowedChoice = nil
        return isYes ? true : wasTurnedDown ? false : nil
    }

    /// The user is happy with this message, and it has not gone out yet: exactly this one needs no second question.
    func agree(to risk: SafetyRisk) {
        if let message = risk.message { agreedMessage = (message, risk.summary, Date(), nil) }
    }

    /// The user said something else, or stopped: what they agreed to before no longer counts. While the same task goes on, the
    /// pages it may read stay the same.
    func forgetAgreement(inTask: Bool = false) {
        if !inTask { allowedRead = PageRead() }
        agreedMessage = nil
        allowedChoice = nil
        turnedDown = []
        ownQuestion = nil
    }

    /// The user's own yes or no, which the card shows. When a question ends in another way, its card just goes.
    /// - Parameter with: What a no was given with, for the log.
    public func answer(approved: Bool, with means: String = "") {
        if !approved, confirmationContinuation != nil {
            wasTurnedDown = true
            AppState.shared.showNo()
            if !means.isEmpty { AppState.shared.appendLog("SafetyGate: turned down with \(means)") }
        }
        resolveConfirmation(approved: approved)
    }

    /// "Don't ask again" on the card of a message: this one goes, and the next ones there go without a question.
    func sendUnasked(onlyToday: Bool) {
        guard let place = pendingRisk?.sendsTo else { return }
        sendPermissions.sendUnasked(place, onlyToday: onlyToday)
        resolveConfirmation(approved: true)
    }

    public func resolveConfirmation(approved: Bool, always: Bool = false) {
        // A yes while the message is being changed is about the new words, not about what is typed there.
        if let written = MessageDraft.shared.words, confirmationContinuation != nil {
            let words = written.trimmingCharacters(in: .whitespacesAndNewlines)
            // Emptied: there is nothing to send, and the old words are not wanted either.
            if approved, words.isEmpty { return }
            MessageDraft.shared.words = nil
            if approved, let message = pendingRisk?.message, words != message.trimmingCharacters(in: .whitespacesAndNewlines) {
                if !JarvisOrchestrator.shared.takeEditedMessage(words) { resolveConfirmation(approved: false) }
                return
            }
        }
        timeoutTask?.cancel()
        timeoutTask = nil
        confirmationStartedAt = nil
        DarianTTSPlayer.shared.stop()
        if approved && always, let risk = pendingRisk {
            alwaysAllow(risk)
        }
        pendingRisk = nil
        JarvisOrchestrator.shared.endCardTalk()
        guard let cont = confirmationContinuation else { return }
        confirmationContinuation = nil
        if approved {
            yeses += 1
            AppState.shared.showYes(always: always)
        }
        AppState.shared.pendingConfirmation = nil
        cont.resume(returning: approved)
    }
}

/// `open_url` with something that is no http or https address is a mistake in one step (rule 2.13). The block itself is
/// unchanged: the address never opens and is never rewritten. The model hears what to do instead, and the task goes on.
public enum UnsafeURLRecoveryPolicy {
    public static let correctiveNote = "BLOCKED open_url: only https URLs can be opened. Use open_app with the app's name to open an app, or the site's https:// address to open a website. The blocked URL was not opened."

    public static func isSchemeOnlyBlock(_ risk: SafetyRisk, op: String) -> Bool {
        risk.hardBlocked && op == "open_url" && risk.reason == SafetyGate.nonHTTPSchemeBlockReason
    }
}
