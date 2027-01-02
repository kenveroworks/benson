import Darwin
import Foundation
import Network
import os

/// The small web server that hands the phone its page and takes the sealed requests. It knows two things: the page (and its
/// icon), and POST /m. It answers only devices of the own network, and stops when no phone may use Benson.
///
/// Plain sockets, as on Windows and Linux. The macOS firewall lets a signed app take connections without a question; a build
/// that isn't signed is asked about once, and refused until somebody allows it.
final class PhoneServer: Sendable {
    /// One request, as far as anything here needs it.
    struct Request: Equatable, Sendable {
        var method: String, path: String, host: String
        var phone: String?
        var length = 0
    }

    struct Reply: Sendable {
        var status: Int, type: String, body: Data
        var policy: String?
        static let nothing = Reply(status: 404, type: "text/plain", body: Data()), refused = Reply(status: 403, type: "text/plain", body: Data())
    }

    typealias LongestBody = @Sendable (String?) -> Int
    typealias Answer = @Sendable (Request, Data) async -> Reply

    /// The first port that is tried. The address on the phone keeps working as long as it is free.
    static let firstPort: UInt16 = 47_113
    private static let longestHead = 8 * 1024, mostAtOnce = 24, mostFromOne = 8
    /// How long the head and the body of a request may take, and its answer.
    private static let longestRead = Duration.seconds(20)

    let port: UInt16
    private let queue = DispatchQueue(label: "benson.phone")
    private let source: any DispatchSourceRead
    private let isClosed = DispatchSemaphore(value: 0)
    private let longestBody: LongestBody
    private let answer: Answer
    /// The open connections, and who is at the other end.
    private let open = OSAllocatedUnfairLock(initialState: [Int32: Data]())

    private init?(onlyFromHere: Bool, port: UInt16, longestBody: @escaping LongestBody, answer: @escaping Answer) {
        let door = socket(AF_INET, SOCK_STREAM, 0)
        guard door >= 0 else { return nil }
        // The port may still be held for a moment by the Benson that ended just now.
        Self.set(door, SO_REUSEADDR, Int32(1))
        _ = fcntl(door, F_SETFD, FD_CLOEXEC)
        _ = fcntl(door, F_SETFL, O_NONBLOCK)
        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = port.bigEndian
        address.sin_addr.s_addr = (onlyFromHere ? INADDR_LOOPBACK : INADDR_ANY).bigEndian
        let isBound = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(door, $0, socklen_t(MemoryLayout<sockaddr_in>.size)) } == 0
        }
        guard isBound, listen(door, 16) == 0 else {
            Darwin.close(door)
            return nil
        }
        source = DispatchSource.makeReadSource(fileDescriptor: door, queue: queue)
        (self.port, self.longestBody, self.answer) = (port, longestBody, answer)
        source.setEventHandler { [weak self] in self?.accept(at: door) }
        source.setCancelHandler { [isClosed] in
            Darwin.close(door)
            isClosed.signal()
        }
        source.activate()
    }

    /// The port the phone knows, or the next free one after it. Nil when there is none.
    /// - Parameters:
    ///   - onlyFromHere: Tailscale brings the phones: then the wifi gets no door at all.
    ///   - longestBody: How much the phone with this id may send. Zero for a stranger.
    static func start(onlyFromHere: Bool, wanted: UInt16, longestBody: @escaping LongestBody, answer: @escaping Answer) -> PhoneServer? {
        for port in min(wanted, .max - 11)...(min(wanted, .max - 11) + 11) {
            if let server = PhoneServer(onlyFromHere: onlyFromHere, port: port, longestBody: longestBody, answer: answer) { return server }
        }
        return nil
    }

    /// Nobody new gets in, and who is waiting goes. The port is free again when this is over.
    func stop() {
        guard !source.isCancelled else { return }
        source.cancel()
        _ = isClosed.wait(timeout: .now() + 1)
        open.withLock { for line in $0.keys { shutdown(line, SHUT_RDWR) } }
    }

    deinit { source.cancel() }

    private static func set<Value: BitwiseCopyable>(_ line: Int32, _ option: Int32, _ value: Value) {
        _ = withUnsafeBytes(of: value) { setsockopt(line, SOL_SOCKET, option, $0.baseAddress, socklen_t($0.count)) }
    }

    private func accept(at door: Int32) {
        while true {
            var address = sockaddr_in(), size = socklen_t(MemoryLayout<sockaddr_in>.size)
            let line = withUnsafeMutablePointer(to: &address) { $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { Darwin.accept(door, $0, &size) } }
            guard line >= 0 else { return }
            let from = withUnsafeBytes(of: address.sin_addr.s_addr) { Data($0) }
            guard Self.isNear(from), enter(line, from) else {
                Darwin.close(line)
                continue
            }
            Self.set(line, SO_NOSIGPIPE, Int32(1))
            _ = fcntl(line, F_SETFD, FD_CLOEXEC)
            _ = fcntl(line, F_SETFL, 0)
            // A phone waits up to 20 seconds for news, so each has a thread of its own.
            Thread.detachNewThread { [self] in
                serve(line)
                // Off the list first: the number belongs to somebody else as soon as it is closed.
                open.withLock { $0[line] = nil }
                Darwin.close(line)
            }
        }
    }

    private func enter(_ line: Int32, _ from: Data) -> Bool {
        open.withLock { open in
            guard open.count < Self.mostAtOnce, open.values.count(where: { $0 == from }) < Self.mostFromOne else { return false }
            open[line] = from
            return true
        }
    }

    /// This Mac, the own network, or the user's own Tailscale. Never the open internet.
    static func isNear(_ address: Data) -> Bool {
        let b = [UInt8](address)
        if b.count == 16 { return b.dropLast().allSatisfy { $0 == 0 } && b[15] == 1 || b[0] == 0xFE && b[1] & 0xC0 == 0x80 || b[0] & 0xFE == 0xFC }
        guard b.count == 4 else { return false }
        return b[0] == 127 || b[0] == 10 || b[0] == 172 && (16..<32).contains(b[1]) || b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254
            || b[0] == 100 && (64..<128).contains(b[1])
    }

    /// The page was asked for by an address of this Mac, and not through a name somebody else has pointed here.
    static func isOurs(_ host: String) -> Bool {
        let name = host.hasPrefix("[") ? String(host.dropFirst().prefix { $0 != "]" }) : String(host.prefix { $0 != ":" })
        let low = name.lowercased()
        return IPv4Address(name) != nil || IPv6Address(name) != nil || low == "localhost" || low.hasSuffix(".local") || low.hasSuffix(".ts.net")
    }

    private func serve(_ line: Int32) {
        let clock = ContinuousClock(), until = clock.now + Self.longestRead, gap = Data("\r\n\r\n".utf8)
        var head = Data(), end: Range<Data.Index>?
        while end == nil {
            guard head.count < Self.longestHead, let more = Self.read(line, atMost: Self.longestHead - head.count, within: clock.now.duration(to: until)) else { return }
            head.append(more)
            end = head.range(of: gap)
        }
        guard let end, let request = Self.read(head.prefix(upTo: end.lowerBound)), Self.isOurs(request.host) else {
            return Self.send(Reply(status: 400, type: "text/plain", body: Data()), to: line)
        }
        var body = Data()
        if request.length > 0 {
            guard request.length <= longestBody(request.phone) else { return Self.send(.refused, to: line) }
            body = Data(head.suffix(from: end.upperBound).prefix(request.length))
            while body.count < request.length {
                guard let more = Self.read(line, atMost: request.length - body.count, within: clock.now.duration(to: until)) else { return }
                body.append(more)
            }
        }
        let isDone = DispatchSemaphore(value: 0), made = OSAllocatedUnfairLock<Reply?>(initialState: nil)
        let work = Task { [answer, body] in
            let reply = await answer(request, body)
            made.withLock { $0 = reply }
            isDone.signal()
        }
        // A phone that goes away while it waits for news takes the waiting with it.
        while isDone.wait(timeout: .now() + 0.5) == .timedOut {
            var byte: UInt8 = 0
            if recv(line, &byte, 1, MSG_PEEK | MSG_DONTWAIT) == 0 { return work.cancel() }
        }
        if let reply = made.withLock({ $0 }) { Self.send(reply, to: line) }
    }

    /// Nil when nothing more comes, or not in time.
    private static func read(_ line: Int32, atMost most: Int, within rest: Duration) -> Data? {
        var ready = pollfd(fd: line, events: Int16(POLLIN), revents: 0)
        guard rest > .zero, poll(&ready, 1, Int32(rest / .milliseconds(1)) + 1) == 1 else { return nil }
        var bytes = [UInt8](repeating: 0, count: min(most, 65_536))
        let count = recv(line, &bytes, bytes.count, 0)
        return count > 0 ? Data(bytes.prefix(count)) : nil
    }

    /// The request line and the few headers that count. Nil when it is not a request this server takes.
    static func read(_ head: Data) -> Request? {
        guard let text = String(data: head, encoding: .isoLatin1) else { return nil }
        let lines = text.components(separatedBy: "\r\n"), first = lines[0].components(separatedBy: " ")
        guard first.count == 3, first[2].hasPrefix("HTTP/1."), first[0] == "GET" || first[0] == "POST" else { return nil }
        var request = Request(method: first[0], path: String(first[1].prefix { $0 != "?" }), host: "")
        for line in lines.dropFirst() {
            guard let colon = line.firstIndex(of: ":"), colon != line.startIndex else { return nil }
            let value = line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)
            switch line[..<colon].lowercased() {
            case "host": request.host = value
            case "x-benson-phone": request.phone = value
            // Only one way to say how long it is, so nobody can hide a second request in the first.
            case "transfer-encoding": return nil
            case "content-length":
                guard request.length == 0, value.utf8.allSatisfy({ (48...57).contains($0) }), let length = Int(value) else { return nil }
                request.length = length
            default: break
            }
        }
        return request
    }

    private static func send(_ reply: Reply, to line: Int32) {
        let status = switch reply.status {
        case 200: "200 OK"
        case 403: "403 Forbidden"
        case 404: "404 Not Found"
        default: "400 Bad Request"
        }
        let head = "HTTP/1.1 \(status)\r\nContent-Type: \(reply.type)\r\nContent-Length: \(reply.body.count)\r\nCache-Control: no-store\r\n"
            + "X-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nX-Frame-Options: DENY\r\n"
            + (reply.policy.map { "Content-Security-Policy: \($0)\r\n" } ?? "") + "Connection: close\r\n\r\n"
        set(line, SO_SNDTIMEO, timeval(tv_sec: Int(longestRead.components.seconds), tv_usec: 0))
        let all = Data(head.utf8) + reply.body
        all.withUnsafeBytes { bytes in
            var sent = 0
            while sent < bytes.count {
                let count = Darwin.send(line, bytes.baseAddress! + sent, bytes.count - sent, 0)
                guard count > 0 else { return }
                sent += count
            }
        }
        shutdown(line, SHUT_WR)
    }
}
