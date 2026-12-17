#if SLICCY
    import SwiftUI

    /// The Start Page's way to the tabs on the Mac, shown once a Mac shares some.
    struct SliccyStartPageMacTabs: View {
        // MARK: - Variables

        let browser: BrowserStore
        var sharing = SliccyTabSharing.shared

        @State private var isShowingTabs = false

        private var tabCount: Int { sharing.macs.reduce(0) { $0 + $1.tabCount } }

        // MARK: - Actions - Drawing

        var body: some View {
            if !browser.isPrivateBrowsing, tabCount > 0 {
                Button {
                    isShowingTabs = true
                } label: {
                    Label {
                        Text(tabCount == 1 ? "1 tab on your Mac" : "\(tabCount) tabs on your Mac")
                    } icon: {
                        Image(systemName: "laptopcomputer")
                    }
                    .font(.callout.weight(.medium))
                }
                .buttonStyle(.crestSecondary)
                .accessibilityIdentifier("sliccy-mac-tabs")
                .sheet(isPresented: $isShowingTabs) {
                    SliccyMacTabsSheet(browser: browser)
                }
            }
        }
    }
#endif
