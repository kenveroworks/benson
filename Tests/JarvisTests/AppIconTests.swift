import XCTest

final class AppIconTests: XCTestCase {
    /// macOS drew the two smallest pictures as coloured noise in System Settings and other lists. Without them it makes
    /// those sizes from the larger ones.
    func testMacOSMakesTheSmallSizesItself() throws {
        let file = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().appendingPathComponent("Resources/AppIcon.icns")
        let data = [UInt8](try Data(contentsOf: file))
        var kinds = Set<String>()
        var at = 8
        while at + 8 <= data.count {
            let length = data[(at + 4)..<(at + 8)].reduce(0) { $0 << 8 | Int($1) }
            guard length >= 8, at + length <= data.count else { return XCTFail("The icon file is damaged") }
            kinds.insert(String(decoding: data[at..<(at + 4)], as: UTF8.self))
            at += length
        }
        XCTAssertTrue(kinds.isDisjoint(with: ["icp4", "icp5", "ic04", "ic05"]), "\(kinds)")
        XCTAssertTrue(kinds.isSuperset(of: ["ic11", "ic12", "ic07", "ic08", "ic09", "ic10"]), "\(kinds)")
    }
}
