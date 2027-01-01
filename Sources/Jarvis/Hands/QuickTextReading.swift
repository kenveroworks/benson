import CoreFoundation
import Vision

extension VNRequestTextRecognitionLevel {
    /// The fast way to read the words in a picture, wherever it works. With some text encodings of the Mac, such as the one
    /// that macOS uses in Japanese, its own code cannot read the path to what it needs, and then it ends the whole app at the
    /// first picture with a word in it. The thorough way works there too and only takes longer.
    static let quick: VNRequestTextRecognitionLevel = worksQuickly(in: CFStringGetSystemEncoding()) ? .fast : .accurate

    /// Asks for a path the same way as macOS does.
    static func worksQuickly(in encoding: CFStringEncoding) -> Bool {
        CFStringGetCStringPtr("/System/Library/Frameworks/Vision.framework" as CFString, encoding) != nil
    }
}
