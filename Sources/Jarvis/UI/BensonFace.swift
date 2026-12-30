import AppKit

/// Benson's mascot: a white head that looks over the lower edge of the mark's circle, with the rings of the logo behind it.
/// What it does with its eyes and how far it rises says what Benson is doing. Laid out on the 26-point square of
/// `BensonMark`, the same as on Windows and Linux (BensonFace.cs).
enum BensonFace {
    enum Mood: CaseIterable {
        case ready
        case listening
        /// It looks up, first to one side, then to the other.
        case thinking
        /// It follows the work with its eyes.
        case working
        /// It waits for an answer, with a small hop.
        case asking
        /// Something went well.
        case happy
        /// The microphone is off, or the task is paused.
        case resting
    }

    enum Eyes { case open, closed, smiling }

    struct Pose: Equatable {
        var eyes = Eyes.open
        /// How far the head goes down. Below zero it rises.
        var lift = 0.0
        /// How far the eyes go to the right.
        var lookX = 0.0
        /// How far the eyes go down.
        var lookY = 0.0
        /// The height of open eyes, 1 at rest.
        var open = 1.0
    }

    /// The middle of the left and the right eye, at rest.
    static let leftEye = 9.2, rightEye = 16.8, eyeLine = 14.6
    static let eyeWidth = 3.2, eyeHeight = 7.2
    static let smilingLine = 1.856, closedLine = 1.664
    /// How long it takes from one pose to the next.
    static let changeSeconds = 0.25

    static func mood(_ palette: BensonMark.Palette, _ motion: BensonMark.Motion) -> Mood {
        switch motion {
        case .voice: return .listening
        // A recording runs: it watches.
        case .breathing: return palette == .red ? .ready : .thinking
        case .tapping: return .working
        case .pulsing: return .asking
        case .happy: return .happy
        case .still: return palette == .softBlue || palette == .amber ? .resting : .ready
        }
    }

    /// `seconds` since the mood began. A ready, happy or resting face keeps still. With 0 it is the face for who asked for
    /// less movement. `level` is the voice level from 0 to 1.
    static func pose(_ mood: Mood, seconds: Double, level: Double = 0) -> Pose {
        let v = level.isFinite ? min(max(level, 0), 1) : 0
        switch mood {
        case .ready: return Pose()
        case .listening: return Pose(lift: -1 - 0.8 * v, lookY: -0.26, open: 1.12)
        case .thinking: return Pose(lift: -0.4, lookX: 2.1 * side(seconds, stay: 2.2), lookY: -1.95, open: 0.92 * lids(seconds))
        case .working: return Pose(lookX: -1.95 * side(seconds, stay: 1.4), lookY: 1.3, open: 0.85 * lids(seconds))
        case .asking: return Pose(lift: -1.2 - 1.3 * hop(seconds), open: 1.15 * lids(seconds))
        case .happy: return Pose(eyes: .smiling, lift: -0.8)
        case .resting: return Pose(eyes: .closed, lift: 2.6)
        }
    }

    /// After how long the movements of a mood begin again. Nil: it keeps still.
    static func periods(_ mood: Mood) -> (look: Double?, lids: Double?, hop: Double?) {
        switch mood {
        case .thinking: return (4.4, 3.6, nil)
        case .working: return (2.8, 3.6, nil)
        case .asking: return (nil, 3.6, 2.4)
        case .ready, .listening, .happy, .resting: return (nil, nil, nil)
        }
    }

    /// 1 and -1 by turns, each for `stay` seconds, with a quick glance from one to the other.
    private static func side(_ seconds: Double, stay: Double) -> Double {
        let glance = 0.3
        let t = max(0, seconds).truncatingRemainder(dividingBy: 2 * stay)
        let way = t < stay ? ease(t, stay - glance, stay) : 1 - ease(t, 2 * stay - glance, 2 * stay)
        return 1 - 2 * way
    }

    /// A blink now and then.
    private static func lids(_ seconds: Double) -> Double {
        let every = 3.6, takes = 0.2
        let t = max(0, seconds).truncatingRemainder(dividingBy: every) - (every - takes)
        return t <= 0 ? 1 : 1 - 0.9 * sin(.pi * t / takes)
    }

    private static func hop(_ seconds: Double) -> Double {
        let every = 2.4, takes = 0.5
        let t = max(0, seconds).truncatingRemainder(dividingBy: every) - 0.6
        return t <= 0 || t >= takes ? 0 : sin(.pi * t / takes)
    }

    private static func ease(_ t: Double, _ from: Double, _ to: Double) -> Double {
        let x = min(max((t - from) / (to - from), 0), 1)
        return x * x * (3 - 2 * x)
    }

    /// How wide and high an open eye is. Its ends are round.
    static func eyeSize(_ open: Double) -> CGSize {
        CGSize(width: eyeWidth * (open > 1 ? 1.06 : 1), height: max(eyeHeight * open, 0.7))
    }

    /// The color of the eyes, a dark one of the circle's own.
    static func ink(_ palette: BensonMark.Palette) -> UInt32 {
        switch palette {
        case .blue: return 0x0A2A6B
        case .amber: return 0x6B3300
        case .red: return 0x5A0D08
        case .softBlue: return 0x0C2350
        }
    }

    static func head(scale s: CGFloat) -> CGPath {
        func at(_ x: CGFloat, _ y: CGFloat) -> CGPoint { CGPoint(x: x * s, y: y * s) }
        let path = CGMutablePath()
        path.move(to: at(2.2, 30))
        path.addLine(to: at(2.2, 16.2))
        path.addCurve(to: at(13, 5), control1: at(2.2, 9), control2: at(7, 5))
        path.addCurve(to: at(23.8, 16.2), control1: at(19, 5), control2: at(23.8, 9))
        path.addLine(to: at(23.8, 30))
        path.closeSubpath()
        return path
    }

    /// A closed or smiling eye around (0, 0), a line with round ends.
    static func curvedEye(_ eyes: Eyes, scale s: CGFloat) -> CGPath {
        let (x, y, bend): (CGFloat, CGFloat, CGFloat) = eyes == .smiling ? (2.304, 1.296, -4.464) : (2.24, -0.144, 2.448)
        let path = CGMutablePath()
        path.move(to: CGPoint(x: -x * s, y: y * s))
        path.addQuadCurve(to: CGPoint(x: x * s, y: y * s), control: CGPoint(x: 0, y: bend * s))
        return path
    }
}

/// Whether Benson's mark has the mascot or the pointer.
enum MascotSettings {
    static let defaultsKey = "jarvis.showsMascot"
    static let defaultValue = true
    static let title = "Show the mascot"
    static let detail = "Its face in the bar shows what it is doing. Off shows the pointer instead."

    static func isOn(in defaults: UserDefaults = .standard) -> Bool { defaults.object(forKey: defaultsKey) as? Bool ?? defaultValue }
}

/// The face's layers. Its movements are Core Animation's, like those of the rings: they cost the app nothing.
@MainActor
final class BensonFaceLayer {
    /// The head and the eyes, moved up and down together.
    let layer = CALayer()
    private let head = CAShapeLayer()
    private let eyes = CALayer()
    private var open: [CALayer] = []
    private var closed: [CAShapeLayer] = []
    private var smiling: [CAShapeLayer] = []
    private let scale: CGFloat
    private var mood = BensonFace.Mood.ready

    init(scale: CGFloat) {
        self.scale = scale
        head.path = BensonFace.head(scale: scale)
        head.fillColor = .white
        layer.addSublayer(head)
        layer.addSublayer(eyes)
        for x in [BensonFace.leftEye, BensonFace.rightEye] {
            let place = CGPoint(x: x * scale, y: BensonFace.eyeLine * scale)
            let eye = CALayer()
            eye.position = place
            eyes.addSublayer(eye)
            open.append(eye)
            closed.append(curve(.closed, width: BensonFace.closedLine, at: place))
            smiling.append(curve(.smiling, width: BensonFace.smilingLine, at: place))
        }
        take(BensonFace.pose(.ready, seconds: 0))
    }

    private func curve(_ look: BensonFace.Eyes, width: Double, at place: CGPoint) -> CAShapeLayer {
        let eye = CAShapeLayer()
        eye.path = BensonFace.curvedEye(look, scale: scale)
        eye.fillColor = nil
        eye.lineWidth = width * scale
        eye.lineCap = .round
        eye.position = place
        eyes.addSublayer(eye)
        return eye
    }

    func setContentsScale(_ factor: CGFloat) {
        for shape in [head] + closed + smiling { shape.contentsScale = factor }
    }

    func setInk(_ color: CGColor) {
        open.forEach { $0.backgroundColor = color }
        (closed + smiling).forEach { $0.strokeColor = color }
    }

    /// The caller decides, with its transaction, how long the change takes.
    func show(_ mood: BensonFace.Mood) {
        self.mood = mood
        take(BensonFace.pose(mood, seconds: 0))
    }

    func hear(_ level: Double) {
        layer.transform = shift(0, BensonFace.pose(mood, seconds: 0, level: level).lift)
    }

    func stop() { ([layer, eyes] + open).forEach { $0.removeAllAnimations() } }

    /// The movements of this mood, from its first pose on, again and again.
    func move() {
        let periods = BensonFace.periods(mood)
        let mood = mood
        if let period = periods.look {
            add(to: eyes, "transform", every: period) { [self] in
                let pose = BensonFace.pose(mood, seconds: $0)
                return NSValue(caTransform3D: shift(pose.lookX, pose.lookY))
            }
        }
        if let period = periods.hop {
            add(to: layer, "transform", every: period) { [self] in NSValue(caTransform3D: shift(0, BensonFace.pose(mood, seconds: $0).lift)) }
        }
        if let period = periods.lids {
            let atRest = BensonFace.pose(mood, seconds: 0).open
            for eye in open { add(to: eye, "transform.scale.y", every: period) { BensonFace.pose(mood, seconds: $0).open / atRest } }
        }
    }

    private func take(_ pose: BensonFace.Pose) {
        layer.transform = shift(0, pose.lift)
        eyes.transform = shift(pose.lookX, pose.lookY)
        let size = BensonFace.eyeSize(pose.open)
        for eye in open {
            eye.bounds = CGRect(x: 0, y: 0, width: size.width * scale, height: size.height * scale)
            eye.cornerRadius = size.width * scale / 2
            eye.isHidden = pose.eyes != .open
        }
        closed.forEach { $0.isHidden = pose.eyes != .closed }
        smiling.forEach { $0.isHidden = pose.eyes != .smiling }
    }

    private func shift(_ x: Double, _ y: Double) -> CATransform3D { CATransform3DMakeTranslation(x * scale, y * scale, 0) }

    /// Thirty pictures a second of the same movement as on Windows and Linux, drawn by the window server.
    private func add(to target: CALayer, _ keyPath: String, every period: Double, _ value: (Double) -> Any) {
        let steps = Int(period * 30)
        let animation = CAKeyframeAnimation(keyPath: keyPath)
        // The last one is a hair before the end, where the movement is back at its beginning.
        animation.values = (0...steps).map { value(period * Double($0) / Double(steps) - ($0 == steps ? 0.0001 : 0)) }
        animation.calculationMode = .linear
        animation.duration = period
        animation.repeatCount = .infinity
        // First it goes over into this pose, see `BensonFace.changeSeconds`.
        animation.beginTime = target.convertTime(CACurrentMediaTime(), from: nil) + BensonFace.changeSeconds
        target.add(animation, forKey: "motion")
    }
}
