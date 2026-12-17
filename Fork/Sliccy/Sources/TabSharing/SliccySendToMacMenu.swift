#if SLICCY
    import SwiftUI

    /// Sends a tab to a Mac, in the tab's menu.
    struct SliccySendToMacMenu: View {
        // MARK: - Variables

        let browser: BrowserStore
        let tab: TabStateModel
        var sharing = SliccyTabSharing.shared

        // MARK: - Actions - Drawing

        var body: some View {
            if !browser.isPrivateBrowsing, !sharing.macs.isEmpty, let address = tab.address {
                Menu {
                    ForEach(sharing.macs) { mac in
                        Button {
                            // An address leaving the app goes through Super Copy.
                            guard let cleaned = browser.core.linkToCopy(address).url else { return }
                            Task { await sharing.send(cleaned, title: tab.shownTitle, to: mac.id) }
                        } label: {
                            Label(mac.name, systemImage: "laptopcomputer")
                        }
                    }
                } label: {
                    Label("Send to Mac", systemImage: "laptopcomputer.and.arrow.down")
                }
            }
        }
    }
#endif
