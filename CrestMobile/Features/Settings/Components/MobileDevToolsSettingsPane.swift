import SwiftUI

/// Turns the DevTools port on or off, and says which websites may use it.
struct MobileDevToolsSettingsPane: View {
    @Environment(MobileBrowserDevTools.self) private var devTools
    @State private var newOrigin = ""

    var body: some View {
        BrowserSettingsPane(.agents) {
            Section {
                Toggle("DevTools Port", isOn: Binding(get: { devTools.isOn }, set: devTools.setOn))
                if let endpoint = devTools.endpoint {
                    LabeledContent("Port", value: String(endpoint.port))
                }
                if let failure = devTools.failure {
                    Text(failure)
                        .font(CrestTypography.metadata)
                        .foregroundStyle(CrestColor.textSecondary)
                }
            } footer: {
                CrestFormFootnote(
                    "Allowed websites can control your open tabs, with your logins, until you turn this off."
                )
            }
            Section("Allowed Websites") {
                ForEach(devTools.allowedOrigins, id: \.self) { origin in
                    HStack {
                        Text(verbatim: origin)
                            .lineLimit(1)
                            .truncationMode(.middle)
                        Spacer()
                        Button {
                            devTools.disallow(origin)
                        } label: {
                            Image(systemName: "minus.circle")
                        }
                        .buttonStyle(CrestChromeButtonStyle())
                        .accessibilityLabel("Remove \(origin)")
                    }
                }
                HStack(spacing: CrestSettingRowMetrics.controlSpacing) {
                    TextField("Website", text: $newOrigin, prompt: Text(verbatim: "https://example.com"))
                        .labelsHidden()
                        .textContentType(.URL)
                        .keyboardType(.URL)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()
                        .onSubmit(addOrigin)
                    Button("Add", action: addOrigin)
                        .disabled(newOrigin.trimmingCharacters(in: .whitespaces).isEmpty)
                }
            }
        }
    }

    private func addOrigin() {
        devTools.allow(newOrigin)
        newOrigin = ""
    }
}
