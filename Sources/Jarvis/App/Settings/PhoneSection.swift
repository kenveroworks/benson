import SwiftUI

/// Whether phones may use Benson, how they get here, which there are, and the code for a new one.
struct PhoneSection: View {
    @ObservedObject var remote: PhoneRemote

    var body: some View {
        Section {
            SettingsToggle(title: PhoneRemote.title, detail: PhoneRemote.detail, isOn: Binding(get: { remote.isOn }, set: { on in Task { await remote.turn(on) } }),
                           entry: SettingsIndex.phone)
                .onAppear { remote.watch(true) }
                .onDisappear { remote.watch(false) }
            if remote.isOn {
                SettingsRow(title: PhoneRemote.howTitle, detail: PhoneRemote.detail(of: remote.way)) {
                    Picker(PhoneRemote.howTitle, selection: Binding(get: { remote.way }, set: { way in Task { await remote.go(way) } })) {
                        ForEach(PhoneWay.allCases, id: \.self) { Text(PhoneRemote.name(of: $0)).tag($0) }
                    }
                    .labelsHidden()
                    .fixedSize()
                }
                ForEach(remote.phones) { phone in
                    SettingsRow(title: phone.name, detail: PhoneRemote.lastUsed(phone)) {
                        Button(PhoneRemote.unpair, role: .destructive) { remote.remove(phone) }
                            .accessibilityLabel("Remove \(phone.name)")
                    }
                }
                if let problem = remote.problem { SettingsNote(text: problem, systemImage: "exclamationmark.triangle", tint: .orange) }
                if !remote.showsCode {
                    Button(PhoneRemote.add) { remote.add() }
                } else if remote.problem == nil {
                    HStack(spacing: 16) {
                        RoundedRectangle(cornerRadius: 10)
                            .fill(.white)
                            .frame(width: 166, height: 166)
                            .overlay {
                                if let code = remote.code { Image(nsImage: code).interpolation(.none).resizable().padding(8) }
                            }
                            .accessibilityElement()
                            .accessibilityLabel("Code to scan with your phone")
                        SettingsNote(text: PhoneRemote.scan)
                    }
                }
            }
        }
    }
}
