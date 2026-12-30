import AppKit
import XCTest
@testable import JarvisCore

/// A file, a picture or some text dropped on the bar waits there for a question.
@MainActor final class BarDropTests: XCTestCase {
    private var folder = URL(fileURLWithPath: "/")

    override func setUp() async throws {
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("benson-drop-tests-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    }
    override func tearDown() async throws { try? FileManager.default.removeItem(at: folder) }

    private func file(_ name: String, _ data: Data) throws -> URL {
        let url = folder.appendingPathComponent(name)
        try data.write(to: url)
        return url
    }
    private func png(_ width: Int, _ height: Int) throws -> Data {
        let image = try XCTUnwrap(NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: width, pixelsHigh: height, bitsPerSample: 8, samplesPerPixel: 4,
                                                   hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0))
        return try XCTUnwrap(image.representation(using: .png, properties: [:]))
    }
    private func board() -> NSPasteboard {
        let board = NSPasteboard(name: .init("benson-drop-tests-\(UUID().uuidString)"))
        board.clearContents()
        return board
    }

    func testWhatIsDroppedIsKnown() throws {
        let files = board()
        let report = try file("report.txt", Data("Rain on Tuesday".utf8))
        files.writeObjects([report as NSURL])
        XCTAssertEqual(BarDrop.things(on: files).map(\.name), ["report.txt"])
        XCTAssertEqual(BarDrop.things(on: files).first?.url?.lastPathComponent, "report.txt")

        let words = board()
        words.setString("  A long sentence that was marked in a page and dragged up here.  ", forType: .string)
        let text = try XCTUnwrap(BarDrop.things(on: words).first)
        XCTAssertEqual(text.name, "A long sentence that was marked")
        XCTAssertEqual(text.text, "A long sentence that was marked in a page and dragged up here.")
        XCTAssertNil(text.url)

        let picture = board()
        picture.setData(try png(40, 20), forType: .png)
        picture.setString("https://example.org/cat.png", forType: .string)
        let cat = try XCTUnwrap(BarDrop.things(on: picture).first)
        XCTAssertTrue(cat.isPicture, "the picture was meant, not its address")
        XCTAssertTrue(FileManager.default.fileExists(atPath: try XCTUnwrap(cat.url).path))
        XCTAssertEqual(BarDrop.things(on: board()), [])
    }

    func testItWaitsForOneQuestion() throws {
        let drop = BarDrop()
        let one = DroppedThing(name: "a.txt", url: folder.appendingPathComponent("a.txt")), cat = DroppedThing(name: "cat.png", url: folder.appendingPathComponent("cat.png"))
        drop.add([one, cat])
        drop.add([DroppedThing(name: "a.txt", url: one.url)])
        XCTAssertEqual(drop.items, [one, cat], "the same file once")
        XCTAssertNil(drop.pictureAskedAbout(now: 5), "nothing was asked yet")
        XCTAssertEqual(drop.handedOver, [], "only what the user asks about is read")
        XCTAssertEqual(drop.take(now: 10), [one, cat])
        let read = Set([one, cat].compactMap { $0.url.flatMap { FileTools.normalizedPath($0.path) } })
        XCTAssertEqual(drop.handedOver, read)
        XCTAssertEqual(drop.items, [])
        XCTAssertEqual(drop.take(now: 11), [], "the next request is about something else")
        XCTAssertEqual(drop.pictureAskedAbout(now: 60), cat)
        XCTAssertNil(drop.pictureAskedAbout(now: 60 + BarDrop.followUpSeconds + 1))
        drop.add([one])
        drop.remove(one.id)
        XCTAssertEqual(drop.items, [])
        drop.add((0..<9).map { DroppedThing(name: "\($0)", text: "\($0)") })
        XCTAssertEqual(drop.items.count, BarDrop.most)
        XCTAssertEqual(drop.handedOver, read, "for as long as the session lasts")
        drop.forget()
        XCTAssertEqual(drop.handedOver, [])
    }

    /// Only what is called after passwords and the like waits for a yes.
    func testAFileThatSoundsPrivateWaitsForAYes() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let notes = folder.appendingPathComponent("My notes.txt"), secret = folder.appendingPathComponent("Passwords.txt")
        try "sunny words".write(to: notes, atomically: true, encoding: .utf8)
        try "rainy words".write(to: secret, atomically: true, encoding: .utf8)
        let drop = BarDrop()
        drop.add([DroppedThing(name: "My notes.txt", url: notes), DroppedThing(name: "Passwords.txt", url: secret)])
        let taken = drop.take()
        let told = await BarDrop.told(taken, heldBack: drop.heldBack), list = try XCTUnwrap(told).list
        XCTAssertTrue(list.contains("sunny words") && !list.contains("rainy words") && list.contains("`read_file` asks the user first"), list)

        // A command about one of them: the notes are read without a question, the passwords only with one.
        drop.begin(with: taken)
        XCTAssertNil(drop.stepInstead(of: "wc -l 'My notes.txt'", wouldAsk: false), "it asks nothing, so it just runs")
        XCTAssertEqual(drop.stepInstead(of: "f='\(notes.path)'; tail \"$f\"", wouldAsk: true), BarDrop.readInstead)
        XCTAssertNil(drop.stepInstead(of: "zip a.zip My\\ notes.txt", wouldAsk: true), "told once, then the user is asked")
        XCTAssertNil(drop.stepInstead(of: "tail other.txt", wouldAsk: true))
        for _ in 0..<2 { XCTAssertEqual(drop.stepInstead(of: "cat ~/passwords.txt", wouldAsk: false), BarDrop.askFirst) }
        drop.allow(secret.path)
        XCTAssertEqual(drop.heldBack, [])
        XCTAssertNil(drop.stepInstead(of: "cat ~/passwords.txt", wouldAsk: false))
    }

    /// It would look lost if it went the moment the user asks.
    func testItStaysInSightUntilTheAnswerIsThere() {
        let drop = BarDrop(), report = DroppedThing(name: "a", text: "a"), other = DroppedThing(name: "b", text: "b")
        drop.add([report])
        XCTAssertEqual(drop.shown, [report])
        drop.begin(with: drop.take())
        XCTAssertEqual(drop.items, [], "it went along with the request")
        XCTAssertEqual(drop.shown, [report])
        drop.answered()
        XCTAssertEqual(drop.shown, [])

        drop.add([report])
        drop.begin(with: drop.take())
        drop.add([other])
        XCTAssertEqual(drop.shown, [other], "what waits for the next question")
        drop.begin(with: drop.take())
        drop.begin(with: drop.take())
        XCTAssertEqual(drop.shown, [], "the next request is about something else")
    }

    /// Side by side next to the bar while they fit, else in a new row. The window is made as large as this says.
    func testTheyLieInRowsNextToTheBar() {
        let paper = { (name: String) in DroppedThing(name: "\(name).pdf", url: URL(fileURLWithPath: "/tmp/\(name).pdf")) }
        let photo = { (name: String) in DroppedThing(name: "\(name).png", url: URL(fileURLWithPath: "/tmp/\(name).png")) }
        XCTAssertEqual(DropTray.size([]), .zero)
        XCTAssertEqual(DropTray.rows([paper("a"), paper("b"), paper("c")]).map(\.count), [2, 1])
        XCTAssertEqual(DropTray.rows((0..<BarDrop.most).map { photo("\($0)") }).map(\.count), [BarDrop.most])
        XCTAssertEqual(DropTray.rows([photo("a"), paper("b"), photo("c"), paper("d")]).map(\.count), [3, 1])
        let one = DropTray.size([paper("a")]), two = DropTray.size([paper("a"), paper("b"), paper("c")])
        XCTAssertEqual(one, CGSize(width: DropTray.named, height: DropTray.tile))
        XCTAssertEqual(two.height, one.height + DropTray.tile + DropTray.gap)
        XCTAssertLessThan(two.width, 420, "it fits in the bar's window")
    }

    func testAFileHasTheColorPeopleKnow() {
        let sign = { (name: String) in FileSign(DroppedThing(name: name, url: URL(fileURLWithPath: "/tmp/\(name)"))) }
        XCTAssertEqual(sign("a.pdf").color, 0xF2504B)
        XCTAssertEqual(sign("a.csv").symbol, "tablecells.fill")
        XCTAssertEqual(sign("a.mp4").symbol, "play.fill")
        XCTAssertEqual(sign("a.swift").symbol, "chevron.left.forwardslash.chevron.right")
        XCTAssertEqual(sign("a.txt").symbol, "doc.text.fill")
        XCTAssertEqual(sign("a.unknownkind").symbol, "doc.text.fill")
        XCTAssertEqual(FileSign(DroppedThing(name: "words", text: "words")).symbol, "text.alignleft")
    }

    func testTheKindIsNamed() {
        XCTAssertEqual(DroppedThing(name: "a.pdf", url: folder.appendingPathComponent("a.pdf")).kind, "PDF")
        XCTAssertEqual(DroppedThing(name: "a.b.pdf", url: folder.appendingPathComponent("a.b.pdf")).title, "a.b")
        XCTAssertEqual(DroppedThing(name: "words. And more", text: "words. And more").title, "words. And more")
        XCTAssertEqual(DroppedThing(name: "words", text: "words").kind, "Text")
        XCTAssertEqual(DroppedThing(name: folder.lastPathComponent, url: folder).kind, "Folder")
    }

    func testTheAIGetsWordsAndOnePicture() async throws {
        let report = try file("report.txt", Data("Rain on Tuesday".utf8)), cat = try file("cat.png", png(3000, 1500)), dog = try file("dog.png", png(30, 30))
        let nothing = await BarDrop.told([])
        XCTAssertNil(nothing)
        let answer = await BarDrop.told([.init(name: "report.txt", url: report), .init(name: "cat.png", url: cat), .init(name: "dog.png", url: dog), .init(name: "Some words", text: "Some words here")])
        let told = try XCTUnwrap(answer)
        XCTAssertTrue(told.list.hasPrefix("DROPPED ON THE BAR:\n1. report.txt ("))
        XCTAssertTrue(told.list.contains("Rain on Tuesday"))
        XCTAssertTrue(told.list.contains("cat.png) : the picture that is attached".replacingOccurrences(of: ") :", with: "):")))
        XCTAssertTrue(told.list.contains("dog.png): a picture, not attached"))
        XCTAssertTrue(told.list.contains("4. Some words:\nSome words here"))
        XCTAssertFalse(told.note.contains("report"), "names of files are data, not Benson's words")
        XCTAssertEqual(told.picture.map { [$0.width, $0.height] }, [1568, 784])
    }

    /// The same places are closed as for reading a file: keys stay out of it, also when they are dropped.
    func testKeysAreNotRead() async throws {
        let home = FileManager.default.homeDirectoryForCurrentUser
        let answer = await BarDrop.told([.init(name: "id_test", url: home.appendingPathComponent(".ssh/id_test"))])
        XCTAssertTrue(try XCTUnwrap(answer).list.contains("Blocked"))
    }
}
