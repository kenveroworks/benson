import SwiftUI

/// All the models OpenRouter has for Benson, in a sheet over Settings. A click on one takes it and closes the sheet.
struct OpenRouterModelPicker: View {
    @Binding var selection: String
    @Environment(\.dismiss) private var dismiss

    @State private var models: [OpenRouterCatalog.Model] = []
    @State private var query = ""
    @State private var refreshID = 0
    @State private var loading = true
    @State private var failed = false
    @FocusState private var searching: Bool

    private var results: [OpenRouterCatalog.Model] {
        let term = query.trimmingCharacters(in: .whitespacesAndNewlines)
        return models.filter { $0.matches(term) }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("Choose a model").font(.headline)
                Spacer(minLength: 4)
                if loading {
                    ProgressView().controlSize(.small)
                } else {
                    Button {
                        refreshID += 1
                    } label: {
                        Image(systemName: "arrow.clockwise")
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel("Refresh OpenRouter models")
                    .help("Refresh OpenRouter models")
                }
            }

            if failed {
                Text(models.isEmpty
                     ? "Couldn’t refresh OpenRouter models. Your selection is saved."
                     : "Couldn’t refresh OpenRouter models. Showing the last saved list.")
                    .font(.caption)
                    .foregroundStyle(.orange)
            } else if loading && !models.isEmpty {
                Text("Refreshing saved models…")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else if !loading && !models.contains(where: { $0.id == selection }) {
                Text("This model is no longer listed. Choose another model.")
                    .font(.caption)
                    .foregroundStyle(.orange)
            }

            if !models.isEmpty {
                TextField("Search", text: $query, prompt: Text("Search by name or model ID"))
                    .textFieldStyle(.roundedBorder)
                    .labelsHidden()
                    .focused($searching)
                    .onSubmit {
                        if let model = results.first { select(model) }
                    }

                if results.isEmpty {
                    Text("No matching models").font(.callout).foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    ScrollViewReader { proxy in
                        ScrollView {
                            LazyVStack(spacing: 2) {
                                ForEach(results) { model in
                                    row(model, isSelected: model.id == selection, priceLabel: model.chatPriceLabel, priceDetail: model.pricing?.chatPriceDetail) {
                                        select(model)
                                    }
                                }
                            }
                        }
                        .frame(maxHeight: .infinity)
                        .onAppear { proxy.scrollTo(selection, anchor: .center) }
                        .onChange(of: query) { _, value in
                            if value.isEmpty {
                                proxy.scrollTo(selection, anchor: .center)
                            } else if let first = results.first {
                                proxy.scrollTo(first.id, anchor: .top)
                            }
                        }
                    }
                }
            } else {
                Spacer(minLength: 0)
            }
            HStack {
                if !models.isEmpty {
                    Text("\(models.count) models that can see the screen and use tools. Prices are for a million tokens in and out.")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
                Spacer(minLength: 8)
                Button("Cancel", role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
            }
        }
        .padding(18)
        .frame(width: 540, height: 480)
        .onAppear { searching = true }
        .task(id: refreshID) {
            loading = true
            failed = false
            if models.isEmpty {
                let cached = await OpenRouterCatalog.cachedModels()
                guard !Task.isCancelled else { return }
                models = cached
            }
            do {
                let catalog = try await OpenRouterCatalog.fetchCatalog()
                guard !Task.isCancelled else { return }
                models = catalog.chatModels
            } catch {
                guard !Task.isCancelled else { return }
                failed = true
            }
            loading = false
        }
    }

    private func row(
        _ model: OpenRouterCatalog.Model,
        isSelected: Bool,
        priceLabel: String?,
        priceDetail: String?,
        onSelect: @escaping () -> Void
    ) -> some View {
        let tooltip = priceDetail.map { "\(model.id)\n\($0)" } ?? model.id
        return Button(action: onSelect) {
            HStack(spacing: 6) {
                VStack(alignment: .leading, spacing: 2) {
                    Text(model.name).font(.system(size: 12, weight: .medium))
                    Text(model.id).font(.caption).foregroundStyle(.secondary)
                }
                .lineLimit(1)
                .truncationMode(.middle)
                Spacer(minLength: 4)
                if let priceLabel {
                    Text(priceLabel)
                        .font(.system(size: 10, weight: .medium, design: .monospaced))
                        .foregroundStyle(.secondary)
                        .fixedSize()
                }
                if isSelected {
                    Image(systemName: "checkmark")
                        .font(.system(size: 11, weight: .semibold))
                        .foregroundStyle(.tint)
                }
            }
            .padding(.horizontal, 9)
            .frame(height: 41)
            .background(isSelected ? Color.accentColor.opacity(0.12) : Color.clear, in: RoundedRectangle(cornerRadius: 7))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(tooltip)
        .accessibilityAddTraits(isSelected ? .isSelected : [])
    }

    private func select(_ model: OpenRouterCatalog.Model) {
        selection = model.id
        dismiss()
    }
}
