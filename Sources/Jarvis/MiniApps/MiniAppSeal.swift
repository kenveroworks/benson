import Foundation
import Network
import WebKit

/// What keeps a mini app to itself. The AI wrote its code, so nothing in it is trusted: it can draw, calculate and keep its
/// own notes, and that is all. It can't load or send anything, open a page or a file, or reach Benson, the Mac or another
/// app. Every way out is closed twice, by what the page may do and by where its requests could go.
@MainActor
enum MiniAppSeal {
    /// The first thing in every page, before anything of the app's own. A page can add rules to these but take none away.
    static let policy = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data: blob:; font-src data:; "
        + "media-src data: blob:; connect-src 'none'; frame-src 'none'; child-src 'none'; worker-src 'none'; form-action 'none'; base-uri 'none'"

    /// - Parameter runsText: a page that is only tried out may also run a text as code (`aloud`). It reaches nothing more with that.
    static func sealed(_ html: String, runsText: Bool = false) -> String {
        let policy = runsText ? policy.replacingOccurrences(of: "script-src 'unsafe-inline'", with: "script-src 'unsafe-inline' 'unsafe-eval'") : policy
        // The second line keeps it from looking up addresses, which the policy does not cover. Once off, a page can't turn it on.
        return "<!doctype html><meta charset=\"utf-8\"><meta http-equiv=\"x-dns-prefetch-control\" content=\"off\"><meta http-equiv=\"Content-Security-Policy\" content=\"\(policy)\">" + html
    }

    /// Blocks every load but pictures, fonts and sounds that are part of the page itself.
    private static let rules = """
    [{"trigger":{"url-filter":".*"},"action":{"type":"block"}},
     {"trigger":{"url-filter":"^data:"},"action":{"type":"ignore-previous-rules"}},
     {"trigger":{"url-filter":"^blob:"},"action":{"type":"ignore-previous-rules"}},
     {"trigger":{"url-filter":"^about:"},"action":{"type":"ignore-previous-rules"}}]
    """

    /// Calls between browsers go around all of the above, so there are none. Frozen, so that the app can't bring them back.
    private static let noCalls = """
    for (const name of ["RTCPeerConnection", "webkitRTCPeerConnection", "RTCDataChannel", "WebTransport", "WebSocket", "EventSource", "Worker", "SharedWorker"]) {
      try { Object.defineProperty(window, name, { value: undefined, writable: false, configurable: false }); } catch (e) {}
    }
    """

    /// Keeps the first errors of the page's code. Set before anything of the page's own, so that it hears its very first line.
    private static let listening = """
    (() => {
      const slips = [], add = text => { if (slips.length < 5) slips.push(String(text).slice(0, 300)); };
      addEventListener("error", e => { if (e.message && !e.message.startsWith("ResizeObserver loop")) add(e.message + " (line " + e.lineno + ")"); });
      addEventListener("unhandledrejection", e => add(e.reason));
      Object.defineProperty(window, "bensonSlips", { value: () => slips.join("\\n") });
    })();
    """

    /// The same page with its code run by a script that catches what stops it. WebKit does not say the words of an error in a
    /// page that belongs to no site, only that there was one, and nobody can put that right.
    static func aloud(_ html: String) -> String {
        html.replacingOccurrences(of: #"<script(?=[\s>])"#, with: "<script type=\"text/plain\"", options: [.regularExpression, .caseInsensitive]) + """
        <script>(() => {
          const code = [...document.querySelectorAll("script[type='text/plain']")].map(s => s.textContent).join("\\n;\\n"), lines = code.split("\\n");
          let told = "";
          const say = e => { const line = lines[e?.line - 1]?.trim(); told ||= String(e) + (line ? " In this line: " + line.slice(0, 200) : ""); };
          const heard = f => typeof f === "function" ? function (...all) { try { return f.apply(this, all); } catch (e) { say(e); throw e; } } : f;
          const listen = EventTarget.prototype.addEventListener;
          EventTarget.prototype.addEventListener = function (kind, f, how) { return listen.call(this, kind, heard(f), how); };
          for (const name of ["setTimeout", "setInterval", "requestAnimationFrame"]) { const own = window[name]; window[name] = (f, ...rest) => own(heard(f), ...rest); }
          try { (0, eval)(code); } catch (e) { say(e); }
          Object.defineProperty(window, "bensonWords", { value: () => told || "An error without words. Perhaps a script runs before the part of the page that it looks for is there." });
        })()</script>
        """
    }

    static let endless = "The page does not answer: something in its code never ends."

    /// What stops the code of a page, tried out of sight, or nil when it runs. Nothing it saves is kept.
    static func slips(in html: String, saved: String? = nil) async -> String? {
        guard let configuration = await configuration(saved: saved) else { return nil }
        guard let told = await tried(html, configuration, "bensonSlips()") else { return endless }
        guard told.hasPrefix("Script error"), let again = await self.configuration(saved: saved) else { return told.isEmpty ? nil : told }
        return await tried(aloud(html), again, "bensonWords()", runsText: true) ?? told
    }

    /// Nil when the page never answers. What it runs in is ended then: letting go of it is not enough while it is busy.
    private static func tried(_ html: String, _ configuration: WKWebViewConfiguration, _ question: String, runsText: Bool = false) async -> String? {
        let view = WKWebView(frame: NSRect(x: 0, y: 0, width: 480, height: 640), configuration: configuration), seal = MiniAppGuard()
        await seal.load(html, in: view, runsText: runsText)
        try? await Task.sleep(for: .milliseconds(300))
        let told: String? = await answer(of: view, to: question)
        view.stopLoading()
        if told == nil { end(view) }
        return told
    }

    private static func end(_ view: WKWebView) {
        let kill = Selector(("_killWebContentProcess"))
        if view.responds(to: kill) { view.perform(kill) }
    }

    /// A page whose code never ends gives no answer, so nobody waits longer than `longest`.
    static func answer<T: Sendable>(of view: WKWebView, to script: String, longest: Duration = .seconds(3)) async -> T? {
        let answer = Answer<T>()
        let limit = Task {
            try? await Task.sleep(for: longest)
            answer.give(nil)
        }
        defer { limit.cancel() }
        return await withCheckedContinuation { continuation in
            answer.waiting = continuation
            view.evaluateJavaScript(script) { result, _ in answer.give(result as? T) }
        }
    }

    @MainActor
    private final class Answer<T: Sendable> {
        var waiting: CheckedContinuation<T?, Never>?

        func give(_ value: T?) {
            waiting?.resume(returning: value)
            waiting = nil
        }
    }

    static let saveMessage = "save"

    /// The one thing the page can say to Benson: a text to remember for it.
    private static func memory(_ saved: String?) -> String {
        let json = (try? JSONEncoder().encode(saved)).map { String(decoding: $0, as: UTF8.self) } ?? "null"
        return """
        (() => {
          const port = window.webkit?.messageHandlers?.\(saveMessage);
          Object.defineProperty(window, "benson", { value: Object.freeze({ saved: \(json), save: text => { port?.postMessage(String(text)); } }) });
        })();
        """
    }

    /// Nil when a part of the seal can't be set up: then there is no app rather than an open one.
    static func configuration(saved: String? = nil) async -> WKWebViewConfiguration? {
        guard let blocked = try? await WKContentRuleListStore.default().compileContentRuleList(forIdentifier: "benson-mini-app", encodedContentRuleList: rules)
        else { return nil }
        let configuration = WKWebViewConfiguration()
        let store = WKWebsiteDataStore.nonPersistent()
        // Whatever would still ask the network for something asks a port where nobody answers.
        store.proxyConfigurations = [ProxyConfiguration(httpCONNECTProxy: .hostPort(host: "127.0.0.1", port: 9))]
        configuration.websiteDataStore = store
        configuration.userContentController.add(blocked)
        configuration.userContentController.addUserScript(WKUserScript(source: noCalls, injectionTime: .atDocumentStart, forMainFrameOnly: false))
        configuration.userContentController.addUserScript(WKUserScript(source: listening, injectionTime: .atDocumentStart, forMainFrameOnly: true))
        configuration.userContentController.addUserScript(WKUserScript(source: memory(saved), injectionTime: .atDocumentStart, forMainFrameOnly: true))
        configuration.preferences.javaScriptCanOpenWindowsAutomatically = false
        configuration.preferences.isElementFullscreenEnabled = false
        configuration.allowsAirPlayForMediaPlayback = false
        let calls = Selector(("_setPeerConnectionEnabled:"))
        if configuration.preferences.responds(to: calls) { configuration.preferences.setValue(false, forKey: "peerConnectionEnabled") }
        return configuration
    }
}

/// Lets the page itself in and nothing after it: no link, no form, no download, no window, no camera or microphone.
@MainActor
final class MiniAppGuard: NSObject, WKNavigationDelegate, WKUIDelegate {
    private var hasLoaded = false
    private(set) var refused = 0

    private var isReady: CheckedContinuation<Void, Never>?

    /// Returns when the page is there, or after `longest` if it never gets done.
    func load(_ html: String, in view: WKWebView, runsText: Bool = false, longest: Duration = .seconds(5)) async {
        view.navigationDelegate = self
        view.uiDelegate = self
        hasLoaded = false
        let limit = Task { [weak self] in
            try? await Task.sleep(for: longest)
            self?.finish()
        }
        await withCheckedContinuation { continuation in
            isReady = continuation
            view.loadHTMLString(MiniAppSeal.sealed(html, runsText: runsText), baseURL: nil)
        }
        limit.cancel()
    }

    private func finish() {
        isReady?.resume()
        isReady = nil
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) { finish() }
    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: any Error) { finish() }
    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: any Error) { finish() }
    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) { finish() }

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction) async -> WKNavigationActionPolicy {
        guard !hasLoaded, !action.shouldPerformDownload, action.targetFrame?.isMainFrame == true, action.request.url?.absoluteString == "about:blank" else {
            refused += 1
            return .cancel
        }
        hasLoaded = true
        return .allow
    }

    func webView(_ webView: WKWebView, decidePolicyFor response: WKNavigationResponse) async -> WKNavigationResponsePolicy {
        response.canShowMIMEType ? .allow : .cancel
    }

    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration, for action: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        refused += 1
        return nil
    }

    func webView(_ webView: WKWebView, decideMediaCapturePermissionsFor origin: WKSecurityOrigin, initiatedBy frame: WKFrameInfo, type: WKMediaCaptureType) async -> WKPermissionDecision { .deny }
}
