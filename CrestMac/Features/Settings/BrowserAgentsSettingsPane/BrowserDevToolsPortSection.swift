import AppKit
import SwiftUI

/// Turns the DevTools port on or off, says how to reach it, and which websites may.
struct BrowserDevToolsPortSection: View {
    @Environment(BrowserMacDevTools.self) private var devTools
    @State private var newOrigin = ""

    var body: some View {
        Section {
            Toggle("DevTools Port", isOn: Binding(get: { devTools.isOn }, set: devTools.setOn))
            if let endpoint = devTools.endpoint {
                HStack {
                    Text(verbatim: endpoint.discoveryURL).lineLimit(1).truncationMode(.middle).textSelection(.enabled)
                    Spacer()
                    Button("Copy") {
                        NSPasteboard.general.clearContents()
                        NSPasteboard.general.setString(endpoint.discoveryURL, forType: .string)
                    }
                }
            }
            if let failure = devTools.failure {
                Text(failure).foregroundStyle(.secondary)
            }
        } footer: {
            CrestFormFootnote(
                "Anything with this address, and allowed websites, can control your tabs, with your logins, until you turn this off."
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
                    .help("Remove \(origin)")
                }
            }
            HStack(spacing: CrestSettingRowMetrics.controlSpacing) {
                TextField("Website", text: $newOrigin, prompt: Text(verbatim: "https://example.com"))
                    .labelsHidden()
                    .textContentType(.URL)
                    .autocorrectionDisabled()
                    .onSubmit(addOrigin)
                Button("Add", action: addOrigin)
                    .disabled(newOrigin.trimmingCharacters(in: .whitespaces).isEmpty)
            }
        }
    }

    private func addOrigin() {
        devTools.allow(newOrigin)
        newOrigin = ""
    }
}
