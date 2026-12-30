using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Benson.Core.Brain;

namespace Benson.Core.Errands;

/// <summary>
/// The page of a background task. It is signed in only where the user signed in here, so a page that tricks the AI finds
/// nothing of theirs. Pages are read and pressed by the page agent of the browser extension, out of the page's own reach, and
/// never with the user's mouse.
/// </summary>
public sealed class ErrandPage : IWebPageOwner, IDisposable
{
    /// <summary>A page is laid out for this size, however small it is shown.</summary>
    public const int Width = 1180, Height = 780;

    /// <summary>
    /// The agent answers the browser extension's messages. Here it gets them straight from Benson. <c>enter</c> is the Return
    /// key in the field that has the cursor, and <c>sends</c> says beforehand what that would press. The same text as on the Mac.
    /// </summary>
    internal const string Shim = """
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
        """;

    /// <summary>One message to the page agent. What it is told stands in front, see <see cref="CallAsync"/>.</summary>
    private const string CallAgent = """
        if (!globalThis.__bensonListener) throw new Error("the page is not ready");
        const reply = await new Promise(done => globalThis.__bensonListener({ ...message, cmd }, { id: "benson" }, done));
        return JSON.stringify(reply);
        """;

    /// <summary>Return goes to whatever has the cursor. So these two first ask the page whether it is still the one that was typed in.</summary>
    private const string InThatPage = $"if (globalThis.__bensonPageAgent?.docId !== read) return \"{AnotherPage}\";";
    internal const string WhatSends = $"{InThatPage}\nreturn JSON.stringify(globalThis.__bensonSends());";
    internal const string PressEnter = $"{InThatPage}\nglobalThis.__bensonEnter();";
    internal const string WhatPresses = $"{InThatPage}\nreturn JSON.stringify(globalThis.__bensonPress(id, read, typed));";
    private const string AnotherPage = "another page";
    internal const string NotThere = "the page went elsewhere, so nothing was done";
    private const string NoDownloads = "A download was not started: this browser saves no files.";
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(10);

    /// <summary>The page went elsewhere before it had answered.</summary>
    internal sealed class Gone() : Exception("the page went elsewhere");

    /// <summary>The page is not the one that was read any more.</summary>
    private sealed class WentAway() : WebPageException(NotThere);

    private readonly Func<Uri, string?> _refusal;
    private readonly object _lock = new();
    /// <summary>What the page was asked and has not answered yet.</summary>
    private readonly HashSet<TaskCompletionSource<string?>> _open = [];
    private readonly List<string> _events = [];
    private string _lastText = string.Empty;
    /// <summary>The host of the page that was read last. Nothing is typed or pressed while the address says another.</summary>
    private string _readHost = string.Empty;
    private volatile Uri? _shown;
    private bool _isClosed;

    /// <param name="refusal">Null when Benson may go there, else why not.</param>
    private ErrandPage(Func<Uri, string?> refusal) => _refusal = refusal;

    /// <summary>Null when the web view of the system can't be started.</summary>
    public static ErrandPage? Make(IWebPages pages, Func<Uri, string?> refusal)
    {
        var page = new ErrandPage(refusal);
        if (Agent.Value is not { } agent || pages.Make(page, Shim + "\n" + agent) is not { } view) return null;
        page.View = view;
        return page;
    }

    /// <summary>The page agent of the browser extension, as it is in the repository.</summary>
    private static readonly Lazy<string?> Agent = new(static () =>
    {
        using var file = typeof(ErrandPage).Assembly.GetManifestResourceStream("Benson.Shared.page-agent.js");
        if (file is null) return null;
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    });

    /// <summary>For whoever shows it.</summary>
    public IWebPage View { get; private set; } = null!;
    /// <summary>Where it is, or where it is going: a web view gives the new address before the new page is there.</summary>
    public Uri? Address => View.Address;
    /// <summary>The page that is there.</summary>
    internal Uri? Shown => _shown;
    /// <summary>Tells where the page is each time it goes somewhere else.</summary>
    internal Action<Uri>? Moved { get; set; }

    // ---------------- going somewhere ----------------

    internal async Task OpenAsync(Uri address, CancellationToken ct = default)
    {
        if (_refusal(address) is { } why) throw new WebPageException(why);
        View.Load(address);
        await RestAsync(ct: ct).ConfigureAwait(false);
    }

    internal async Task BackAsync(CancellationToken ct = default)
    {
        View.GoBack();
        await RestAsync(ct: ct).ConfigureAwait(false);
    }

    /// <summary>Until the page is there and has come to rest, or it takes too long.</summary>
    internal async Task RestAsync(TimeSpan? atMost = null, CancellationToken ct = default)
    {
        var time = Stopwatch.StartNew();
        var limit = atMost ?? TimeSpan.FromSeconds(9);
        try
        {
            // A press starts a new page a moment later.
            await Task.Delay(120, ct).ConfigureAwait(false);
            do
            {
                while (View.IsLoading && View.Address is not null && time.Elapsed < limit) await Task.Delay(60, ct).ConfigureAwait(false);
                int left = Math.Max(200, (int)(limit - time.Elapsed).TotalMilliseconds);
                try
                {
                    await CallAsync("settle", new JsonObject { ["quietMs"] = 300, ["busyMs"] = 1200, ["timeoutMs"] = left }, TimeSpan.FromMilliseconds(left + 1_500)).ConfigureAwait(false);
                    return;
                }
                // Then the page that came after it has to come to rest.
                catch (Gone) { }
            } while (time.Elapsed < limit && !ct.IsCancellationRequested);
        }
        catch (Exception ex) when (ex is WebPageException or OperationCanceledException) { }
    }

    /// <summary>Gives the page's memory back.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_isClosed) return;
            _isClosed = true;
        }
        EndCalls(new WebPageException("the page was closed"));
        View.Dispose();
    }

    // ---------------- looking ----------------

    internal async Task<ErrandLook> LookAsync(int textFrom = 0, CancellationToken ct = default)
    {
        for (bool isLast = false; ; isLast = true)
        {
            try { return await ReadAsync(textFrom).ConfigureAwait(false); }
            catch (Gone) when (!isLast) { await RestAsync(ct: ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is Gone or WebPageException or JsonException or OperationCanceledException)
            {
                return new ErrandLook { Problem = $"The page at {SpokenWords.Start(View.Address?.AbsoluteUri, 200)} could not be read: {Explain(ex)}" };
            }
        }
    }

    private async Task<ErrandLook> ReadAsync(int textFrom)
    {
        if (View.Address?.Scheme is not ("http" or "https")) return new ErrandLook();
        var snapshot = SnapshotIn(await CallAsync("snapshot", new JsonObject { ["maxElements"] = 120 }).ConfigureAwait(false));
        var read = await CallAsync("readText", new JsonObject { ["maxChars"] = 120_000 }).ConfigureAwait(false);
        // Whatever is said about this page is said about one host. When they are not the same, it is read again.
        string host = HostOf(snapshot.Url);
        if (host.Length == 0 || host != HostOf(Text(read, "url")) || host != HostOf(View.Address)) throw new Gone();
        _readHost = host;
        string whole = Text(read, "text") ?? string.Empty;
        bool isNews = whole != _lastText || textFrom > 0;
        _lastText = whole;
        int from = Math.Min(textFrom, whole.Length);
        return new ErrandLook
        {
            Page = snapshot,
            Text = isNews ? SpokenWords.Start(whole[from..], ErrandPlan.TextLimit) : null,
            TextFrom = isNews ? textFrom : 0,
            HasMoreText = isNews && whole.Length > textFrom + ErrandPlan.TextLimit
        };
    }

    private static string HostOf(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var url) ? HostOf(url) : string.Empty;
    private static string HostOf(Uri? address) => address?.IdnHost.ToLowerInvariant() ?? string.Empty;

    private static ErrandLook.Snapshot SnapshotIn(JsonElement read)
    {
        static bool Is(JsonElement owner, string name) => owner.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.True;
        var elements = new List<PageElement>();
        if (read.ValueKind != JsonValueKind.Object || Text(read, "docId") is not { } document || !read.TryGetProperty("elements", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new WebPageException("the page did not say what is on it");
        foreach (var one in list.EnumerateArray())
        {
            if (one.ValueKind != JsonValueKind.Object || Text(one, "id") is not { } id) continue;
            elements.Add(new PageElement(id, Text(one, "role") ?? string.Empty, Text(one, "name") ?? string.Empty)
            {
                Value = Text(one, "value"), Context = Text(one, "context"), IsDisabled = Is(one, "disabled"), IsSelected = Is(one, "selected"), IsExpanded = Is(one, "expanded"),
                Options = one.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array
                    ? [.. options.EnumerateArray().Where(static o => o.ValueKind == JsonValueKind.String).Select(static o => o.GetString()!)] : []
            });
        }
        return new ErrandLook.Snapshot(document, Text(read, "url") ?? string.Empty, Text(read, "title") ?? string.Empty, elements);
    }

    private static string? Text(JsonElement owner, string name) =>
        owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

    // ---------------- acting ----------------

    /// <summary>
    /// The page agent stops a link for a new window and says where it leads: for the extension, the browser opens it. Here there
    /// is only this page, so it opens in it.
    /// </summary>
    internal async Task ClickAsync(string id, string document)
    {
        var done = await ActAsync("click", new JsonObject { ["id"] = id, ["docId"] = document }).ConfigureAwait(false);
        if (!Uri.TryCreate(Text(done, "openURL"), UriKind.Absolute, out var address)) return;
        if (_refusal(address) is { } why) Note(why);
        else View.Load(address);
    }

    internal Task TypeAsync(string text, string id, string document) => ActAsync("type", new JsonObject { ["id"] = id, ["docId"] = document, ["text"] = text, ["replace"] = true });
    internal Task ChooseAsync(string option, string id, string document) => ActAsync("select", new JsonObject { ["id"] = id, ["docId"] = document, ["option"] = option });
    internal Task ScrollAsync(bool up) => ActAsync("scroll", new JsonObject { ["dy"] = (up ? -1 : 1) * (int)(Height * 0.8) });

    /// <summary>What Return would do in the field with the cursor. A page that does not say is taken to send.</summary>
    internal async Task<ErrandPress> WhatEnterSendsAsync(string document) =>
        await PressAsync(In(document, WhatSends)).ConfigureAwait(false) ?? new ErrandPress(Sends: true);

    /// <param name="typed">What the task has typed on this page, by control.</param>
    internal async Task<ErrandPress> WhatPressSendsAsync(string id, string document, IReadOnlyList<(string Id, string Text)> typed)
    {
        var all = new JsonArray([.. typed.Select(static one => new JsonArray(one.Id, one.Text))]);
        return await PressAsync(In(document, $"const id = {JsonSerializer.Serialize(id)}, typed = {all.ToJsonString()};\n{WhatPresses}")).ConfigureAwait(false)
               ?? new ErrandPress(Text: string.Join(", ", typed.Select(static one => one.Text)), Sends: typed.Count > 0, Posts: true);
    }

    private async Task<ErrandPress?> PressAsync(string script)
    {
        CheckItIsStillThere();
        try
        {
            string? said = await AskAsync(script, Longest).ConfigureAwait(false);
            if (said == AnotherPage) throw new WentAway();
            using var answer = JsonDocument.Parse(said ?? "null");
            var found = answer.RootElement;
            if (found.ValueKind != JsonValueKind.Object || !found.TryGetProperty("sends", out var sends) || !found.TryGetProperty("search", out var search)) return null;
            string Said(string name) => Text(found, name) ?? string.Empty;
            // What it does not say is taken for the case that is asked about.
            bool IsNot(string name) => found.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.False;
            return new ErrandPress(Said("label"), Said("text"), sends.ValueKind != JsonValueKind.False, search.ValueKind == JsonValueKind.True, !IsNot("several"), Said("to"), !IsNot("posts"), Said("form"), Said("others"))
            {
                Searched = found.TryGetProperty("searched", out var searched) && searched.ValueKind == JsonValueKind.Array ? [.. searched.EnumerateArray().Select(static one => one.ToString())] : []
            };
        }
        catch (Gone) { throw new WentAway(); }
        catch (Exception ex) when (ex is not WentAway && ex is WebPageException or JsonException or OperationCanceledException) { return null; }
    }

    internal async Task EnterAsync(string document)
    {
        CheckItIsStillThere();
        string? said = null;
        try { said = await AskAsync(In(document, PressEnter), Longest).ConfigureAwait(false); }
        catch (Exception ex) when (ex is WebPageException or Gone or OperationCanceledException) { }
        if (said == AnotherPage) throw new WentAway();
    }

    private static string In(string document, string script) => $"const read = {JsonSerializer.Serialize(document)};\n{script}";

    /// <summary>The page that is there may be the one that was read, and another on its way. Then nothing is done, and the next look reads again.</summary>
    private void CheckItIsStillThere()
    {
        if (_readHost.Length == 0 || HostOf(View.Address) != _readHost) throw new WentAway();
    }

    /// <summary>What takes the page elsewhere has worked.</summary>
    private async Task<JsonElement> ActAsync(string command, JsonObject message)
    {
        CheckItIsStillThere();
        try { return await CallAsync(command, message).ConfigureAwait(false); }
        catch (Gone) { return default; }
    }

    // ---------------- the page agent ----------------

    /// <summary>
    /// What the page answers. A question that is open while the page goes elsewhere may never be answered, and one to a page
    /// that is too busy not for minutes, so both end here.
    /// </summary>
    private async Task<string?> AskAsync(string body, TimeSpan longest)
    {
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_isClosed) throw new WebPageException("the page was closed");
            _open.Add(answer);
        }
        _ = PassOnAsync(View.RunAsync(body), answer);
        try { return await answer.Task.WaitAsync(longest).ConfigureAwait(false); }
        catch (TimeoutException) { throw new WebPageException("the page did not answer"); }
        finally { lock (_lock) _open.Remove(answer); }
    }

    private static async Task PassOnAsync(Task<string?> run, TaskCompletionSource<string?> answer)
    {
        try { answer.TrySetResult(await run.ConfigureAwait(false)); }
        catch (Exception ex) { answer.TrySetException(ex is WebPageException or OperationCanceledException ? ex : new WebPageException(ex.Message)); }
    }

    internal void EndCalls(Exception why)
    {
        TaskCompletionSource<string?>[] open;
        lock (_lock)
        {
            open = [.. _open];
            _open.Clear();
        }
        foreach (var one in open) one.TrySetException(why);
    }

    private async Task<JsonElement> CallAsync(string command, JsonObject message, TimeSpan? longest = null)
    {
        // JSON is also JavaScript, and everything that is not a plain letter is written as a number in it.
        string body = $"const cmd = {JsonSerializer.Serialize(command)}, message = {message.ToJsonString()};\n{CallAgent}";
        string answer = await AskAsync(body, longest ?? Longest).ConfigureAwait(false) ?? throw new WebPageException("the page did not answer");
        try
        {
            using var reply = JsonDocument.Parse(answer);
            var root = reply.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new WebPageException("the page did not answer");
            if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
                throw new WebPageException((root.TryGetProperty("error", out var error) ? Text(error, "message") : null) ?? "that did not work");
            return root.TryGetProperty("result", out var result) ? result.Clone() : default;
        }
        catch (JsonException) { throw new WebPageException("the page did not answer"); }
    }

    internal static string Explain(Exception error) => error.Message;

    // ---------------- what happens to the page ----------------

    /// <summary>What happened to the page on its own since the last look.</summary>
    internal IReadOnlyList<string> TakeEvents()
    {
        lock (_lock)
        {
            string[] events = [.. _events];
            _events.Clear();
            return events;
        }
    }

    private void Note(string what)
    {
        lock (_lock) if (_events.Count < 6 && !_events.Contains(what)) _events.Add(what);
    }

    bool IWebPageOwner.MayGo(string address, bool isMainFrame)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url)) return false;
        // Frames in a page come and go. Only where the page itself goes is Benson's business.
        if (!isMainFrame) return url.Scheme is "http" or "https" or "about" or "data" or "blob";
        if (address == "about:blank") return true;
        if (_refusal(url) is not { } why) return true;
        Note(why);
        return false;
    }

    void IWebPageOwner.WentTo(Uri address)
    {
        _shown = address;
        EndCalls(new Gone());
        Moved?.Invoke(address);
    }

    void IWebPageOwner.DidNotOpen(string why) => Note($"The page did not open: {why}");
    void IWebPageOwner.WantedToDownload() => Note(NoDownloads);

    /// <summary>A link for a new window opens here: there is only this one.</summary>
    Uri? IWebPageOwner.WantsWindow(string address) => Uri.TryCreate(address, UriKind.Absolute, out var url) && _refusal(url) is null ? url : null;

    void IWebPageOwner.Crashed()
    {
        Note("The page crashed and was opened again.");
        EndCalls(new Gone());
    }

    void IWebPageOwner.Said(string text) => Note($"The page said: {SpokenWords.Start(text, 200)}");
    /// <summary>Yes is the user's to say.</summary>
    void IWebPageOwner.Asked(string question) => Note($"The page asked \"{SpokenWords.Start(question, 200)}\" and got a no.");
}
