import SwiftUI

struct MobileBrowserSidebarContent: View {
    let configuration: MobileBrowserSidebarContentConfiguration

    var body: some View {
        // visionOS has no UIKit gesture representable to end a drag on release.
        #if os(visionOS)
            MobileBrowserSidebarLayout(configuration: configuration)
        #else
            if #available(iOS 27.0, *) {
                MobileBrowserSidebarLayout(configuration: configuration)
            } else {
                MobileBrowserSidebarLayout(configuration: configuration)
                    .gesture(
                        MobileDragReleaseGesture {
                            configuration.context.sidebarInteraction.tabDragState
                                .endAfterTouchRelease()
                            configuration.context.sidebarInteraction.folderDragState
                                .endAfterTouchRelease()
                        }
                    )
            }
        #endif
    }
}
