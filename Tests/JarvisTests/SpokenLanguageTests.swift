import XCTest
@testable import JarvisCore

/// The languages that can be picked in Settings, and their files.
final class SpokenLanguageTests: XCTestCase {
    private func all() throws -> SpokenLanguages { try XCTUnwrap(SpokenLanguages.all) }

    func testEveryLanguageHasItsFile() throws {
        let all = try all()
        XCTAssertGreaterThan(all.languages.count, 70)
        XCTAssertEqual(Set(all.languages.map(\.code)).count, all.languages.count)
        XCTAssertEqual(Set(all.languages.map(\.name)).count, all.languages.count)
        XCTAssertNil(all.language("en"), "the voice pack is for English")
        XCTAssertNil(all.language(nil))
        for language in all.languages { XCTAssertEqual(all.needed(for: language).count, 2, language.name) }
        for file in all.files + [all.detector] {
            XCTAssertEqual(file.downloadSHA256.count, 64, file.name)
            XCTAssertLessThan(file.download, 45_000_000, "Settings says about 35 MB")
            XCTAssertGreaterThan(file.size, file.download)
        }
        XCTAssertEqual(all.source.host, "huggingface.co")
        XCTAssertFalse(all.source.path.contains("/main/"), "always the very files that were tried")
    }

    func testAPickedLanguageTakesTheCommands() throws {
        let english = SpeechLanguagePlan.resolve(preferredLanguages: ["en-GB"], appleLocale: { _ in nil })
        XCTAssertEqual(english.speaking(nil), english)
        let hindi = english.speaking(try all().language("hi"))
        XCTAssertFalse(hindi.usesVoicePack)
        XCTAssertNil(hindi.appleCommandLocale, "nothing to allow for it")
        XCTAssertEqual(hindi.languageName, "Hindi")
        XCTAssertEqual(hindi.languageCode, "hi")
        XCTAssertEqual(hindi.summary, "Earlybird + TinyASR (hi)")
        XCTAssertFalse(hindi.liveWordsFit(fromEarlybird: true), "the live words are English")
        // In place of Apple's recognition too.
        let japanese = SpeechLanguagePlan.resolve(preferredLanguages: ["ja-JP"], appleLocale: { $0 })
        XCTAssertNotNil(japanese.appleCommandLocale)
        XCTAssertNil(japanese.speaking(try all().language("ja")).appleCommandLocale)
        XCTAssertEqual(english.speaking(try all().language("zh-Hant")).languageCode, "zh")
    }

    func testOnlyALanguageNothingHereKnowsIsAskedAbout() throws {
        let all = try all()
        func asks(_ language: String, apple: Bool = false) -> String? {
            LanguageOffer.language(for: .resolve(preferredLanguages: [language, "en-US"], appleLocale: { apple ? $0 : nil }), from: all)?.code
        }
        for (mac, code) in [("bn-IN", "bn"), ("zh-TW", "zh-Hant"), ("zh-Hans-CN", "zh-Hans"), ("nb-NO", "no-Bokm\u{E5}l"), ("sr-Latn-RS", "sr-Latn")] {
            XCTAssertEqual(asks(mac), code)
            XCTAssertNil(asks(mac, apple: true), "Apple's recognition knows it")
        }
        for known in ["en-ZA", "de-DE", "pt-BR", "uk", "fil-PH", "xx-XX"] { XCTAssertNil(asks(known), known) }
        let bengali = SpeechLanguagePlan.resolve(preferredLanguages: ["bn-IN"], appleLocale: { _ in nil })
        XCTAssertNil(LanguageOffer.language(for: bengali.speaking(all.language("hi")), from: all), "one was picked")
    }

    func testWordsBecomeASentence() throws {
        func sentence(_ json: String) throws -> String { TinySpeech.sentence(try JSONDecoder().decode([TinySpeech.Word].self, from: Data(json.utf8))) }
        XCTAssertEqual(try sentence(#"[{"text":"Abre","start":0.1,"end":0.4},{"text":"el calendario","start":0.5,"end":1},{"text":".","join":true,"start":1,"end":1}]"#), "Abre el calendario.")
        XCTAssertEqual(try sentence(#"[{"text":"打","start":0,"end":1},{"text":"开","join":true,"start":1,"end":2}]"#), "打开")
        XCTAssertEqual(try sentence("[]"), "")
    }

    func testOnlyTheRightFileIsUnpacked() throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        // "hello hello hello hello" with a file name in its header, as gzip writes it.
        let packed = try XCTUnwrap(Data(base64Encoded: "H4sICAAAAAAC/2hlbGxvLnR4dADLSM3JyVfIQCcB41E9jRcAAAA="))
        XCTAssertEqual(SpokenLanguageFiles.unzipped(packed, size: 23), Data("hello hello hello hello".utf8))
        XCTAssertNil(SpokenLanguageFiles.unzipped(packed, size: 22))
        XCTAssertNil(SpokenLanguageFiles.unzipped(packed, size: 24))
        XCTAssertNil(SpokenLanguageFiles.unzipped(packed.prefix(20), size: 23))
        XCTAssertNil(SpokenLanguageFiles.unzipped(Data("not packed at all, just text".utf8), size: 23))

        let download = folder.appendingPathComponent("download"), target = folder.appendingPathComponent("there")
        try packed.write(to: download)
        func file(_ name: String, _ sum: String) -> SpokenLanguages.File { .init(name: name, download: packed.count, downloadSHA256: sum, size: 23) }
        let right = file("a.tzf", try SmartTurnController.sha256Hex(ofFileAt: download))
        XCTAssertThrowsError(try SpokenLanguageFiles.unpack(download, as: file("b.tzf", String(repeating: "0", count: 64)), in: target))
        XCTAssertFalse(FileManager.default.fileExists(atPath: target.path), "nothing of a wrong file is kept")
        try SpokenLanguageFiles.unpack(download, as: right, in: target)
        XCTAssertTrue(SpokenLanguageFiles.isThere(right, in: target))
        XCTAssertFalse(SpokenLanguageFiles.isThere(file("b.tzf", ""), in: target))

        try Data("old".utf8).write(to: target.appendingPathComponent("old.tzf"))
        SpokenLanguageFiles.keepOnly([right], in: target)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: target.path), ["a.tzf"])
    }

    func testWithoutItsLibraryNothingChanges() {
        XCTAssertNil(TinyLibrary(at: URL(fileURLWithPath: "/nowhere/libtinyasr.dylib")))
        XCTAssertNil(TinyLibrary(at: URL(fileURLWithPath: "/etc/hosts")))
    }
}
