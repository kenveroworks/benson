import AppKit
import Combine

/// Live: a talk back and forth without Benson's name, while it does what it is asked for. Off until it is switched on in
/// Settings, and it needs the key for OpenRouter.
///
/// Benson listens, decides and acts exactly as it does without Live. A small model says of everything that was said whether
/// something has to be done for it (`LiveDecision`), and only then is it a command. What is left is talk: with a live model
/// (`LiveModel.talksItself`) that one answers, which hears the user and sees the screen but can do nothing. Its answer is
/// held back until it is clear that one is wanted. With Voxtral Benson answers itself, and with no voice its answers are
/// only shown.
@MainActor
final class LiveDesk {
    static let shared = LiveDesk()

    /// What is said before the connection is there is kept: 5 s.
    private static let mostWaiting = 60
    /// What the other end says about the user is about sound it was sent up to so long ago, in seconds.
    private static let comesLate = 1.5
    /// "Stop" so soon after Live has spoken only means that it should be quiet, in seconds.
    private static let hushes = 3.0
    /// So soon, in seconds, after a "stop" over its voice another one is the same word.
    private static let sameStop = 1.5
    /// A connection that was lost sooner than this, in seconds, is not made anew.
    static let shortestToGoOn = 30.0
    /// So long, in seconds, the live model's own words for something wait for the ear's, and longer while the ear is at it.
    private static let waitsForWords = 1.2, waitsForEar = 3.0
    /// What the live model has understood so soon after the ear, in seconds, is the same.
    private static let isTheSame = 4.0
    /// Shorter than this, in seconds, the user has just watched it happen and needs no telling.
    private static let needsNoTelling = 8.0
    /// An answer waits so long, in seconds, for what was decided about the words before it.
    private static let holdsBack = 1.5, holdsBackLonger = 4.0
    /// What was decided longer ago, in seconds, is not about the answer that comes now.
    private static let staysDecided = 20.0

    private var model: LiveModel?
    private var line: (any LiveLine)?
    private var voice: (any LiveSpeaking)?
    private var hearing: LiveHearing?
    private var stopHearing: () -> Void = {}
    private var watching: Set<AnyCancellable> = []
    private var jobs: [Task<Void, Never>] = []
    private var tell: AsyncStream<Told>.Continuation?
    private var isReady = false
    private var endsWhenSilent = false
    private var waiting: [String] = []
    private var answered: Set<String> = []
    private var eyes = LiveEyes()
    private var isLooking = false
    private var lastTalk = 0.0
    private var lastSpoke = -Double.infinity
    /// "Stop" has made it quiet, or stopped what was being done. The next one is meant for Live itself.
    private var hasStopped = false
    /// A "stop" over its voice was counted then. The open microphone may hear the same word once more.
    private var stopHeardAt = -Double.infinity
    private var bill = LiveBill(model: .standard)
    private var said: [String] = []
    /// All of the talk, as it is told to the model when it goes on over a new connection.
    private var talk: [String] = []
    private var saying = ""
    private var connectedAt = 0.0
    private var goesOn = false

    // MARK: What was said, and what was decided about it

    /// When Benson's own ear last had something.
    private var heardAt = -Double.infinity
    /// What only the live model has heard, until it is clear that the ear has missed it.
    private var missed = ""
    private var waitingForEar: Task<Void, Never>?
    /// What the ear says until then has been taken from the live model already.
    private var isTooLateUntil = -Double.infinity
    /// They began while the voice was speaking, and the ear has missed the beginning.
    private var isHalfHeard = false
    /// When the ear had the rest of that.
    private var halfAt: Double?
    private var deciding: (number: Int, task: Task<Void, Never>)?
    private var decided: (isTalk: Bool, at: Double)?
    private var asked = ""

    // MARK: What the live model says

    private struct Answer {
        enum State { case held, plays, dropped }
        var state = State.held
        var sounds: [Data] = []
        /// All of it has come.
        var isWhole = false
    }
    private var answer: Answer?
    /// Somebody has spoken since the live model last answered.
    private var hasSpokenSince = false
    /// It was told to speak about something.
    private var isToldToSpeak = false
    /// The user has begun to speak, and the live model has not answered yet.
    private var isUserTalking = false
    /// OpenAI's model is in the middle of an answer. What it is to know waits until that is over, and so does asking it to
    /// speak about it.
    private var isAnswerOpen = false, isCutOff = false, speaksNext = false
    private var heldNews: [String] = []

    // MARK: What is being done

    /// What Benson last answered while it did something for Live.
    private var reply: String?
    private var hasProblem = false
    /// The last reply has not been told yet, and it is not on the screen.
    private var isUntold = false
    private var wantsWords = false
    private var began = 0.0
    private var started = 0
    /// The ones that are not over yet.
    private var working: Set<Int> = []

    private enum Told: Sendable { case event(LiveEvent), end(LiveEnd) }

    // Replaced in tests.
    var connect: @MainActor (LiveModel, @escaping @Sendable (LiveEvent) -> Void, @escaping @Sendable (LiveEnd) -> Void) -> (any LiveLine)? = { model, hears, ended in
        KeychainStore.load(AppState.shared.liveOffer.isIncluded(model) ? .pro : .openRouter).flatMap { OpenRouterLine(model, key: $0, hears: hears, ended: ended) }
    }
    var makeVoice: (@escaping @Sendable ([Float], Double) -> Void) -> any LiveSpeaking = { LiveSpeaker(played: $0) }
    /// Hands on what the microphone hears, 16 kHz, until what it gives back is called.
    var hearMicrophone: @MainActor (@escaping @Sendable ([Float], Double) -> Void) -> () -> Void = { hears in
        let sixteen = SixteenKilohertz()
        Microphone.alsoHear { hears(sixteen.samples(of: $0), $1) }
        return { Microphone.alsoHear(nil) }
    }
    var picture: @MainActor () async -> Data? = { await JarvisOrchestrator.pictureForOthers(maxWidth: 1_280, quality: 0.6) }
    /// Whether something has to be done, and whether the user wants to hear something. Nil when nobody could say.
    var decide: @MainActor (_ said: String, _ before: String?, _ reply: String?) async -> LiveDecision? = {
        await JarvisOrchestrator.shared.decideForLive($0, before: $1, reply: $2)
    }
    /// Begins at once, and tells when it is over.
    var carryOut: @MainActor (LiveWish) -> Task<LiveOutcome, Never> = { JarvisOrchestrator.shared.carryOutForLive($0) }
    /// Something the user said while Benson is at it: it takes that in, as it does without Live.
    var correct: @MainActor (_ words: String) -> Void = { JarvisOrchestrator.shared.injectSteeringNote($0) }
    /// What is being done waits while the user speaks. That was not about it.
    var goOnWorking: @MainActor () -> Void = { JarvisOrchestrator.shared.voiceHoldHeardNothingForBenson() }
    /// "Scroll down", "open Calendar": nobody has to think about what is meant.
    var startsAtOnce: @MainActor (_ said: String) -> Bool = { JarvisOrchestrator.shared.startsAtOnce($0) }
    /// Something has happened on the screen in this task.
    var hasActed: @MainActor () -> Bool = { JarvisOrchestrator.shared.hasActedInThisTask }
    /// As "sleep" does without Live: it ends, and Benson waits for its name.
    var sleep: @MainActor () -> Void = { JarvisOrchestrator.shared.sleepListening() }
    var isHearing: @MainActor () -> Bool = { WakeAndSTTManager.shared.isHearingUser }
    /// With Voice ID only the user's own voice is acted on, and only the ear can tell whose it was.
    var onlyKnownVoice: @MainActor () -> Bool = { AppState.shared.useSpeakerVerification && VoiceIDSwitch.isReady }
    var isBusy: () -> Bool = { JarvisOrchestrator.shared.hasRunningTask || AppState.shared.pendingConfirmation != nil }
    var isInCall: @Sendable () -> Bool = { AudioOutputProbe.isInCall() }
    /// The microphone is closed for the ear while Live speaks, as it is for Benson's own voice, and only somebody who speaks
    /// over it is heard. True at the end: they are heard from their first word.
    var speaks: @MainActor (Bool) -> Bool = { speaks in
        OthersSound.bensonSpeaks(speaks, hasSamples: true)
        return WakeAndSTTManager.shared.setOutputSpeechMuted(speaks)
    }
    /// `saying`: what the voice says around now, so that the ear does not take it for the user.
    var listenOver: @MainActor (_ saying: String) -> Void = { WakeAndSTTManager.shared.listenOverReply(saying: $0) }
    var hasEcho: @Sendable () -> Bool = { !WakeAndSTTManager.isOutputHeadphonesOrBluetooth() }
    var keepListening: @MainActor () -> Void = { WakeAndSTTManager.shared.openMicUsed() }
    var remember: @MainActor (_ said: String, _ did: String) -> Void = { JarvisOrchestrator.shared.addToConversation($0, $1) }
    var uptime: () -> Double = { ProcessInfo.processInfo.systemUptime }
    var state = AppState.shared

    init() {}

    var isOn: Bool { model != nil }
    /// A live model answers what is only talk.
    var hasLiveModel: Bool { model?.talksItself == true }
    /// The live model is speaking. Benson's own voice has its own way (`DarianTTSPlayer`).
    var isSpeaking: Bool { hasLiveModel && state.live?.phase == .speaking }

    // MARK: - Beginning and ending

    /// The button in the menu.
    func toggle() {
        guard !isOn else { return end() }
        Task { await start() }
    }

    func start() async {
        let isInCall = isInCall
        let isCall = await Task.detached(priority: .userInitiated) { isInCall() }.value
        guard !isOn, let problem = begin(isInCall: isCall) else { return }
        say(problem)
    }

    /// Nil when it has begun, or why it has not.
    func begin(isInCall: Bool) -> String? {
        let offer = state.liveOffer
        guard offer.isThere else { return "Live needs an OpenRouter key. You can add one in Settings, under Model." }
        guard state.isWakeListeningEnabled, !state.isMuted else { return "I\u{2019}m muted, so I can\u{2019}t hear you. Unmute me first." }
        guard !isInCall else { return "You\u{2019}re in a call. Live would hear the others too, so it stays off." }
        guard state.notes == nil else { return "I\u{2019}m taking notes. Live can start when they\u{2019}re done." }
        guard !isOverLimit else { return SpendingGuard.dailyLimitReply(limitUSD: state.dailySpendLimitUSD) }
        let model = offer.model
        (talk, saying, goesOn, connectedAt) = ([], "", false, uptime())
        if model.talksItself {
            let (stream, tell) = AsyncStream.makeStream(of: Told.self)
            guard let line = connect(model, { tell.yield(.event($0)) }, { tell.yield(.end($0)) }) else { return "I couldn\u{2019}t start Live." }
            (self.line, self.tell) = (line, tell)
            jobs = [Task { [weak self] in for await told in stream { self?.hear(told) } }]
        }
        self.model = model
        (isReady, endsWhenSilent, waiting, answered, said, eyes, bill) = (false, false, [], [], [], LiveEyes(), LiveBill(model: model, isIncluded: offer.isIncluded(model)))
        (heardAt, missed, waitingForEar, isTooLateUntil, isHalfHeard, halfAt) = (-.infinity, "", nil, -.infinity, false, nil)
        (deciding, decided, asked, working, reply, lastSpoke) = (nil, nil, "", [], nil, -.infinity)
        (hasStopped, stopHeardAt, isUntold) = (false, -.infinity, false)
        forgetAnswer()
        lastTalk = uptime()
        state.beginLive(tells: model.talksItself)
        jobs.append(Task { [weak self] in await self?.watch() })
        if let line {
            state.appendLog("Live: connecting to \(model.name)")
            line.send(LiveMessage.setUp(LiveMessage.instructions(name: AssistantName.current), for: model))
            listen()
        } else {
            state.appendLog("Live: on, with \(model.name)")
            let voice = model == .silent ? nil : state.voiceReplyChoice.nearestVoxtral
            state.live = LiveSign(phase: .listening, voice: voice)
            if let voice { VoxtralVoice.shared.warmUp(voice) }
            SoundCuePlayer.shared.play(.wake)
        }
        state.$isListeningPausedForLock.combineLatest(state.$isWakeListeningEnabled).first { $0 || !$1 }
            .sink { [weak self] _ in Task { @MainActor in self?.end() } }
            .store(in: &watching)
        state.isSessionAwake = true
        keepListening()
        return nil
    }

    private func forgetAnswer() {
        (answer, hasSpokenSince, isToldToSpeak, isUserTalking) = (nil, false, false, false)
        (isAnswerOpen, isCutOff, speaksNext, heldNews) = (false, false, false, [])
    }

    private func listen() {
        let hearing = LiveHearing { [weak self] sound in
            let message = LiveMessage.sound(sound)
            // One after the other, in the order they were heard.
            DispatchQueue.main.async { MainActor.assumeIsolated { self?.sendSound(message, seconds: Double(sound.count) / 2 / Double(LiveMessage.rate)) } }
        }
        self.hearing = hearing
        let voice = makeVoice { samples, seconds in
            hearing.played(samples, at: seconds)
            TalkOverMonitor.shared.played(samples, at: seconds)
        }
        voice.onTurn = { [weak self] in self?.turned(speaks: $0) }
        self.voice = voice
        stopHearing = hearMicrophone { hearing.hear($0, at: $1) }
        state.$isMuted.combineLatest(state.$phase)
            .sink { [weak self] isMuted, phase in
                hearing.setDeaf(isMuted || phase == .confirming)
                // Benson asks for a yes, and the answer is not for the live model.
                if phase == .confirming { self?.hush() }
            }
            .store(in: &watching)
    }

    /// OpenRouter closes some talks after two minutes, and all after 30. The user need not notice: what was said goes along to
    /// a new connection, which OpenRouter checks like the first. False: it is over.
    private func goOn(after why: LiveEnd) -> Bool {
        guard why.mayGoOn, isReady, !endsWhenSilent, uptime() - connectedAt >= Self.shortestToGoOn, !isOverLimit, let tell,
              let line = connect(bill.model, { tell.yield(.event($0)) }, { tell.yield(.end($0)) }) else { return false }
        voice?.answerEnded()
        keepWords()
        pay(bill.rest())
        state.appendLog("Live: goes on over a new connection, \(bill.summary)")
        (self.line, isReady, goesOn, connectedAt) = (line, false, true, uptime())
        (waiting, answered, eyes, bill) = ([], [], LiveEyes(), LiveBill(model: bill.model, isIncluded: state.liveOffer.isIncluded(bill.model)))
        forgetAnswer()
        line.send(LiveMessage.setUp(LiveMessage.instructions(name: AssistantName.current, soFar: talk), for: bill.model))
        return true
    }

    private func keepWords() {
        let words = saying.trimmingCharacters(in: .whitespacesAndNewlines)
        saying = ""
        if !words.isEmpty { talk = talk.suffix(60) + ["You: \(words)"] }
    }

    func end(_ why: String? = nil) {
        guard let model else { return }
        self.model = nil
        line?.close()
        line = nil
        tell?.finish()
        tell = nil
        stopHearing()
        stopHearing = {}
        watching = []
        voice?.close()
        (voice, hearing) = (nil, nil)
        jobs.forEach { $0.cancel() }
        jobs = []
        deciding?.task.cancel()
        waitingForEar?.cancel()
        (deciding, waitingForEar) = (nil, nil)
        if model.talksItself { pay(bill.rest()) }
        state.appendLog(model.talksItself ? "Live: ended, \(bill.summary)" : "Live: ended")
        state.endLive()
        if !said.isEmpty { remember("(talked live)", "Talked live with the user. What they said in it:\n\(said.joined(separator: "\n").suffix(1_500))") }
        // What it did not get to tell is shown after all.
        let untold = isUntold && state.isReplyOnlySpoken ? state.replyText : nil
        if let why { say([why, untold].compactMap { $0 }.joined(separator: "\n\n")) } else if let untold { state.showReply(untold, speak: false) }
    }

    /// "Live mode" and "live mode off", said or typed. True: it was that.
    func take(_ said: String) -> Bool {
        if isOn, LiveOrders.ends(said, wakeWord: state.wakeWord) {
            end()
            return true
        }
        guard state.usesLive, state.liveOffer.isThere, LiveOrders.starts(said, wakeWord: state.wakeWord) else { return false }
        if !isOn { Task { await start() } }
        return true
    }

    // MARK: - What the user says

    /// What Benson itself heard the user say while Live is on. What needs no thinking begins at once.
    /// `isScrolled`: the scrolling in it is done already.
    func heardToo(_ said: String, fromOpenSession: Bool = true, isScrolled: Bool = false) {
        if take(said) { return goOnWorking() }
        if WakeAndSTTManager.isExplicitStopIntent(said, wakeWord: state.wakeWord) {
            goOnWorking()
            return wasStopped(hadTask: false)
        }
        lastTalk = uptime()
        // Microsoft does not write down what it hears.
        if model == .realtime { heard(said) }
        if let at = halfAt, uptime() - at > Self.isTheSame { (isHalfHeard, halfAt) = (false, nil) }
        if isHalfHeard {
            state.appendLog("Live: spoken over, so only the live model has heard all of it")
            // Google's models tell what it was, a moment before or after this.
            if model == .realtime { isHalfHeard = false } else { halfAt = uptime() }
            return goOnWorking()
        }
        guard uptime() >= isTooLateUntil else { return state.appendLog("Live: heard later than by the live model") }
        (heardAt, missed) = (uptime(), "")
        if !isScrolled, !isBusy(), startsAtOnce(said) {
            isDecided(isTalk: false)
            return begin(LiveWish(words: said, isCertain: !fromOpenSession), wantsWords: false)
        }
        consider(isScrolled ? "\(said) (the scrolling in this is done)" : said, isOwn: true)
    }

    /// The page moved as soon as the user said so.
    func hasScrolled() {
        if isOn { isDecided(isTalk: false) }
    }

    /// What was said just before, for what "it" and "yes" mean. Empty when Benson itself has said all of it.
    var context: String {
        guard hasLiveModel else { return "" }
        let last = (talk + (saying.isEmpty ? [] : ["You: \(saying)"])).suffix(8).joined(separator: "\n").suffix(1_200)
        return last.isEmpty ? "" : "LIVE TALK (you and the user are talking live. This only tells what their words are about; what they want done is the command):\n\(last)"
    }

    private func heard(_ words: String) {
        said.append(words)
        talk = talk.suffix(60) + ["They: \(words)"]
    }

    /// The live model tells what it heard. Mostly the ear has it as well.
    private func liveHeard(_ words: String) {
        guard isHalfHeard || uptime() - heardAt > Self.isTheSame else { return }
        missed += missed.isEmpty ? words : " \(words)"
        guard waitingForEar == nil else { return }
        waitingForEar = Task {
            let clock = ContinuousClock(), since = clock.now
            while !missed.isEmpty, !isHalfHeard, (clock.now - since) / .seconds(1) < (isHearing() ? Self.waitsForEar : Self.waitsForWords) {
                try? await Task.sleep(for: .milliseconds(30))
                guard isOn, !Task.isCancelled else { return }
            }
            let words = missed
            (waitingForEar, missed, isHalfHeard, halfAt) = (nil, "", false, nil)
            guard !words.isEmpty else { return }
            isTooLateUntil = uptime() + 2
            state.appendLog("Live: the live model\u{2019}s words, because the ear has none")
            consider(words, isOwn: false)
        }
    }

    /// Asks what is to come of it, and does that. One after the other, in the order they were said.
    private func consider(_ words: String, isOwn: Bool) {
        let before = deciding, at = uptime(), number = (before?.number ?? 0) + 1
        decided = nil
        deciding = (number, Task {
            let lastSaid = talk.last { $0.hasPrefix("You: ") }?.dropFirst(5)
            let decision = await decide(words, asked.isEmpty ? nil : asked, lastSaid.map(String.init))
            await before?.task.value
            guard isOn, !Task.isCancelled else { return }
            if deciding?.number == number { deciding = nil }
            act(on: decision ?? .byItsWords(words, wakeWord: state.wakeWord), words, isOwn: isOwn, age: uptime() - at)
        })
    }

    private func act(on decision: LiveDecision, _ words: String, isOwn: Bool, age: Double) {
        if decision.isOver {
            state.appendLog("Live: they want it to end")
            // What is being done goes on. Nothing else is heard without the name again.
            if isBusy() {
                end()
                state.isSessionAwake = false
            } else {
                sleep()
            }
            return goOnWorking()
        }
        let isBensons = decision.needsDoing || !hasLiveModel && decision.wantsWords
        state.appendLog("Live: \(decision.needsDoing ? "to be done" : decision.wantsWords ? "talk" : "nothing to do or to say")")
        isDecided(isTalk: !decision.needsDoing && decision.wantsWords)
        guard isBensons else { return goOnWorking() }
        // A card hears its own answers. Nothing that comes from here can be one.
        guard state.pendingConfirmation == nil else { return goOnWorking() }
        let isBusy = isBusy()
        // Only what the ear has heard may change what is being done.
        guard isOwn || !isBusy && !onlyKnownVoice() else {
            goOnWorking()
            return bring("They wanted something \(isBusy ? "changed" : "done"), and it was not heard clearly. Ask them to say it again, in one short sentence.", isWorthTelling: true)
        }
        if isBusy {
            wantsWords = wantsWords || decision.wantsWords
            state.live?.isQuiet = !wantsWords
            return correct(words)
        }
        begin(LiveWish(words: words, isOwn: isOwn, isCertain: decision.isSure, age: age), wantsWords: decision.wantsWords)
    }

    private func begin(_ wish: LiveWish, wantsWords: Bool) {
        (reply, hasProblem, self.wantsWords, asked, began) = (nil, false, wantsWords, wish.words, uptime())
        state.live?.isWorking = true
        state.live?.isQuiet = !wantsWords
        talk = talk.suffix(60) + ["(Being done: \(wish.words))"]
        started += 1
        working.insert(started)
        bring("Being done now: \(wish.words)", isWorthTelling: false)
        let number = started, began = began, work = carryOut(wish)
        jobs.append(Task {
            let came = await work.value
            working.remove(number)
            guard isOn, !Task.isCancelled else { return }
            lastTalk = uptime()
            if number == started {
                state.live?.isWorking = isBusy()
                state.live?.isQuiet = false
            }
            let told = reply?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            talk.append(came.isDone ? "(Done. \(told))" : "(Stopped before it was done.)")
            guard came.isDone else { return bring("That was stopped before it was done.", isWorthTelling: false) }
            let isWorthTelling = told.isEmpty
                ? wantsWords || !came.hasActed || uptime() - began >= Self.needsNoTelling
                : isWorthTelling(told, hasActed: came.hasActed, began: began)
            isUntold = isUntold && isWorthTelling
            bring(!isWorthTelling ? "That is done, and they can see it. \(told)"
                : told.isEmpty ? "That is done. Tell them so in two or three words."
                : "That is done. What came of it: \(told)\nTell them that now, in one or two short sentences.", isWorthTelling: isWorthTelling)
        })
    }

    /// Simple things are seen. What was asked, what went wrong and what took long is told.
    private func isWorthTelling(_ reply: String, hasActed: Bool, began: Double) -> Bool {
        wantsWords || hasProblem || !hasActed || uptime() - began >= Self.needsNoTelling || ShortAnswerWindow.replyInvitesAnswer(reply)
    }

    /// "Stop", Esc twice or the button. With nothing else to stop, it is meant for Live.
    func wasStopped(hadTask: Bool) {
        let hushes = state.live?.phase == .speaking || uptime() - lastSpoke < Self.hushes
        let isTheSame = uptime() - stopHeardAt < Self.sameStop
        stopHeardAt = -.infinity
        hush()
        if !hadTask, isTheSame { return }
        if !hadTask, hasStopped || !hushes { return end() }
        hasStopped = true
    }

    /// "Stop", heard over its voice with nothing else to stop.
    func stopSaidOver() {
        hush()
        if isOn { (hasStopped, stopHeardAt) = (true, uptime()) }
    }

    /// Quiet at once: the user speaks over it, or said so.
    func hush() {
        if answer?.state == .plays { keepWords() }
        answer?.state = .dropped
        voice?.hush()
    }

    /// Benson's own voice begins or ends, in a talk without a live model.
    func bensonSpeaks(_ isSpeaking: Bool) {
        guard isOn, !hasLiveModel else { return }
        state.live?.phase = isSpeaking ? .speaking : .listening
        lastTalk = uptime()
        if isSpeaking { hasStopped = false } else { lastSpoke = lastTalk }
    }

    // MARK: - What the other end tells

    private func hear(_ told: Told) {
        guard isOn else { return }
        switch told {
        case .end(let why): if !goOn(after: why) { end(why.words) }
        case .event(let event): hear(event)
        }
    }

    private func hear(_ event: LiveEvent) {
        switch event {
        case .ready:
            guard !isReady else { return }
            isReady = true
            state.appendLog("Live: connected in \(Int((uptime() - connectedAt) * 1_000)) ms")
            connectedAt = uptime()
            if !goesOn {
                lastTalk = uptime()
                state.live?.phase = .listening
                SoundCuePlayer.shared.play(.wake)
            }
            waiting.forEach { line?.send($0) }
            waiting = []
            look()
        case .hearsSpeech:
            lastTalk = uptime()
            // It stops for a sound that was none of the user's. What is here of its answer is still said.
            if isSpeaking, let hearing, hearing.silentFor > Self.comesLate {
                return state.appendLog("Live: it stopped although nobody spoke")
            }
            (hasSpokenSince, isUserTalking) = (true, true)
            // Their turn gets an answer of its own.
            (isCutOff, speaksNext) = (isAnswerOpen, false)
            (isHalfHeard, halfAt, isToldToSpeak) = (isSpeaking, nil, false)
            if isSpeaking { state.appendLog("Live: stopped talking, because it heard somebody") }
            voice?.hush()
            if answer?.state != .plays { saying = "" }
            keepWords()
            (answer, decided) = (nil, nil)
            look(asTheySpeak: true)
        case .heard(let words):
            lastTalk = uptime()
            // Google's models say that somebody speaks only when it is over their own voice. This comes a second later.
            hasSpokenSince = true
            heard(words)
            liveHeard(words)
        case .says(let words):
            isAnswerOpen = true
            if answer?.state != .dropped { saying += words }
        case .sound(let samples):
            lastTalk = uptime()
            (isAnswerOpen, isUserTalking) = (true, false)
            bill.said += Double(samples.count) / 2 / Double(LiveMessage.rate)
            play(samples)
        case .answerEnded:
            // Cut off by the user, who is still speaking.
            if !isCutOff { isUserTalking = false }
            (isAnswerOpen, isCutOff) = (false, false)
            if answer?.state == .held { answer?.isWhole = true } else { answerIsOver() }
            let (late, isWorthTelling) = (heldNews, speaksNext)
            (heldNews, speaksNext) = ([], false)
            if !late.isEmpty { tell(late, isWorthTelling: isWorthTelling) }
            if endsWhenSilent, !isSpeaking { end() }
        case .asks(let id, let tool):
            (isAnswerOpen, isUserTalking) = (true, false)
            use(tool, id)
        case .costs(let total): pay(bill.isNow(total))
        case .failed(let why): state.appendLog("Live: \(why.prefix(200))")
        }
    }

    // MARK: - Whether it is heard

    private func play(_ samples: Data) {
        if answer?.isWhole != false {
            // One that was never decided about makes room for the next.
            answer = Answer()
            if isToldToSpeak || endsWhenSilent {
                answer?.state = .plays
                isToldToSpeak = false
            } else {
                holdBack()
            }
        }
        switch answer?.state {
        case .held: answer?.sounds.append(samples)
        case .plays: if state.phase != .confirming { voice?.play(samples) }
        case .dropped, nil: break
        }
    }

    /// What was decided may be there already, and mostly comes a moment later.
    private func holdBack() {
        if let decided, uptime() - decided.at < Self.staysDecided { return letAnswer(play: decided.isTalk) }
        jobs.append(Task {
            let clock = ContinuousClock(), since = clock.now
            while answer?.state == .held, (clock.now - since) / .seconds(1) < (deciding != nil || waitingForEar != nil || isHearing() ? Self.holdsBackLonger : Self.holdsBack) {
                try? await Task.sleep(for: .milliseconds(30))
                guard isOn, !Task.isCancelled else { return }
            }
            guard answer?.state == .held else { return }
            // Nobody could say. When nobody has spoken either, it is talking to itself.
            letAnswer(play: hasSpokenSince)
        })
    }

    private func isDecided(isTalk: Bool) {
        decided = (isTalk, uptime())
        letAnswer(play: isTalk)
    }

    private func letAnswer(play: Bool) {
        guard let held = answer, held.state == .held else { return }
        answer?.state = play ? .plays : .dropped
        answer?.sounds = []
        if !play { state.appendLog("Live: its answer is not needed") }
        if play, state.phase != .confirming { held.sounds.forEach { voice?.play($0) } }
        if held.isWhole { answerIsOver() }
    }

    private func answerIsOver() {
        // What nobody has heard was not said.
        if answer?.state != .plays { saying = "" }
        answer = nil
        hasSpokenSince = false
        voice?.answerEnded()
        if isSpeaking { listenOver(saying) }
        keepWords()
    }

    private func turned(speaks isSpeaking: Bool) {
        state.live?.phase = isSpeaking ? .speaking : .listening
        lastTalk = uptime()
        hearing?.setSpeaks(isSpeaking, at: lastTalk)
        if isSpeaking {
            hasStopped = false
            if working.isEmpty, heldNews.isEmpty { isUntold = false }
            let hearing = hearing, hasEcho = hasEcho
            Task.detached(priority: .userInitiated) { hearing?.setHasEcho(hasEcho()) }
        } else {
            lastSpoke = lastTalk
        }
        let isHeardWhole = speaks(isSpeaking)
        if isSpeaking {
            listenOver(saying)
        } else {
            if isHeardWhole { isHalfHeard = false }
            // A short yes is an answer now, and not a stray word.
            if let last = talk.last, last.hasPrefix("You: "), ShortAnswerWindow.replyInvitesAnswer(last) { ShortAnswerWindow.open(forSeconds: 20) }
            if endsWhenSilent { end() }
        }
    }

    private func use(_ tool: String, _ id: String) {
        guard answered.insert(id).inserted else { return }
        func answer(_ words: String, isWorthTelling: Bool) { tell([LiveMessage.outcome(of: id, words)], isWorthTelling: isWorthTelling, isAnswer: true) }
        guard LiveTool(rawValue: tool) == .endLive else { return answer("There is no tool of that name.", isWorthTelling: false) }
        endsWhenSilent = true
        answer("Say goodbye in two words.", isWorthTelling: true)
        jobs.append(Task {
            try? await Task.sleep(for: .seconds(4))
            if !Task.isCancelled, isOn, !isSpeaking { end() }
        })
    }

    /// Something for the live model to know, and mostly not to talk about.
    private func bring(_ words: String, isWorthTelling: Bool) {
        guard hasLiveModel else { return }
        let news = LiveMessage.news(words), told = isWorthTelling ? news : Array(news.prefix(1))
        if !isReady {
            isToldToSpeak = isToldToSpeak || isWorthTelling
            waiting += told
        } else {
            tell(Array(news.prefix(1)), isWorthTelling: isWorthTelling)
        }
    }

    /// Nothing is said to it in the middle of its answer: Google's models stop for that and begin anew. Only what it has asked
    /// for itself (`isAnswer`) they wait for. OpenAI's is asked to speak when it is not speaking, and nobody is talked over.
    private func tell(_ messages: [String], isWorthTelling: Bool, isAnswer: Bool = false) {
        let isGoogle = bill.model.isGoogle
        if isAnswerOpen, !(isGoogle && isAnswer) {
            heldNews += messages
            speaksNext = speaksNext || isWorthTelling
            return
        }
        messages.forEach { line?.send($0) }
        guard isWorthTelling, isGoogle || !isUserTalking else { return }
        (isAnswerOpen, isToldToSpeak) = (true, true)
        line?.send(LiveMessage.goOn)
    }

    /// What Benson has to say while Live is on. With a live model that one tells it, and Benson does not speak. Without one
    /// it is only not spoken when the user can see it anyway. False: it is to be spoken.
    func tells(_ reply: String, isProblem: Bool = false) -> Bool {
        guard isOn else { return false }
        if !working.isEmpty { (self.reply, hasProblem) = (reply, isProblem) }
        guard hasLiveModel else { return !working.isEmpty && !isWorthTelling(reply, hasActed: hasActed(), began: began) }
        isUntold = true
        if working.isEmpty { bring("Tell them this now, in one short sentence: \(reply)", isWorthTelling: true) }
        return true
    }

    // MARK: - What it hears and sees

    private func sendSound(_ message: String, seconds: Double) {
        guard isOn else { return }
        guard isReady else {
            waiting = waiting.suffix(Self.mostWaiting - 1) + [message]
            return
        }
        bill.heard += seconds
        line?.send(message)
    }

    private func look(asTheySpeak: Bool = false) {
        guard line != nil, isReady, !isLooking, state.phase != .confirming, !state.isMuted, bill.model.isGoogle || asTheySpeak else { return }
        isLooking = true
        Task {
            defer { isLooking = false }
            guard let jpeg = await picture(), let small = await Task.detached(priority: .utility, operation: { LiveEyes.small(jpeg) }).value, isOn else { return }
            guard eyes.isNew(small) else { return }
            bill.pictures += 1
            line?.send(LiveMessage.picture(jpeg, for: bill.model))
        }
    }

    /// Looks at the screen, and at whether it is time to end.
    private func watch() async {
        var turns = 0
        while !Task.isCancelled, isOn {
            try? await Task.sleep(for: .seconds(LiveEyes.every))
            guard !Task.isCancelled, isOn else { return }
            turns += 1
            look()
            if turns % 5 == 0 {
                let isInCall = isInCall
                if await Task.detached(priority: .utility, operation: { isInCall() }).value { return end("Live ended: you\u{2019}re in a call, and it would hear the others too.") }
            }
            check()
        }
    }

    func check() {
        guard isOn else { return }
        if isBusy() { lastTalk = uptime() }
        if uptime() - lastTalk >= bill.model.longestSilence { return end("Live ended, because nobody has said anything for a while.") }
        if isOverLimit { return end(SpendingGuard.dailyLimitReply(limitUSD: state.dailySpendLimitUSD)) }
        // Benson needs no name for as long as it is on.
        keepListening()
    }

    // MARK: - Money

    private var isOverLimit: Bool { SpendingGuard.isOverDailyLimit(todaySpendUSD: state.todaySpendUSD + bill.estimatedNotPaid, dailyLimitUSD: state.spendLimitTodayUSD) }

    private func pay(_ usd: Double) {
        guard usd > 0 else { return }
        state.recordUsage(inputTokens: 0, cachedReadTokens: 0, outputTokens: 0, estimatedUSD: usd, provider: "OpenRouter")
    }

    private func say(_ words: String) {
        state.appendLog("Jarvis: \(words)")
        state.showReply(words)
    }
}

/// What a session costs. OpenRouter says it as it goes on. Until it does, it is worked out from the list prices.
struct LiveBill {
    let model: LiveModel
    /// In Benson Pro. Nobody pays for it on top.
    let isIncluded: Bool
    /// Seconds.
    var heard = 0.0, said = 0.0
    var pictures = 0
    private(set) var told: Double?

    init(model: LiveModel, isIncluded: Bool = false) { (self.model, self.isIncluded) = (model, isIncluded) }

    var estimated: Double { heard / 60 * model.perMinuteHeard + said / 60 * model.perMinuteSaid + Double(pictures) * model.perPicture }
    /// Counts toward the daily limit before it is on the books.
    var estimatedNotPaid: Double { told == nil && !isIncluded ? estimated : 0 }

    /// What has come on top since the last time.
    mutating func isNow(_ total: Double) -> Double {
        defer { told = max(total, told ?? 0) }
        return max(0, total - (told ?? 0))
    }

    /// At the end: nothing when OpenRouter has said what it cost.
    func rest() -> Double { estimatedNotPaid }

    var summary: String {
        "\(Int(heard)) s heard, \(Int(said)) s spoken, \(pictures) pictures, " + (isIncluded ? "included in \(BensonPro.name)" : "\(SpendingGuard.formatUSD(told ?? estimated))\(told == nil ? " by the list prices" : "") (list: \(String(format: "$%.4f", estimated)))")
    }
}

/// Something Benson does because of what was said in Live.
struct LiveWish: Equatable, Sendable {
    var words: String
    /// The user's words, as Benson's ear heard them. Otherwise the live model's, in which nothing counts as asked for.
    var isOwn = true
    /// It was said to Benson: the decision says so, or its name was in it.
    var isCertain = true
    /// How long ago it was said, in seconds.
    var age = 0.0
}

struct LiveOutcome: Equatable, Sendable {
    /// False: it was stopped, or something else took its place.
    var isDone = true
    /// Something happened on the screen.
    var hasActed = false
}

/// What is to come of something that was said in Live.
struct LiveDecision: Equatable, Sendable {
    /// Something has to be done on the Mac, or looked up. Otherwise it is talk.
    var needsDoing: Bool
    /// The user wants to hear something back.
    var wantsWords: Bool
    /// They want the talk itself to end: "go to sleep now", "bye Benson".
    var isOver = false
    /// False: nobody could be asked, so whether it was for Benson at all is still open.
    var isSure = true

    /// Without the model that decides.
    static func byItsWords(_ said: String, wakeWord: String) -> LiveDecision {
        let isTask = QuickAnswerPolicy.classify(said, wakeWord: wakeWord) == .task
        return LiveDecision(needsDoing: isTask, wantsWords: !isTask || said.contains("?"), isSure: false)
    }
}
