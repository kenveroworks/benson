import CoreGraphics
import CoreText
import Vision
import XCTest
@testable import JarvisCore

/// Reading the words on screen on Macs in every language. Run with `__CF_USER_TEXT_ENCODING=0x1F5:0x1:0xE` (the first number is
/// the user's id) these are the tests of a Mac in Japanese.
final class QuickTextReadingTests: XCTestCase {
    func testTheFastWayIsLeftOutWhereItWouldEndTheApp() {
        for (encoding, works) in [(0, true), (1, false), (2, true), (3, true), (7, true), (25, true), (29, true), (152, false)] as [(CFStringEncoding, Bool)] {
            XCTAssertEqual(VNRequestTextRecognitionLevel.worksQuickly(in: encoding), works, "\(encoding)")
        }
        XCTAssertEqual(VNRequestTextRecognitionLevel.quick, VNRequestTextRecognitionLevel.worksQuickly(in: CFStringGetSystemEncoding()) ? .fast : .accurate)
    }

    func testSecretsAreCoveredAndWordsAreFoundEitherWay() throws {
        let picture = try Self.picture(["Hello world", "sk-proj-4f9aK2mXq7Lr8TzW3bYc6NdE1uVh5JsP"])
        XCTAssertGreaterThan(PrivacyRedactor.redactImage(picture).redactedCount, 0)
        let bounds = CGRect(x: 0, y: 0, width: picture.width, height: picture.height)
        XCTAssertNotNil(try PrivacyRedactor.findNonSecretText("Hello world", in: picture, logicalBounds: bounds, privacyShieldEnabled: true))
    }

    private static func picture(_ lines: [String]) throws -> CGImage {
        let context = try XCTUnwrap(CGContext(data: nil, width: 1_000, height: 300, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpaceCreateDeviceRGB(), bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue))
        context.setFillColor(CGColor(red: 1, green: 1, blue: 1, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: 1_000, height: 300))
        let font = CTFontCreateWithName("Helvetica" as CFString, 34, nil)
        for (at, words) in lines.enumerated() {
            context.textPosition = CGPoint(x: 40, y: 220 - 100 * at)
            CTLineDraw(CTLineCreateWithAttributedString(NSAttributedString(string: words, attributes: [NSAttributedString.Key(kCTFontAttributeName as String): font])), context)
        }
        return try XCTUnwrap(context.makeImage())
    }
}
