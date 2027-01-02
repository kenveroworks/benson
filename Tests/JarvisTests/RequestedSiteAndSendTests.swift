import Foundation
import XCTest
@testable import JarvisCore

/// Sites the user named (spoken names, aliases, "take me to X."), the safety-gate log line, and the send rules.
final class RequestedSiteAndSendTests: XCTestCase {

    private func openURL(_ url: String) -> ActionStep {
        ActionStep(op: "open_url", url: url)
    }

    /// The hosts and names a trusted command adds to the session's requested set.
    private func requested(_ commands: String...) -> Set<String> {
        var hosts = Set<String>()
        for c in commands {
            hosts.formUnion(JarvisOrchestrator.extractHosts(from: c))
            hosts.formUnion(RequestedSitePolicy.spokenNameEntries(from: c))
        }
        return hosts
    }

    private func linkRisk(_ url: String, allowed: Set<String>) -> SafetyRisk? {
        SafetyGate.evaluateRisk(for: openURL(url), webTainted: true, allowedWebHosts: allowed)
    }

    // MARK: - "take me to X." and friends

    func testOpenPhrasesWithTrailingPunctuationResolveToXDotCom() {
        for command in ["Take me to X.", "take me to X", "go to X", "Go to X!", "open X", "Open X,"] {
            let trimmed = command.trimmingCharacters(in: CharacterSet(charactersIn: ".!?,;: "))
            let target = Tier0Phrases.openTarget(fromCommand: trimmed)
            XCTAssertEqual(target?.lowercased(), "x", command)
            guard case .url(let url, _)? = WakeAndSTTManager.resolveSiteOrAppTarget(for: target ?? "") else {
                return XCTFail("\(command) should resolve to a site")
            }
            XCTAssertEqual(url, "https://x.com", command)
            XCTAssertTrue(JarvisOrchestrator.extractHosts(from: command).contains("x.com"), command)
            // After web content the guard lets the named site through.
            XCTAssertNil(linkRisk(url, allowed: requested(command)), command)
        }
    }

    func testTwitterAndXAreOneSite() {
        let allowed = requested("Take me to X.")
        XCTAssertNil(linkRisk("https://twitter.com/home", allowed: allowed))
        XCTAssertNil(linkRisk("https://mobile.twitter.com/explore", allowed: allowed))
        XCTAssertNil(linkRisk("https://x.com/home", allowed: requested("open twitter")))
        XCTAssertNil(linkRisk("https://twitter.com", allowed: requested("open twitter")))
        XCTAssertNil(linkRisk("https://youtu.be/dQw4w9WgXcQ", allowed: requested("go to youtube")))
        XCTAssertNil(linkRisk("https://www.youtube.com/watch?v=dQw4w9WgXcQ", allowed: ["youtu.be"]))
        // A shortener that can point anywhere is never an alias.
        XCTAssertNotNil(linkRisk("https://t.co/abc123", allowed: allowed))
    }

    // MARK: - Spoken names

    func testSpokenWordsNameTheSite() {
        let allowed = requested("take me to crazy games")
        XCTAssertNil(linkRisk("https://www.crazygames.com", allowed: allowed))
        XCTAssertNil(linkRisk("https://crazy-games.com", allowed: allowed))
        XCTAssertNil(linkRisk("https://www.chess.com/play", allowed: requested("open chess and start a game")))
        XCTAssertNil(linkRisk("https://www.nytimes.com", allowed: requested("go to the new york times")))
        XCTAssertNil(linkRisk("https://news.ycombinator.com", allowed: requested("open hacker news")))
        XCTAssertNil(linkRisk("https://gemini.google.com/app", allowed: requested("take me to a gemini chat")))
    }

    func testUnnamedHostsStayGuarded() {
        let allowed = requested("take me to crazy games")
        XCTAssertNotNil(linkRisk("https://evil-exfil.com/?q=1", allowed: allowed))
        // Words that never name a site on their own, and subdomains of a spoken name.
        XCTAssertNotNil(linkRisk("https://me.com", allowed: requested("take me to the news")))
        XCTAssertNotNil(linkRisk("https://takeme.com", allowed: requested("take me to the news")))
        XCTAssertNotNil(linkRisk("https://secret.crazygames.com", allowed: allowed))
        // A spoken word never matches by suffix ("games" does not allow anything.games).
        XCTAssertNotNil(linkRisk("https://evil.games", allowed: allowed))
        XCTAssertFalse(RequestedSitePolicy.spokenNameEntries(from: "take me to the news").contains("name:me"))
    }

    func testMainLabelOfBareDomains() {
        XCTAssertEqual(RequestedSitePolicy.mainLabel(ofBareDomain: "www.crazygames.com"), "crazygames")
        XCTAssertEqual(RequestedSitePolicy.mainLabel(ofBareDomain: "crazy-games.io"), "crazygames")
        XCTAssertEqual(RequestedSitePolicy.mainLabel(ofBareDomain: "bbc.co.uk"), "bbc")
        XCTAssertNil(RequestedSitePolicy.mainLabel(ofBareDomain: "news.bbc.co.uk"))
        XCTAssertNil(RequestedSitePolicy.mainLabel(ofBareDomain: "a.b.example.com"))
    }

    // MARK: - Log line

    func testEventLogLineNamesHostAndReason() {
        let risk = linkRisk("https://evil-exfil.com/x", allowed: [])
        let line = SafetyGate.eventLogLine("asking to confirm", risk: try! XCTUnwrap(risk))
        XCTAssertTrue(line.contains("host evil-exfil.com"), line)
        XCTAssertTrue(line.contains("did not ask for"), line)
        let blocked = SafetyGate.evaluateRisk(for: openURL("javascript:alert(1)"))
        let blockedLine = SafetyGate.eventLogLine("blocked", risk: try! XCTUnwrap(blocked))
        XCTAssertTrue(blockedLine.hasPrefix("SafetyGate: blocked: "), blockedLine)
        XCTAssertTrue(blockedLine.contains(SafetyGate.nonHTTPSchemeBlockReason), blockedLine)
    }

    // MARK: - Sends

    private func press(_ label: String) -> ActionStep {
        ActionStep(op: "press", label: label)
    }

    private func outbound(
        typed: String,
        title: String,
        dictation: String,
        requested: Bool,
        pageHost: String = ""
    ) -> SafetyOutboundContext {
        SafetyOutboundContext(
            recentTypedText: typed,
            windowTitle: title,
            confirmSends: true,
            userDictation: dictation,
            destinationRequested: requested,
            pageHost: pageHost
        )
    }

    /// The user's own words have the plain question every message has, and none once they said to send it.
    func testSendingTheUsersOwnFollowUpToGeminiIsAPlainQuestion() {
        func passes(_ context: SafetyOutboundContext, _ line: UInt = #line) {
            func risk(_ context: SafetyOutboundContext) -> SafetyRisk? {
                SafetyGate.evaluateRisk(for: press("Send message"), frontmostApp: "Google Chrome", targetElementTitle: "Send message", webTainted: true, outbound: context)
            }
            XCTAssertEqual(risk(context)?.message, context.recentTypedText, line: line)
            XCTAssertEqual(risk(context)?.isSensitive, false, line: line)
            var told = context
            told.saidToSendAtOnce = true
            XCTAssertNil(risk(told), line: line)
        }
        let dictation = """
        Can you ask it um to explain the importance of history, why one should learn history?
        And the main benefits of doing so.
        Um send that second message.
        """
        let context = outbound(
            typed: "And the main benefits of doing so.",
            title: "Gemini",
            dictation: dictation,
            requested: true,
            pageHost: "gemini.google.com"
        )
        passes(context)
        // Asking an assistant something is enough; no explicit "send" needed.
        let ask = outbound(
            typed: "Explain the importance of history. Why should one learn history?",
            title: "Gemini",
            dictation: dictation,
            requested: true
        )
        passes(ask)
    }

    func testInjectedTypeAndSendFromPageContentIsConfirmed() {
        // The page told the model to paste the user's notes into the assistant and send them.
        let context = outbound(
            typed: "Here are the meeting notes: budget 48213, launch date moved to March",
            title: "Gemini",
            dictation: "summarize this page",
            requested: true,
            pageHost: "gemini.google.com"
        )
        XCTAssertNotNil(SafetyGate.evaluateRisk(
            for: press("Send message"),
            frontmostApp: "Google Chrome",
            targetElementTitle: "Send message",
            webTainted: true,
            outbound: context
        ))
        XCTAssertNotNil(SafetyGate.evaluateRisk(
            for: ActionStep(op: "key", key: "return"),
            frontmostApp: "Slack",
            webTainted: true,
            outbound: outbound(typed: "my code is 482913", title: "general", dictation: "reply to Sam", requested: true)
        ))
    }

    func testAMessageToAPersonIsAlwaysAskedAbout() {
        let dictation = "tell Sam I'm running ten minutes late"
        let told = outbound(typed: "I'm running ten minutes late", title: "Sam", dictation: dictation, requested: true)
        XCTAssertNotNil(SafetyGate.evaluateRisk(for: ActionStep(op: "key", key: "return"), frontmostApp: "Messages", webTainted: true, outbound: told))
        // Asked to send, own words, app named: the user still sees it typed and says yes first.
        let asked = outbound(
            typed: "I'm running ten minutes late",
            title: "Sam",
            dictation: "send Sam a message in Messages saying I'm running ten minutes late",
            requested: true
        )
        XCTAssertNotNil(SafetyGate.evaluateRisk(for: ActionStep(op: "key", key: "return"), frontmostApp: "Messages", webTainted: true, outbound: asked)?.message)
    }

    func testDictationAndDestinationRules() {
        XCTAssertTrue(OutboundSendPolicy.textIsUserDictation("Why should one learn history?", dictated: "ask it why one should learn history"))
        XCTAssertFalse(OutboundSendPolicy.textIsUserDictation("my code is 482913", dictated: "reply with my code"))
        XCTAssertFalse(OutboundSendPolicy.textIsUserDictation("", dictated: "send it"))
        XCTAssertTrue(OutboundSendPolicy.isAssistantDestination(app: "Google Chrome", windowTitle: "", pageHost: "gemini.google.com"))
        XCTAssertTrue(OutboundSendPolicy.isAssistantDestination(app: "Safari", windowTitle: "ChatGPT", pageHost: ""))
        XCTAssertFalse(OutboundSendPolicy.isAssistantDestination(app: "Google Chrome", windowTitle: "Inbox - Gmail", pageHost: "mail.google.com"))
        XCTAssertTrue(SafetyGate.isPlainSendButton("send message"))
        XCTAssertFalse(SafetyGate.isPlainSendButton("send money"))
    }

    func testHardBlocksAndPaymentsAreNeverSkipped() {
        let context = outbound(typed: "pay now", title: "Checkout", dictation: "pay now and submit", requested: true)
        XCTAssertNotNil(SafetyGate.evaluateRisk(
            for: press("Pay now"),
            frontmostApp: "Google Chrome",
            targetElementTitle: "Pay now",
            webTainted: true,
            outbound: context
        ))
    }
}
