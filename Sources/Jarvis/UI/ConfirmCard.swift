import SwiftUI

/// The words on the confirmation card: a plain question and what will happen after a yes. `SafetyGate` writes its summaries
/// and reasons for the log; this turns them into words anyone can read. A command or a script is never shown: the card says
/// what it does (`PlainWords`). A reason it does not know is shown as it is, so a new warning is never hidden.
struct ConfirmCopy: Equatable {
    var title: String
    var message: String
    /// The text of a message, or what a dialog says.
    var detail: String
    /// What Benson says out loud. For a message it is always the same question, without any of the words that send it: the
    /// microphone may hear it.
    var spoken: String
    var allow = "Allow"
    var deny = "Deny"
    /// A message that is typed and waits: any answer will do.
    var isMessage: Bool
    /// An ordinary message: Benson just asks, in its own words, and there is no card with Allow and Deny.
    var isLight = false
    /// What can be said instead of a click. "Allow" on its own is easily heard as "hello", so there is a second way.
    var hint = "Say “allow” or “go ahead”, or ask me about it."

    static let messageQuestion = "How does that look?"

    init(_ pending: PendingConfirmation) {
        self.init(summary: pending.summary, reason: pending.reason, preview: pending.commandPreview, isMessage: pending.isMessage,
                  isSensitive: pending.isSensitive, plain: pending.plain, question: pending.question)
        if let goes = pending.leaves, let stays = pending.stays { asks(pending, goes: goes, stays: stays) }
    }

    /// An app's own question, in its own words and with its own buttons. Out loud it is another one: the microphone may hear it, and
    /// the name of a button is an answer.
    private mutating func asks(_ pending: PendingConfirmation, goes: String, stays: String) {
        title = pending.summary.isEmpty ? "Go on?" : Self.curly(pending.summary)
        message = Self.curly(pending.commandPreview)
        detail = ""
        spoken = DialogConsequencePolicy.announcement(in: "\(pending.summary)\n\(pending.commandPreview)")?.acts.contains(.lose) == true
            ? "Something there may get lost. What should I do?" : "An app is asking something. What should I do?"
        guard max(goes.count, stays.count) <= 17 else {
            // They have no room on the buttons.
            message = [message, "“Allow” presses “\(goes)”."].filter { !$0.isEmpty }.joined(separator: "\n")
            return
        }
        (allow, deny) = (goes, stays)
        func said(_ button: String) -> String {
            let name = button.lowercased(), short = DialogConsequencePolicy.withoutPage(name.split(separator: " ").map(String.init))
            return short.isEmpty ? name : short.joined(separator: " ")
        }
        hint = "Say “\(said(goes))” or “\(said(stays))”"
        // It has one line.
        hint += hint.count <= 27 ? ", or ask me about it." : "."
    }

    init(summary: String, reason: String, preview: String, isMessage: Bool = false, isSensitive: Bool = false, plain: PlainWords? = nil, question: String? = nil) {
        let summary = summary.trimmingCharacters(in: .whitespacesAndNewlines)
        let preview = preview.trimmingCharacters(in: .whitespacesAndNewlines)
        self.isMessage = isMessage
        if isMessage {
            let isPost = summary.lowercased().hasPrefix("post")
            // Where it goes. The usual reason says nothing the question does not.
            let place = [" in ", " to "].compactMap { summary.range(of: $0) }.min { $0.lowerBound < $1.lowerBound }.map { String(summary[$0.upperBound...]) } ?? ""
            detail = preview
            spoken = Self.messageQuestion
            isLight = !isSensitive
            if isSensitive {
                title = isPost ? "Post this?" : "Send this?"
                message = [place, Self.explanation(reason)].filter { !$0.isEmpty }.joined(separator: "\n")
            } else {
                title = question ?? Self.messageQuestion
                message = place
                allow = isPost ? "Post" : "Send"
                deny = "Not now"
            }
            return
        }
        let asked = Self.question(summary, hasPreview: !preview.isEmpty, plain: plain)
        title = asked.text
        spoken = asked.text
        // The title says it already, or it is an address, a path or a key.
        detail = asked.showsDetail && !asked.text.contains(preview) && !CommandFacts.looksLikeCode(preview) ? preview : ""
        message = Self.explanation(reason)
        if let plain, !asked.isTool {
            message = plain.explanation(leavingOut: asked.said)
            if message.isEmpty { message = Self.explanation(reason) }
        }
    }

    /// What the model says with a message it is about to send, when that is one short question about it.
    static func ownQuestion(from say: String?) -> String? {
        let text = (say ?? "").split(whereSeparator: \.isWhitespace).joined(separator: " ")
        return text.hasSuffix("?") && text.count <= 120 ? text : nil
    }

    /// The question, whether what is behind it may be shown below it, and which effect the question names already.
    private struct Question {
        var text: String
        var showsDetail = false
        var said: String?
        var isTool = false
    }

    private static func question(_ summary: String, hasPreview: Bool, plain: PlainWords?) -> Question {
        let low = summary.lowercased()
        func rest(_ prefix: String) -> String? {
            guard low.hasPrefix(prefix) else { return nil }
            let tail = summary.dropFirst(prefix.count).trimmingCharacters(in: .whitespaces)
            return tail.isEmpty ? nil : tail
        }
        /// What a command is for in the model's words, else the first thing it does, else a question that promises nothing.
        func doing(_ otherwise: String, before lead: String = "") -> Question {
            if lead.isEmpty, let purpose = plain?.purpose { return Question(text: purpose + "?") }
            guard let first = plain?.effects.first else { return Question(text: otherwise) }
            let words = lead + first
            return Question(text: words.prefix(1).uppercased() + words.dropFirst() + "?", said: first)
        }
        if low == "run applescript action" { return doing("Let \(AssistantName.current) do this on your Mac?") }
        if low == "run browser script" { return doing("Let \(AssistantName.current) work on this page?") }
        if low == "watch screen" { return Question(text: "Keep watching your screen?", showsDetail: true) }
        if low == "schedule a reminder" { return Question(text: "Set this reminder?", showsDetail: true) }
        if low == "search contacts" { return Question(text: "Search your contacts?") }
        if low == "read calendar events" { return Question(text: "Read your calendar?") }
        if hasPreview, low.hasPrefix("run "), !low.hasPrefix("run shortcut"), let colon = summary.firstIndex(of: ":") {
            // "Run Terminal input", "Run in python", or a command that no window shows.
            let place = summary[..<colon].dropFirst("run ".count)
            if let app = place.range(of: " input").map({ place[..<$0.lowerBound] }) { return doing("Run what \(AssistantName.current) types in \(app)?") }
            if place.lowercased().hasPrefix("in ") { return Question(text: "Run what \(AssistantName.current) types in \(place.dropFirst(3))?") }
            return doing("Let \(AssistantName.current) do this on your Mac?")
        }
        if hasPreview, let tail = rest("open "), let end = tail.range(of: " and run:") {
            return doing("Open \(tail[..<end.lowerBound]) and start something there?", before: "open \(tail[..<end.lowerBound]) and ")
        }
        if hasPreview, rest("schedule:") != nil { return Question(text: "Do this later, by itself?", showsDetail: true) }
        if hasPreview, let tail = rest("type into "), let colon = tail.firstIndex(of: ":") {
            return Question(text: "Let \(AssistantName.current) type into \(tail[..<colon])?")
        }
        if hasPreview, let tail = rest("send to "), let colon = tail.firstIndex(of: ":") {
            return Question(text: "Send this to \(tail[..<colon])?", showsDetail: true)
        }
        if let app = rest("press return in ") ?? rest("press enter in ") { return Question(text: "Run what is typed in \(app)?") }
        if low.hasPrefix("press "), let keys = rest("press ").flatMap({ $0.range(of: " in ") != nil ? $0 : nil }), let place = keys.range(of: " in ") {
            let app = keys[place.upperBound...]
            if low.hasPrefix("press cmd+delete in finder") { return Question(text: "Move this to the Trash?") }
            return Question(text: keys[..<place.lowerBound].lowercased().hasSuffix("+v") ? "Paste into \(app)?" : "Run what is typed in \(app)?")
        }
        if let place = rest("send in ") { return Question(text: "Send this in \(place)?", showsDetail: true) }
        if let host = rest("open url on ") ?? rest("open local url ") { return Question(text: "Open \(host)?") }
        if let host = rest("fetch ") { return Question(text: "Read \(host)?") }
        if let file = rest("read ") { return Question(text: "Read “\(file)”?") }
        if let item = rest("menu ") { return Question(text: "Choose \(curly(item))?") }
        if let tail = rest("mcp "), let colon = tail.firstIndex(of: ":") {
            let tool = CommandFacts.spaced(tail[tail.index(after: colon)...].trimmingCharacters(in: .whitespaces))
            return Question(text: "\(plain?.purpose ?? "Use “\(tool)” from \(CommandFacts.spaced(String(tail[..<colon])))")?", showsDetail: true, isTool: true)
        }
        if let name = rest("run shortcut ") { return Question(text: "Run the \(curly(name)) shortcut?") }
        if low == "press cmd+shift+delete" { return Question(text: "Clear or delete everything here?") }
        if low == "press cmd+q" { return Question(text: "Quit this app?") }
        guard let last = summary.last else { return Question(text: "Go ahead?") }
        return Question(text: curly(summary) + ("?!".contains(last) ? "" : "?"), showsDetail: true)
    }

    /// Straight quotes around a name become curly ones.
    private static func curly(_ text: String) -> String {
        var open = false
        return String(text.map { ch -> Character in
            guard ch == "\"" else { return ch }
            open.toggle()
            return open ? "“" : "”"
        })
    }

    /// The more serious a warning, the earlier it is matched.
    private static var explanations: [(match: [String], text: String)] { [
        (["submits a form"], "This sends the form. You may not be able to take it back."),
        (["agrees to a dialog"], "That is what the window says. You may not be able to take it back."),
        (["url data exfiltration"], "This link may carry your information to another site."),
        (["encoded-looking subdomain"], "This link looks suspicious, and you didn’t ask for it."),
        (["unrequested", "did not ask for"], "You didn’t ask for this site. It came up while \(AssistantName.current) was reading a page."),
        (["cookies/storage"], "It can read or send information from this page."),
        (["private-network"], "This address may be on your own network. It came up while \(AssistantName.current) was reading a page."),
        (["after web", "web-tainted", "after viewing", "after reading web", "web or message content"],
         "\(AssistantName.current) was just reading a page or message, so it’s checking that this is really what you want."),
        (["irreversible delete"], "This can’t be undone."),
        (["to trash"], "You can still get it back from the Trash."),
        (["moving or renaming"], "This moves or renames a file on your computer."),
        (["apple shortcut"], "A shortcut can do anything it was built to do."),
        (["mcp tool"], "This uses a tool outside \(AssistantName.current)."),
        (["run later by itself"], "\(AssistantName.current) will run it later without asking again."),
        (["follow-up command"], "When it sees what you described, \(AssistantName.current) will act on it."),
        (["ui action", "menu item"], "This might send, delete or pay for something."),
        (["data-exfiltrating"], "This could delete something, change your computer or send your information elsewhere."),
        (["destructive", "applescript"], "This could delete or change something on your computer."),
        (["metacharacters", "non-read-only", "buffered command"], "This could change something on your computer.")
    ] }

    private static func explanation(_ reason: String) -> String {
        let low = reason.lowercased()
        return explanations.first { $0.match.contains(where: low.contains) }?.text
            ?? reason.trimmingCharacters(in: .whitespacesAndNewlines)
    }
}

/// Small bars that move with the voice: whoever sees them move knows that Benson hears them.
struct VoiceWave: View {
    @ObservedObject private var meter = VoiceMeterState.shared
    @Environment(\.accessibilityReduceMotion) private var isStill

    static let height: CGFloat = 14
    /// How far each bar is behind the voice, and how much of it it shows: the middle one moves first and most.
    private static let small: [(behind: Int, share: CGFloat)] = [(2, 0.55), (1, 0.8), (0, 1), (1, 0.75), (2, 0.5)]
    /// In the bar it stands alone, so it is longer.
    private static let wide: [(behind: Int, share: CGFloat)] = [
        (6, 0.3), (5, 0.45), (4, 0.4), (3, 0.65), (2, 0.55), (1, 0.85), (0, 1), (1, 0.8), (2, 0.6), (3, 0.7), (4, 0.4), (5, 0.45), (6, 0.3)
    ]

    var isWide = false
    private var bars: [(behind: Int, share: CGFloat)] { isWide ? Self.wide : Self.small }

    var body: some View {
        HStack(spacing: 2) {
            ForEach(bars.indices, id: \.self) { index in
                Capsule()
                    .fill(Color(red: 0.23, green: 0.61, blue: 1.0).opacity(meter.level > 0 ? 1 : 0.6))
                    .frame(width: 2.4, height: Self.barHeight(bars[index].share, level: isStill ? 0 : meter.recent[bars[index].behind]))
            }
        }
        .frame(height: Self.height)
        .animation(isStill ? nil : .easeOut(duration: 0.1), value: meter.level)
        .accessibilityHidden(true)
    }

    /// Speech at a desk is a quiet signal, so its square root is drawn.
    static func barHeight(_ share: CGFloat, level: Float) -> CGFloat {
        3 + (height - 3) * min(1, CGFloat(level).squareRoot() * 1.35) * share
    }
}

/// The line on a card that shows it is listening: the wave, and beside it what was said so far. While nobody speaks it
/// says something else. It is one line high either way, so the card never moves under the words.
private struct HeardLine: View {
    let otherwise: String
    var size: CGFloat = 12
    @ObservedObject private var caption = LiveCaptionState.shared

    var body: some View {
        HStack(spacing: 7) {
            VoiceWave()
            if caption.hasText {
                Self.words(caption.confirmedText, caption.uncertainText, size: size)
            } else if !otherwise.isEmpty {
                Self.quiet(otherwise, size: size)
            }
        }
    }

    static func quiet(_ text: String, size: CGFloat) -> some View {
        Text(text)
            .font(.system(size: size))
            .foregroundStyle(.white.opacity(0.55))
            .lineLimit(1)
            .truncationMode(.middle)
    }

    /// The newest words are the ones to see.
    private static func words(_ sure: String, _ unsure: String, size: CGFloat) -> some View {
        (Text(sure).foregroundStyle(.white.opacity(0.92))
            + Text(sure.isEmpty || unsure.isEmpty ? "" : " ")
            + Text(unsure).foregroundStyle(.white.opacity(0.5)))
            .font(.system(size: size, weight: .medium))
            .lineLimit(1)
            .truncationMode(.head)
            .accessibilityLabel("Hearing: \(sure) \(unsure)")
    }
}

/// The card next to the bar when Benson needs a yes: one question, two big buttons. The buttons carry the same
/// words the user can say out loud. "Always allow" is click only, because a misheard word must not become a
/// lasting yes.
struct ConfirmCard: View {
    nonisolated static let width: CGFloat = 340
    /// An ordinary message is a question in the look and the width of Benson's other replies.
    nonisolated static let lightWidth: CGFloat = StatusPillController.compactBarWidth

    nonisolated static func width(for pending: PendingConfirmation) -> CGFloat {
        pending.isMessage && !pending.isSensitive ? lightWidth : width
    }

    let copy: ConfirmCopy
    /// False for the first moment, so a click meant for something else cannot approve it.
    let isReady: Bool
    /// The microphone is on, so an answer can be said. Then the card shows that it is heard, too.
    let canSay: Bool
    var answer: QuestionAnswer = .none
    /// Benson's answer to what the user asked about the card.
    var reply: String?
    let onDeny: () -> Void
    let onAllow: () -> Void
    /// `nil` when the action must be asked about every time.
    let onAlwaysAllow: (() -> Void)?

    /// Benson's blue, a step deeper than the icon so white text on it is easy to read.
    static let blue = Color(red: 0.04, green: 0.43, blue: 0.93)
    static let green = Color(red: 0.13, green: 0.70, blue: 0.36)
    static let red = Color(red: 0.87, green: 0.24, blue: 0.22)
    static let quiet = Color.white.opacity(0.14)
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    private static let shape = RoundedRectangle(cornerRadius: 26, style: .continuous)
    private static let lightShape = RoundedRectangle(cornerRadius: 18, style: .continuous)

    /// How tall the card is for this text.
    @MainActor
    static func height(copy: ConfirmCopy, canSay: Bool, canAlwaysAllow: Bool, reply: String? = nil) -> CGFloat {
        let card = ConfirmCard(copy: copy, isReady: true, canSay: canSay, reply: reply, onDeny: {}, onAllow: {},
                               onAlwaysAllow: canAlwaysAllow ? {} : nil)
        return ceil(NSHostingView(rootView: card).fittingSize.height)
    }

    var body: some View {
        VStack(spacing: 8) {
            if copy.isLight { light } else { card }
            if let reply { below(reply) }
        }
        .opacity(answer.isLeaving ? 0 : 1)
        .scaleEffect(answer.isLeaving && !reduceMotion ? 0.96 : 1, anchor: .top)
        .animation(answer.isLeaving ? .easeIn(duration: QuestionAnswer.leaveSeconds) : nil, value: answer.isLeaving)
        .allowsHitTesting(!answer.isGiven)
    }

    private func below(_ reply: String) -> some View {
        Text(reply)
            .font(.system(size: 13.8, weight: .medium))
            .lineSpacing(2.5)
            .foregroundStyle(.white)
            .lineLimit(7)
            .fixedSize(horizontal: false, vertical: true)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.horizontal, 16)
            .padding(.vertical, 12)
            .frame(width: copy.isLight ? Self.lightWidth : Self.width)
            .background(Self.lightShape.fill(.black).overlay(Self.lightShape.strokeBorder(.white.opacity(0.08), lineWidth: 0.85)))
            .clipShape(Self.lightShape)
            .accessibilityLabel("\(AssistantName.current): \(reply)")
    }

    private func yesButton(isSmall: Bool = false) -> ConfirmCardButton {
        ConfirmCardButton(fill: answer.isYesOnce ? Self.green : Self.blue, isSmall: isSmall, isHeard: answer == .heard,
                          mark: answer.isYesOnce ? .tick : nil, isStill: reduceMotion)
    }

    private func noButton(isSmall: Bool = false) -> ConfirmCardButton {
        ConfirmCardButton(fill: answer.isNo ? Self.red : Self.quiet, isSmall: isSmall, mark: answer.isNo ? .cross : nil, isStill: reduceMotion)
    }

    private var card: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(copy.title)
                .font(.system(size: 17, weight: .semibold))
                .foregroundStyle(.white)
                .lineLimit(4)
                .fixedSize(horizontal: false, vertical: true)
            if !copy.message.isEmpty {
                Text(copy.message)
                    .font(.system(size: 13))
                    .foregroundStyle(.white.opacity(0.68))
                    .lineSpacing(1.5)
                    .lineLimit(5)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(.top, 5)
            }
            if !copy.detail.isEmpty { detail(maxHeight: 104).padding(.top, 14) }
            buttons.padding(.top, 18)
            if canSay { HeardLine(otherwise: copy.isMessage ? "Say “yes”, or tell me what to change." : copy.hint).padding(.top, 13) }
        }
        .padding(20)
        .frame(width: Self.width)
        .background(Self.shape.fill(.black).overlay(Self.shape.strokeBorder(.white.opacity(0.13), lineWidth: 1)))
        .clipShape(Self.shape)
    }

    /// "Does that sound right?" with the message below it. The answer is said; the buttons are there for the mouse.
    private var light: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(copy.title)
                .font(.system(size: 13.8, weight: .medium))
                .lineSpacing(2.5)
                .foregroundStyle(.white)
                .lineLimit(4)
                .fixedSize(horizontal: false, vertical: true)
            if !copy.detail.isEmpty { detail(maxHeight: 168).padding(.top, 9) }
            HStack(spacing: 6) {
                if canSay {
                    HeardLine(otherwise: copy.message, size: 11).help(copy.message)
                } else if !copy.message.isEmpty {
                    HeardLine.quiet(copy.message, size: 11).help(copy.message)
                }
                Spacer(minLength: 4)
                Button(copy.deny, action: onDeny)
                    .buttonStyle(noButton(isSmall: true))
                    .help("Control Option Escape")
                Button(copy.allow, action: onAllow)
                    .buttonStyle(yesButton(isSmall: true))
                    .opacity(isReady ? 1 : 0.6)
                    .help("Control Option Return")
            }
            .animation(.easeOut(duration: 0.12), value: isReady)
            .padding(.top, 10)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 12)
        .frame(width: Self.lightWidth)
        .background(Self.lightShape.fill(.black).overlay(Self.lightShape.strokeBorder(.white.opacity(0.08), lineWidth: 0.85)))
        .clipShape(Self.lightShape)
    }

    private var buttons: some View {
        VStack(spacing: 8) {
            HStack(spacing: 8) {
                Button(copy.deny, action: onDeny)
                    .buttonStyle(noButton())
                    .help("Control Option Escape")
                    .accessibilityLabel(copy.deny)
                Button(copy.allow, action: onAllow)
                    .buttonStyle(yesButton())
                    .opacity(isReady ? 1 : 0.6)
                    .help("Control Option Return")
                    .accessibilityLabel(copy.allow == "Allow" && !copy.isMessage ? "Allow once" : copy.allow)
            }
            if let onAlwaysAllow {
                Button("Always allow", action: onAlwaysAllow)
                    .buttonStyle(ConfirmCardButton(
                        fill: answer.isYesAlways ? Self.green : Self.quiet, mark: answer.isYesAlways ? .tick : nil, isStill: reduceMotion
                    ))
                    .opacity(isReady ? 1 : 0.6)
                    .help("\(AssistantName.current) won’t ask about this again. Change it in Settings, under Privacy & Safety.")
                    .accessibilityLabel("Always allow. \(AssistantName.current) will not ask about this again.")
            }
        }
        .animation(.easeOut(duration: 0.12), value: isReady)
    }

    /// A long message scrolls, so nothing in it is ever cut off unseen.
    @ViewBuilder
    private func detail(maxHeight: CGFloat) -> some View {
        let text = Text(copy.detail)
            .font(.system(size: 13))
            .foregroundStyle(.white.opacity(0.92))
            .lineSpacing(2)
            .frame(maxWidth: .infinity, alignment: .leading)
            .fixedSize(horizontal: false, vertical: true)
            .padding(.horizontal, copy.isLight ? 11 : 13)
            .padding(.vertical, copy.isLight ? 9 : 11)
        ViewThatFits(in: .vertical) {
            text
            ScrollView { text }
        }
        .frame(maxHeight: maxHeight)
        .fixedSize(horizontal: false, vertical: true)
        .background(.white.opacity(0.09), in: RoundedRectangle(cornerRadius: 13, style: .continuous))
        .accessibilityLabel(copy.detail)
    }
}

struct ConfirmCardButton: ButtonStyle {
    enum Mark { case tick, cross }

    let fill: Color
    var isSmall = false
    /// Pressed in: a yes was heard and is being checked.
    var isHeard = false
    /// Drawn in place of the words once this button is the answer.
    var mark: Mark?
    /// Nothing moves, for people who set macOS to that.
    var isStill = false

    private var isMarked: Bool { mark != nil }

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: isSmall ? 12 : 14, weight: .semibold))
            .foregroundStyle(.white)
            .lineLimit(1)
            .opacity(isMarked ? 0 : 1)
            .overlay { drawing(.tick) }
            .overlay { drawing(.cross) }
            .padding(.horizontal, isSmall ? 11 : 0)
            .frame(maxWidth: isSmall ? nil : .infinity)
            .frame(height: isSmall ? 26 : 38)
            .background(fill, in: Capsule())
            .contentShape(Capsule())
            .fixedSize(horizontal: isSmall, vertical: false)
            .brightness(configuration.isPressed ? -0.12 : isHeard ? 0.1 : 0)
            .animation(isMarked || isHeard ? .easeOut(duration: 0.06) : nil, value: isMarked)
            .scaleEffect((isHeard || configuration.isPressed) && !isMarked && !isStill ? 0.95 : 1)
            // Let go again with a small bounce.
            .animation(isMarked ? .spring(response: 0.22, dampingFraction: 0.5) : .easeOut(duration: 0.08), value: isHeard || isMarked || configuration.isPressed)
    }

    private func drawing(_ drawn: Mark) -> some View {
        let isShown = mark == drawn
        return (drawn == .tick ? AnyShape(Tick()) : AnyShape(Cross()))
            .trim(from: 0, to: isShown ? 1 : 0)
            .stroke(.white, style: StrokeStyle(lineWidth: isSmall ? 2.2 : 2.8, lineCap: .round, lineJoin: .round))
            .frame(width: isSmall ? (drawn == .tick ? 12 : 9) : drawn == .tick ? 16 : 12, height: isSmall ? 9 : 12)
            .opacity(isShown ? 1 : 0)
            .animation(isShown && !isStill ? .easeOut(duration: 0.16) : nil, value: isShown)
    }
}

/// The same green tick where there is no button to turn green.
struct TickBadge: View {
    let isTicked: Bool
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        Tick()
            .trim(from: 0, to: isTicked ? 1 : 0)
            .stroke(.white, style: StrokeStyle(lineWidth: 2.2, lineCap: .round, lineJoin: .round))
            .frame(width: 12, height: 9)
            .animation(isTicked && !reduceMotion ? .easeOut(duration: 0.18).delay(0.03) : nil, value: isTicked)
            .frame(width: 44, height: 24)
            .background(ConfirmCard.green, in: Capsule())
            .scaleEffect(isTicked || reduceMotion ? 1 : 0.8)
            .opacity(isTicked ? 1 : 0)
            .animation(isTicked && !reduceMotion ? .spring(response: 0.22, dampingFraction: 0.5) : nil, value: isTicked)
            .accessibilityHidden(true)
    }
}

/// A tick, drawn from its short end.
private struct Tick: Shape {
    func path(in rect: CGRect) -> Path {
        Path { p in
            p.move(to: CGPoint(x: rect.minX, y: rect.minY + rect.height * 0.55))
            p.addLine(to: CGPoint(x: rect.minX + rect.width * 0.36, y: rect.maxY))
            p.addLine(to: CGPoint(x: rect.maxX, y: rect.minY))
        }
    }
}

/// One stroke after the other.
private struct Cross: Shape {
    func path(in rect: CGRect) -> Path {
        Path { p in
            p.move(to: CGPoint(x: rect.minX, y: rect.minY))
            p.addLine(to: CGPoint(x: rect.maxX, y: rect.maxY))
            p.move(to: CGPoint(x: rect.maxX, y: rect.minY))
            p.addLine(to: CGPoint(x: rect.minX, y: rect.maxY))
        }
    }
}
