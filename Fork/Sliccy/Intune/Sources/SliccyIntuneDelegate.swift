#if SLICCY_INTUNE
    import Foundation
    import IntuneMAMSwift
    import UIKit

    /// What the Intune App SDK asks of Sliccy Browser and tells it, on
    /// whichever thread it calls from, handed to `SliccyIntune` on the main
    /// actor.
    final class SliccyIntuneDelegate: NSObject, IntuneMAMEnrollmentDelegate, IntuneMAMPolicyDelegate,
        @unchecked Sendable
    {
        // MARK: - Actions - Enrollment

        @objc(enrollmentRequestWithStatus:)
        func enrollmentRequest(with status: IntuneMAMEnrollmentStatus) {
            let report = SliccyIntune.Report(status)
            Task { @MainActor in SliccyIntune.shared.enrollmentEnded(report) }
        }

        @objc(policyRequestWithStatus:)
        func policyRequest(with status: IntuneMAMEnrollmentStatus) {
            let report = SliccyIntune.Report(status)
            Task { @MainActor in SliccyIntune.shared.enrollmentEnded(report) }
        }

        @objc(unenrollRequestWithStatus:)
        func unenrollRequest(with status: IntuneMAMEnrollmentStatus) {
            let report = SliccyIntune.Report(status)
            Task { @MainActor in SliccyIntune.shared.unenrollmentEnded(report) }
        }

        // MARK: - Actions - Policy

        /// The organization wiped the account's data: the Work Space goes with
        /// everything it kept before this returns, and the SDK removes the
        /// files it marked as the account's.
        @objc(wipeDataForAccountId:)
        func wipeData(forAccountId accountId: String) -> Bool {
            guard !Thread.isMainThread else {
                Task { @MainActor in await SliccyIntune.shared.removeWorkSpace() }
                return false
            }
            let done = DispatchSemaphore(value: 0)
            Task { @MainActor in
                await SliccyIntune.shared.removeWorkSpace()
                done.signal()
            }
            done.wait()
            return false
        }

        /// The SDK restarts the app itself once it applies policy the first time.
        @objc(restartApplication)
        func restartApplication() -> Bool { false }

        @objc(addAccountId:completionHandler:)
        func addAccountId(_ accountId: String, completionHandler: @escaping (IntuneMAMAddIdentityResult) -> Void) {
            nonisolated(unsafe) let completion = completionHandler
            Task { @MainActor in
                SliccyIntune.shared.refresh()
                completion(SliccyIntune.shared.managedAccountID == accountId ? .success : .failed)
            }
        }

        @objc(identitySwitchRequiredForAccountId:forWindow:reason:completionHandler:)
        func identitySwitchRequired(
            forAccountId accountId: String, for window: UIWindow, reason: IntuneMAMIdentitySwitchReason,
            completionHandler: @escaping (IntuneMAMSwitchIdentityResult) -> Void
        ) {
            nonisolated(unsafe) let completion = completionHandler
            nonisolated(unsafe) let window = window
            Task { @MainActor in
                let switched = SliccyIntune.shared.switchWindow(window, to: accountId, forLink: reason == .openURL)
                completion(switched ? .success : .failed)
            }
        }

        /// The account's checks blocked it: its windows leave the Work Space.
        @objc(blockAccountId:reason:forWindow:completionHandler:)
        func blockAccountId(
            _ accountId: String, reason: IntuneMAMBlockAccountReason, for window: UIWindow,
            completionHandler: @escaping (IntuneMAMBlockAccountResult) -> Void
        ) {
            nonisolated(unsafe) let completion = completionHandler
            nonisolated(unsafe) let window = window
            Task { @MainActor in
                completion(SliccyIntune.shared.switchWindow(window, to: "", forLink: false) ? .success : .failed)
            }
        }
    }
#endif
