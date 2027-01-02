import Foundation

/// Asks the user's own AI for the page of a mini app, on the side: the user goes on as usual while it is written.
enum MiniAppWriter {
    /// Room for the biggest app that was ever asked for, twice over. A server of the user's own may have less.
    static func maxTokens(_ route: SideRequest.Route) -> Int {
        guard route.api == .chat, let url = SideRequest.url(route), !ProviderCachePolicy.isOpenRouter(url) else { return 32_000 }
        return 16_000
    }

    static let instructions = """
    You write a small app for someone's computer: one HTML page in a small window of its own, which opens as soon as you are done. Answer with the page alone, from <!doctype html> to </html>, and no other words.

    Make what they ask for, working in full, with nothing left as an example. Add only what such an app plainly needs.

    It is sealed off: no internet, files, links, other pages, libraries or web fonts, and no alert, confirm or prompt. All CSS and JavaScript is in the page. Draw icons as text or inline SVG.

    It looks like a small Mac app: font -apple-system at 13 to 15 px, larger for the result, `color-scheme: light dark` with colors for both, 16 px of space around it, rounded controls, one accent color. The window shows the name already, so no heading repeats it. Everything fits without scrolling, unless it is a list that grows.

    Results change while the user types. The first field has the focus and Enter does the obvious thing. Buttons are at least 28 px high. Start with sensible values, and take empty or odd input calmly.

    In the head: <title> with a name of at most three words, and <meta name="size" content="WIDTHxHEIGHT"> with the size the page needs in points, from 220x140 to 720x720.

    To remember something for the next time, such as a list or a score, call benson.save(text) whenever it changes. benson.saved is the last text, or null. localStorage does not work.
    """

    /// What the user said, and the page as it is when they want it changed.
    static func words(asked: String, changing app: MiniApp?) -> String {
        guard let app else { return asked }
        return "Change this app and answer with the whole page again. Keep everything else about it as it is, also what benson.save writes.\n\nWhat to change: \(asked)\n\nThe page now:\n\(app.html)"
    }

    /// The page does not run: it goes back with what its code said.
    static func words(asked: String, mending app: MiniApp, slips: String) -> String {
        "The code of this page stops with an error. Find what causes it, put that right and answer with the whole page again. Change nothing else.\n\nThe error:\n\(slips)\n\nWhat the page is for: \(asked)\n\nThe page now:\n\(app.html)"
    }

    static let tooLong = "\n\nYour last answer was too long and broke off. Write it shorter this time: less of everything that is not needed."

    static func request(asked: String, changing app: MiniApp?, route: SideRequest.Route) -> SideRequest { request(words(asked: asked, changing: app), route: route) }

    /// Without thinking first. Of 48 apps that a model thought about, 28 never got done: the thinking had used up the room. Written
    /// at once, all of them did, four times as fast, and what does not run is seen when it is tried.
    private static func request(_ words: String, route: SideRequest.Route) -> SideRequest {
        SideRequest(route: route, instructions: instructions, turns: [.init(isUser: true, text: words)], maxTokens: maxTokens(route), thinks: false, isExact: true)
    }

    /// How often a page that does not run goes back.
    static let mends = 2

    /// The app, tried out before anybody sees it. `slips` says what stops the code of a page, or nil when it runs.
    @MainActor
    static func write(asked: String, changing before: MiniApp?, name: String?, route: SideRequest.Route,
                      send: @MainActor (SideRequest) async throws -> SideRequest.Reply, slips: @MainActor (MiniApp) async -> String?) async throws -> MiniApp {
        let counted = BensonPro.newCommand()
        func answer(_ words: String) async throws -> MiniApp {
            var asking = request(words, route: route)
            asking.command = counted
            let reply = try await send(asking)
            return try MiniApp(reply: reply.text, wasCutOff: reply.wasCutOff, name: name)
        }
        let order = words(asked: asked, changing: before)
        var app: MiniApp
        do { app = try await answer(order) } catch MiniApp.Problem.cutOff { app = try await answer(order + tooLong) }
        for round in 0...mends {
            guard let found = await slips(app), !Task.isCancelled else { break }
            guard round < mends, let better = try? await answer(words(asked: asked, mending: app, slips: found)) else {
                // One that can't be mended is shown as it is: most of it may work. One that never ends only stands still and keeps the computer busy.
                if found == MiniAppSeal.endless { throw MiniApp.Problem.cutOff }
                break
            }
            app = better
        }
        return app
    }

    /// For the window, in plain words.
    static func explain(_ error: any Error) -> String { (error as? MiniApp.Problem)?.text ?? SideRequest.explain(error) }
}
