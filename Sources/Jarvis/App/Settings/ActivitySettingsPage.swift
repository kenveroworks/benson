import AppKit
import SwiftUI

/// What Benson cost, the daily limit and what it did. The 30-day total rolls over by itself, and memory use is in the report.
struct ActivitySettingsPage: View {
    @ObservedObject var appState: AppState
    @ObservedObject private var pro = BensonProAccount.shared
    @State private var isCopied = false

    /// The offered limits, plus a saved value that is not one of them.
    private var dailyLimitChoices: [Double] {
        var choices = SpendingGuard.dailyLimitChoicesUSD
        if !choices.contains(appState.dailySpendLimitUSD) {
            choices.append(appState.dailySpendLimitUSD)
            choices.sort()
        }
        return choices
    }

    var body: some View {
        SettingsCardPage(page: .activity) {
            if appState.usesPro { proCards }
            if showsCosts {
                CardHeading(appState.usesPro ? "Your own keys" : "What it costs")
                CardGrid {
                    amount(appState.usageStats.totalEstimatedUSD, "This session", "Since it began.", SettingsIndex.spending)
                    amount(appState.monthlyUsageStats.totalEstimatedUSD, "Last 30 days", "Models on this Mac are free.")
                    amount(appState.costOf90Days, "Last 90 days", "As far back as it was counted.")
                }
                CardGrid(minimum: 240) {
                    limitCard
                    if !paid.isEmpty { providerCard }
                }
            }
            CardHeading("Time with \(AssistantName.current)")
            CardGrid(minimum: 240) {
                time("Today", days: 1)
                time("Last 30 days", days: 30, entry: nil)
            }
            CardHeading("What it did")
            logCard
            SettingsCard(icon: "report", title: "Something wrong?", detail: "A report for us: timings, settings and the log. No keys, and what you said only as word counts.", entry: SettingsIndex.diagnostics) {
                Button(isCopied ? "Copied!" : "Copy Report") {
                    DiagnosticsReport.copyToClipboard(from: appState)
                    isCopied = true
                    Task { @MainActor in
                        try? await Task.sleep(nanoseconds: 1_800_000_000)
                        isCopied = false
                    }
                }
                .help("You can paste it into a GitHub issue." + (appState.lastTurnTimingSummary.isEmpty ? "" : " Last command: \(appState.lastTurnTimingSummary)"))
            }
            .fixedSize(horizontal: false, vertical: true)
        }
    }

    // MARK: - Benson Pro

    /// The plan is paid for, so dollars are only there for who pays somebody else, too.
    private var showsCosts: Bool { !appState.usesPro || !paid.isEmpty }
    private var paid: [(name: String, usd: Double)] { appState.costByProvider.filter { $0.name != BensonPro.name } }

    @ViewBuilder private var proCards: some View {
        CardHeading("\(BensonPro.name) this month")
        if let plan = pro.plan, plan.active {
            CardGrid {
                share(plan.commands.used, of: plan.commands.of, part: plan.commands.part, "AI commands", SettingsIndex.planUsage)
                share(plan.images.used, of: plan.images.of, part: plan.images.part, "Images")
                if let live = plan.live { share(live.used.minutesBegun, of: live.of / 60, "min", part: live.part, "Live") }
            }
        }
        HStack(spacing: 12) {
            SettingsIcon(id: "persona", size: 36)
            CardWords(title: extraTitle, detail: pro.problem ?? proDetail, detailTint: pro.problem == nil ? nil : .orange)
            Spacer(minLength: 8)
            if pro.isSignedOut || pro.isWaiting {
                BensonProButtons(appState: appState, account: pro)
            } else {
                if pro.plan?.active == true { Button("Get More\u{2026}") { pro.openAccount() }.help("Extra AI commands, on your account page.") }
                Button("Account\u{2026}") { pro.openAccount() }.help("Your computers, payment and invoices.")
            }
        }
        .settingsCard()
        .fixedSize(horizontal: false, vertical: true)
        .task { if !SettingsActions.isRenderingSnapshot { pro.refresh() } }
    }

    private var extraTitle: String {
        guard let plan = pro.plan, plan.active, plan.extra > 0 else { return pro.plan?.active == true ? "Need more?" : "Your plan" }
        return plan.extra == 1 ? "1 extra command left" : "\(plan.extra.formatted()) extra commands left"
    }

    private var proDetail: String {
        guard let plan = pro.plan else { return "Looking at what is left\u{2026}" }
        return ["Extra commands stay until you\u{2019}ve used them.", plan.untilInWords].compactMap(\.self).joined(separator: " ")
    }

    private func share(_ used: Int, of most: Int, _ unit: String = "", part: Double, _ title: String, _ entry: SettingsSearchEntry? = nil) -> some View {
        let small = Font.system(size: 17, weight: .semibold, design: .rounded)
        return VStack(alignment: .leading, spacing: 7) {
            (Text(used.formatted()).font(.system(size: 30, weight: .bold, design: .rounded))
                + Text(" of \(most.formatted())\(unit.isEmpty ? "" : " " + unit)").font(small).foregroundColor(.secondary))
                .monospacedDigit().lineLimit(1).minimumScaleFactor(0.6)
            CardWords(title: title, detail: "Used this month.")
            ShareBar(part: part)
        }
        .accessibilityElement(children: .combine)
        .settingsCard(entry)
    }

    // MARK: - What it costs

    private func amount(_ usd: Double, _ title: String, _ detail: String, _ entry: SettingsSearchEntry? = nil) -> some View {
        let cost = CostParts(usd)
        let small = Font.system(size: 17, weight: .semibold, design: .rounded)
        return VStack(alignment: .leading, spacing: 7) {
            (Text(cost.sign).font(small).foregroundColor(.secondary)
                + Text(cost.whole).font(.system(size: 30, weight: .bold, design: .rounded))
                + Text(cost.rest).font(small).foregroundColor(.secondary))
                .monospacedDigit().lineLimit(1).minimumScaleFactor(0.6)
            CardWords(title: title, detail: detail)
        }
        .accessibilityElement(children: .combine)
        .settingsCard(entry)
    }

    /// The numbers large, "h" and "min" beside them.
    private func time(_ title: String, days: Int, entry: SettingsSearchEntry? = SettingsIndex.timeTogether) -> some View {
        let (seconds, commands) = appState.timeTogether(days: days)
        let text = TimeTogether.text(seconds).split(separator: " ").enumerated().reduce(Text("")) { text, part in
            let isNumber = part.element.first?.isLetter == false
            return text + Text(part.offset == 0 ? "" : " ").font(.system(size: 12))
                + Text(part.element).font(isNumber ? .system(size: 30, weight: .bold, design: .rounded) : .system(size: 17, weight: .semibold, design: .rounded))
                .foregroundColor(isNumber ? .primary : .secondary)
        }
        return VStack(alignment: .leading, spacing: 7) {
            text.monospacedDigit().lineLimit(1).minimumScaleFactor(0.6)
            CardWords(title: title, detail: commands == 1 ? "1 command" : "\(commands.formatted()) commands")
        }
        .accessibilityElement(children: .combine)
        .settingsCard(entry)
        .help("Talking to it, and the time it works for you. Counted on this Mac, for you only.")
    }

    private var limitCard: some View {
        let limit = appState.dailySpendLimitUSD, today = appState.todaySpendUSD
        return SettingsCard(icon: "limit", title: "Daily limit", detail: "\(AssistantName.current) asks before it spends more.", entry: SettingsIndex.dailySpendingLimit) {
            Picker("Daily spending limit", selection: $appState.dailySpendLimitUSD) {
                ForEach(dailyLimitChoices, id: \.self) { value in
                    Text(SpendingGuard.formatUSD(value)).tag(value)
                }
            }
            .labelsHidden()
            .fixedSize()
            .accessibilityLabel("Daily spending limit")
            .help("A single command that passes \(SpendingGuard.formatUSD(SpendingGuard.firstCommandCheckpointUSD)) asks before it goes on, too.")
        } more: {
            VStack(alignment: .leading, spacing: 5) {
                ShareBar(part: limit > 0 ? min(1, max(0, today / limit)) : 0)
                Text("\(CostParts(today).text) of \(SpendingGuard.formatUSD(limit)) today").font(.system(size: 11.5)).monospacedDigit().foregroundStyle(.secondary)
            }
        }
    }

    private var providerCard: some View {
        SettingsCard(icon: "usage", title: "Who was paid", detail: "In the last 30 days.") {
            EmptyView()
        } more: {
            VStack(spacing: 5) {
                ForEach(paid, id: \.name) { paid in
                    HStack {
                        Text(paid.name).foregroundStyle(.secondary).lineLimit(1)
                        Spacer(minLength: 8)
                        Text(CostParts(paid.usd).text).fontWeight(.semibold).monospacedDigit()
                    }
                    .accessibilityElement(children: .combine)
                }
            }
            .font(.system(size: 12))
        }
    }

    // MARK: - What it did

    private var logCard: some View {
        VStack(alignment: .leading, spacing: 9) {
            HStack(alignment: .top, spacing: 12) {
                SettingsIcon(id: "log", size: 36)
                CardWords(title: "Activity log", detail: "The newest at the bottom.")
                Spacer(minLength: 8)
                if !appState.recentLog.isEmpty {
                    Button("Clear") { appState.clearLogs() }
                        .help("Clear the activity log (in memory and on disk)")
                        .accessibilityLabel("Clear the activity log")
                }
            }
            if appState.recentLog.isEmpty {
                Text("Nothing yet.").font(.system(size: 12)).foregroundStyle(.secondary)
            } else {
                let lines = appState.recentLog.suffix(60)
                let text = Text(lines.joined(separator: "\n"))
                    .font(.system(size: 10.5, design: .monospaced))
                    .foregroundStyle(.secondary)
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(10)
                Group {
                    if lines.count > 12 {
                        ScrollView { text }
                            .defaultScrollAnchor(.bottom)
                            .frame(height: 220)
                    } else {
                        text
                    }
                }
                .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Color.primary.opacity(0.045)))
                .accessibilityLabel("Activity log")
            }
        }
        .settingsCard(SettingsIndex.activityLog)
        .fixedSize(horizontal: false, vertical: true)
    }
}

/// How much of something is used. Near its end it turns orange.
private struct ShareBar: View {
    let part: Double

    var body: some View {
        GeometryReader { area in
            ZStack(alignment: .leading) {
                Capsule().fill(Color.primary.opacity(0.1))
                Capsule().fill(part < 0.8 ? Color.green : .orange).frame(width: part == 0 ? 0 : max(7, area.size.width * part))
            }
        }
        .frame(height: 7)
        .accessibilityHidden(true)
    }
}

private extension Int {
    /// Seconds as the minutes they began, the way the account page counts them.
    var minutesBegun: Int { (self + 59) / 60 }
}
