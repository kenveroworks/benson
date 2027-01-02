import Foundation
import SystemConfiguration

/// Where a phone on the same wifi finds this Mac.
enum PhoneAddress {
    /// The address on the network that leads out, as a number: every phone understands it. Nil without a network.
    static func onThisNetwork() -> String? {
        let main = (SCDynamicStoreCopyValue(nil, "State:/Network/Global/IPv4" as CFString) as? [String: Any])?["PrimaryInterface"] as? String
        var list: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&list) == 0 else { return nil }
        defer { freeifaddrs(list) }
        var found: [(net: String, address: String)] = []
        for one in sequence(first: list, next: { $0?.pointee.ifa_next }) {
            guard let one = one?.pointee, let from = one.ifa_addr, from.pointee.sa_family == UInt8(AF_INET),
                  one.ifa_flags & UInt32(IFF_UP) != 0, one.ifa_flags & UInt32(IFF_LOOPBACK | IFF_POINTOPOINT) == 0 else { continue }
            let number = from.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { withUnsafeBytes(of: $0.pointee.sin_addr.s_addr) { Data($0) } }
            // An address that a home or office network gives out. Not Tailscale's, and not one the Mac gave itself.
            guard PhoneServer.isNear(number), number[0] != 100, number[0] != 169 else { continue }
            found.append((String(cString: one.ifa_name), number.map(String.init).joined(separator: ".")))
        }
        // "en" is the wifi or a cable, the rest are bridges to virtual machines and the like.
        return (found.first { $0.net == main } ?? found.first { $0.net.hasPrefix("en") })?.address
    }
}
