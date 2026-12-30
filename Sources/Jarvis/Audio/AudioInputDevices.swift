import CoreAudio
import Foundation
import IOKit
import os

/// One audio input device, reduced to what the input picker needs.
public struct AudioInputDeviceInfo: Equatable, Identifiable, Sendable {
    public let deviceID: UInt32
    /// Stable Core Audio UID (survives reboots and reconnects).
    public let uid: String
    public let name: String
    public let isBuiltIn: Bool
    public let isBluetooth: Bool

    public var id: String { uid }

    public init(deviceID: UInt32, uid: String, name: String, isBuiltIn: Bool, isBluetooth: Bool) {
        self.deviceID = deviceID
        self.uid = uid
        self.name = name
        self.isBuiltIn = isBuiltIn
        self.isBluetooth = isBluetooth
    }
}

/// Input-device discovery and the "which mic should Benson listen on" decision.
///
/// A device picked in Settings always wins. Otherwise Benson follows the macOS default input, with one
/// automatic exception: when that input is a Bluetooth headset (AirPods and the like) and the Mac has a
/// usable built-in mic, Benson listens on the built-in mic instead, because an always-open mic on
/// AirPods switches them to the muffled hands-free (call) profile for as long as Benson listens. With no
/// built-in mic (Mac mini, Mac Studio) or the lid closed, the Bluetooth mic is used as before.
public enum AudioInputDevices {

    /// Which microphone to open.
    public enum Resolution: Equatable, Sendable {
        /// The one that is macOS's default.
        case followSystemDefault
        /// This one, whatever macOS's default is.
        case use(AudioInputDeviceInfo)
    }

    /// Pure decision over a device list, so it can be tested without hardware.
    public static func resolve(
        devices: [AudioInputDeviceInfo],
        preferredUID: String,
        defaultInputUID: String?,
        isLidClosed: Bool = false
    ) -> Resolution {
        let wanted = preferredUID.trimmingCharacters(in: .whitespacesAndNewlines)
        if !wanted.isEmpty, let match = devices.first(where: { $0.uid == wanted }) {
            return .use(match)
        }
        // A picked device that is unplugged falls through to the automatic rule rather than failing.
        let defaultInput = devices.first(where: { $0.uid == defaultInputUID })
        if defaultInput?.isBluetooth == true,
           !isLidClosed,
           let builtIn = devices.first(where: { $0.isBuiltIn }) {
            return .use(builtIn)
        }
        return .followSystemDefault
    }

    // MARK: - Active override (read by Voice ID so profiles stay per-microphone)

    private static let overrideUID = OSAllocatedUnfairLock<String?>(initialState: nil)

    /// UID of the microphone that is open, or nil when that is macOS's default.
    public static var activeOverrideUID: String? {
        get { overrideUID.withLock { $0 } }
        set { overrideUID.withLock { $0 = newValue } }
    }

    // MARK: - Core Audio queries (no permission prompt)

    private static func stringProperty(_ deviceID: AudioObjectID, selector: AudioObjectPropertySelector) -> String? {
        var address = AudioObjectPropertyAddress(
            mSelector: selector,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        guard AudioObjectHasProperty(deviceID, &address) else { return nil }
        var ref: Unmanaged<CFString>?
        var size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        let status = withUnsafeMutablePointer(to: &ref) { ptr in
            AudioObjectGetPropertyData(deviceID, &address, 0, nil, &size, ptr)
        }
        guard status == noErr, let value = ref?.takeRetainedValue() else { return nil }
        return value as String
    }

    private static func transportType(_ deviceID: AudioObjectID) -> UInt32 {
        var address = AudioObjectPropertyAddress(
            mSelector: kAudioDevicePropertyTransportType,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        var transport: UInt32 = 0
        var size = UInt32(MemoryLayout<UInt32>.size)
        guard AudioObjectHasProperty(deviceID, &address),
              AudioObjectGetPropertyData(deviceID, &address, 0, nil, &size, &transport) == noErr else {
            return 0
        }
        return transport
    }

    private static func hasInputChannels(_ deviceID: AudioObjectID) -> Bool {
        var address = AudioObjectPropertyAddress(
            mSelector: kAudioDevicePropertyStreamConfiguration,
            mScope: kAudioDevicePropertyScopeInput,
            mElement: kAudioObjectPropertyElementMain
        )
        var size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(deviceID, &address, 0, nil, &size) == noErr, size > 0 else {
            return false
        }
        let raw = UnsafeMutableRawPointer.allocate(
            byteCount: Int(size),
            alignment: MemoryLayout<AudioBufferList>.alignment
        )
        defer { raw.deallocate() }
        guard AudioObjectGetPropertyData(deviceID, &address, 0, nil, &size, raw) == noErr else { return false }
        let list = UnsafeMutableAudioBufferListPointer(raw.assumingMemoryBound(to: AudioBufferList.self))
        var channels: UInt32 = 0
        for buffer in list {
            channels += buffer.mNumberChannels
        }
        return channels > 0
    }

    private static func defaultDevice(_ selector: AudioObjectPropertySelector) -> AudioObjectID? {
        var deviceID = AudioObjectID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioObjectID>.size)
        var address = AudioObjectPropertyAddress(
            mSelector: selector,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        guard AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address, 0, nil, &size, &deviceID) == noErr,
              deviceID != AudioObjectID(kAudioObjectUnknown) else {
            return nil
        }
        return deviceID
    }

    /// Every device that can capture audio, built-in first, then by name.
    public static func availableInputs() -> [AudioInputDeviceInfo] {
        var address = AudioObjectPropertyAddress(
            mSelector: kAudioHardwarePropertyDevices,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        var size: UInt32 = 0
        let system = AudioObjectID(kAudioObjectSystemObject)
        guard AudioObjectGetPropertyDataSize(system, &address, 0, nil, &size) == noErr, size > 0 else { return [] }
        let count = Int(size) / MemoryLayout<AudioObjectID>.size
        var ids = [AudioObjectID](repeating: 0, count: count)
        guard AudioObjectGetPropertyData(system, &address, 0, nil, &size, &ids) == noErr else { return [] }

        var out: [AudioInputDeviceInfo] = []
        for id in ids where hasInputChannels(id) {
            guard let uid = stringProperty(id, selector: kAudioDevicePropertyDeviceUID), !uid.isEmpty else { continue }
            let name = stringProperty(id, selector: kAudioObjectPropertyName) ?? "Microphone"
            let transport = transportType(id)
            // Aggregate and virtual devices (including Benson's own echo-cancellation tap) are not microphones.
            if transport == kAudioDeviceTransportTypeAggregate || transport == kAudioDeviceTransportTypeVirtual {
                continue
            }
            out.append(AudioInputDeviceInfo(
                deviceID: id,
                uid: uid,
                name: name,
                isBuiltIn: transport == kAudioDeviceTransportTypeBuiltIn,
                isBluetooth: transport == kAudioDeviceTransportTypeBluetooth || transport == kAudioDeviceTransportTypeBluetoothLE
            ))
        }
        return out.sorted { lhs, rhs in
            if lhs.isBuiltIn != rhs.isBuiltIn { return lhs.isBuiltIn }
            return lhs.name.localizedCaseInsensitiveCompare(rhs.name) == .orderedAscending
        }
    }

    public static func defaultInputUID() -> String? {
        guard let id = defaultDevice(kAudioHardwarePropertyDefaultInputDevice) else { return nil }
        return stringProperty(id, selector: kAudioDevicePropertyDeviceUID)
    }

    public static func defaultInputDeviceID() -> UInt32? {
        defaultDevice(kAudioHardwarePropertyDefaultInputDevice)
    }

    private static let isAnyThere = OSAllocatedUnfairLock<Bool?>(initialState: nil)

    /// Whether this Mac has a microphone at all. Remembered once `onChange` watches: while macOS keeps one thread waiting for
    /// its audio service, asking that on the main thread could hang all of Benson.
    static var isThereOne: Bool { isAnyThere.withLock { $0 } ?? (defaultInputDeviceID() != nil) }

    /// Calls `handler`, not on the main thread, whenever another microphone becomes the default, or any audio device comes or
    /// goes. For as long as the app runs.
    static func onChange(_ handler: @escaping @Sendable () -> Void) {
        let queue = DispatchQueue(label: "com.kenveroworks.benson.microphones", qos: .userInitiated)
        let look: @Sendable () -> Void = {
            let isThere = defaultInputDeviceID() != nil
            isAnyThere.withLock { $0 = isThere }
        }
        let watchDevices: @Sendable () -> Void = {
            for selector in [kAudioHardwarePropertyDefaultInputDevice, kAudioHardwarePropertyDevices] {
                watch(selector, on: queue) { look(); handler() }
            }
        }
        watchDevices()
        // The audio service has started again, and knows nothing of who watched.
        watch(kAudioHardwarePropertyServiceRestarted, on: queue) { watchDevices(); look(); handler() }
        queue.sync(execute: look)
    }

    private static func watch(_ selector: AudioObjectPropertySelector, on queue: DispatchQueue, _ handler: @escaping @Sendable () -> Void) {
        var address = AudioObjectPropertyAddress(
            mSelector: selector, mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain
        )
        AudioObjectAddPropertyListenerBlock(AudioObjectID(kAudioObjectSystemObject), &address, queue) { _, _ in handler() }
    }

    /// What kind of microphone it is, and how far it is turned up in macOS. For the log, so without its name, which is often
    /// also the owner's.
    static func kind(of deviceID: UInt32) -> String {
        let kind = switch transportType(deviceID) {
        case kAudioDeviceTransportTypeBuiltIn: "built-in"
        case kAudioDeviceTransportTypeBluetooth, kAudioDeviceTransportTypeBluetoothLE: "Bluetooth"
        case kAudioDeviceTransportTypeUSB: "USB"
        case kAudioDeviceTransportTypeContinuityCaptureWired, kAudioDeviceTransportTypeContinuityCaptureWireless: "iPhone"
        case kAudioDeviceTransportTypeAggregate, kAudioDeviceTransportTypeVirtual: "virtual"
        default: "external"
        }
        return inputVolume(of: deviceID).map { "\(kind), input volume \(Int(($0 * 100).rounded()))%" } ?? kind
    }

    private static func inputVolume(of deviceID: AudioObjectID) -> Float32? {
        // Some have one volume for all channels, some one for each.
        for element in [kAudioObjectPropertyElementMain, 1] {
            var address = AudioObjectPropertyAddress(
                mSelector: kAudioDevicePropertyVolumeScalar, mScope: kAudioObjectPropertyScopeInput, mElement: element
            )
            var volume: Float32 = 0
            var size = UInt32(MemoryLayout<Float32>.size)
            if AudioObjectHasProperty(deviceID, &address), AudioObjectGetPropertyData(deviceID, &address, 0, nil, &size, &volume) == noErr {
                return volume
            }
        }
        return nil
    }

    public static func isDefaultOutputBluetooth() -> Bool {
        guard let id = defaultDevice(kAudioHardwarePropertyDefaultOutputDevice) else { return false }
        let transport = transportType(id)
        return transport == kAudioDeviceTransportTypeBluetooth || transport == kAudioDeviceTransportTypeBluetoothLE
    }

    /// True when a MacBook's lid is closed (clamshell mode), which disconnects its built-in mic.
    /// Read from the power-management registry entry, with no permission prompt; false on desktops.
    public static func isLidClosed() -> Bool {
        let service = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("IOPMrootDomain"))
        guard service != 0 else { return false }
        defer { IOObjectRelease(service) }
        guard let value = IORegistryEntryCreateCFProperty(service, "AppleClamshellState" as CFString, kCFAllocatorDefault, 0)?
            .takeRetainedValue() else {
            return false
        }
        return (value as? Bool) ?? false
    }

    /// Resolves against the live hardware.
    public static func resolveLive(preferredUID: String) -> Resolution {
        let devices = availableInputs()
        let defaultUID = defaultInputUID()
        // Only a Bluetooth default input needs the lid check.
        let lidClosed = devices.first(where: { $0.uid == defaultUID })?.isBluetooth == true ? isLidClosed() : false
        return resolve(
            devices: devices,
            preferredUID: preferredUID,
            defaultInputUID: defaultUID,
            isLidClosed: lidClosed
        )
    }
}
