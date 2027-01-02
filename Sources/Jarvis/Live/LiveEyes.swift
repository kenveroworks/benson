import Foundation
import ImageIO

/// Which pictures of the screen are worth sending: only those that show something new.
struct LiveEyes {
    /// The least time between two looks. One more is taken when the user begins to speak.
    static let every = 2.0
    private static let width = 64, height = 40
    /// Of 255. A blinking cursor or the clock stays below it at this size.
    private static let differs = 7

    private var last: [UInt8]?

    /// Nil for a picture that cannot be read.
    static func small(_ jpeg: Data) -> [UInt8]? {
        guard let source = CGImageSourceCreateWithData(jpeg as CFData, nil),
              let image = CGImageSourceCreateThumbnailAtIndex(source, 0, [kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceThumbnailMaxPixelSize: 256] as CFDictionary)
        else { return nil }
        var pixels = [UInt8](repeating: 0, count: width * height)
        let isDrawn = pixels.withUnsafeMutableBytes { place -> Bool in
            guard let page = CGContext(data: place.baseAddress, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width,
                                       space: CGColorSpaceCreateDeviceGray(), bitmapInfo: CGImageAlphaInfo.none.rawValue) else { return false }
            page.interpolationQuality = .high
            page.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
            return true
        }
        return isDrawn ? pixels : nil
    }

    mutating func isNew(_ small: [UInt8]) -> Bool {
        defer { last = small }
        guard let last, last.count == small.count else { return true }
        return zip(last, small).contains { abs(Int($0) - Int($1)) > Self.differs }
    }
}
