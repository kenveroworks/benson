import AppKit
import SwiftUI
import XCTest
@testable import JarvisCore

/// Images: what goes out for one, what comes back, and what the user sees and keeps of it. Nothing here reaches an AI.
@MainActor
final class ImageTests: XCTestCase {
    private var folder = URL(fileURLWithPath: NSTemporaryDirectory()).appendingPathComponent("benson-images-\(UUID().uuidString)")

    override func tearDown() async throws { try? FileManager.default.removeItem(at: folder) }

    private static func jpeg(_ width: Int = 64, _ height: Int = 36, _ color: NSColor = .systemTeal) -> Data {
        let bitmap = NSBitmapImageRep(
            bitmapDataPlanes: nil, pixelsWide: width, pixelsHigh: height, bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
            colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0
        )!
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: bitmap)
        NSGradient(starting: color, ending: .systemIndigo)?.draw(in: NSRect(x: 0, y: 0, width: width, height: height), angle: 70)
        NSGraphicsContext.restoreGraphicsState()
        return bitmap.representation(using: .jpeg, properties: [:])!
    }

    private final class Sent {
        var prompts: [String] = []
        var before: [ImageRequest.Picture?] = []
        var fails: (any Error)?
        /// Fails the first send only — the failover path (spec §5.10).
        var firstFailure: (any Error)?
        var size = (64, 36)
        var takes: Duration?
        /// What the desk logged, for the failover's announcement.
        var logs: [String] = []
        /// What was put on the desktop, and whether macOS turns it down.
        var desktops: [String] = []
        var turnsDown = false
        /// The wallpaper there is now.
        var wallpaper: ImageRequest.Picture?
    }

    private func desk(
        _ sent: Sent = Sent(), minutes: Int = 240, now: @escaping () -> Date = { Date() },
        failover: (@MainActor (ImageModel, any Error) -> ImageModel?)? = nil
    ) -> ImageDesk {
        var means = ImageDesk.Means()
        means.model = { ImageModels.all[0] }
        means.send = { prompt, before, _ in
            sent.prompts.append(prompt)
            sent.before.append(before)
            if let takes = sent.takes { try? await Task.sleep(for: takes) }
            if sent.prompts.count == 1, let first = sent.firstFailure { throw first }
            if let error = sent.fails { throw error }
            return ImageRequest.Picture(data: Self.jpeg(sent.size.0, sent.size.1), kind: .jpeg, memory: Data("{\"data\":\"\(sent.prompts.count)\"}".utf8))
        }
        // Hermetic by default: the failover stand-in is the test's, never the machine's truth.
        means.failoverTarget = failover ?? { _, _ in nil }
        means.log = { sent.logs.append($0) }
        means.keptMinutes = { minutes }
        means.folder = folder.appendingPathComponent("Images")
        means.downloads = folder.appendingPathComponent("Downloads")
        means.wallpapers = folder.appendingPathComponent("Wallpapers")
        means.wallpaper = { sent.wallpaper }
        means.putOnDesktop = { file in
            guard !sent.turnsDown else { throw CocoaError(.fileReadUnknown) }
            sent.desktops.append(file.lastPathComponent)
        }
        means.now = now
        try? FileManager.default.createDirectory(at: means.downloads, withIntermediateDirectories: true)
        return ImageDesk(means: means)
    }

    private func settle(_ desk: ImageDesk, file: StaticString = #filePath, line: UInt = #line) async {
        for _ in 0..<400 where desk.isMaking { try? await Task.sleep(for: .milliseconds(10)) }
        XCTAssertFalse(desk.isMaking, file: file, line: line)
    }

    private func files(_ name: String) -> [String] {
        ((try? FileManager.default.contentsOfDirectory(atPath: folder.appendingPathComponent(name).path)) ?? []).sorted()
    }

    // MARK: - What goes out

    func testTheModelIsTheOneWhoseKeyIsThere() {
        func id(_ picked: String?, _ prefersOpenAI: Bool, _ openRouter: Bool, _ openAI: Bool) -> String? {
            ImageModels.inUse(picked: picked, prefersOpenAI: prefersOpenAI, hasOpenRouterKey: openRouter, hasOpenAIKey: openAI)?.id
        }
        XCTAssertEqual(id("", false, true, true), "google/gemini-nano-banana-3")
        XCTAssertEqual(id(nil, true, true, true), "gpt-image-2.6-flare")
        XCTAssertEqual(id("", false, false, true), "gpt-image-2.6-flare")
        XCTAssertEqual(id("", true, true, false), "google/gemini-nano-banana-3")
        XCTAssertEqual(id("gpt-image-2.6-sunburst", false, true, true), "gpt-image-2.6-sunburst")
        XCTAssertEqual(id("gpt-image-2.6-sunburst", false, true, false), "google/gemini-nano-banana-3", "its key is gone")
        XCTAssertNil(id("", false, false, false))
    }

    func testOpenRouterGetsTheWordsAndMayKeepNothing() throws {
        let request = try ImageRequest(model: ImageModels.all[0], key: "k", prompt: "a red boat").request()
        XCTAssertEqual(request.url?.absoluteString, "https://openrouter.ai/api/v1/images")
        XCTAssertEqual(request.value(forHTTPHeaderField: "Authorization"), "Bearer k")
        let body = try XCTUnwrap(JSONSerialization.jsonObject(with: XCTUnwrap(request.httpBody)) as? NSDictionary)
        XCTAssertEqual(body, ["model": "google/gemini-nano-banana-3", "prompt": "a red boat", "resolution": "2K", "provider": ["zdr": true, "data_collection": "deny"]] as NSDictionary)
    }

    func testAChangeTakesTheImageAndWhatItsMakerGaveWithIt() throws {
        let data = Self.jpeg(), address = "data:image/jpeg;base64,\(data.base64EncodedString())"
        var request = ImageRequest(model: ImageModels.all[0], key: "k", prompt: "make it blue", before: .init(data: data, kind: .jpeg, memory: Data(#"{"format":"google-gemini-v1","data":"abc"}"#.utf8)))
        let body = request.body() as NSDictionary
        XCTAssertEqual(body["input_references"] as? NSArray, [["type": "image_url", "image_url": ["url": address]]] as NSArray)
        XCTAssertEqual(body["image_edit_details"] as? NSArray, [["format": "google-gemini-v1", "data": "abc"]] as NSArray)

        request = ImageRequest(model: ImageModels.all[2], key: "k", prompt: "make it blue", before: .init(data: data, kind: .jpeg, memory: Data("state".utf8)))
        XCTAssertEqual(request.url.absoluteString, "https://api.openai.com/v1/images/edits")
        XCTAssertEqual(request.body() as NSDictionary, [
            "model": "gpt-image-2.6-flare", "prompt": "make it blue", "size": "auto", "quality": "medium", "output_format": "jpeg", "store": false,
            "images": [["image_url": address]], "encrypted_edit_state": "state"
        ] as NSDictionary)
        XCTAssertEqual(ImageRequest(model: ImageModels.all[2], key: "k", prompt: "x").url.absoluteString, "https://api.openai.com/v1/images/generations")
    }

    // MARK: - What comes back

    func testTheAnswerIsReadWithItsPrice() throws {
        let data = Self.jpeg(), text = data.base64EncodedString()
        let router = try XCTUnwrap(ImageRequest.reply(from: Data(#"{"created":1,"data":[{"b64_json":"\#(text)","media_type":"image/png","image_edit_details":[{"data":"abc"}]}],"usage":{"prompt_tokens":12,"completion_tokens":1680,"cost":0.05}}"#.utf8), model: ImageModels.all[0]))
        XCTAssertEqual(router.picture, .init(data: data, kind: .jpeg, memory: Data(#"{"data":"abc"}"#.utf8)), "what it is stands in its first bytes")
        XCTAssertEqual(router.usage.estimatedUSD, 0.05)
        XCTAssertEqual(router.usage.outputTokens, 1680)
        let openAI = try XCTUnwrap(ImageRequest.reply(from: Data(#"{"data":[{"b64_json":"\#(text)"}],"usage":{"input_tokens":1000,"input_tokens_details":{"text_tokens":200,"image_tokens":800},"output_tokens":2000}}"#.utf8), model: ImageModels.all[2]))
        XCTAssertNil(openAI.picture.memory)
        XCTAssertEqual(openAI.usage.estimatedUSD, (200 * 5 + 800 * 8 + 2000 * 30) / 1_000_000, accuracy: 0.000_001)
    }

    func testWhatIsNoImageIsNotTaken() {
        let page = Data("<html></html>".utf8).base64EncodedString()
        for answer in ["", "{}", #"{"data":[]}"#, #"{"data":[{"b64_json":"%%"}]}"#, #"{"data":[{"b64_json":"\#(page)"}]}"#] {
            XCTAssertNil(ImageRequest.reply(from: Data(answer.utf8), model: ImageModels.all[0]), answer)
        }
        XCTAssertEqual(ImageRequest.Kind(Data([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0])), .png)
        XCTAssertEqual(ImageRequest.Kind(Data("RIFF1234WEBPVP8 ".utf8)), .webp)
        XCTAssertNil(ImageRequest.Kind(Data("RIFF1234WAVE".utf8)))
    }

    func testWhatWentWrongIsSaidInPlainWords() {
        func words(_ status: Int, _ body: String = "") -> String { ImageRequest.explain(LLMClientError.httpError(status, body)) }
        XCTAssertEqual(words(400, #"{"error":{"code":"moderation_blocked"}}"#), "The AI turned this one down. Say it in other words.")
        XCTAssertEqual(words(402), "Your AI account has no credit left.")
        XCTAssertEqual(words(429, "insufficient_quota"), "Your AI account has no credit left.")
        XCTAssertEqual(words(429), "Your AI is busy. Try again in a moment.")
        XCTAssertEqual(words(401), "Your AI provider turned the key down.")
        XCTAssertTrue(words(403, "Your organization must be verified to use the model").contains("verified"))
        XCTAssertEqual(ImageRequest.explain(URLError(.timedOut)), "The image took too long. Try again.")
        XCTAssertTrue(ImageRequest.explain(ImageRequest.Problem.noKey).contains("OpenRouter or OpenAI key"))
    }

    // MARK: - The desk

    func testAnImageShowsAsSoonAsItIsThere() async throws {
        let sent = Sent(), desk = desk(sent)
        desk.make("a small red boat, at sea", isChange: false)
        XCTAssertTrue(desk.isShowing && desk.isMaking, "its card is there before the image")
        XCTAssertNil(desk.picture)
        XCTAssertTrue(try XCTUnwrap(desk.note()).contains("still being made"))
        await settle(desk)
        let picture = try XCTUnwrap(desk.picture)
        XCTAssertEqual(picture.file.lastPathComponent, "A small red boat at sea.jpg")
        XCTAssertEqual(files("Images"), ["A small red boat at sea.jpg"])
        XCTAssertTrue(try XCTUnwrap(desk.note()).contains("a small red boat, at sea"))
        let rights = try FileManager.default.attributesOfItem(atPath: picture.file.path)[.posixPermissions] as? Int
        XCTAssertEqual(rights, 0o600)
    }

    func testAChangeIsMadeToTheOneThatShowsAndCanBeTakenBack() async throws {
        let sent = Sent(), desk = desk(sent)
        desk.make("a boat", isChange: false)
        // Said while the first is still on its way.
        desk.make("make the sky pink", isChange: true)
        await settle(desk)
        XCTAssertEqual(sent.prompts, ["a boat", "make the sky pink"])
        XCTAssertNil(sent.before[0])
        XCTAssertEqual(sent.before[1]?.memory, Data(#"{"data":"1"}"#.utf8))
        XCTAssertEqual(desk.picture?.asked, "a boat. make the sky pink")
        XCTAssertEqual(files("Images"), ["A boat 2.jpg", "A boat.jpg"])
        XCTAssertTrue(desk.back())
        XCTAssertEqual(desk.picture?.asked, "a boat")
        XCTAssertFalse(desk.back())
    }

    func testWhatFailsLeavesTheImageAndCanBeTriedAgain() async {
        let sent = Sent(), desk = desk(sent)
        desk.make("a boat", isChange: false)
        await settle(desk)
        sent.fails = LLMClientError.httpError(502, "")
        desk.change("  add a dog ")
        await settle(desk)
        XCTAssertEqual(desk.problem, "Your AI did not answer. Try again.")
        XCTAssertEqual(desk.picture?.asked, "a boat")
        sent.fails = nil
        desk.tryAgain()
        await settle(desk)
        XCTAssertNil(desk.problem)
        XCTAssertEqual(desk.picture?.asked, "a boat. add a dog")
    }

    // MARK: - Failover (spec §5.10)

    func testAFailoverRetriesWithTheOtherMaker() async throws {
        let sent = Sent()
        sent.firstFailure = ImageRequest.Problem.outOfMemory
        // The desk's model fails; the stand-in sends it to a different one.
        let desk = desk(sent, failover: { _, _ in ImageModels.all[2] })
        desk.make("a red boat", isChange: false)
        await settle(desk)
        XCTAssertNotNil(desk.picture, "the retry made it")
        XCTAssertEqual(sent.prompts, ["a red boat", "a red boat"], "the same words, once more")
        XCTAssertTrue(
            sent.logs.contains { $0.contains("ran out of memory") && $0.contains("GPT Image 2.6 Flare") },
            "the announcement is logged: \(sent.logs)")
        XCTAssertEqual(desk.picture?.maker, "gpt-image-2.6-flare", "the attribution follows the maker that finished")
        XCTAssertNil(desk.makingNote, "the note goes with the making")
        XCTAssertNil(desk.problem)
    }

    func testWithNoFailoverTargetTheFailureStands() async {
        let sent = Sent()
        sent.fails = ImageRequest.Problem.outOfMemory
        let desk = desk(sent, failover: { _, _ in nil })
        desk.make("a red boat", isChange: false)
        await settle(desk)
        XCTAssertNil(desk.picture)
        XCTAssertNotNil(desk.problem)
        XCTAssertEqual(sent.prompts.count, 1, "one attempt, no silent retry")
    }

    func testAFailoverThatFailsTooSaysSo() async {
        let sent = Sent()
        sent.firstFailure = ImageRequest.Problem.outOfMemory
        sent.fails = ImageRequest.Problem.noPicture
        let desk = desk(sent, failover: { _, _ in ImageModels.all[0] })
        desk.make("a red boat", isChange: false)
        await settle(desk)
        XCTAssertNil(desk.picture)
        XCTAssertEqual(sent.prompts.count, 2, "one retry, never chained")
        XCTAssertTrue(sent.logs.contains { $0.contains("also failed") }, "the second failure is logged: \(sent.logs)")
        XCTAssertNotNil(desk.problem, "the user still hears one plain message")
    }

    func testItBecomesTheWallpaperAndStaysThere() async throws {
        let sent = Sent(), desk = desk(sent, minutes: 5)
        XCTAssertEqual(desk.makeWallpaper(), .noImage)
        desk.make("a boat", isChange: false)
        await settle(desk)
        XCTAssertTrue(try XCTUnwrap(desk.note()).contains("wallpaper"))
        XCTAssertEqual(desk.makeWallpaper(), .done)
        XCTAssertEqual(sent.desktops, ["A boat.jpg"])
        XCTAssertEqual(files("Wallpapers"), ["A boat.jpg"], "its own copy: the images are deleted after a while")
        XCTAssertEqual(files("Downloads"), [])
        // A new file each time, or the desktop would go on showing the old one.
        XCTAssertEqual(desk.makeWallpaper(), .done)
        XCTAssertEqual(sent.desktops, ["A boat.jpg", "A boat 2.jpg"])
        for _ in 0..<12 { desk.makeWallpaper() }
        XCTAssertEqual(files("Wallpapers").count, 10)
        XCTAssertTrue(files("Wallpapers").contains(try XCTUnwrap(sent.desktops.last)))
        sent.turnsDown = true
        XCTAssertEqual(desk.makeWallpaper(), .refused)
        XCTAssertEqual(files("Wallpapers").count, 10)
    }

    func testOneThatIsStillBeingMadeBecomesTheWallpaperWhenItIsReady() async {
        let sent = Sent(), desk = desk(sent)
        desk.make("a boat", isChange: false)
        XCTAssertEqual(desk.makeWallpaper(), .whenReady)
        XCTAssertEqual(sent.desktops, [])
        await settle(desk)
        XCTAssertEqual(sent.desktops, ["A boat.jpg"])
        // Only that one, and not one that was stopped or that failed.
        desk.make("a horse", isChange: false)
        await settle(desk)
        desk.make("a dog", isChange: false)
        desk.makeWallpaper()
        desk.stop()
        sent.fails = LLMClientError.httpError(502, "")
        desk.make("a cat", isChange: false)
        desk.makeWallpaper()
        await settle(desk)
        sent.fails = nil
        desk.tryAgain()
        await settle(desk)
        XCTAssertEqual(sent.desktops, ["A boat.jpg"])
    }

    func testOneLikeTheWallpaperTheyHaveStartsFromIt() async throws {
        let sent = Sent(), desk = desk(sent)
        desk.make("a man instead of the woman", isChange: false, fromWallpaper: true)
        await settle(desk)
        XCTAssertEqual(desk.problem, "macOS did not give me your wallpaper. Say what it should show instead.")
        XCTAssertEqual(sent.prompts, [], "nothing is made up instead")
        sent.wallpaper = ImageRequest.Picture(data: Self.jpeg(), kind: .jpeg, memory: nil)
        desk.tryAgain()
        await settle(desk)
        XCTAssertEqual(sent.before, [sent.wallpaper])
        XCTAssertTrue(try XCTUnwrap(sent.prompts.first).hasSuffix(": a man instead of the woman"))
        XCTAssertEqual(desk.picture?.asked, "a man instead of the woman")
        // What is said next is about the new one.
        desk.change("make the sky pink")
        await settle(desk)
        XCTAssertEqual(sent.prompts.last, "make the sky pink")
        XCTAssertEqual(sent.before.last??.memory, Data(#"{"data":"1"}"#.utf8))
        // Told only when it is about the wallpaper.
        XCTAssertTrue(try XCTUnwrap(desk.wallpaperNote(for: "The same as my Wallpaper, but at night")).contains("`path` `wallpaper`"))
        XCTAssertNil(desk.wallpaperNote(for: "make an image of a boat"))
    }

    func testAWallpaperIsReadInAFormatEveryModelTakes() throws {
        let file = folder.appendingPathComponent("wallpaper.heic")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let large = try XCTUnwrap(NSBitmapImageRep(data: Self.jpeg(3000, 1950))?.cgImage)
        let target = try XCTUnwrap(CGImageDestinationCreateWithURL(file as CFURL, "public.heic" as CFString, 1, nil))
        CGImageDestinationAddImage(target, large, nil)
        XCTAssertTrue(CGImageDestinationFinalize(target))
        let read = try XCTUnwrap(WallpaperPicture.read(file)), size = try XCTUnwrap(NSBitmapImageRep(data: read.data))
        XCTAssertEqual(read.kind, ImageRequest.Kind(read.data))
        XCTAssertEqual(size.pixelsWide, 2048)
        XCTAssertEqual(Double(size.pixelsHigh), 1331, accuracy: 1)
        XCTAssertNil(WallpaperPicture.read(folder.appendingPathComponent("none.heic")))
        XCTAssertTrue(WallpaperPicture.isWallpaper(title: "Wallpaper-1A", owner: "com.apple.dock", layer: -2_147_483_624))
        XCTAssertFalse(WallpaperPicture.isWallpaper(title: "Wallpaper ideas", owner: "com.apple.Safari", layer: 0))
        XCTAssertFalse(WallpaperPicture.isWallpaper(title: "Dock", owner: "com.apple.dock", layer: 20))
    }

    func testStopEndsWhatIsBeingMade() async {
        let sent = Sent(), desk = desk(sent)
        desk.make("a boat", isChange: false)
        desk.stop()
        XCTAssertFalse(desk.isShowing || desk.isMaking)
        try? await Task.sleep(for: .milliseconds(60))
        XCTAssertNil(desk.picture)
        XCTAssertNil(desk.note())
        desk.make("a horse", isChange: false)
        await settle(desk)
        XCTAssertEqual(desk.picture?.asked, "a horse")
    }

    func testWhatWasStoppedDoesNotComeBack() async {
        let sent = Sent(), desk = desk(sent)
        sent.takes = .milliseconds(80)
        desk.make("a boat", isChange: false)
        desk.make("a dog", isChange: false)
        try? await Task.sleep(for: .milliseconds(20))
        desk.close()
        desk.make("a horse", isChange: false)
        XCTAssertEqual(desk.making.map(\.words), ["a horse"])
        await settle(desk)
        XCTAssertEqual(desk.picture?.asked, "a horse")
        XCTAssertTrue(desk.earlier.isEmpty)
    }

    func testANewOneDoesNotShowTheOneBefore() async {
        let sent = Sent(), desk = desk(sent)
        desk.make("a boat", isChange: false)
        await settle(desk)
        desk.change("add a dog")
        XCTAssertEqual(desk.visible?.asked, "a boat")
        await settle(desk)
        sent.fails = LLMClientError.httpError(502, "")
        desk.make("a horse", isChange: false)
        desk.change("make it white")
        XCTAssertNil(desk.visible)
        XCTAssertTrue(desk.isShowing)
        await settle(desk)
        XCTAssertEqual(sent.prompts, ["a boat", "add a dog", "a horse"], "without the horse there is nothing to make white")
        XCTAssertEqual(desk.visible?.asked, "a boat. add a dog")
        XCTAssertNotNil(desk.problem)
    }

    func testTheSizesGoUpAndDown() async {
        let desk = desk()
        desk.show(.large)
        XCTAssertEqual(desk.form, .small, "there is nothing to show yet")
        desk.make("a boat", isChange: false)
        await settle(desk)
        desk.show(.full)
        for form in [ImageDesk.Form.large, .small] {
            desk.shrink()
            XCTAssertEqual(desk.form, form)
        }
        desk.shrink()
        XCTAssertFalse(desk.isShowing)
        desk.show(.small)
        XCTAssertTrue(desk.isShowing, "asked for again, it comes back")
    }

    func testSavingPutsItInDownloadsOnce() async throws {
        let desk = desk()
        XCTAssertNil(desk.save())
        desk.make("a boat", isChange: false)
        await settle(desk)
        XCTAssertEqual(desk.goneNote, "Deleted in 4 hours unless you save it")
        XCTAssertEqual(desk.save()?.lastPathComponent, "A boat.jpg")
        XCTAssertEqual(desk.save()?.lastPathComponent, "A boat.jpg")
        XCTAssertEqual(files("Downloads"), ["A boat.jpg"])
        XCTAssertEqual(desk.goneNote, "Saved to Downloads")
        desk.make("a boat", isChange: false)
        await settle(desk)
        XCTAssertEqual(desk.save()?.lastPathComponent, "A boat 2.jpg", "it writes over nothing")
    }

    func testOldOnesAreDeletedButNotTheOneThatShows() async {
        var now = Date()
        let desk = desk(minutes: 5, now: { now })
        desk.make("a boat", isChange: false)
        await settle(desk)
        desk.make("a horse", isChange: false)
        await settle(desk)
        XCTAssertEqual(files("Images").count, 2)
        now += 6 * 60
        desk.deleteOld()
        XCTAssertEqual(files("Images"), ["A horse.jpg"])
        XCTAssertTrue(desk.earlier.isEmpty)
        desk.close()
        XCTAssertEqual(files("Images"), [])
        XCTAssertNil(desk.picture)
    }

    func testTheyStayWhenTheUserWantsThat() async {
        let desk = desk(minutes: 0, now: { Date() + 400 * 86_400 })
        desk.make("a boat", isChange: false)
        await settle(desk)
        desk.close()
        XCTAssertEqual(files("Images"), ["A boat.jpg"])
        XCTAssertEqual(ImageSettings.note(keptMinutes: 0), "Kept until you delete it")
        XCTAssertEqual(ImageSettings.note(keptMinutes: 5), "Deleted in 5 minutes unless you save it")
    }

    func testAFileNameIsReadable() {
        XCTAssertEqual(ImageDesk.name(for: "a cat / dog: \"friends\"?"), "A cat dog friends")
        XCTAssertEqual(ImageDesk.name(for: "../../x"), "X")
        XCTAssertEqual(ImageDesk.name(for: "???"), "Image")
        XCTAssertLessThanOrEqual(ImageDesk.name(for: String(repeating: "mountain ", count: 40)).count, 48)
    }

    // MARK: - Where it shows

    func testItHangsUnderTheBarWithAGap() {
        let screen = CGRect(x: 0, y: 0, width: 1512, height: 982)
        func spot(_ bar: CGRect, opensAbove: Bool = false, size: CGSize? = nil) -> CGRect {
            ImageWindow.spot(form: .small, size: size, at: .init(screenFrame: screen, barFrame: bar, opensAbove: opensAbove), visible: screen).frame
        }
        let bar = CGRect(x: 624, y: 902, width: 264, height: 38)
        for size in [nil, CGSize(width: 2048, height: 1152), CGSize(width: 1152, height: 2048)] {
            let card = spot(bar, size: size)
            XCTAssertEqual(card.maxY, bar.minY - ImageLayout.gap, "nothing of it lies under the bar")
            XCTAssertEqual(card.midX, bar.midX)
        }
        let above = spot(CGRect(x: 1240, y: 40, width: 264, height: 38), opensAbove: true)
        XCTAssertEqual(above.minY, 78 + ImageLayout.gap)
        XCTAssertLessThanOrEqual(above.maxX, screen.maxX - 8)
    }

    func testItMovesWithADraggedBarAtOnce() {
        XCTAssertEqual(ImageWindow.glide(from: .small, to: .small, withBar: true), 0)
        XCTAssertGreaterThan(ImageWindow.glide(from: .small, to: .small, withBar: false), 0)
        XCTAssertGreaterThan(ImageWindow.glide(from: .small, to: .large, withBar: false), 0)
    }

    func testEveryShapeFits() {
        let visible = CGRect(x: 0, y: 70, width: 1512, height: 874)
        for size in [CGSize(width: 2048, height: 1152), CGSize(width: 1152, height: 2048), CGSize(width: 1024, height: 1024), CGSize(width: 4096, height: 512), CGSize(width: 512, height: 4096)] {
            let small = ImageLayout.small(size), large = ImageLayout.large(size, on: visible)
            XCTAssertEqual(small.width, ImageLayout.width)
            XCTAssertLessThanOrEqual(small.height, 520)
            XCTAssertTrue(visible.contains(large), "\(size)")
        }
    }

    // MARK: - Pictures

    /// Pictures of the card to look at: `IMAGE_PICTURES=<folder>`.
    func testPictures() async throws {
        guard let place = ProcessInfo.processInfo.environment["IMAGE_PICTURES"] else { throw XCTSkip("only on request") }
        try FileManager.default.createDirectory(atPath: place, withIntermediateDirectories: true)
        func take(_ name: String, _ desk: ImageDesk, _ size: CGSize) throws {
            let host = NSHostingView(rootView: ImageCard(desk: desk, isAlive: false).frame(width: size.width, height: size.height))
            let window = NSWindow(contentRect: CGRect(origin: CGPoint(x: -4000, y: -4000), size: size), styleMask: [.borderless], backing: .buffered, defer: false)
            window.contentView = host
            host.frame = CGRect(origin: .zero, size: size)
            host.layoutSubtreeIfNeeded()
            RunLoop.main.run(until: Date() + 0.15)
            let bitmap = try XCTUnwrap(host.bitmapImageRepForCachingDisplay(in: host.bounds))
            host.cacheDisplay(in: host.bounds, to: bitmap)
            try XCTUnwrap(bitmap.representation(using: .png, properties: [:])).write(to: URL(fileURLWithPath: place).appendingPathComponent("\(name).png"))
        }
        let sent = Sent()
        sent.size = (2048, 1152)
        let wide = desk(sent)
        wide.make("a small red boat at sea, in the evening light", isChange: false)
        try take("1-making", wide, ImageLayout.small(nil))
        await settle(wide)
        try take("2-small", wide, ImageLayout.small(wide.picture?.image.size))
        sent.fails = LLMClientError.httpError(402, "")
        wide.change("add a dog")
        await settle(wide)
        try take("3-problem", wide, ImageLayout.small(wide.picture?.image.size))
        wide.show(.large)
        try take("4-large", wide, ImageLayout.large(wide.picture?.image.size, on: CGRect(x: 0, y: 0, width: 1512, height: 874)).size)
        wide.show(.full)
        try take("5-full", wide, CGSize(width: 1512, height: 982))
        let tall = Sent()
        tall.size = (1152, 2048)
        let high = desk(tall)
        high.make("a lighthouse", isChange: false)
        await settle(high)
        try take("6-tall-under-a-bar", high, ImageLayout.small(high.picture?.image.size))
    }
}
