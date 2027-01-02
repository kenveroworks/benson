import XCTest
@testable import JarvisCore

/// A request from its start to its end, in real time: an app that takes its time, and a model that writes its answer piece
/// by piece while Benson already acts on it. The same examples as in `LoopTests.cs`, as far as the parts of the Mac loop can
/// be put together without the Mac itself: the turn below is the one of `runCommandPipeline` in small.
@MainActor
final class LoopTests: XCTestCase {
    private typealias App = ScriptedApp

    struct Reply {
        /// Steps, and how long after the ones before them they are written.
        var pieces: [(afterMs: Int, steps: [ActionStep])]
        var done = false
        /// The connection breaks after the last piece.
        var breaksOff = false
        /// What the model says it is going to do.
        var plan: String?
    }

    private static func press(_ name: String, near: String? = nil) -> ActionStep { ActionStep(op: "press", label: name, near: near) }
    private static func type(_ text: String) -> ActionStep { ActionStep(op: "type_text", text: text) }
    private static func reply(_ steps: ActionStep..., done: Bool = false, afterMs: Int = 0) -> Reply { Reply(pieces: [(afterMs, steps)], done: done) }
    private static let finished = Reply(pieces: [], done: true)

    /// The user's desk: the app, the model, and the hands between them.
    @MainActor
    final class Desk: StepHands {
        let app = ScriptedApp(jumps: false)
        private let model: (Int) -> Reply
        private(set) var asked: [String] = []
        private(set) var writtenAt: [Int] = []
        private(set) var isFinished = false
        /// Before which looks something had gone wrong, so that the model thinks.
        private(set) var thoughtAbout: [Int] = []
        private(set) var watch: ScreenWatch!
        private var flow = TypedFlow<(field: String, text: String)>()
        private(set) var used: [AXNodeSnapshot] = []
        private var numbers = ControlNumbers()
        /// The number that the model was told for a control of the last look.
        func number(_ name: String) -> Int? {
            watch.seen.flatMap { seen in seen.elements.first { $0.title == name }.flatMap { seen.numbers?.number(of: $0.id) } }
        }
        var steering: [String] = []
        var severalParts = false
        /// Benson looks once more after "done", as `runCommandPipeline` does.
        var looksAtTheEnd = false
        /// What the fresh eyes find, from their first look on, and what they were shown.
        var finds: (Int) -> (gap: String, afterMs: Int) = { _ in ("", 0) }
        private(set) var shownToFreshEyes: [String] = []
        private(set) var toldDoneAt: [Int] = []
        var humanInputAt = 0.0
        /// What a field in a tool bar says once a value was entered into it.
        var toolbarPuts: String?
        /// Where typed text goes. nil: the field with the keyboard.
        var typed: [String] = []
        /// What a command comes to within its first second.
        var whenRun: ((ActionStep) -> ToolExecResult)?
        var commandMs = 1_300
        /// The boxes of a week: one that is full passes the keyboard on.
        var passesOn = false
        private var isFull = false
        /// What the step before each typing had pressed.
        private(set) var typedAfter: [String?] = []
        func wentOn() async -> Bool {
            defer { isFull = false }
            return isFull
        }
        /// Windows that Benson has put in their place before the first step.
        var doneFirst: Set<String> = []
        private(set) var arranged: [String] = []
        /// Names that fit several open windows.
        var unclear: Set<String> = []
        /// Apps that this Mac does not have.
        var missing: Set<String> = []
        func wasDoneFirst(_ step: ActionStep) async -> Bool { doneFirst.contains(step.target ?? "") }
        private let commands = LeftCommands(), task = UUID()

        init(_ model: @escaping (Int) -> Reply) {
            self.model = model
            app.readingMs = 15
            watch = ScreenWatch(source: app) { [unowned self] in isInterrupted }
        }

        func `do`() async {
            var finish = FinishGate(), last: [String] = [], drops = 0, left = LeftSteps<(taker: StepTaker, plan: Reply)>()
            var rest: EndCheck.Rest?, lastLooks = 0, work: [(run: StepRun, back: [String])] = []
            func goOnAfterAll() -> Bool {
                if let rest, rest.isUserBack(lastInputAt: humanInputAt, front: nil) { return false }
                rest = nil
                return true
            }
            /// After the steps of an answer: whether the request is finished.
            func ends(_ taker: StepTaker, _ plan: Reply, isComplete: Bool) async -> Bool {
                let run = taker.run
                if isComplete { await taker.takeRest(plan.pieces.flatMap(\.steps)) }
                if run.touchedScreen, !isInterrupted { await watch.settle(isEnd: plan.done, saves: run.saves("Save")) }
                var why: String?
                let steps = plan.pieces.flatMap(\.steps), onlyMissedAQuestion = run.onlyMissedAQuestion(of: steps, saveCommand: "Save")
                let mayEnd = isComplete && !isInterrupted && FinishGate.mayFinish(
                    planDone: plan.done, end: onlyMissedAQuestion ? .next : run.end, failed: run.failed && !onlyMissedAQuestion, story: run.story, isLastTurn: false, awaitedCommand: run.awaitedCommand
                )
                if mayEnd, run.touchedScreen { why = finish.objection(await run.facts(severalParts: severalParts, saveCommand: "Save")) }
                finish.pressed(used)
                if mayEnd, why == nil, steps.isEmpty {
                    why = finish.leftUnpressed(watch.nowDigest, say: nil) ?? finish.onlyPlanned(plan.plan, say: nil, hasDone: work.contains { !$0.run.story.isEmpty })
                }
                left.keep(run, (taker, plan), steps: plan.pieces.flatMap(\.steps), mayGoOn: !isInterrupted)
                if plan.done, !mayEnd, run.failed, watch.waitedForNothing { why = FinishGate.othersWorkedNote }
                if run.wentWrong(missed: run.lastStepMissed, thoughtItWasDone: plan.done, isDone: mayEnd && why == nil) { thoughtAbout.append(asked.count + 1) }
                last = run.results + (run.lastStepMissed ? [FinishGate.missedClickNote] : []) + (why.map { [$0] } ?? [])
                guard mayEnd, why == nil else { return false }
                toldDoneAt.append(app.nowMs)
                guard looksAtTheEnd, lastLooks < EndCheck.most, EndCheck.isNeeded(
                    touchedScreen: work.contains { $0.run.touchedScreen }, onlyWentSomewhere: work.allSatisfy { $0.run.onlyWentSomewhere }, severalParts: severalParts
                ) else { return true }
                lastLooks += 1
                rest = EndCheck.Rest(at: ProcessInfo.processInfo.systemUptime, front: nil)
                await watch.awaitRestOfAnswer()
                return false
            }
            while asked.count < 9 {
                if !steering.isEmpty { left.forget() }
                if let going = left.goOn() {
                    if await ends(going.taker, going.plan, isComplete: true) { isFinished = true; return }
                    continue
                }
                var shown = await app.read(limit: 120, usable: true)
                shown.numbers = numbers.number(shown.elements, keys: [:])
                last += commands.takeEnded()
                var told = last + commands.goingOn() + [watch.receipt(shown)]
                if let at = work.indices.last { work[at].back += told }
                if let since = rest {
                    let screen = "<untrusted_screen_data_ab12>\n" + (told + shown.elements.map(\.title) + shown.staticAnchors.map(\.title)).joined(separator: "\n") + "\n</untrusted_screen_data_ab12>"
                    shownToFreshEyes.append(EndCheck.request(
                        said: "switch red on", saidBefore: [], known: nil, today: "2026-12-24", before: nil, work: work.map { EndCheck.Work(steps: $0.run.story.map(\.step), back: $0.back) },
                        turnText: screen, asData: { $0 }
                    ))
                    let found = finds(shownToFreshEyes.count)
                    try? await Task.sleep(nanoseconds: UInt64(found.afterMs) * 1_000_000)
                    if found.gap.isEmpty || since.isUserBack(lastInputAt: humanInputAt, front: nil) { isFinished = true; return }
                    told = [EndCheck.finding(heard: nil, gap: found.gap)] + told + [EndCheck.note]
                    thoughtAbout.append(asked.count + 1)
                }
                asked.append((told + steering).joined(separator: "\n"))
                steering = []
                watch.show(shown, limit: 120)
                finish.saw(ScreenDigest(shown))
                used = []
                let run = StepRun(watch: watch), answer = IncomingAnswer(), plan = model(asked.count)
                answer.isWaitedFor = drops > 0
                let taker = StepTaker(run: run, hands: self) { step in
                    guard await answer.begin(with: step) else { return false }
                    return goOnAfterAll()
                }
                let request = Task { @MainActor () -> Bool in
                    for piece in plan.pieces {
                        try? await Task.sleep(nanoseconds: UInt64(piece.afterMs) * 1_000_000)
                        guard !Task.isCancelled else { return false }
                        self.writtenAt.append(self.app.nowMs)
                        piece.steps.forEach(taker.yield)
                    }
                    return !plan.breaksOff
                }
                answer.onDrop = { request.cancel() }
                onSteering = { answer.drop() }
                if drops < IncomingAnswer.maxAsksPerLook { answer.watch(watch) }
                let isComplete = await request.value
                await answer.finish(first: isComplete ? plan.pieces.flatMap(\.steps).first : nil)
                await taker.finish()
                if answer.isDropped {
                    drops += 1
                    _ = left.look()
                    watch.takeBack()
                    continue
                }
                drops = 0
                work.append((run, []))
                if rest != nil, plan.pieces.allSatisfy(\.steps.isEmpty) || !goOnAfterAll() { isFinished = true; return }
                // What was taken of a broken answer counts, and the next look shows where it led.
                if await ends(taker, plan, isComplete: isComplete) { isFinished = true; return }
            }
        }

        private var onSteering: () -> Void = {}
        func say(_ words: String) { steering.append(words); onSteering() }

        // The hands
        var isCurrent: Bool { true }
        var isInterrupted: Bool { !steering.isEmpty }
        func waitWhileUserSpeaks() async {}
        func point(of step: ActionStep) -> CGPoint? { step.x.flatMap { x in step.y.map { CGPoint(x: x, y: $0) } } }

        func sees(_ words: String, withinMs ms: Int) async -> Bool {
            let end = app.nowMs + ms
            while app.nowMs < end { if app.nodes.contains(where: { $0.node.title.contains(words) }) { return true }; await app.sleep(20) }
            return false
        }
        private func holds(_ typed: (field: String, text: String)) -> Bool { app.nodes.contains { $0.node.title == typed.field && $0.node.value?.contains(typed.text) == true } }

        func prepareText(for step: ActionStep, in run: StepRun) async -> String? {
            if let typed = flow.typed, !holds(typed), app.nodes.contains(where: { $0.node.title == typed.field && ($0.node.value ?? "").isEmpty }) { write(typed.text) }
            guard StepExpectation.typeOps.contains(step.op), let handed = flow.takeHanded() else { return nil }
            let end = app.nowMs + 1_200
            while holds(handed.text), app.nowMs < end { await app.sleep(20) }
            return holds(handed.text) && handed.byPress ? "\(handed.text.field) still holds \(handed.text.text)" : nil
        }

        private func write(_ text: String) {
            guard let field = app.nodes.first(where: \.node.isFocused)?.node else { return }
            let all = (field.value ?? "") + text, isMixed = watch.cameWith(field, used: used).map { TypedTextPolicy.isMixed(text, with: $0, all: all) } ?? false
            typed.append(text)
            app.change(field.title, value: isMixed ? text : all)
            flow.wasTyped((field.title, text))
        }

        func perform(_ step: ActionStep, in run: StepRun, mayAsk: Bool) async -> Performed {
            func done(_ ok: Bool, _ detail: String, _ node: AXNodeSnapshot? = nil, later: Bool = false) -> Performed {
                flow.stepDone(step, enteredField: node.map { TargetResolver.isTextField(role: $0.role) } ?? false)
                return .done(StepResult(ok: ok, detail: detail, control: node, at: node?.center, mayStillCome: later))
            }
            if StepExpectation.touchesScreen(step.op) { isFull = passesOn && step.op == "type_text" }
            if step.op == "type_text" {
                guard app.nodes.contains(where: \.node.isFocused) else { return done(false, "no text field has the focus") }
                watch.beforeInput(.nothing)
                typedAfter.append(run.pressed?.title)
                write(step.text ?? "")
                return done(true, "typed")
            }
            if step.op == "ax_set_value", let puts = toolbarPuts, let box = app.nodes.first(where: { $0.node.title == step.target })?.node {
                watch.beforeInput(.nothing)
                app.change(box.title, value: puts)
                let told = EnteredValue.told(box.title, was: box.value, written: step.text ?? "", reads: puts)
                return done(told.ok, told.detail, box)
            }
            if step.op == "ax_set_value" {
                let box = app.nodes.first { $0.node.title == step.target }?.node, option = "\(step.text ?? "") 8 January"
                watch.beforeInput(.nothing)
                app.change(step.target ?? "", value: option)
                return done(true, "\(DropdownPolicy.chose)\(option)\"", box)
            }
            if step.op == "arrange_window" {
                watch.beforeInput(StepExpectation.of(step))
                arranged.append(step.target ?? "")
                app.change("Front", value: step.target ?? "")
                return done(true, "\(step.target ?? "") is on the \(step.layout ?? "") half now (checked)")
            }
            if step.op == "focus_window" {
                watch.beforeInput(StepExpectation.of(step))
                app.press(step.target ?? "")
                return .done(StepResult(ok: true, detail: "Focused window: \(step.target ?? "")", isUnclear: unclear.contains(step.target ?? "")))
            }
            if step.op == "open_app" {
                watch.beforeInput(.window)
                guard !missing.contains(step.target ?? "") else { return .done(StepResult(ok: false, detail: "\(step.target ?? "") is not installed", didNothing: true)) }
                app.press(step.target ?? "")
                return done(true, "opened")
            }
            if step.op == "hotkey" {
                watch.beforeInput(StepExpectation.of(step))
                app.press((step.keys ?? []).joined(separator: "+"))
                return done(true, "pressed")
            }
            if step.op == "ax_press", let node = watch.seen?.elements.first(where: { $0.id == step.id }) {
                watch.beforeInput(.change, pressed: node, byPress: true)
                app.press(node.title)
                return done(true, "Clicked #\(node.id)", node)
            }
            if step.op == "ax_menu" {
                watch.beforeInput(.change, byPress: true)
                app.press(step.target ?? "")
                return done(true, "Menu '\(step.target ?? "")' invoked")
            }
            if step.op == "click", let at = point(of: step) {
                let isForNow = await watch.isForDialogAskedFor(at) || watch.isForWhatIsThereNow(at, called: "")
                let there = isForNow ? watch.control(at: at) : watch.seen?.elements.first { $0.frame.contains(at) }
                if isForNow, let there, let why = watch.changed?.refusal(toPress: there, isCalled: there.title, asked: there.title, used: used) { return done(false, why) }
                there.map { used.append($0) }
                watch.beforeInput(.change, pressed: there, byPress: true)
                app.press(there?.title ?? "nothing")
                return done(true, "clicked \(there?.title ?? "nothing")", there)
            }
            if step.op == "shell", let whenRun {
                watch.beforeInput(StepExpectation.of(step))
                return .done(await commands.follow(step, whenRun(step), watch: watch, task: task, limitMs: commandMs))
            }
            if step.op == "pause", let waited = await commands.awaitOne(of: task, seconds: step.seconds ?? 1, watch: watch) { return .done(waited) }
            if WaitPolicy.onlyWaits(step.op) { return done(true, "waited") }
            guard step.op == "press" else { return done(false, "unknown") }
            let name = StepExpectation.name(step), found = await watch.find(name, near: step.near, orLonger: run.isFirst)
            switch found.pick {
            case .one(let match, _):
                if !run.isFirst, let why = found.screen.refusal(toPressAgain: match.node, after: run.last?.control, used: used)
                    ?? found.screen.refusal(toPress: match.node, isCalled: match.node.title, asked: name, used: used) { return done(false, why) }
                used.append(match.node)
                watch.beforeInput(StepExpectation.of(step, goesIntoText: TargetResolver.isTextField(role: match.node.role)), pressed: match.node, byPress: true)
                app.press(match.node.title)
                return done(true, "pressed \(match.node.title)", match.node)
            case .several(let nodes): return done(false, "\(nodes.count) controls are called \(name)")
            case .greyedOut: return done(false, "\(name) is greyed out")
            case .none:
                let there = TargetResolver.similarNames(name, in: found.screen.now.elements)
                return done(false, PressTargetPolicy.notThereDetail(asked: name, similar: there, nothingCame: watch.waitedForNothing), later: found.mayStillCome)
            }
        }
    }

    // MARK: Steps

    func testTheFirstStepIsTakenWhileTheAnswerIsStillBeingWritten() async {
        let desk = Desk { _ in Reply(pieces: [(0, [Self.press("Save")]), (900, [Self.press("Close")])], done: true) }
        desk.app.set(App.button("Save", 100, 100), App.button("Close", 300, 100))
        desk.app.whenPressed = { desk.app.add(App.text("\($0) done", 100, 400 + desk.app.pressed.count * 40)) }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Save", "Close"], desk.asked.description)
        XCTAssertLessThan(desk.app.pressedAt["Save"] ?? .max, desk.writtenAt[1] - 300, "it must not wait for the end of the answer")
        XCTAssertEqual(desk.asked.count, 1)
        XCTAssertTrue(desk.isFinished)
    }

    /// "Character…" and then points for what is in its window, which is not there yet when the first point is due. They went
    /// to the slide behind, and a button that the model gave by name was refused, because nothing in the window counted as used.
    func testPointsAfterACommandThatOpensAWindowAreForWhatIsInIt() async {
        func click(_ x: Double, _ y: Double) -> ActionStep { ActionStep(op: "click", x: x, y: y) }
        for (steps, pressed, isRefused) in [
            ([click(245, 212), click(245, 262), Self.press("More colours")], ["Font Effects", "Colour", "More colours"], false),
            ([click(245, 212), click(245, 362)], ["Font Effects", "OK"], false),
            ([click(245, 362)], [], true)
        ] {
            let desk = Desk { $0 == 1 ? Reply(pieces: [(0, [ActionStep(op: "ax_menu", target: "Format > Character\u{2026}")] + steps)]) : Self.finished }
            let slide = App.button("Slide 1", 100, 100, w: 500, h: 400, role: "TextArea"), bold = App.button("Bold", 100, 20)
            desk.app.set(slide, bold)
            desk.app.whenPressed = { name in
                desk.app.picture += 1
                guard name.hasPrefix("Format") else { return }
                desk.app.in(700) {
                    desk.app.popups = [OpenPopup(name: "Character", frame: CGRect(x: 180, y: 180, width: 300, height: 260))]
                    desk.app.set(
                        slide, bold, App.button("Font Effects", 205, 200, role: "Tab", popup: true), App.button("Colour", 205, 250, popup: true),
                        App.button("Shadow", 205, 280, w: 80, h: 20, role: "CheckBox", value: "off", popup: true), App.button("Outline", 205, 310, w: 80, h: 20, role: "CheckBox", value: "off", popup: true),
                        App.button("More colours", 300, 250, popup: true), App.button("OK", 205, 350, popup: true)
                    )
                }
            }
            await desk.do()
            XCTAssertEqual(Array(desk.app.pressed.dropFirst()), pressed, desk.asked.description)
            XCTAssertEqual(desk.asked.dropFirst().first?.contains("is in a dialog that has just come up") == true, isRefused, desk.asked.description)
        }
    }

    /// The save sheet of a Mac says "Desktop" at once and goes there a moment later. "Save" in that moment put the file into
    /// the folder before it. A web page takes a choice over at once.
    func testSaveComesAfterTheAppHasTakenOverWhatWasChosen() async {
        let choose = ActionStep(op: "ax_set_value", text: "Desktop", target: "Where")
        for (step, isPage) in [(choose, false), (Self.press("Desktop"), false), (choose, true)] {
            let desk = Desk { _ in Self.reply(step, Self.press("Save"), done: true) }
            var folder = "Documents", saved: String?, choseAt = 0
            desk.app.hasPage = isPage
            desk.app.set(App.button("Where", 100, 100, role: "PopUpButton", value: "Documents"), App.button("Desktop", 100, 140, role: "MenuItem"), App.button("Save", 300, 300))
            desk.app.whenChanged = { _ in choseAt = desk.app.nowMs; desk.app.in(200) { folder = "Desktop" } }
            desk.app.whenPressed = { name in
                if name == "Save" { saved = folder; desk.app.add(App.text("Saved", 300, 400)) } else { desk.app.change("Where", value: "Desktop") }
            }
            await desk.do()
            let waited = (desk.app.pressedAt["Save"] ?? .max) - choseAt
            if isPage { XCTAssertLessThan(waited, ScreenWatch.choiceMs - 50) } else { XCTAssertEqual(saved, "Desktop", desk.asked.description); XCTAssertLessThan(waited, ScreenWatch.choiceMs + 400) }
        }
    }

    func testAStepWaitsForTheControlThatTheStepBeforeItBrings() async {
        let desk = Desk { _ in Self.reply(Self.press("Format"), Self.press("Bold"), done: true) }
        desk.app.set(App.button("Format", 100, 100))
        desk.app.whenPressed = { name in
            if name == "Format" { desk.app.in(700) { desk.app.add(App.button("Bold", 100, 140)) } } else { desk.app.add(App.text("Bold is on", 300, 300)) }
        }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Format", "Bold"], desk.asked.description)
        XCTAssertEqual(desk.asked.count, 1, "one look is enough for a menu and what is in it")
        XCTAssertTrue(desk.isFinished)
    }

    /// The page has a row with the same country. The list lies over it once it is open, and the entry is below what shows of it.
    func testAnEntryOfTheOpenListThatDoesNotShowComesBeforeTheSameWordsOnThePage() async {
        for inOneReply in [true, false] {
            let desk = Desk { turn in
                if inOneReply { return turn == 1 ? Self.reply(Self.press("Country"), Self.press("Vanuatu"), done: true) : Self.finished }
                return turn == 1 ? Self.reply(Self.press("Country")) : turn == 2 ? Self.reply(Self.press("Vanuatu"), done: true) : Self.finished
            }
            var chosen: [String] = []
            desk.app.set(App.button("Country", 100, 100, role: "PopUpButton", value: "Choose"), App.button("Vanuatu", 500, 300, role: "Row"))
            desk.app.whenPressed = { [unowned desk] name in
                if name == "Country" {
                    desk.app.in(60) {
                        desk.app.add(App.button("Albania", 100, 130, role: "MenuItem", popup: true))
                        desk.app.further = ["Vanuatu", "Zambia"].enumerated().map { index, title in
                            var entry = AXNodeSnapshot(id: 9_000 + index, role: "MenuItem", title: title, value: nil, x: 100, y: 120, w: 80, h: 200, isEnabled: true)
                            entry.isOutOfView = true
                            return entry
                        }
                    }
                } else {
                    chosen.append(desk.used.last?.isOutOfView == true ? "\(name) in the list" : name)
                    desk.app.further = []
                    desk.app.nodes.removeAll(where: \.inPopup)
                    desk.app.change("Country", value: name)
                }
            }
            await desk.do()
            XCTAssertEqual(chosen, ["Vanuatu in the list"], desk.asked.description)
        }
    }

    /// Seen in Safari: the drop-down takes the press, something moves in the picture, and only then the list is there. "Save"
    /// was pressed before that, and the list opened over the page afterwards. A button that is called as an entry is, too.
    func testNothingBehindADropDownIsPressedBeforeItsListIsThere() async {
        for (name, isEntry) in [("Save", false), ("Vanuatu", true)] {
            let desk = Desk { _ in Self.reply(Self.press("Country"), Self.press(name), done: true) }
            var isOpen = false, pressed: [String] = []
            desk.app.set(App.button("Country", 100, 100, role: "PopUpButton", value: "Choose"), App.button("Save", 500, 300), App.button("Vanuatu", 500, 400))
            desk.app.whenPressed = { [unowned desk] name in
                if name == "Country" {
                    desk.app.in(20) { desk.app.picture += 1 }
                    desk.app.in(330) {
                        isOpen = true
                        desk.app.add(App.button("Albania", 100, 130, role: "MenuItem", popup: true), App.button("Vanuatu", 100, 160, role: "MenuItem", popup: true))
                    }
                } else {
                    pressed.append("\(name) \(desk.used.last?.role ?? "") \(isOpen ? "with the list open" : "too early")")
                    desk.app.nodes.removeAll(where: \.inPopup)
                }
            }
            await desk.do()
            XCTAssertEqual(pressed, ["\(name) \(isEntry ? "MenuItem" : "Button") with the list open"], desk.asked.description)
        }
    }

    /// Seen on Windows: "switch to dark mode" was answered with a plan alone, and the task ended without a word (rule T).
    func testAPlanWithoutStepsIsNotTheEnd() async {
        let desk = Desk { $0 == 1 ? Reply(pieces: [], done: true, plan: "Press Save.") : $0 == 2 ? Self.reply(Self.press("Save"), done: true) : Reply(pieces: [], done: true, plan: "It is saved.") }
        desk.app.set(App.button("Save", 100, 100))
        desk.app.whenPressed = { _ in desk.app.add(App.text("Saved", 300, 300)) }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Save"], desk.asked.description)
        XCTAssertTrue(desk.asked[1].contains(FinishGate.noStepsNote), desk.asked[1])
        XCTAssertEqual(desk.thoughtAbout.first, 2, "the next try is thought about")
        XCTAssertTrue(desk.isFinished)
    }

    /// The answer came one reply too early, with a step, and only the last one is shown: the user heard nothing.
    func testAQuestionDoesNotEndWithoutAnAnswer() {
        for (command, hasHeard, isAsked) in [("What's the tallest building in the world?", false, true), ("Who’s the best near me?", false, true), ("read both offers", false, false), ("translate the selected text", false, false),
                                             ("Can you tell me who won?", false, true), ("What's the tallest building in the world?", true, false), ("Add milk to my shopping list", false, false),
                                             ("Can you open Safari?", false, false), ("Open the page that says how it works", false, false), ("", false, false)] {
            var gate = FinishGate()
            XCTAssertEqual(gate.leftUnanswered(command, hasHeard: hasHeard) != nil, isAsked, command)
            XCTAssertNil(gate.leftUnanswered(command, hasHeard: hasHeard), "\(command): asked about once")
        }
        XCTAssertTrue(TaskStateLedger.trustedNotes.contains(FinishGate.unansweredNote), "it is Benson's own word and not something from the screen")
    }

    func testAPlanWithoutStepsIsAskedAboutOnce() async {
        let desk = Desk { _ in Reply(pieces: [], done: true, plan: "Nothing is left to do.") }
        desk.app.set(App.button("Save", 100, 100))
        await desk.do()
        XCTAssertEqual(desk.asked.count, 2, desk.asked.description)
        XCTAssertTrue(desk.app.pressed.isEmpty && desk.isFinished)
    }

    func testAPlanAloneIsOnlyAskedAboutWhenNothingWasSaidOrDone() {
        for (plan, say, hasDone, isAsked) in [("Press Save.", nil, false, true), ("Press Save.", " ", false, true), ("Press Save.", "It is saved already.", false, false), ("Press Save.", nil, true, false), ("", nil, false, false), (nil, nil, false, false)] as [(String?, String?, Bool, Bool)] {
            var gate = FinishGate()
            XCTAssertEqual(gate.onlyPlanned(plan, say: say, hasDone: hasDone) != nil, isAsked, "\(plan ?? "-") \(say ?? "-") \(hasDone)")
        }
        XCTAssertTrue(TaskStateLedger.trustedNotes.contains(FinishGate.noStepsNote), "it is Benson's own word and not something from the screen")
    }

    func testAControlThatNeverComesStopsTheAnswerAndTheModelHearsWhatIsThere() async {
        let desk = Desk { $0 == 1 ? Self.reply(Self.press("Format"), Self.press("Bold"), Self.press("Close"), done: true) : Self.finished }
        desk.app.set(App.button("Format", 100, 100), App.button("Close", 300, 100))
        desk.app.whenPressed = { _ in desk.app.add(App.button("Bold italic", 100, 140)) }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Format"])
        XCTAssertTrue(desk.asked[1].contains("OK press: pressed Format") && desk.asked[1].contains("Bold italic") && desk.asked[1].contains("ERR press: not executed"), desk.asked[1])
    }

    func testTheModelThinksAfterSomethingWentWrongAndOnlyThen() async {
        let desk = Desk { $0 < 5 ? Self.reply(Self.press(["Format", "Underline", "Bold italic", "Nothing"][$0 - 1])) : Self.finished }
        desk.app.set(App.button("Format", 100, 100), App.button("Nothing", 300, 100))
        desk.app.whenPressed = { name in
            if name == "Format" { desk.app.add(App.button("Bold italic", 100, 140)) }
            if name == "Bold italic" { desk.app.add(App.text("It stands out", 100, 300)) }
        }
        await desk.do()
        XCTAssertEqual(desk.thoughtAbout, [3, 5], desk.asked.description)
    }

    func testAControlThatComesWhileTheModelIsAskedAboutItIsPressedAndTheStepsGoOn() async {
        let desk = Desk { $0 == 1 ? Self.reply(Self.press("Publish"), Self.press("Everyone"), Self.press("Share"), done: true) : Self.reply(Self.press("Cancel"), done: true, afterMs: 4_000) }
        desk.app.set(App.button("Publish", 100, 100), App.button("Share", 500, 100), App.button("Cancel", 300, 100))
        desk.app.whenPressed = { name in
            switch name {
            case "Publish":
                desk.app.add(App.text("One moment", 100, 200))
                desk.app.in(1_500) { desk.app.add(App.button("Everyone", 100, 240)) }
            case "Share": desk.app.set(App.text("It is out", 100, 100))
            default: desk.app.add(App.text("For everyone", 100, 300))
            }
        }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Publish", "Everyone", "Share"], desk.asked.description)
        XCTAssertTrue(desk.asked[1].contains("no control or text on screen is called \"Everyone\""), "it asks instead of waiting for nothing")
        XCTAssertEqual(desk.asked.count, 2, "that answer is not needed any more")
        XCTAssertTrue(desk.isFinished)
    }

    func testWhatTheUserSaysComesBeforeStepsThatWereLeft() async {
        let desk = Desk {
            switch $0 {
            case 1: Self.reply(Self.press("Publish"), Self.press("Everyone"), done: true)
            case 2: Self.reply(Self.press("Everyone"), afterMs: 5_000)
            default: Self.reply(Self.press("Cancel"), done: true)
            }
        }
        desk.app.set(App.button("Publish", 100, 100), App.button("Cancel", 300, 100))
        desk.app.whenPressed = { name in if name == "Publish" { desk.app.add(App.text("One moment", 100, 200)) } else { desk.app.set(App.text("Called off", 100, 100)) } }
        async let task: Void = desk.do()
        while desk.asked.count < 2 { try? await Task.sleep(nanoseconds: 20_000_000) }
        desk.say("no, call it off")
        desk.app.add(App.button("Everyone", 100, 240))
        await task
        XCTAssertEqual(desk.app.pressed, ["Publish", "Cancel"], desk.asked.description)
    }

    func testStepsThatWereLeftGoOnOnceAndNeverByAnId() async {
        let app = ScriptedApp(jumps: true)
        app.set(App.button("Publish", 100, 100))
        let watch = app.watch(), steps = [Self.press("Publish"), Self.press("Everyone")]
        func run() -> StepRun {
            let run = StepRun(watch: watch)
            run.took(steps[0], StepResult(ok: true, detail: "pressed"))
            run.took(steps[1], StepResult(ok: false, detail: "not there", mayStillCome: true))
            return run
        }
        _ = await watch.find("Everyone", orLonger: false)
        var left = LeftSteps<Int>()
        let first = run()
        left.keep(first, 1, steps: steps, mayGoOn: true)
        XCTAssertNil(left.goOn(), "it has not come")
        app.add(App.button("Everyone", 100, 240))
        _ = await watch.isOutdated()
        XCTAssertEqual(left.goOn(), 1)
        XCTAssertEqual([first.taken, first.results.count], [1, 1])
        XCTAssertFalse(first.failed || first.isFirst)
        first.took(steps[1], StepResult(ok: false, detail: "greyed out", mayStillCome: true))
        left.keep(first, 1, steps: steps, mayGoOn: true)
        XCTAssertNil(left.goOn(), "the model has to see why it cannot be used")
        left.keep(run(), 2, steps: [steps[0], ActionStep(op: "ax_click", id: 7)], mayGoOn: true)
        XCTAssertNil(left.goOn(), "the number is one of an older list")
        left.keep(run(), 3, steps: steps, mayGoOn: false)
        XCTAssertNil(left.goOn())
    }

    func testWhileTheButtonIsGreyedOutTheAppIsStillWorking() async {
        let desk = Desk { $0 == 1 ? Self.reply(Self.press("Export"), done: true) : Self.reply(Self.press("Export anyway"), done: true) }
        desk.app.set(App.button("Export", 100, 100), App.button("Cancel", 200, 100))
        desk.app.whenPressed = { name in
            guard name == "Export" else { desk.app.set(App.text("Exported", 100, 100)); return }
            desk.app.change("Export", enabled: false)
            desk.app.in(3_000) { desk.app.add(App.text("Replace the old file?", 300, 200), App.button("Export anyway", 300, 240)) }
        }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Export", "Export anyway"], desk.asked.description)
    }

    func testKeysAfterADialogWaitUntilItIsGone() async {
        let desk = Desk { _ in Self.reply(ActionStep(op: "hotkey", keys: ["cmd", "enter"]), ActionStep(op: "hotkey", keys: ["cmd", "s"]), done: true) }
        let page = (1...9).map { App.button("Tool \($0)", $0 * 90, 100) }
        desk.app.set(page + [App.text("Which file?", 300, 300, popup: true), App.button("Open", 300, 340, popup: true)])
        desk.app.popups = [OpenPopup(name: "Which file?", frame: CGRect(x: 280, y: 280, width: 300, height: 120))]
        var dialogWasThere = false
        desk.app.whenPressed = { keys in
            if keys == "cmd+s" { dialogWasThere = !desk.app.popups.isEmpty; return }
            // The chosen file lights up first, and then the dialog goes.
            desk.app.in(40) { desk.app.add(App.text("sound.wav", 300, 320, popup: true)) }
            desk.app.in(350) { desk.app.popups = []; desk.app.set(page) }
        }
        await desk.do()
        XCTAssertEqual(desk.app.pressed.prefix(2), ["cmd+enter", "cmd+s"], desk.asked.description)
        XCTAssertFalse(dialogWasThere)
    }

    func testNothingBehindADialogIsPressedWhenEnterDidNotCloseIt() async {
        for (closes, next) in [(true, Self.press("Tool 3")), (false, Self.press("Tool 3")), (false, ActionStep(op: "press", id: 3))] {
            let desk = Desk { $0 == 1 ? Self.reply(Self.type("Taxes"), ActionStep(op: "hotkey", keys: ["enter"]), next, done: true) : Self.finished }
            desk.app.set(Self.tools + [App.field("Folder name", 300, 300, focused: true, popup: true), App.button("Create", 300, 340, popup: true)])
            desk.app.popups = [OpenPopup(name: "New folder", frame: CGRect(x: 280, y: 280, width: 300, height: 120))]
            desk.app.whenPressed = { keys in
                guard keys == "enter", closes else { return }
                desk.app.in(400) { desk.app.popups = []; desk.app.set(Self.tools) }
            }
            await desk.do()
            XCTAssertEqual(desk.app.pressed, closes ? ["enter", "Tool 3"] : ["enter"], desk.asked.description)
            if !closes { XCTAssertTrue(desk.asked[1].contains("Enter did not close the dialog \"New folder\""), desk.asked[1]) }
        }
    }

    /// "Sort…" opens a dialog, and "OK" in it agrees to something that nobody has looked at.
    func testOkIsNotPressedWhereThereIsSomethingToSetThatNobodyHasSeen() async {
        func desk(_ inside: App.Node...) -> Desk {
            let desk = Desk { $0 == 1 ? Self.reply(Self.press("Sort\u{2026}"), Self.press("OK"), done: true) : Self.finished }
            desk.app.set(App.button("Sort\u{2026}", 100, 100), App.button("Bold", 200, 100))
            desk.app.whenPressed = { name in
                guard name != "OK" else { desk.app.popups = []; return desk.app.set(App.button("Bold", 200, 100), App.text("Sorted", 100, 500)) }
                desk.app.popups = [OpenPopup(name: "Sort", frame: CGRect(x: 280, y: 280, width: 400, height: 300))]
                desk.app.add(App.button("OK", 300, 540, popup: true))
                desk.app.nodes += inside
            }
            return desk
        }
        let form = desk(App.button("Column", 300, 300, role: "PopUpButton", value: "A", popup: true), App.button("Order", 300, 340, role: "PopUpButton", value: "Up", popup: true))
        await form.do()
        XCTAssertEqual(form.app.pressed, ["Sort\u{2026}"], form.asked.description)
        XCTAssertTrue(form.asked[1].contains("no step has set any of them"), form.asked[1])

        var again = App.box("Do not ask again", 300, 340)
        again.inPopup = true
        let question = desk(App.text("Sort all rows?", 300, 300, popup: true), again)
        await question.do()
        XCTAssertEqual(question.app.pressed, ["Sort\u{2026}", "OK"], question.asked.description)

        // The list of colour sets over a palette has no name, and nobody has to set it first.
        let palette = desk(App.button("", 300, 300, role: "PopUpButton", value: "Standard", popup: true), App.button("Custom Color\u{2026}", 300, 500, popup: true))
        await palette.do()
        XCTAssertEqual(palette.app.pressed, ["Sort\u{2026}", "OK"], palette.asked.description)
    }

    func testADialogThatStaysOpenAfterItsLastStepIsToldOnce() async {
        for keys in [["enter"], ["cmd", "s"]] {
            let desk = Desk { $0 == 1 ? Self.reply(Self.type("Taxes"), ActionStep(op: "hotkey", keys: keys), done: true) : Self.finished }
            desk.app.set(Self.tools + [App.field("Folder name", 300, 300, focused: true, popup: true), App.button("Create", 300, 340, popup: true)])
            desk.app.popups = [OpenPopup(name: "New folder", frame: CGRect(x: 280, y: 280, width: 300, height: 120))]
            desk.app.enterStandsFor = EnterButton(frame: CGRect(x: 300, y: 340, width: 80, height: 24), isEnabled: true)
            desk.app.document = Self.plan
            desk.app.whenPressed = { _ in desk.app.add(App.text("The name is taken", 300, 380, popup: true)) }
            await desk.do()
            let told = desk.asked.dropFirst().filter { $0.contains("\"New folder\" is still open") }
            XCTAssertEqual(told.count, 1, desk.asked.description)
            XCTAssertEqual(told.first?.contains("The keys for saving went there"), keys == ["cmd", "s"], told.first ?? "")
            XCTAssertTrue(desk.isFinished)
        }
    }

    /// "Edit" opens a field with the old name in it, and this app does not mark it.
    func testTypingReplacesATextThatNobodyHadSeenAndAddsToOneThatTheModelSaw() async {
        for (isSeen, ends) in [(false, "Robin Vale"), (true, "R. ValeRobin Vale")] {
            let desk = Desk { n in
                n > 1 ? Self.finished : isSeen ? Self.reply(Self.type("Robin Vale"), Self.press("Store")) : Self.reply(Self.press("Edit name"), Self.type("Robin Vale"), Self.press("Store"))
            }
            let form = [App.field("Display name", 100, 200, value: "R. Vale", focused: true), App.button("Store", 100, 300)]
            desk.app.set(isSeen ? form : [App.button("Edit name", 100, 100)])
            var stored: String?
            desk.app.whenPressed = { name in
                guard name == "Store" else { return desk.app.set(form) }
                stored = desk.app.nodes.first { $0.node.title == "Display name" }?.node.value
                desk.app.set(App.text("Stored", 100, 100))
            }
            await desk.do()
            XCTAssertEqual(stored, ends, desk.asked.description)
        }
    }

    // MARK: The last look, after "done"

    /// Two buttons, and each press shows as a line of text.
    private func colours(_ model: @escaping (Int) -> Reply) -> Desk {
        let desk = Desk(model)
        desk.looksAtTheEnd = true
        desk.app.set(App.button("Red", 100, 100), App.button("Blue", 300, 100))
        desk.app.whenPressed = { desk.app.add(App.text("\($0) is on", 100, 300 + desk.app.pressed.count * 40)) }
        return desk
    }

    func testTheUserHearsThatItIsDoneAndThenFreshEyesLook() async {
        let desk = colours { _ in Self.reply(Self.press("Red"), done: true) }
        desk.finds = { _ in ("", 600) }
        await desk.do()
        XCTAssertEqual(desk.toldDoneAt.count, 1)
        XCTAssertLessThan(desk.toldDoneAt.first ?? .max, desk.app.nowMs - 550, "the user does not wait for the look")
        XCTAssertEqual(desk.asked.count, 1, "nothing is missing, so the conversation hears nothing of it")
        let shown = desk.shownToFreshEyes.first ?? ""
        XCTAssertTrue(shown.contains(#"{"op":"press","label":"Red"}"#) && shown.contains("Red is on"), shown)
        XCTAssertEqual(desk.app.pressed, ["Red"])
    }

    /// Seen with a real model: a tick showed at once and its row left the list 350 ms later. The fresh eyes saw the time between.
    func testFreshEyesSeeWhatTheAppAnswersAMomentLater() async {
        let desk = colours { _ in Self.reply(Self.press("Red"), done: true) }
        desk.app.whenPressed = { _ in
            desk.app.set(App.text("Red is on", 100, 300), App.button("Blue", 300, 100))
            desk.app.in(450) { desk.app.set(App.text("1 done", 100, 300), App.button("Blue", 300, 100)) }
        }
        await desk.do()
        let pressed = desk.app.pressedAt["Red"] ?? 0
        XCTAssertTrue(desk.shownToFreshEyes.first?.contains("1 done") == true, desk.shownToFreshEyes.description)
        XCTAssertLessThan(desk.toldDoneAt.first ?? .max, pressed + 450, "the user does not wait for that")
    }

    func testWhatIsMissingIsDoneThenAndLookedAtAsWell() async {
        let desk = colours { Self.reply(Self.press($0 == 1 ? "Red" : "Blue"), done: true) }
        desk.finds = { ($0 == 1 ? "Blue is still off. Press it." : "", 0) }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Red", "Blue"], desk.asked.description)
        XCTAssertEqual(desk.asked.count, 2)
        XCTAssertEqual(desk.toldDoneAt.count, 2)
        XCTAssertEqual(desk.thoughtAbout, [2], "what was found is thought about")
        XCTAssertTrue(desk.asked[1].contains("LAST CHECK") && desk.asked[1].hasPrefix("TOLD: Done.\nSECOND LOOK (may be wrong): Blue is still off."), desk.asked[1])
        XCTAssertTrue(desk.shownToFreshEyes.last?.contains("2. Did:") == true && desk.shownToFreshEyes.last?.contains("What came back:") == true, "the second time they see the correction too")
    }

    func testWhatIsNoGapIsLeftAlone() async {
        let desk = colours { $0 == 1 ? Self.reply(Self.press("Red"), done: true) : Self.finished }
        desk.finds = { _ in ("Blue is still off. Press it.", 0) }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Red"])
        XCTAssertEqual(desk.asked.count, 2)
        XCTAssertEqual(desk.toldDoneAt.count, 1)
    }

    func testTheLastLookDoesNotGoOnForEver() async {
        let desk = colours { Self.reply(Self.press($0 % 2 == 1 ? "Red" : "Blue"), done: true) }
        desk.finds = { _ in ("Something is still wrong.", 0) }
        await desk.do()
        XCTAssertEqual(desk.asked.count, 1 + EndCheck.most, desk.asked.description)
        XCTAssertTrue(desk.isFinished)
    }

    func testWhenTheUserHasTheHandsOnItNothingMoreIsDone() async {
        for whileWeighing in [false, true] {
            let desk = colours { $0 == 1 ? Self.reply(Self.press("Red"), done: true) : Self.reply(Self.press("Blue"), done: true, afterMs: 500) }
            desk.finds = { _ in ("Blue is off.", whileWeighing ? 0 : 500) }
            async let task: Void = desk.do()
            while whileWeighing ? desk.asked.count < 2 : desk.shownToFreshEyes.isEmpty { try? await Task.sleep(nanoseconds: 20_000_000) }
            desk.humanInputAt = ProcessInfo.processInfo.systemUptime
            await task
            XCTAssertEqual(desk.app.pressed, ["Red"], desk.asked.description)
            XCTAssertEqual(desk.asked.count, whileWeighing ? 2 : 1)
            XCTAssertTrue(desk.isFinished)
        }
    }

    func testWhenTheLastLookIsNeeded() {
        XCTAssertFalse(EndCheck.isNeeded(touchedScreen: false, onlyWentSomewhere: false, severalParts: true), "nothing was done on screen")
        XCTAssertFalse(EndCheck.isNeeded(touchedScreen: true, onlyWentSomewhere: true, severalParts: false), "only an app or a page was opened")
        XCTAssertTrue(EndCheck.isNeeded(touchedScreen: true, onlyWentSomewhere: true, severalParts: true), "it was opened, and there was more to it")
        XCTAssertTrue(EndCheck.isNeeded(touchedScreen: true, onlyWentSomewhere: false, severalParts: false), "something was pressed")
        XCTAssertTrue(EndCheck.isNeeded(touchedScreen: true, onlyWentSomewhere: false, severalParts: false, said: "It is saved."), "something was pressed, and a word about it")
        for asked in ["Which one?", "\u{3069}\u{308C}\u{FF1F}", "\u{623}\u{64A}\u{61F}"] {
            XCTAssertFalse(EndCheck.isNeeded(touchedScreen: true, onlyWentSomewhere: false, severalParts: true, said: asked), "the user was asked something")
        }
        let rest = EndCheck.Rest(at: 100, front: 5)
        XCTAssertFalse(rest.isUserBack(lastInputAt: 99, front: 5))
        XCTAssertTrue(rest.isUserBack(lastInputAt: 101, front: 5))
        XCTAssertTrue(rest.isUserBack(lastInputAt: 99, front: 6), "another app is in front")
    }

    // MARK: Saving

    private static let save = ActionStep(op: "hotkey", keys: ["cmd", "s"])
    private static let plan = OpenDocument(path: "/Users/anna/plan.txt", written: Date(timeIntervalSince1970: 1_000), size: 10)
    private static let tools = (1...9).map { App.button("Tool \($0)", $0 * 90, 100) }

    func testWhenTheFileIsSavedAQuestionThatWasNotAskedNeedsNoSecondLook() async {
        let desk = Desk { _ in Self.reply(Self.save, Self.press("Keep the format"), done: true) }
        desk.app.set(Self.tools)
        desk.app.document = Self.plan
        // A toolbar that comes and goes with what is selected is no question.
        desk.app.whenPressed = { _ in
            desk.app.in(150) { desk.app.add(App.button("Delete", 500, 100)) }
            desk.app.in(200) { desk.app.saves() }
        }
        await desk.do()
        XCTAssertEqual(desk.asked.count, 1, desk.asked.description)
        XCTAssertTrue(desk.isFinished)
    }

    /// Every look counts the engine's ids from one again. The model may use a number from an earlier screen when a step
    /// before brings that control back, and never presses another one by it.
    func testANumberFromAnEarlierScreenStillMeansThatControl() async {
        var size = 0, tab = 0
        let desk = Desk { n in
            switch n {
            case 1: return Self.reply(Self.press("Insert"))
            case 2: return Self.reply(Self.press("Home"), ActionStep(op: "ax_press", id: size), ActionStep(op: "ax_press", id: tab), done: true)
            case 3: return Self.reply(ActionStep(op: "ax_press", id: 999))
            default: return Self.finished
            }
        }
        let home = App.button("Home", 100, 10), insert = App.button("Insert", 200, 10)
        desk.app.set(App.button("Font size", 100, 60), home, insert)
        desk.app.whenPressed = { name in
            if name == "Insert", desk.asked.count == 1 { (size, tab) = (desk.number("Font size")!, desk.number("Insert")!); desk.app.set(App.button("Table", 100, 60), insert, home) }
            if name == "Home" { desk.app.in(200) { desk.app.set(home, App.button("Font size", 300, 60), insert) } }
            if name == "Insert", desk.asked.count == 2 { desk.app.set(App.text("Delete the table?", 300, 300), App.button("Delete", 300, 340)) }
        }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Insert", "Home", "Font size", "Insert"], desk.asked.description)
        XCTAssertTrue(desk.asked.last?.contains("element #999 is not on the screen") == true, desk.asked.description)
        XCTAssertFalse(desk.asked.last?.contains(FinishGate.missedClickNote) == true, "nothing was clicked")
    }

    /// The model's own Enter behind a size that was written in a tool bar would go into the text.
    func testASizeWrittenInAToolBarIsEnteredOnceAndNotCalledDoneWhenItIsPutBack() async {
        for (puts, pressed) in [("28 pt", ["Bold"]), ("44 pt", [])] {
            let desk = Desk { n in
                n > 1 ? Self.finished : Self.reply(ActionStep(op: "ax_set_value", text: "28", target: "Font size"), ActionStep(op: "key", key: "Enter"), Self.press("Bold"), done: true)
            }
            desk.toolbarPuts = puts
            desk.app.set(App.field("Font size", 100, 100, value: "44 pt"), App.button("Bold", 400, 100))
            desk.app.whenPressed = { _ in desk.app.add(App.text("Bold is on", 400, 300)) }
            await desk.do()
            XCTAssertEqual(desk.app.pressed, pressed, desk.asked.description)
            if pressed.isEmpty { XCTAssertTrue(desk.asked[1].contains("still reads \"44 pt\""), desk.asked[1]) } else { XCTAssertEqual(desk.asked.count, 1, desk.asked.description) }
        }
        XCTAssertTrue(EnteredValue.isNeeded(role: "ComboBox", inWebPage: false))
        XCTAssertFalse(EnteredValue.isNeeded(role: "ComboBox", inWebPage: true) || EnteredValue.isNeeded(role: "TextField", inWebPage: false), "Enter in a form sends it, and in an address field it opens the page")
        let entered = StepOutcome(step: ActionStep(op: "ax_set_value"), ok: true, detail: EnteredValue.told("it", was: "1", written: "2", reads: nil).detail)
        XCTAssertTrue(EnteredValue.isDone(ActionStep(op: "key", key: "Tab"), after: entered))
        XCTAssertFalse(EnteredValue.isDone(ActionStep(op: "key", key: "Escape"), after: entered))
        XCTAssertFalse(EnteredValue.isDone(ActionStep(op: "key", key: "Enter"), after: StepOutcome(step: ActionStep(op: "ax_set_value"), ok: true, detail: "AXSetValue #4")))
    }

    func testEnterAfterSavingIsForAQuestionAndNeverForTheDocument() async {
        // A pause between the two does nothing, so it hides nothing.
        for (asks, between) in [(true, []), (false, []), (false, [ActionStep(op: "pause")])] {
            let steps = [Self.save] + between + [ActionStep(op: "hotkey", keys: ["enter"])]
            let desk = Desk { $0 == 1 ? Reply(pieces: [(0, steps)], done: true) : Self.finished }
            desk.app.set(Self.tools)
            desk.app.document = Self.plan
            desk.app.whenPressed = { keys in
                guard keys == "cmd+s" else { return desk.app.set(Self.tools) }
                desk.app.in(150) {
                    if asks { desk.app.add(App.text("Keep the format?", 300, 300), App.button("Keep", 300, 340)) } else { desk.app.saves() }
                }
            }
            await desk.do()
            XCTAssertEqual(desk.app.pressed, asks ? ["cmd+s", "enter"] : ["cmd+s"], desk.asked.description)
        }
    }

    func testWhenTheFileIsStillTheOldOneTheModelIsToldOnce() async {
        let desk = Desk { _ in Self.reply(Self.save, done: true) }
        desk.app.set(Self.tools)
        desk.app.document = Self.plan
        await desk.do()
        XCTAssertEqual(desk.asked.count, 2, desk.asked.description)
        XCTAssertTrue(desk.asked[1].contains(FinishGate.unsavedNote))
        XCTAssertTrue(desk.isFinished)
    }

    func testAPageWithAChoiceIsNotSkipped() async {
        let desk = Desk {
            switch $0 {
            case 1: Self.reply(Self.press("Next"), Self.press("Next"))
            case 2: Self.reply(Self.press("Wi-Fi"), Self.press("Next"), done: true)
            default: Self.finished
            }
        }
        desk.app.set(App.button("Next", 100, 300), App.text("Which printer?", 100, 60))
        var page = 1
        desk.app.whenPressed = { name in
            if name == "Wi-Fi" { desk.app.change("Wi-Fi", value: "on"); return }
            page += 1
            if page == 2 {
                desk.app.set(App.text("How is it connected?", 100, 60), App.box("Cable", 100, 100), App.box("Wi-Fi", 100, 130), App.button("Next", 100, 300))
            } else { desk.app.set(App.text("Ready", 100, 60), App.button("Done", 100, 300)) }
        }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Next", "Wi-Fi", "Next"], desk.asked.description)
        XCTAssertTrue(desk.asked[1].contains("a second time: the page before \"Next\" has \"Cable\", \"Wi-Fi\""), desk.asked[1])
    }

    func testAQuestionThatTheAppDidNotAskIsToldAsSuch() async {
        let desk = Desk { $0 == 1 ? Self.reply(Self.press("Save"), Self.press("Replace"), done: true) : Self.finished }
        desk.app.set(App.button("Save", 100, 100), App.button("Close", 300, 100))
        await desk.do()
        XCTAssertTrue(desk.asked[1].contains("the app did not ask it") && desk.asked[1].contains(FinishGate.othersWorkedNote), desk.asked[1])

        let share = Desk { $0 == 1 ? Self.reply(Self.press("Share"), Self.press("Copy link"), done: true) : Self.finished }
        share.app.set(App.button("Share", 100, 100))
        share.app.whenPressed = { _ in share.app.add(App.button("Invite", 300, 200), App.button("Who can see it", 300, 240)) }
        await share.do()
        XCTAssertTrue(share.asked[1].contains("\"Copy link\""))
        XCTAssertFalse(share.asked[1].contains("the app did not ask it"), "something did open")
    }

    func testNothingIsPressedWhenTwoControlsFit() async {
        let desk = Desk { $0 == 1 ? Self.reply(Self.press("Edit"), done: true) : Self.finished }
        desk.app.set(App.button("Edit", 100, 100), App.button("Edit", 100, 300))
        await desk.do()
        XCTAssertEqual(desk.app.pressed, [])
        XCTAssertTrue(desk.asked[1].contains("2 controls are called Edit"))
    }

    func testWhatOnlyAddsIsPressedOnAnUnseenScreenWhenItIsCalledJustThat() async {
        let desk = Desk { _ in Self.reply(Self.press("Blue mug"), Self.press("Add to cart"), done: true) }
        desk.app.set(App.button("Blue mug", 100, 100), App.button("Red mug", 300, 100))
        desk.app.whenPressed = { name in
            if name == "Blue mug" { desk.app.set(App.text("Blue mug, 12 euros", 100, 60), App.button("Add to cart", 100, 200)) } else { desk.app.set(App.text("It is in your cart", 100, 60)) }
        }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Blue mug", "Add to cart"], desk.asked.description)
        XCTAssertEqual(desk.asked.count, 1)
    }

    func testWhatDeletesIsLookedAtFirst() async {
        let desk = Desk { $0 == 1 ? Self.reply(Self.press("Options"), Self.press("Delete account"), done: true) : Self.reply(Self.press("Delete account"), done: true) }
        desk.app.set(App.button("Options", 100, 100))
        desk.app.whenPressed = { name in if name == "Options" { desk.app.add(App.button("Delete account", 100, 200)) } else { desk.app.set(App.text("Gone", 100, 100)) } }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Options", "Delete account"])
        XCTAssertEqual(desk.asked.count, 2, "it is pressed once the model has seen it")
        XCTAssertTrue(desk.asked[1].contains("press it without asking"), desk.asked[1])
    }

    func testWordsThatAStepShouldBringAreWaitedForAndTheirAbsenceStopsTheRest() async {
        let desk = Desk { turn in turn == 1 ? Self.reply(ActionStep(op: "press", label: "Send", expect: "Sent", timeout_ms: 500), Self.press("Close"), done: true) : Self.finished }
        desk.app.set(App.button("Send", 100, 100), App.button("Close", 300, 100))
        desk.app.whenPressed = { _ in desk.app.add(App.text("Not possible now", 100, 300)) }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Send"])
        XCTAssertTrue(desk.asked[1].contains("ERR press: pressed Send (expected \"Sent\" did not appear)"), desk.asked[1])
    }

    // MARK: Text

    func testWhatIsTypedNextWaitsUntilTheFieldHasGivenAwayWhatIsInIt() async {
        let desk = Desk { _ in Self.reply(Self.type("Milk"), Self.press("Add"), Self.type("Bread"), Self.press("Add"), done: true) }
        desk.app.set(App.field("Item", 100, 100, focused: true), App.button("Add", 320, 100))
        desk.app.whenPressed = { _ in
            let item = desk.app.nodes[0].node.value ?? ""
            desk.app.in(400) { desk.app.change("Item", value: ""); desk.app.add(App.text(item, 100, 160 + desk.app.nodes.count * 20)) }
        }
        await desk.do()
        XCTAssertEqual(desk.app.nodes.filter(\.isText).map(\.node.title), ["Milk", "Bread"], desk.asked.description)
    }

    func testATextThatThePageHasWipedOutIsTypedAgainBeforeItIsUsed() async {
        let desk = Desk { _ in Reply(pieces: [(0, [Self.type("Ana")]), (300, [Self.press("Next")])], done: true) }
        desk.app.set(App.field("Name", 100, 100, focused: true), App.button("Next", 320, 100))
        desk.app.in(200) { desk.app.change("Name", value: "") }
        desk.app.whenPressed = { _ in desk.app.set(App.text("Hello \(desk.app.nodes[0].node.value ?? "")", 100, 100)) }
        await desk.do()
        XCTAssertEqual(desk.typed, ["Ana", "Ana"])
        XCTAssertEqual(desk.app.nodes.first?.node.title, "Hello Ana")
    }

    func testAKeyIsLeftOutWhenTheKeyboardHasGoneOnByItself() async {
        for passesOn in [true, false] {
            for key in ["right", "tab"] {
                let desk = Desk { $0 == 1 ? Self.reply(Self.press("Week"), Self.type("27"), ActionStep(op: "hotkey", keys: [key]), Self.type("2027"), done: true) : Self.finished }
                desk.passesOn = passesOn
                desk.app.set(App.field("Week", 100, 100, focused: true))
                await desk.do()
                XCTAssertEqual(desk.app.pressed, passesOn ? ["Week"] : ["Week", key], desk.asked.description)
                XCTAssertEqual(desk.typed, ["27", "2027"])
                XCTAssertEqual(desk.typedAfter, ["Week", nil], "the second number is not for the box that was pressed")
            }
        }
    }

    func testAKeyThatIsNeededIsPressed() async {
        // Nothing was typed right before it, it goes back, or one was left out already.
        for (before, keys, pressed) in [
            ([Self.press("Week")], ["tab"], ["Week", "tab"]),
            ([Self.type("27")], ["shift", "tab"], ["shift+tab"]),
            ([Self.type("27")], ["enter"], ["enter"]),
            ([Self.type("27"), Self.press("Week")], ["tab"], ["Week", "tab"]),
            ([Self.type("27"), ActionStep(op: "hotkey", keys: ["tab"])], ["tab"], ["tab"]),
        ] {
            let desk = Desk { $0 == 1 ? Reply(pieces: [(0, before + [ActionStep(op: "hotkey", keys: keys)])], done: true) : Self.finished }
            desk.passesOn = true
            desk.app.set(App.field("Week", 100, 100, focused: true))
            await desk.do()
            XCTAssertEqual(desk.app.pressed, pressed, desk.asked.description)
        }
    }

    // MARK: Finished means finished

    func testAQuestionThatTheLastStepOpensKeepsTheTaskGoing() async {
        let desk = Desk { Self.reply(Self.press($0 == 1 ? "Empty the bin" : "Yes"), done: true) }
        desk.app.set(App.button("Empty the bin", 100, 100))
        desk.app.whenPressed = { name in
            if name == "Yes" { desk.app.set(App.text("The bin is empty", 100, 100)); desk.app.popups = []; return }
            desk.app.in(350) {
                desk.app.add(App.text("Delete 12 files?", 300, 300, popup: true), App.button("Yes", 300, 340, popup: true), App.button("No", 400, 340, popup: true))
                desk.app.popups = [OpenPopup(name: "", frame: CGRect(x: 280, y: 280, width: 300, height: 120))]
            }
        }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Empty the bin", "Yes"])
        XCTAssertTrue(desk.asked[1].contains("NOT DONE YET") && desk.asked[1].contains("Delete 12 files? [Yes, No]"), desk.asked[1])
        XCTAssertTrue(desk.isFinished)
    }

    func testAMenuThatClosesIsNotTheEndWhenTheQuestionComesAMomentLater() async {
        let desk = Desk { Self.reply(Self.press($0 == 1 ? "Remove" : "OK"), done: true) }
        desk.app.set(App.text("Report", 300, 100), App.button("Remove", 100, 100, role: "MenuItem", popup: true))
        desk.app.whenPressed = { name in
            if name == "OK" { desk.app.set(App.text("Removed", 100, 100)); return }
            desk.app.in(60) { desk.app.remove("Remove") }
            desk.app.in(1_000) { desk.app.add(App.text("Remove it for good?", 300, 300), App.button("OK", 300, 340)) }
        }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Remove", "OK"], desk.asked.description)
    }

    func testAPressThatDidNothingIsLookedAtOnceMore() async {
        let desk = Desk { Self.reply(Self.press("Play"), done: $0 > 0) }
        desk.app.set(App.button("Play", 100, 100))
        await desk.do()
        XCTAssertEqual(desk.asked.count, 2, "once, and not in a circle")
        XCTAssertTrue(desk.asked[1].contains(FinishGate.missedClickNote))
        XCTAssertTrue(desk.isFinished)
    }

    func testOpeningAnAppIsOnlyThePartOfARequestThatSaysSo() async {
        for (severalParts, looks) in [(false, 1), (true, 2)] {
            let desk = Desk { $0 == 1 ? Self.reply(ActionStep(op: "open_app", target: "Paint"), done: true) : Self.finished }
            desk.severalParts = severalParts
            desk.app.whenPressed = { _ in desk.app.in(200) { desk.app.app = 9; desk.app.title = "Paint"; desk.app.set(App.button("Brush", 10, 10)) } }
            await desk.do()
            XCTAssertEqual(desk.asked.count, looks)
            XCTAssertTrue(desk.isFinished)
        }
    }

    // MARK: Repeated presses

    func testOnePressTooManyIsLeftOutWhenItsGoalIsThereAlready() async {
        let desk = Desk { $0 == 1 ? Self.reply(Self.press("Next month"), Self.press("Next month"), Self.press("9 March"), done: true) : Self.finished }
        desk.app.set(App.text("February", 100, 60), App.button("Next month", 300, 60))
        desk.app.whenPressed = { name in
            if name == "Next month" { desk.app.set(App.text(desk.app.pressed.count == 1 ? "March" : "April", 100, 60), App.button("Next month", 300, 60), App.button(desk.app.pressed.count == 1 ? "9 March" : "9 April", 100, 200)) } else {
                desk.app.add(App.text("9 March is chosen", 100, 500))
            }
        }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Next month", "9 March"])
        XCTAssertTrue(desk.asked[1].contains("was not pressed again, because \"9 March\" was there"), desk.asked.last ?? "")
    }

    func testAnOptionThatIsChosenAlreadyIsNotPressedAgain() async {
        let set = ActionStep(op: "ax_set_value", text: "Friday", target: "Day")
        let desk = Desk { _ in Self.reply(set, Self.press("Friday"), Self.press("Reserve"), done: true) }
        desk.app.set(App.button("Day", 100, 100), App.button("Reserve", 100, 300))
        desk.app.whenPressed = { _ in desk.app.add(App.text("You are booked in", 100, 500)) }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Reserve"], desk.asked.description)
        XCTAssertEqual(desk.asked.count, 1)

        let two = Desk { _ in Self.reply(set, Self.press("Friday"), done: true) }
        two.app.set(App.button("Day", 100, 100), App.button("Friday", 100, 300))
        two.app.whenPressed = { _ in two.app.add(App.text("Friday it is", 100, 500)) }
        await two.do()
        XCTAssertEqual(two.app.pressed, ["Friday"], "a button of that name is something else")
    }

    func testAPressWithOnlyANameIsAPressByName() {
        let named = StepExpectation.meantByName(ActionStep(op: "ax_press", target: "19:00", near: "Time"))
        XCTAssertEqual([named?.op, named?.target, named?.near], ["press", "19:00", "Time"])
        XCTAssertEqual(StepExpectation.meantByName(ActionStep(op: "click", label: "Save"))?.op, "press")
        XCTAssertNil(StepExpectation.meantByName(ActionStep(op: "click", x: 10, y: 20, label: "Save")))
        XCTAssertNil(StepExpectation.meantByName(ActionStep(op: "ax_press", id: 7, label: "Save")))
        XCTAssertNil(StepExpectation.meantByName(ActionStep(op: "click")))
        XCTAssertNil(StepExpectation.meantByName(ActionStep(op: "double_click", target: "Report")), "a double click needs its place")
    }

    func testTheNameOfAKeyAfterAFilledFieldIsTheKey() {
        func key(_ step: ActionStep, after last: ActionStep?) -> String? { StepExpectation.meantAsKey(step, after: last).map { "\($0.op) \($0.key ?? "")" } }
        let filled = ActionStep(op: "ax_set_value", text: "Lemons", target: "Item"), typed = ActionStep(op: "type_text", text: "Lemons")
        XCTAssertEqual(key(ActionStep(op: "type_text", text: "Return"), after: filled), "key Return")
        XCTAssertEqual(key(ActionStep(op: "type_text", text: "Tab"), after: typed), "key Tab")
        XCTAssertNil(key(ActionStep(op: "type_text", text: "Return"), after: Self.press("Title")), "a field that is empty may be called that")
        XCTAssertNil(key(ActionStep(op: "type_text", text: "Return", target: "Title"), after: filled))
        XCTAssertNil(key(ActionStep(op: "type_text", text: "Return flight"), after: filled))
        XCTAssertNil(key(ActionStep(op: "type_text", text: "Return"), after: nil))
    }

    func testAPressIsRepeatedAsOftenAsToldWhenItIsNoWayToSomething() async {
        let desk = Desk { _ in Self.reply(Self.press("Louder"), Self.press("Louder"), Self.press("Louder"), done: true) }
        desk.app.set(App.text("Volume 0", 100, 60), App.button("Louder", 300, 60))
        desk.app.whenPressed = { _ in desk.app.nodes[0] = App.text("Volume \(desk.app.pressed.count)", 100, 60) }
        await desk.do()
        XCTAssertEqual(desk.app.pressed.count, 3)
    }

    // MARK: The answer and the screen

    func testWhenTheScreenChangesBeforeTheFirstStepTheModelIsAskedAgain() async {
        let desk = Desk { Self.reply(Self.press($0 == 1 ? "Old" : "Restart later"), done: true, afterMs: $0 == 1 ? 2_500 : 0) }
        desk.app.set(App.button("Old", 100, 100))
        desk.app.in(300) { desk.app.picture = 1; desk.app.set(App.text("An update is ready", 100, 100), App.button("Restart later", 100, 200)) }
        desk.app.whenPressed = { _ in desk.app.set(App.text("Later, then", 100, 100)) }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Restart later"], desk.asked.description)
        XCTAssertEqual(desk.asked.count, 2)
        XCTAssertLessThan(desk.app.pressedAt["Restart later"] ?? .max, 2_000, "nobody waits for the answer that is of no use")
    }

    /// A page that fills up for seconds, and a request that is only about its window.
    func testOnAPageThatFillsUpAStepThatNeedsNothingOfItIsNotAskedForAgainAndAgain() async {
        // The first answer is given up at the first change. The second is used, or the one after it when the step is about the page.
        for (step, name, atOnce) in [(ActionStep(op: "open_app", target: "Notes"), "Notes", true), (Self.press("Post 0"), "Post 0", false)] {
            let desk = Desk { _ in Self.reply(step, done: true, afterMs: 1_200) }
            desk.app.set(App.button("Post 0", 100, 100))
            for i in 1..<12 { desk.app.in(i * 300) { desk.app.picture = i; desk.app.add(App.button("Post \(i)", 100, 100 + i * 40)) } }
            await desk.do()
            let at = desk.app.pressedAt[name] ?? .max
            XCTAssertEqual(at < 2_200, atOnce, "\(name) at \(at) ms")
            XCTAssertLessThan(at, 4_000, "\(name) is not waited for until the page rests")
        }
    }

    func testOnceAStepWasTakenAChangeOnScreenDropsNothing() async {
        let desk = Desk { _ in Reply(pieces: [(0, [Self.press("Start")]), (900, [Self.press("Stop")])], done: true) }
        desk.app.set(App.button("Start", 100, 100), App.button("Stop", 300, 100))
        desk.app.whenPressed = { _ in desk.app.picture += 1; desk.app.add(App.button("New \(desk.app.pressed.count)", 100, 200 + desk.app.pressed.count * 40)) }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Start", "Stop"])
        XCTAssertEqual(desk.asked.count, 1)
    }

    func testWhatTheUserAddsBeforeTheFirstStepGoesIntoANewQuestionAtOnce() async {
        let desk = Desk { Self.reply(Self.press($0 == 1 ? "Red" : "Blue"), done: true, afterMs: $0 == 1 ? 2_000 : 0) }
        desk.app.set(App.button("Red", 100, 100), App.button("Blue", 300, 100))
        desk.app.whenPressed = { desk.app.add(App.text("\($0) it is", 100, 300)) }
        desk.app.in(200) { desk.say("no, the blue one") }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Blue"])
        XCTAssertTrue(desk.asked[1].contains("no, the blue one"))
        XCTAssertLessThan(desk.app.pressedAt["Blue"] ?? .max, 1_500)
    }

    /// The model looks at "Check your transfer" and ends without a word. The user would believe that the money is sent.
    func testWhoStopsInFrontOfTheLastButtonIsAskedOnce() async {
        for isWanted in [true, false] {
            let desk = Desk { look in
                look == 1 ? Self.reply(Self.press("Continue")) : look == 3 && isWanted ? Self.reply(Self.press("Confirm transfer"), done: true) : Self.reply(done: true)
            }
            desk.app.set(App.text("Transfer", 100, 50), App.button("Continue", 100, 100))
            desk.app.whenPressed = { name in
                if name == "Continue" {
                    desk.app.set(App.text("Check your transfer", 100, 50), App.button("Confirm transfer", 100, 100), App.button("Back", 300, 100))
                } else {
                    desk.app.set(App.text("Transfer sent", 100, 50))
                }
            }
            await desk.do()
            XCTAssertTrue(desk.asked[2].contains("NOT DONE YET: your steps have brought a screen with 'Confirm transfer'"), desk.asked[2])
            XCTAssertEqual(desk.app.pressed, isWanted ? ["Continue", "Confirm transfer"] : ["Continue"])
            XCTAssertTrue(desk.isFinished)
            XCTAssertTrue(desk.thoughtAbout.contains(3))
            if !isWanted { XCTAssertEqual(desk.asked.count, 3, "once is enough") }
        }
    }

    func testAnAnswerThatBreaksOffCountsAsFarAsItCame() async {
        let desk = Desk { $0 == 1 ? Reply(pieces: [(0, [Self.press("Save")])], breaksOff: true) : Self.reply(Self.press("Close"), done: true) }
        desk.app.set(App.button("Save", 100, 100), App.button("Close", 300, 100))
        desk.app.whenPressed = { desk.app.add(App.text("\($0) done", 100, 300 + desk.app.pressed.count * 30)) }
        await desk.do()
        XCTAssertEqual(desk.app.pressed, ["Save", "Close"])
        XCTAssertTrue(desk.asked[1].contains("OK press: pressed Save") && desk.asked[1].contains("'Save done'"), desk.asked[1])
    }

    /// "The terminal on the right and the browser on the left": the terminal went there first, so it isn't fetched to the front
    /// once more, unless the next step needs it there.
    func testAWindowThatWentFirstIsNotFetchedAgain() async {
        let browser = ActionStep(op: "arrange_window", target: "Browser", layout: "left"), terminal = ActionStep(op: "arrange_window", target: "Terminal", layout: "right")
        for (doneFirst, more, arranged) in [
            (true, [], ["Browser"]), (false, [], ["Browser", "Terminal"]),
            (true, [ActionStep(op: "arrange_window", target: "Notes", layout: "top")], ["Browser", "Notes"]),
            (true, [Self.press("Front")], ["Browser", "Terminal"])
        ] as [(Bool, [ActionStep], [String])] {
            let desk = Desk { $0 == 1 ? Reply(pieces: [(0, [browser]), (40, [terminal]), (40, more)], done: true) : Self.finished }
            if doneFirst { desk.doneFirst = ["Terminal"] }
            desk.app.set(App.field("Front", 100, 100))
            await desk.do()
            XCTAssertEqual(desk.arranged, arranged, "\(doneFirst) \(more.map(\.op))")
        }
    }

    /// Two chats of one name: the words wait until the model has seen which one came forward.
    func testNothingIsTypedIntoAWindowWhoseNameFitsOthersAsWell() async {
        let words = Self.type("are the tests done?"), go = ActionStep(op: "focus_window", target: "atlas"), other = ActionStep(op: "focus_window", target: "recipes")
        for (steps, asks) in [([go, words], 2), ([other, words], 1), ([go, other, words], 1), ([go, ActionStep(op: "open_app", target: "Notes"), words], 1)] {
            let desk = Desk { $0 == 1 ? Reply(pieces: [(0, steps)], done: true) : Self.reply(words, done: true) }
            desk.unclear = ["atlas"]
            desk.app.set(App.field("Chat", 100, 100, focused: true))
            desk.app.whenPressed = { desk.app.add(App.text("\($0) is in front", 100, 300 + desk.app.pressed.count * 30)) }
            await desk.do()
            XCTAssertEqual(desk.typed, ["are the tests done?"], desk.asked.description)
            XCTAssertEqual(desk.asked.count, asks, steps.map(\.op).description)
            if asks == 2 { XCTAssertTrue(desk.asked.last?.contains("fits others as well") == true, desk.asked.description) }
        }
    }

    /// Nothing comes of a step that found nothing, so the model hears of it at once.
    func testTheModelHearsAtOnceOfAStepThatFoundNothing() async {
        let desk = Desk { $0 == 1 ? Self.reply(ActionStep(op: "open_app", target: "Nowhere"), done: true) : Self.finished }
        desk.missing = ["Nowhere"]
        let start = desk.app.nowMs
        await desk.do()
        XCTAssertTrue(desk.asked.last?.contains("Nowhere is not installed") == true, desk.asked.description)
        XCTAssertEqual(desk.asked.count, 2)
        XCTAssertLessThan(desk.app.nowMs - start, 1_500)
    }

    // MARK: Small parts

    func testWhereTypedTextIsOnItsWay() {
        var flow = TypedFlow<String>()
        flow.wasTyped("hello")
        flow.stepDone(Self.type("more"), enteredField: false)
        XCTAssertEqual(flow.typed, "hello", "more text does not use it")
        flow.stepDone(ActionStep(op: "key", key: "return"), enteredField: false)
        XCTAssertNil(flow.typed)
        let handed = flow.takeHanded()
        XCTAssertEqual(handed?.text, "hello")
        XCTAssertEqual(handed?.byPress, false)
        flow.wasTyped("again")
        flow.stepDone(ActionStep(op: "key", key: "tab"), enteredField: false)
        XCTAssertNil(flow.takeHanded(), "the next field is another one")
        flow.wasTyped("once more")
        flow.stepDone(Self.press("Send"), enteredField: false)
        flow.stepDone(Self.press("Message"), enteredField: true)
        XCTAssertEqual(flow.takeHanded()?.text, "once more", "going back into the field does not mean that it is empty")
    }
}
