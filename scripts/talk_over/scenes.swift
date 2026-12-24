import Foundation

// Makes the scenes the talk-over detector learns from: a made-up voice speaks a reply in a made-up room, and now and
// then a made-up person, a noise or nobody at all is heard over it. Runs the app's own delay finder and filter on what
// the microphone would hear, and writes what the detector gets to see beside what it should say.
//
//     scenes <out> <first> <count> [short]
//
// Every scene comes from its number, so the same numbers give the same scenes. `short`: words of one to three syllables
// instead of sentences. One row per 16 ms block, Float16: the detector's inputs, how much of each band to keep, the level
// of each band, the person's level, and whether the reply under test has begun. See make.sh.

extension TalkOverDetector.Weights {
    /// The detector does not judge here, it only looks.
    init() {
        middle = 1
        memory = 1
        ahead = 2
        let zero: [Float] = [0], three: [Float] = [0, 0, 0], bands = [Float](repeating: 0, count: TalkOverDetector.bands)
        inWeights = [Float](repeating: 0, count: TalkOverDetector.inputs)
        (inBias, gateInput, gateMemory, gateInputBias, gateMemoryBias) = (zero, three, three, three, three)
        (scoreWeights, scoreBias, gainWeights, gainBias) = (zero, zero, bands, bands)
    }
}

/// Without the silence around it.
func trim(_ x: [Float]) -> [Float] {
    let floor = TalkOverRoom.loudness(x) * 0.05
    guard let a = x.firstIndex(where: { abs($0) > floor }), let b = x.lastIndex(where: { abs($0) > floor }) else { return x }
    return Array(x[max(0, a - 320)...min(x.count - 1, b + 800)])
}

func quiet(_ seconds: Double) -> [Float] { [Float](repeating: 0, count: Int(seconds * TalkOverRoom.rate)) }

/// One to three syllables, now and then followed by some more.
func word(_ speaker: inout MadeUpSpeaker, _ r: inout SeededRandom) -> [Float] {
    var x = trim(speaker.phrase(syllables: r.pick([1, 1, 1, 2, 2, 3])))
    if r.next() % 8 == 0 { x += quiet(r.uniform(0.1, 0.4)) + trim(speaker.phrase(syllables: r.pick([1, 2]))) }
    return x
}

let arguments = CommandLine.arguments
guard arguments.count >= 4, let first = Int(arguments[2]), let count = Int(arguments[3]) else { fatalError("scenes <out> <first> <count> [short]") }
let isShort = arguments.count > 4 && arguments[4] == "short"
let kinds = isShort ? ["said", "said", "own", "said", "noise", "said", "own", "said", "noise", "said"]
    : ["own", "said", "said", "own", "talk", "noise", "said", "own", "noise", "said"]
let rowsFile = fopen(arguments[1] + ".f16", "wb")!, listFile = fopen(arguments[1] + ".tsv", "w")!
let window: [Float] = (0..<512).map { sin(.pi * (Float($0) + 0.5) / 512) }
let bands = TalkOverDetector.bands, block = TalkOverListener.block

/// One scene's rows, and its line in the list.
func scene(_ i: Int) -> (rows: [Float16], line: String) {
    let id = "t1-false-\(i)", kind = kinds[i % kinds.count], rate = TalkOverRoom.rate
    var r = SeededRandom(id)
    func reply() -> [Float] {
        var speaker = MadeUpSpeaker("reply\(i)-\(r.next() % 1000)")
        return TalkOverRoom.atLevel(speaker.talk(seconds: r.uniform(1.5, 12)), 0.1)
    }
    func person(_ a: Double, _ b: Double) -> [Float] {
        var speaker = MadeUpSpeaker("person\(i)")
        return isShort ? word(&speaker, &r) : trim(speaker.talk(seconds: r.uniform(a, b)))
    }
    let room = TalkOverRoom(id, echoLevel: i % 17 == 0 ? -95 : r.uniform(-46, -14), personLevel: r.uniform(-40, -22),
                            longestLagMs: i % 5 == 0 ? 250 : 100)
    var played = quiet(0.5)
    if r.next() % 4 != 0 { played += reply() + quiet(r.uniform(0.3, 1.5)) }
    let replyAt = played.count, last = reply()
    played += last
    var over: [Float] = [], distance = r.uniform(0.3, 0.8), level = room.personLevel
    switch kind {
    case "said": over = i % 2 == 0 ? person(0.3, 3) : person(2, 7)
    case "talk":
        over = person(1, 5)
        distance = r.uniform(1.2, 3)
        level = r.uniform(-50, -34)
    case "noise":
        over = TalkOverNoise.make(r.pick(TalkOverNoise.kinds), name: id)
        distance = r.uniform(0.35, 2)
        level = r.uniform(-45, -22)
    default: break
    }
    // Mostly over the reply under test, now and then in the first seconds.
    let start = (r.next() % 6 == 0 ? 0 : replyAt) + Int(r.uniform(0.02, 0.8) * Double(last.count))
    played += [Float](repeating: 0, count: max(0, start + over.count - played.count)) + quiet(1)

    // Benson lowers its voice when somebody speaks, and sometimes raises it again.
    var dips: [(from: Int, to: Int)] = []
    if kind != "own", r.next() % 3 != 0 {
        let a = start + Int(r.uniform(0.08, 0.7) * rate)
        dips.append((a, r.next() % 2 == 0 ? played.count : a + Int(r.uniform(0.5, 1.6) * rate)))
    }
    if kind == "own", r.next() % 4 == 0 {
        let a = replyAt + Int(r.uniform(0.1, 0.8) * Double(last.count))
        dips.append((a, a + Int(r.uniform(0.4, 1.5) * rate)))
    }
    let low = Float(r.uniform(0.06, 0.25)), n = played.count
    for (a, b) in dips {
        for j in min(a, n)..<min(b, n) { played[j] *= max(low, 1 - Float(j - a) / 480) }
        for j in min(b, n)..<min(n, b + 1_600) { played[j] *= low + (1 - low) * Float(j - b) / 1_600 }
    }

    let plain = room.echo(of: played), gain = TalkOverRoom.fromDB(room.echoLevel) / max(1e-7, TalkOverRoom.loudness(plain))
    var echo = plain.map { $0 * gain }
    if r.next() % 7 == 0 {
        // The volume keys.
        let at = Int(r.uniform(0.2, 0.9) * Double(n)), to = TalkOverRoom.fromDB(r.pick([-12, -6, -3, 3, 6]) + r.uniform(-1, 1))
        for j in at..<n { echo[j] *= 1 + (to - 1) * min(1, Float(j - at) / 800) }
    } else if r.next() % 12 == 0 {
        // The lid, or the computer itself, is moved.
        let other = TalkOverRoom(id + "moved"), moved = other.echo(of: played)
        let g = TalkOverRoom.fromDB(room.echoLevel) / max(1e-7, TalkOverRoom.loudness(moved)), at = Int(r.uniform(0.3, 0.9) * Double(n))
        for j in at..<n {
            let k = j - (room.lag - other.lag), v = k >= 0 && k < n ? moved[k] * g : 0, t = min(1, Float(j - at) / 3_200)
            echo[j] = echo[j] * (1 - t) + v * t
        }
    }
    var near = [Float](repeating: 0, count: n)
    if !over.isEmpty {
        let sound = TalkOverRoom.atLevel(room.person(over, distance: distance, name: id), TalkOverRoom.fromDB(level))
        for j in 0..<sound.count where start + j < n { near[start + j] += sound[j] }
    }
    let keep = zip(near, room.noise(n, name: id)).map { $0 + $1 }

    var listener = TalkOverListener(weights: .init()), clean: [Float] = [], inputs: [[Float]] = []
    for k in stride(from: 0, to: n, by: 512) {
        let e = min(n, k + 512)
        let out = listener.process(mic: (k..<e).map { max(-1, min(1, echo[$0] + keep[$0])) }, played: Array(played[k..<e]))
        clean += out.linear
        inputs += out.inputs
    }

    let filter = EchoPathFilter(channels: 1), edges = TalkOverDetector.edges
    func levels(_ x: [Float]) -> [Float] {
        let s = filter.forward(zip(x, window).map { $0 * $1 })
        return (0..<bands).map { b in
            (edges[b]..<edges[b + 1]).reduce(Float(0)) { $0 + s.re[$1] * s.re[$1] + s.im[$1] * s.im[$1] } / Float(edges[b + 1] - edges[b])
        }
    }
    var rows: [Float16] = []
    rows.reserveCapacity(inputs.count * (TalkOverDetector.inputs + 2 * bands + 2))
    for b in 0..<inputs.count {
        let k = b * block, frame = (k - block)..<(k + block)
        let all = frame.map { $0 >= 0 ? clean[$0] : 0 }, good = frame.map { $0 >= 0 ? keep[$0] : 0 }
        let goodLevels = levels(good), restLevels = levels(zip(all, good).map { $0 - $1 })
        rows += inputs[b].map { Float16($0) }
        rows += zip(goodLevels, restLevels).map { Float16(($0 / ($0 + $1 + 1e-9)).squareRoot()) }
        rows += levels(all).map { Float16(log10($0 + 1e-8)) }
        rows += [Float16(log10(near[k..<k + block].reduce(Float(0)) { $0 + $1 * $1 } / Float(block) + 1e-9)), k >= replyAt ? 1 : 0]
    }
    let blocks = inputs.count
    return (rows, "\(i)\t\(kind)\t\(room.echoLevel)\t\(level)\t\(room.drive * room.gain)\t\(replyAt / block)\t\(start / block)\t\(blocks)\n")
}

let lock = NSLock()
nonisolated(unsafe) var next = first
DispatchQueue.concurrentPerform(iterations: 4) { _ in
    while true {
        let i: Int = lock.withLock { next += 1; return next - 1 }
        guard i < first + count else { return }
        autoreleasepool {
            let made = scene(i)
            lock.withLock {
                made.rows.withUnsafeBytes { _ = fwrite($0.baseAddress!, 1, $0.count, rowsFile) }
                fputs(made.line, listFile)
            }
        }
    }
}
fclose(rowsFile)
fclose(listFile)
