import AppKit
import BrowserBridgeKit
import WebKit

/// The browser that Benson has to itself. It keeps its own cookies, apart from the user's browser: it is signed in only
/// where the user signed in here, so a page that tricks the AI finds nothing of theirs. Pages are read and pressed by the
/// page agent of the browser extension (`page-agent.js`), out of the page's own reach, and never with the user's mouse.
@MainActor
final class ErrandPage: NSObject, WKNavigationDelegate, WKUIDelegate {
    /// A page is laid out for this size, however small it is shown.
    static let size = NSSize(width: 1180, height: 780)
    private static let world = WKContentWorld.world(name: "benson")
    /// Its cookies, on disk.
    static let storeID = UUID(uuidString: "6E1B6E0C-6B1C-4C0B-9A53-0B9C8D1E7F20")!

    enum Refusal: Error, Equatable {
        case said(String)
        var text: String { if case .said(let text) = self { return text } else { return "" } }
    }

    /// The agent answers the browser extension's messages. Here it gets them straight from Benson. `enter` is the Return key in
    /// the field that has the cursor, and `sends` says beforehand what that would press.
    private static let shim = """
    globalThis.chrome = { runtime: { id: "benson", onMessage: { addListener: f => { globalThis.__bensonListener = f; }, removeListener: () => {} } } };
    globalThis.__bensonField = () => { let el = document.activeElement; while (el?.shadowRoot?.activeElement) el = el.shadowRoot.activeElement; return el; };
    globalThis.__bensonButton = form => [...Object.getOwnPropertyDescriptor(HTMLFormElement.prototype, "elements").get.call(form)].find(b => !b.disabled && (b.type === "submit" || b.type === "image"));
    globalThis.__bensonEnter = () => {
      const el = globalThis.__bensonField();
      if (!el) return;
      const key = type => el.dispatchEvent(new KeyboardEvent(type, { key: "Enter", code: "Enter", keyCode: 13, which: 13, bubbles: true, cancelable: true, composed: true }));
      const goesOn = key("keydown") && key("keypress");
      if (goesOn && el.form && el.localName === "input") { const b = globalThis.__bensonButton(el.form); if (b) b.click(); else el.form.requestSubmit(); }
      key("keyup");
    };
    // What a press would send, read from the page and not from the words on a button.
    (() => {
      const attr = (el, name) => (el ? Element.prototype.getAttribute.call(el, name) : null) ?? "", role = el => attr(el, "role").trim().split(" ")[0].toLowerCase();
      // A field that is called "action" or "elements" hides what its form has under that name.
      const own = (type, name, el) => Object.getOwnPropertyDescriptor(type.prototype, name).get.call(el);
      const up = (el, is) => { for (let n = el; n; n = own(Node, "parentElement", n) ?? Node.prototype.getRootNode.call(n).host) if (is(n)) return n; return null; };
      const editable = '[contenteditable]:not([contenteditable="false"])', isField = el => ["input", "textarea"].includes(el.localName);
      const fields = form => [
        ...[...own(HTMLFormElement, "elements", form)].filter(el => el.localName === "input" ? !["hidden", "button", "submit", "reset", "image"].includes(el.type) : ["select", "textarea"].includes(el.localName) || el.localName.includes("-")),
        ...Element.prototype.querySelectorAll.call(form, editable)];
      // What stands in a field, unless the page put it there and it says nothing, such as "1" for how many.
      const textOf = (el, isTyped) => {
        if (!isTyped && (el.disabled || el.readOnly || !el.getClientRects().length)) return "";
        if (el.type === "password") return el.value ? "a password" : "";
        if (el.type === "file") return el.files?.[0]?.name ?? "";
        if (["checkbox", "radio", "range", "color"].includes(el.type)) return "";
        const text = String((isField(el) ? el.value : el.isContentEditable ? el.innerText : "") ?? "").trim();
        return isTyped || !isField(el) || el.value !== el.defaultValue || [...text].some(c => c.toLowerCase() !== c.toUpperCase() || c.codePointAt(0) > 591) ? text : "";
      };
      const goesTo = (form, button) => {
        const to = (button && attr(button, "formaction")) || attr(form, "action");
        try { const url = new URL(to, own(Node, "baseURI", form)); return !to || url.protocol === "javascript:" ? "" : url.href; } catch { return ""; }
      };
      // What becomes part of an address looks something up. A form that posts, or that only a script reads, can be a message.
      const isAddress = (form, button) => {
        const how = ((button && attr(button, "formmethod")) || attr(form, "method")).toLowerCase();
        return how === "get" || (!how && !!goesTo(form, button) && !attr(form, "action").startsWith("#"));
      };
      // For an e-mail address, a phone number, a name, a postal address, a card or a password, as the page says itself.
      const isAboutSomebody = el => attr(el, "autocomplete").toLowerCase().split(" ").some(one => /^(email|tel|name|given|additional|family|honorific|nick|user|organization|street|address|postal|country|cc-|bday|sex|impp|current-|new-|one-time|shipping|billing)/.test(one));
      const lines = ["text", "search", "number", "date", "month", "week", "time", "datetime-local", "checkbox", "radio", "range"];
      // One word or a whole flight: lines, lists and boxes to tick, and nothing about somebody.
      const looksUp = (form, button) => {
        const all = fields(form);
        return isAddress(form, button) && all.length > 0 && all.every(el => (el.localName === "select" || (el.localName === "input" && lines.includes(el.type))) && !isAboutSomebody(el) && !textOf(el, true).includes("@"));
      };
      const isSearchPart = el => el.localName === "search" || role(el) === "search", inSearch = el => !!up(el, isSearchPart);
      const isSearch = el => el.type === "search" || role(el) === "searchbox" || inSearch(el);
      const searches = (el, button) => isSearch(el) || (isField(el) && !!el.form && looksUp(el.form, button));
      const isOneOfSeveral = el => !isSearch(el) && isField(el) && !!el.form && fields(el.form).length > 1;
      const isSubmit = el => ["submit", "image"].includes(el?.type);
      // One form can stand around a whole page, with a search box at the top and the order at the end. So a press only looks
      // something up when it comes from a part for searching, or when its form is nothing but that: no such part in it, which the
      // press would be outside of, no other field or button and no link.
      const isOnlyToSearch = (form, from) => inSearch(from) || (fields(form).every(isSearch)
        && ![...Element.prototype.querySelectorAll.call(form, "a[href], search, [role]")].some(el => el.localName === "a" || isSearchPart(el))
        && [...own(HTMLFormElement, "elements", form), ...Element.prototype.querySelectorAll.call(form, "input[type=image]")].filter(isSubmit).length < 2);
      // Tells one form that posts from another, so that a yes for its button can hold for the next press. The names of its fields do,
      // or where it goes when they say too little. Nothing for one that only a script reads: that can be another each time.
      const whichForm = (form, button) => {
        if ((attr(button, "formmethod") || attr(form, "method")).toLowerCase() !== "post") return "";
        const names = fields(form).map(el => attr(el, "name")), isTold = names.length > 0 && names.every(name => name);
        return JSON.stringify([attr(button, "name"), names, isTold ? [] : [goesTo(form, button) || location.href.split("#")[0], attr(button, "value")]]);
      };
      const textIn = all => all.map(([, text]) => text).join(", ").slice(0, 20000);
      // `from`: what is pressed, or the field with the cursor when the form has no button.
      const says = (label, all, search, form, button, from) => ({
        label, text: textIn(all), sends: true, search, several: search && all.some(([one]) => isOneOfSeveral(one)), to: form ? goesTo(form, button) : "",
        posts: !!form && !isAddress(form, button) && !(search && isOnlyToSearch(form, from)), form: form ? whichForm(form, button) : "", others: "", searched: []
      });

      // Return in the field that has the cursor.
      globalThis.__bensonSends = () => {
        const el = globalThis.__bensonField(), form = (el && isField(el) && el.form) || null, button = form && globalThis.__bensonButton(form);
        const all = (form ? fields(form) : el ? [el] : []).map(one => [one, textOf(one, one === el)]).filter(([, text]) => text);
        const about = all.length ? all.map(([one]) => one) : el ? [el] : [];
        return says((button?.innerText || button?.value || button?.ariaLabel || button?.title || "").trim().slice(0, 120), all, about.length > 0 && about.every(one => searches(one, button)), form, button, button ?? el);
      };

      // A press on a control. `typed`: what the task has typed on this page, as pairs of a control and the text.
      const isButton = el => el.localName === "button" || (el.localName === "input" && ["submit", "image", "button", "reset"].includes(el.type));
      // A press on a label is one on its control.
      const buttonOf = el => isButton(el) ? el : el.localName === "label" && el.control && isButton(el.control) ? el.control : null;
      const opens = el => (role(el) !== "button" && ["input", "select", "textarea", "option", "label", "li", "td", "tr"].includes(el.localName) && !isButton(el)) || el.localName === "summary"
        || ["option", "menuitem", "menuitemcheckbox", "menuitemradio", "tab", "treeitem", "gridcell", "switch", "checkbox", "radio", "combobox", "slider", "spinbutton", "textbox", "searchbox"].includes(role(el))
        || ["aria-expanded", "aria-pressed", "aria-selected", "popovertarget", "commandfor"].some(name => attr(el, name)) || !["", "false"].includes(attr(el, "aria-haspopup"))
        || !!up(el, n => ["listbox", "menu", "menubar", "tablist", "tree", "grid", "radiogroup"].includes(role(n)));
      const isLink = el => el.localName === "a" && role(el) !== "button" && ["http:", "https:"].includes(el.protocol) && !attr(el, "href").startsWith("#") && !attr(el, "onclick");
      globalThis.__bensonPress = (id, docId, typed) => {
        const find = one => { try { return globalThis.__bensonPageAgent.resolve({ id: one, docId }); } catch { return null; } };
        const el = find(id), nothing = { ...says("", [], false), sends: false };
        // The press itself says that it is gone.
        if (!el) return nothing;
        const pressed = up(el, buttonOf), button = pressed ? buttonOf(pressed) : Element.prototype.querySelector.call(el, "button, input[type=submit], input[type=image]"), form = (isSubmit(button) && button.form) || null;
        if (!form && (button?.type === "reset" || isLink(el) || opens(button ?? el))) return nothing;
        // What was typed waits until its field is empty. When the field is gone, the page may still have it.
        const fieldOf = one => { const at = find(one); return at && (isField(at) || at.isContentEditable ? at : Element.prototype.querySelector.call(at, "input, textarea, " + editable)); };
        const waits = typed.map(([one, text]) => ({ id: one, one: fieldOf(one), text })).map(w => ({ ...w, text: w.one ? textOf(w.one, true) : w.text })).filter(w => w.text);
        const formOf = one => (isField(one) && one.form) || up(one, n => n.localName === "form");
        // A plain button is for the form that it stands in, for all that stands in none, and for a step that is hidden since.
        const around = form || formOf(button ?? el), isIts = one => !one || !around || !formOf(one) || formOf(one) === around || (!form && !one.getClientRects().length);
        const there = form ? fields(form) : [...document.querySelectorAll("textarea, " + editable)];
        const every = there.map(one => [one, textOf(one, waits.some(w => w.one === one))]).filter(([, text]) => text);
        every.push(...waits.filter(w => !there.includes(w.one)).map(w => [w.one, w.text]));
        const all = every.filter(([one]) => isIts(one)), others = form ? [] : every.filter(([one]) => !isIts(one) && (!searches(one) || isOneOfSeveral(one)));
        // A script reads the fields when the button is a plain one, so then only what is said to be a search is one.
        const search = all.length > 0 && all.every(([one]) => one && searches(one, form && button) && (form || !isOneOfSeveral(one)));
        return {
          ...says("", all, search, form, button, button), sends: all.length > 0, others: textIn(others),
          searched: search ? waits.filter(w => all.some(([one]) => one === w.one)).map(w => w.id) : []
        };
      };
    })();
    """

    /// Return goes to whatever has the cursor. So the page is first asked whether it is still the one that was typed in.
    private static let inThatPage = "if (globalThis.__bensonPageAgent?.docId !== read) return \"another page\";"
    static let notThere = "the page went elsewhere, so nothing was done"

    /// Its `url` is where it is, or where it is going: WebKit gives the new address before the new page is there, and gives it for
    /// good when a load is stopped before it has begun. So `stopLoading` is only for a page that nobody reads any more.
    let view: WKWebView
    /// Nil when Benson may go there, else why not.
    private let refusal: @MainActor (URL) -> String?
    /// What happened to the page on its own since the last look.
    private(set) var events: [String] = []
    private var lastText = ""
    /// The host of the page that was read last. Nothing is typed or pressed while the address says another.
    private var readHost = ""
    /// The page that is there.
    private(set) var shown: URL?
    /// Tells where the page is each time it goes somewhere else.
    var wentTo: (@MainActor (URL) -> Void)?
    /// What the page was asked and has not answered yet.
    private var open: [UUID: CheckedContinuation<String?, any Error>] = [:]
    /// Tests show a page of their own here, so that nothing is fetched.
    var fetch: @MainActor (WKWebView, URL) -> Void = { $0.load(URLRequest(url: $1, timeoutInterval: 25)) }

    /// The page went elsewhere before it had answered.
    struct Gone: Error {}

    static func agent(in bundle: Bundle = .main) -> String? {
        bundle.url(forResource: "page-agent", withExtension: "js").flatMap { try? String(contentsOf: $0, encoding: .utf8) }
    }

    init(agent: String, store: WKWebsiteDataStore, refusal: @escaping @MainActor (URL) -> String?) {
        self.refusal = refusal
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = store
        // Pages give an app's web view a poorer version. This is the same engine as Safari.
        configuration.applicationNameForUserAgent = "Version/18.6 Safari/605.1.15"
        configuration.mediaTypesRequiringUserActionForPlayback = .all
        // It works while nobody looks at it.
        configuration.preferences.inactiveSchedulingPolicy = .none
        configuration.userContentController.addUserScript(
            WKUserScript(source: Self.shim + "\n" + agent, injectionTime: .atDocumentEnd, forMainFrameOnly: true, in: Self.world)
        )
        view = WKWebView(frame: NSRect(origin: .zero, size: Self.size), configuration: configuration)
        super.init()
        view.navigationDelegate = self
        view.uiDelegate = self
        view.allowsBackForwardNavigationGestures = false
    }

    // MARK: - Going somewhere

    func open(_ url: URL) async throws {
        if let why = refusal(url) { throw Refusal.said(why) }
        fetch(view, url)
        await rest()
    }

    func back() async {
        view.goBack()
        await rest()
    }

    /// Until the page is there and has come to rest, or it takes too long.
    func rest(atMost: Duration = .seconds(9)) async {
        let end = ContinuousClock.now + atMost
        // A press starts a new page a moment later.
        try? await Task.sleep(for: .milliseconds(120))
        repeat {
            while view.isLoading, view.url?.scheme != nil, ContinuousClock.now < end, !Task.isCancelled { try? await Task.sleep(for: .milliseconds(60)) }
            let left = max(200, Int((end - ContinuousClock.now) / .milliseconds(1)))
            do {
                _ = try await call("settle", ["quietMs": 300, "busyMs": 1200, "timeoutMs": left], within: .milliseconds(left + 1_500))
                return
            } catch {
                // Then the page that came after it has to come to rest.
                guard error is Gone else { return }
            }
        } while ContinuousClock.now < end && !Task.isCancelled
    }

    /// Gives the page's memory back.
    func close() {
        endCalls(with: Refusal.said("the page was closed"))
        view.stopLoading()
        view.navigationDelegate = nil
        view.uiDelegate = nil
        view.removeFromSuperview()
        view.configuration.userContentController.removeAllUserScripts()
    }

    // MARK: - Looking

    func look(textFrom: Int = 0) async -> ErrandLook {
        for isLast in [false, true] {
            do { return try await read(textFrom) } catch {
                if error is Gone, !isLast {
                    await rest()
                    continue
                }
                var out = ErrandLook()
                out.problem = "The page at \((view.url?.absoluteString ?? "").prefix(200)) could not be read: \(Self.explain(error))"
                return out
            }
        }
        return ErrandLook()
    }

    private func read(_ textFrom: Int) async throws -> ErrandLook {
        var out = ErrandLook()
        guard view.url?.scheme?.hasPrefix("http") == true else { return out }
        let snapshot = try JSONDecoder().decode(ErrandLook.Snapshot.self, from: try await call("snapshot", ["maxElements": 120]))
        let read = try JSONSerialization.jsonObject(with: try await call("readText", ["maxChars": 120_000])) as? [String: Any]
        // Whatever is said about this page is said about one host. When they are not the same, it is read again.
        guard let host = snapshot.host, host == URL(string: read?["url"] as? String ?? "")?.host, host == view.url?.host else { throw Gone() }
        (out.snapshot, readHost) = (snapshot, host)
        let whole = read?["text"] as? String ?? ""
        if whole != lastText || textFrom > 0 {
            out.text = String(whole.dropFirst(textFrom).prefix(ErrandPlan.textLimit))
            out.textFrom = textFrom
            out.hasMoreText = whole.count > textFrom + ErrandPlan.textLimit
        }
        lastText = whole
        return out
    }

    // MARK: - Acting

    /// The page agent stops a link for a new window and says where it leads: for the extension, the browser opens it. Here there
    /// is only this page, so it opens in it.
    func click(_ id: String, in document: String) async throws {
        guard let done = try await act("click", ["id": id, "docId": document]), let address = try? JSONDecoder().decode(Pressed.self, from: done).openURL,
              let url = URL(string: address) else { return }
        if let why = refusal(url) { note(why) } else { fetch(view, url) }
    }

    private struct Pressed: Decodable { var openURL: String? }

    func type(_ text: String, into id: String, in document: String) async throws { try await act("type", ["id": id, "docId": document, "text": text, "replace": true]) }

    /// What Return would do in the field with the cursor. A page that does not say is taken to send.
    func whatEnterSends(in document: String) async throws -> ErrandPress {
        try await press("return JSON.stringify(globalThis.__bensonSends());", ["read": document]) ?? ErrandPress(sends: true)
    }

    /// `typed`: what the task has typed on this page, by control.
    func whatPressSends(_ id: String, in document: String, typed: [(id: String, text: String)]) async throws -> ErrandPress {
        try await press("return JSON.stringify(globalThis.__bensonPress(id, read, typed));", ["read": document, "id": id, "typed": typed.map { [$0.id, $0.text] }])
            ?? ErrandPress(text: typed.map { $0.text }.joined(separator: ", "), sends: !typed.isEmpty, posts: true)
    }

    private func press(_ script: String, _ arguments: [String: Any]) async throws -> ErrandPress? {
        try checkItIsStillThere()
        var answer: String?
        do { answer = try await ask(Self.inThatPage + "\n" + script, arguments) } catch {
            if error is Gone { answer = "another page" }
        }
        if answer == "another page" { throw Refusal.said(Self.notThere) }
        return answer.flatMap { try? JSONDecoder().decode(ErrandPress.self, from: Data($0.utf8)) }
    }

    func enter(in document: String) async throws {
        try checkItIsStillThere()
        let answer = try? await ask(Self.inThatPage + "\nglobalThis.__bensonEnter();", ["read": document])
        if answer == "another page" { throw Refusal.said(Self.notThere) }
    }

    func choose(_ option: String, in id: String, of document: String) async throws { try await act("select", ["id": id, "docId": document, "option": option]) }

    func scroll(up: Bool) async throws { try await act("scroll", ["dy": (up ? -1 : 1) * Int(Self.size.height * 0.8)]) }

    /// The page that is there may be the one that was read, and another on its way. Then nothing is done, and the next look reads again.
    private func checkItIsStillThere() throws {
        guard !readHost.isEmpty, view.url?.host == readHost else { throw Refusal.said(Self.notThere) }
    }

    /// What takes the page elsewhere has worked.
    @discardableResult
    private func act(_ command: String, _ arguments: [String: Any]) async throws -> Data? {
        try checkItIsStillThere()
        do { return try await call(command, arguments) } catch {
            guard error is Gone else { throw error }
            return nil
        }
    }

    // MARK: - The page agent

    /// What the page answers. A question that is open while the page goes elsewhere is never answered by WebKit, and one to a
    /// page that is too busy not for minutes, so both end here.
    private func ask(_ script: String, _ arguments: [String: Any] = [:], within limit: Duration = .seconds(10)) async throws -> String? {
        let id = UUID()
        return try await withCheckedThrowingContinuation { answer in
            open[id] = answer
            view.callAsyncJavaScript(script, arguments: arguments, in: nil, in: Self.world) { [weak self] result in
                self?.open.removeValue(forKey: id)?.resume(with: result.map { $0 as? String })
            }
            Task { [weak self] in
                try? await Task.sleep(for: limit)
                self?.open.removeValue(forKey: id)?.resume(throwing: Refusal.said("the page did not answer"))
            }
        }
    }

    func endCalls(with error: any Error) {
        for id in Array(open.keys) { open.removeValue(forKey: id)?.resume(throwing: error) }
    }

    private func call(_ command: String, _ arguments: [String: Any] = [:], within limit: Duration = .seconds(10)) async throws -> Data {
        let body = """
        if (!globalThis.__bensonListener) throw new Error("the page is not ready");
        const reply = await new Promise(done => globalThis.__bensonListener({ ...message, cmd }, { id: "benson" }, done));
        return JSON.stringify(reply);
        """
        let answer = try await ask(body, ["cmd": command, "message": arguments], within: limit)
        guard let answer, let reply = try JSONSerialization.jsonObject(with: Data(answer.utf8)) as? [String: Any] else {
            throw Refusal.said("the page did not answer")
        }
        guard reply["ok"] as? Bool == true else { throw Refusal.said((reply["error"] as? [String: Any])?["message"] as? String ?? "that did not work") }
        return try JSONSerialization.data(withJSONObject: reply["result"] ?? [:], options: .fragmentsAllowed)
    }

    static func explain(_ error: any Error) -> String {
        if let refusal = error as? Refusal { return refusal.text }
        if error is Gone { return "the page went elsewhere" }
        return (error as NSError).userInfo["WKJavaScriptExceptionMessage"] as? String ?? error.localizedDescription
    }

    func takeEvents() -> [String] {
        defer { events = [] }
        return events
    }

    private func note(_ event: String) { if events.count < 6, !events.contains(event) { events.append(event) } }

    // MARK: - What the page may do

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction) async -> WKNavigationActionPolicy {
        guard let url = action.request.url else { return .cancel }
        if action.shouldPerformDownload {
            note("A download was not started: this browser saves no files.")
            return .cancel
        }
        // Frames in a page come and go. Only where the page itself goes is Benson's business.
        guard action.targetFrame?.isMainFrame != false else { return ["http", "https", "about", "data", "blob"].contains(url.scheme ?? "") ? .allow : .cancel }
        if url.absoluteString == "about:blank" { return .allow }
        guard let why = refusal(url) else { return .allow }
        note(why)
        return .cancel
    }

    func webView(_ webView: WKWebView, decidePolicyFor response: WKNavigationResponse) async -> WKNavigationResponsePolicy {
        if response.canShowMIMEType { return .allow }
        if response.isForMainFrame { note("A download was not started: this browser saves no files.") }
        return .cancel
    }

    func webView(_ webView: WKWebView, didCommit navigation: WKNavigation!) {
        endCalls(with: Gone())
        shown = webView.url
        if let url = webView.url { wentTo?(url) }
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: any Error) {
        // 102 and -999: it was stopped here, and that was said already.
        guard ![102, NSURLErrorCancelled].contains((error as NSError).code) else { return }
        note("The page did not open: \(error.localizedDescription)")
    }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        note("The page crashed and was opened again.")
        endCalls(with: Gone())
        webView.reload()
    }

    /// A link for a new window opens here: there is only this one.
    func webView(_ webView: WKWebView, createWebViewWith configuration: WKWebViewConfiguration, for action: WKNavigationAction, windowFeatures: WKWindowFeatures) -> WKWebView? {
        if let url = action.request.url, refusal(url) == nil { webView.load(action.request) }
        return nil
    }

    func webView(_ webView: WKWebView, runJavaScriptAlertPanelWithMessage message: String, initiatedByFrame frame: WKFrameInfo) async { note("The page said: \(message.prefix(200))") }

    /// Yes is the user's to say.
    func webView(_ webView: WKWebView, runJavaScriptConfirmPanelWithMessage message: String, initiatedByFrame frame: WKFrameInfo) async -> Bool {
        note("The page asked \"\(message.prefix(200))\" and got a no.")
        return false
    }

    func webView(_ webView: WKWebView, decideMediaCapturePermissionsFor origin: WKSecurityOrigin, initiatedBy frame: WKFrameInfo, type: WKMediaCaptureType) async -> WKPermissionDecision { .deny }
}
