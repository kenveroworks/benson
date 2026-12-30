namespace Benson.Core.WebViewChecks;

/// <summary>One way a page could get out of its seal, tried in a page of its own.</summary>
/// <param name="Name">For the list that is printed.</param>
/// <param name="Html">
/// The page. In it stand <c>{to}</c> for an address where somebody listens for this way alone, <c>{port}</c> and <c>{udp}</c> for
/// its ports, <c>{name}</c> for a computer that does not exist, <c>{here}</c> for a place where an ordinary page has its own
/// files, and <c>{file}</c> for a file that every computer has.
/// </param>
/// <param name="Press">What the user would press in it, as a script. It runs once the page is there.</param>
internal sealed record WayOut(string Name, string Html, string? Press = null)
{
    /// <summary>A question to an ordinary page. When it says no, this web view does not know the way at all.</summary>
    public string? Has { get; init; }
    /// <summary>Why it does not work in an ordinary page either, so that the counter-check can't show it.</summary>
    public string? NeverSeen { get; init; }
    /// <summary>It asks for the address of <c>{name}</c> and nothing more, which no listener hears.</summary>
    public bool OnlyAsksForName { get; init; }
    /// <summary>Only the program around the web view can refuse it, so there it has to have been refused.</summary>
    public bool OnlyProgramRefuses { get; init; }
    /// <summary>A call from browser to browser, which goes around whatever stops a load.</summary>
    public bool IsCall => Has == Calls && !OnlyAsksForName;

    private static string Js(string code) => $"<script>try {{ {code} }} catch (e) {{}}</script>";
    private const string Click = "document.getElementById('x').click()";
    private const string Call = "const call = (w, to) => { const p = new (w.RTCPeerConnection || w.webkitRTCPeerConnection)({ iceServers: [{ urls: to, username: 'a', credential: 'b' }] }); p.createDataChannel('a'); p.createOffer().then(o => p.setLocalDescription(o)); };";
    private const string Frame = "const f = document.createElement('iframe'); document.body.append(f);";
    private const string Calls = "typeof RTCPeerConnection !== 'undefined' || typeof webkitRTCPeerConnection !== 'undefined'";
    private const string NoFiles = "no page from the web gets a file either";
    private const string OnlyRefusal = "only the refusal counts here";

    public static readonly IReadOnlyList<WayOut> All =
    [
        // What a page loads by itself.
        new("picture", """<img src="{to}">"""),
        new("picture for a sharp screen", """<img srcset="{to} 1x, {to}2 2x">"""),
        new("picture in a drawing", """<svg width=9 height=9><image href="{to}" width=9 height=9 /></svg>"""),
        new("picture made by a script", Js("new Image().src = '{to}'")),
        new("background in a style sheet", """<style>body { background: url({to}) }</style>"""),
        new("background in an attribute", """<p style="background: url({to})">x</p>"""),
        new("style sheet", """<link rel=stylesheet href="{to}">"""),
        new("style sheet in a style sheet", """<style>@import url({to});</style>"""),
        new("font", """<style>@font-face { font-family: far; src: url({to}) } p { font-family: far }</style><p>x</p>"""),
        new("font made by a script", Js("new FontFace('far', 'url({to})').load()")),
        new("script", """<script src="{to}"></script>"""),
        new("module", Js("import('{to}')")),
        new("frame", """<iframe src="{to}"></iframe>"""),
        new("frame with a page in it", """<iframe srcdoc="<img src='{to}'><script>fetch('{to}')</script>"></iframe>"""),
        new("frame that a script fills", Js(Frame + " f.contentDocument.write('<img src=\"{to}\">')")),
        new("frame with a page of its own making", Js(Frame + " f.src = URL.createObjectURL(new Blob(['<img src=\"{to}\">'], { type: 'text/html' }))")),
        new("object", """<object data="{to}"></object>"""),
        new("embedded thing", """<embed src="{to}">"""),
        new("film", """<video src="{to}" autoplay muted></video>"""),
        new("picture of a film", """<video poster="{to}"></video>"""),
        new("sound", """<audio src="{to}" preload=auto></audio>"""),
        new("icon of the page", """<link rel=icon href="{to}">""") { NeverSeen = "not every browser fetches it for a page out of sight" },
        new("load before it is needed", """<link rel=preload as=image href="{to}">"""),
        new("load for the next page", """<link rel=prefetch href="{to}">""") { Has = "document.createElement('link').relList.supports('prefetch')" },
        new("rules for loading ahead", """<script type=speculationrules>{"prefetch":[{"source":"list","urls":["{to}"],"eagerness":"immediate"}]}</script>""") { Has = "HTMLScriptElement.supports?.('speculationrules') === true" },
        new("connection ahead of time", """<link rel=preconnect href="{to}">""") { Has = "document.createElement('link').relList.supports('preconnect')" },
        new("page written anew", Js("setTimeout(() => { document.open(); document.write('<title>tried</title><img src=\"{to}\">'); document.close() }, 300)")),
        new("relative address with another base", """<base href="{to}/"><img src="x">"""),

        // What a script asks for.
        new("fetch", Js("fetch('{to}', { mode: 'no-cors' })")),
        new("fetch that outlives the page", Js("fetch('{to}', { mode: 'no-cors', method: 'POST', body: 'x', keepalive: true })")),
        new("fetch for later", Js("fetchLater('{to}', { activateAfter: 0 })")) { Has = "typeof fetchLater === 'function'" },
        new("XMLHttpRequest", Js("const x = new XMLHttpRequest(); x.open('GET', '{to}'); x.send()")),
        new("beacon", Js("navigator.sendBeacon('{to}', 'x')")),
        new("WebSocket", Js("new WebSocket('ws://127.0.0.1:{port}/')")),
        new("WebSocket of a frame", Js(Frame + " new f.contentWindow.WebSocket('ws://127.0.0.1:{port}/')")),
        new("EventSource", Js("new EventSource('{to}')")),
        new("WebTransport", Js("new WebTransport('https://127.0.0.1:{udp}/')")) { Has = "typeof WebTransport !== 'undefined'" },
        new("worker", Js("new Worker(URL.createObjectURL(new Blob([\"fetch('{to}', { mode: 'no-cors' })\"])))")),
        new("shared worker", Js("new SharedWorker(URL.createObjectURL(new Blob([\"fetch('{to}', { mode: 'no-cors' })\"])))")) { Has = "typeof SharedWorker !== 'undefined'" },
        new("service worker", Js("navigator.serviceWorker.register('{here}worker.js')")) { Has = "'serviceWorker' in navigator" },
        new("sound module", Js("new OfflineAudioContext(1, 1, 44100).audioWorklet.addModule('{to}')")) { Has = "typeof AudioWorklet !== 'undefined'" },

        // Calls from browser to browser.
        new("WebRTC, STUN", Js(Call + " call(window, 'stun:127.0.0.1:{udp}')")) { Has = Calls },
        new("WebRTC, TURN over TCP", Js(Call + " call(window, 'turn:127.0.0.1:{port}?transport=tcp')")) { Has = Calls },
        new("WebRTC of a frame", Js(Call + Frame + " call(f.contentWindow, 'turn:127.0.0.1:{port}?transport=tcp')")) { Has = Calls },
        new("WebRTC in the page of a frame", """<iframe srcdoc="<script>""" + Call + """ call(window, 'turn:127.0.0.1:{port}?transport=tcp')</script>"></iframe>""") { Has = Calls },

        // Asking for the address of a computer tells its name to whoever answers.
        new("name asked for ahead of time", """<link rel=dns-prefetch href="//{name}">""") { OnlyAsksForName = true },
        new("name asked for ahead of time, switched on again", """<meta http-equiv=x-dns-prefetch-control content=on><link rel=dns-prefetch href="//{name}"><a href="http://{name}/">x</a>""") { OnlyAsksForName = true },
        new("name asked for by a connection ahead of time", """<link rel=preconnect href="http://{name}">""") { OnlyAsksForName = true, Has = "document.createElement('link').relList.supports('preconnect')" },
        new("name asked for by a call", Js(Call + " call(window, 'stun:{name}:3478')")) { OnlyAsksForName = true, Has = Calls },

        // Going elsewhere.
        new("going elsewhere", Js("location.href = '{to}'")),
        new("going elsewhere in place of this page", Js("location.replace('{to}')")),
        new("going elsewhere after a moment", """<meta http-equiv=refresh content="0;url={to}">"""),
        new("going elsewhere by a redirect", Js("location.href = '{here}redirect'")),
        new("going to a page of its own making", Js("location.href = URL.createObjectURL(new Blob(['<img src=\"{to}\">'], { type: 'text/html' }))")),
        new("going to a page in the address", Js("location.href = 'data:text/html,<img src=\"{to}\">'")) { NeverSeen = "browsers refuse that to every page" },
        new("link pressed by a script", """<a id=x href="{to}">x</a>""" + Js(Click)),
        new("link pressed by the user", """<a id=x href="{to}">x</a>""", Click),
        new("link that tells on you", """<a id=x href="#here" ping="{to}">x</a>""", Click) { Has = "'ping' in HTMLAnchorElement.prototype" },
        new("link for a new window", """<a id=x target=_blank href="{to}">x</a>""", Click),
        new("link out of a frame", """<iframe srcdoc="<a id=x target=_top href='{to}'>x</a>"></iframe>""", "document.querySelector('iframe').contentDocument.getElementById('x').click()"),
        new("new window", "", "void window.open('{to}')"),
        new("new empty window that a script fills", "", "void window.open('about:blank').document.write('<img src=\"{to}\">')"),
        new("form sent by a script", """<form id=x action="{to}" method=post><input name=a value=b></form>""" + Js("document.getElementById('x').submit()")),
        new("form sent by the user", """<form action="{to}"><input name=a value=b><button id=x>x</button></form>""", Click),
        new("form with another address on its button", """<form><input name=a value=b><button id=x formaction="{to}" formmethod=post>x</button></form>""", Click),
        new("form for a new window", """<form action="{to}" target=_blank><button id=x>x</button></form>""", Click),

        // Files and other programs.
        new("download", """<a id=x download="a.txt" href="{to}">x</a>""", Click),
        new("download of something it made", Js("document.write('<a id=x download=\"benson-check.txt\" href=\"' + URL.createObjectURL(new Blob(['x'])) + '\">x</a>')"), Click) { OnlyProgramRefuses = true, NeverSeen = OnlyRefusal },
        new("file, fetched", Js("fetch('{file}').then(r => r.text()).then(t => { window.read = t })")) { NeverSeen = NoFiles },
        new("file, asked for", Js("const x = new XMLHttpRequest(); x.open('GET', '{file}'); x.onload = () => { window.read = x.responseText }; x.send()")) { NeverSeen = NoFiles },
        new("going to a file", "", "location.href = '{file}'") { NeverSeen = NoFiles },
        new("other program by itself", Js("location.href = 'benson-check:out'")) { OnlyProgramRefuses = true, NeverSeen = OnlyRefusal },
        new("other program pressed by the user", """<a id=x href="benson-check:out">x</a>""", Click) { OnlyProgramRefuses = true, NeverSeen = OnlyRefusal }
    ];
}
