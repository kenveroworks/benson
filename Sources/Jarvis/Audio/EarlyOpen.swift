import AppKit
import Foundation

/// Gets ready what a sentence needs while it is still being said: the site or app it begins with is opened, and an app
/// named further on is started in the background. No list of phrases decides that. Benson looks for a name it knows in
/// the words so far, and the user's own model says whether it is wanted now (`EarlyQuestion`).
enum EarlyOpen {
    struct Mention: Equatable, Sendable {
        /// As it is written, for the model.
        let name: String
        let target: SpeculativeTarget
    }

    /// Names of more than one word that are compared, "visual studio code".
    private static let longestName = 4

    /// The names in `words`, in the order they were said. The last word may still be on its way ("google" of "google
    /// docs"), so a name counts once another word has begun.
    static func mentions(in words: String, apps: [NamedThing], sites: [NamedThing]) -> [Mention] {
        let said = words.split(whereSeparator: \.isWhitespace).map { NameMatcher.joined(String($0)) }.filter { !$0.isEmpty }
        guard said.count >= 2 else { return [] }
        let known = names(apps: apps, sites: sites)
        var out: [Mention] = [], at = 0
        while at < said.count - 1 {
            var step = 1
            for length in stride(from: min(longestName, said.count - 1 - at), through: 1, by: -1) {
                guard let found = known[said[at..<(at + length)].joined()] else { continue }
                if !out.contains(where: { $0.target == found.target }) { out.append(found) }
                step = length
                break
            }
            at += step
        }
        return out
    }

    /// Everything a name can be said as. A site Benson opens at once keeps its name, then the apps have theirs, then the
    /// other sites. An app the user works with also goes by the first or last word of its name when nothing else has that
    /// word: "word", "brave".
    static func names(apps: [NamedThing], sites: [NamedThing]) -> [String: Mention] {
        var out: [String: Mention] = [:]
        func add(_ spoken: String, _ mention: Mention) {
            let key = NameMatcher.joined(spoken)
            if !key.isEmpty, out[key] == nil { out[key] = mention }
        }
        for name in NameCatalog.instantSites + WakeAndSTTManager.instantApps {
            guard let target = WakeAndSTTManager.resolveSiteOrAppTarget(for: name) else { continue }
            // An app that is not on this Mac is not started.
            if case .app(let app) = target, !apps.contains(where: { $0.name == app }) { continue }
            add(name, Mention(name: { if case .app(let app) = target { return app } else { return name } }(), target: target))
        }
        for app in apps { add(app.name, Mention(name: app.name, target: .app(app.name))) }
        for site in sites {
            // One letter or two are too easily something else, unless Benson opens them at once.
            guard case .site(let url) = site.target, NameMatcher.joined(site.name).count > 2 else { continue }
            add(site.name, Mention(name: site.name, target: .url(url, label: site.name)))
        }
        let words = apps.map { $0.name.split(separator: " ").map { NameMatcher.joined(String($0)) } }
        var uses: [String: Int] = [:]
        for word in words.flatMap({ Set($0) }) + sites.flatMap({ Set($0.name.split(separator: " ").map { NameMatcher.joined(String($0)) }) }) { uses[word, default: 0] += 1 }
        for (app, parts) in zip(apps, words) where app.habit > 0 && parts.count > 1 {
            for word in [parts.last, parts.first].compactMap({ $0 }) where word.count > 2 && uses[word] == 1 {
                add(word, Mention(name: app.name, target: .app(app.name)))
            }
        }
        return out
    }
}

/// Follows one sentence from its first word to its last.
@MainActor
final class EarlyOpener {
    static let shared = EarlyOpener()

    /// Questions about one sentence. A long story full of names asks no more than this.
    static let mostQuestions = 3

    /// The names in the words so far. The apps are read from disk now and then, so not on the main thread.
    var find: @Sendable (String, Set<String>, Bool) async -> [EarlyOpen.Mention] = { words, hidden, privacy in
        EarlyOpen.mentions(
            in: words, apps: NameCatalog.installedApps(excluding: hidden, privacyShieldEnabled: privacy), sites: NameCatalog.sites(opened: OpenedSites.all())
        )
    }
    var ask: @MainActor (EarlyQuestion, EarlyOpen.Mention, String) async -> Bool = { question, mention, words in
        await JarvisOrchestrator.shared.saysYes(to: question, about: mention.name, words: words)
    }
    var isRunning: @MainActor (String) -> Bool = { name in
        NSWorkspace.shared.runningApplications.contains { $0.localizedName == name || $0.bundleURL?.deletingPathExtension().lastPathComponent == name }
    }
    var isInFront: @MainActor (String) -> Bool = { name in
        guard let app = NSWorkspace.shared.frontmostApplication else { return false }
        return app.localizedName == name || app.bundleURL?.deletingPathExtension().lastPathComponent == name
    }
    /// Its window is being put in its place, which opens it too.
    var isMoved: @MainActor (String) -> Bool = { EarlyArranger.shared.hasMoved($0) }
    var start: @MainActor (String) -> Void = { EarlyOpener.startInBackground($0) }
    /// Whose words they are may only be known by the time the answer is there.
    var isForSomebodyElse: @MainActor () -> Bool = { false }
    /// The words so far and how many apps they name: a window may have to move.
    var named: @MainActor (String, Int) -> Void = { _, _ in }

    private static func startInBackground(_ name: String) {
        // Mission Control shows as soon as it starts, and closes when it is started again.
        guard SystemViews.target(name) == nil else { return }
        let state = AppState.shared, privacy = state.enablePrivacyShield, hidden = privacy ? state.excludedAppNameSet() : []
        state.appendLog("Starting \(name) in the background while listening")
        Task { await SystemToolsEngine.shared.startInBackground(name, excludedAppNames: hidden, privacyShieldEnabled: privacy) }
    }

    private var sentence = 0
    private var asked: [SpeculativeTarget] = []
    /// What was in front when it was named. It does not come back over what opens after it.
    private var wasInFront: [SpeculativeTarget] = []

    func newSentence() {
        sentence += 1
        (asked, wasInFront) = ([], [])
    }

    /// `hasOpened`: something was opened for this sentence already, so the rest is only got ready. `open` checks for itself
    /// whether the user is still talking: once the sentence is over, the command opens what it needs.
    /// - Parameter window: an open window the sentence begins with. Then only that one is asked about.
    @discardableResult
    func heard(_ words: String, window: EarlyOpen.Mention? = nil, hasOpened: @escaping @MainActor () -> Bool, open: @escaping @MainActor (SpeculativeTarget) -> Void) -> Task<Void, Never> {
        let during = sentence, find = find, state = AppState.shared
        let privacy = state.enablePrivacyShield, hidden = privacy ? state.excludedAppNameSet() : []
        // A mini app is no reason to open an app with a name like it.
        let places = MiniAppWindows.shared.leavingOutNames(words)
        return Task {
            var mentions = [window].compactMap { $0 }
            if window == nil {
                mentions = await Task.detached(priority: .userInitiated) { await find(places, hidden, privacy) }.value
                guard during == self.sentence else { return }
                self.named(words, mentions.filter { if case .app = $0.target { return true } else { return false } }.count)
            }
            var questions: [Task<Void, Never>] = []
            for (place, mention) in mentions.enumerated() {
                guard during == self.sentence, self.asked.count < Self.mostQuestions else { break }
                let isFirst = place == 0 && !hasOpened()
                guard !self.asked.contains(mention.target), !self.wasInFront.contains(mention.target) else { continue }
                guard self.hasSomethingToGetReady(mention.target, isFirst: isFirst) else {
                    if isFirst { self.wasInFront.append(mention.target) }
                    continue
                }
                self.asked.append(mention.target)
                questions.append(Task {
                    guard await self.ask(isFirst ? .isFirstStep : .isNeeded, mention, words) else {
                        AppState.shared.appendLog("Early: \(mention.name) was named, not opened yet")
                        return
                    }
                    guard during == self.sentence, !self.isForSomebodyElse() else { return }
                    if isFirst, case .app(let name) = mention.target, self.isMoved(name) { return }
                    if isFirst { open(mention.target) } else if case .app(let name) = mention.target, !self.isRunning(name) { self.start(name) }
                })
            }
            for question in questions { await question.value }
        }
    }

    /// An app that runs is ready, but the one the sentence begins with has to come to the front too. A site named further on is left: if it was not meant, its tab would stay behind.
    private func hasSomethingToGetReady(_ target: SpeculativeTarget, isFirst: Bool) -> Bool {
        switch target {
        case .app(let name): return isFirst ? !isInFront(name) : !isRunning(name)
        case .url, .window: return isFirst
        }
    }
}
