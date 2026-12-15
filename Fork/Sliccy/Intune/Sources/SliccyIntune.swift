#if SLICCY_INTUNE
    import Foundation
    import IntuneMAMSwift
    import Observation
    import UIKit

    /// Microsoft Intune in Sliccy Browser. The account a person signs in with
    /// gets a Work Space only while the Intune App SDK enrolls it and its
    /// organization targets it with app protection policy. The Space keeps its
    /// data in its own directory, which the SDK protects for the account, and
    /// every window that shows it runs under the account's policy; every other
    /// Space, and private browsing, runs unmanaged. Removing the account, an
    /// organization's wipe, or a policy that no longer reaches the account
    /// takes the Work Space away with everything it kept.
    @MainActor
    @Observable
    final class SliccyIntune {
        // MARK: - Types

        /// What the SDK reported of a request, as the main actor reads it.
        struct Report: Sendable {
            let accountID: String
            let identity: String
            let code: IntuneMAMEnrollmentStatusCode
            let succeeded: Bool
            let reason: String?

            init(_ status: IntuneMAMEnrollmentStatus) {
                accountID = status.accountId
                identity = status.identity
                code = status.statusCode
                succeeded = status.didSucceed
                reason = status.errorString
            }
        }

        // MARK: - Static Variables

        static let shared = SliccyIntune()

        // MARK: - Variables

        /// The account the SDK enrolled, while its organization manages it.
        private(set) var managedAccountID: String?
        /// The name the account signed in with, to show in Settings.
        private(set) var accountName: String?
        /// Why the last sign-in left the device without a Work Space.
        private(set) var problem: String?
        private(set) var isSigningIn = false

        @ObservationIgnored private var browser: BrowserStore?
        @ObservationIgnored private var dataDeleter: (any BrowserSpaceDataDeleting)?
        @ObservationIgnored private let delegate = SliccyIntuneDelegate()
        /// The windows' stores whose next link from another app the SDK
        /// switched to the managed account, so the link opens in the Work Space.
        @ObservationIgnored private var managedLinkStores: Set<ObjectIdentifier> = []
        /// The Space each window showed before the SDK moved it, so a window
        /// the SDK moves back returns there.
        @ObservationIgnored private var windowStores: [ObjectIdentifier: WeakStore] = [:]

        private struct WeakStore {
            weak var value: BrowserStore?
        }

        /// The Work Space of the persistent workspace, if it has one.
        var workSpace: SpaceModel? { browser?.spaceModels.first(where: \.isManaged) }

        // MARK: - Initializers

        private init() {}

        // MARK: - Actions - Launch

        /// Starts Intune over the persistent workspace `browser`, whose Spaces
        /// `dataDeleter` erases, and brings the Work Space in line with the
        /// account the SDK enrolled.
        func attach(browser: BrowserStore, dataDeleter: any BrowserSpaceDataDeleting) {
            guard self.browser == nil else { return }
            self.browser = browser
            self.dataDeleter = dataDeleter
            IntuneMAMEnrollmentManager.instance().delegate = delegate
            IntuneMAMPolicyManager.instance().delegate = delegate
            BrowserPlatformDownloadDirectory.managedSpaceDirectory = { [weak self] spaceID in
                self?.downloadDirectory(forSpace: spaceID)
            }
            refresh()
        }

        /// Reads which account the SDK enrolled and whether its organization
        /// manages it, and gives the device a Work Space exactly then.
        func refresh() {
            let manager = IntuneMAMEnrollmentManager.instance()
            if let accountID = manager.enrolledAccountId(),
                IntuneMAMPolicyManager.instance().isAccountIdManaged(accountID)
            {
                managedAccountID = accountID
                ensureWorkSpace()
            } else {
                managedAccountID = nil
                accountName = nil
                Task { await removeWorkSpace() }
            }
        }

        // MARK: - Actions - Account

        /// Has the SDK sign the person in with their work account over
        /// `window` and enroll it.
        func signIn(over window: UIWindow?) {
            problem = nil
            isSigningIn = true
            IntuneMAMEnrollmentManager.instance().loginAndEnrollAccount(nil, on: window)
        }

        /// Removes the work account, which wipes the Work Space.
        func signOut() {
            guard let accountID = IntuneMAMEnrollmentManager.instance().enrolledAccountId() else {
                refresh()
                return
            }
            IntuneMAMEnrollmentManager.instance().deRegisterAndUnenrollAccountId(accountID, withWipe: true)
        }

        /// What the SDK reported of an enrollment or policy request.
        func enrollmentEnded(_ report: Report) {
            isSigningIn = false
            accountName = report.identity.isEmpty ? accountName : report.identity
            switch report.code {
            case .accountNotLicensed, .licensedNotTargeted, .noPolicyReceived, .tenantMigration:
                problem = String(localized: "Your organization doesn’t manage Sliccy Browser for this account.")
                IntuneMAMEnrollmentManager.instance().deRegisterAndUnenrollAccountId(report.accountID, withWipe: true)
            case .loginCanceled:
                break
            default:
                if !report.succeeded, let reason = report.reason { problem = reason }
            }
            refresh()
        }

        /// The SDK un-enrolled the account.
        func unenrollmentEnded(_ report: Report) {
            isSigningIn = false
            refresh()
        }

        // MARK: - Actions - Work Space

        /// Adds the Work Space when the device holds none, and protects what it
        /// keeps on disk for the managed account.
        func ensureWorkSpace() {
            guard let browser, let accountID = managedAccountID else { return }
            if workSpace == nil {
                try? browser.family.commit(
                    CreateManagedSpace(workspaceID: browser.family.workspaceID, spaceID: UUID()), from: browser)
            }
            guard let space = workSpace else { return }
            for directory in protectedDirectories(of: space) {
                try? FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
                IntuneMAMFileProtectionManager.instance().protect(directory.path, accountId: accountID)
            }
        }

        /// Deletes the Work Space with everything it kept, as an organization's
        /// wipe or a removed account asks.
        func removeWorkSpace() async {
            guard let browser, let dataDeleter, let space = workSpace else { return }
            for store in windowStores.values.compactMap(\.value) where store.shownSpace?.isManaged == true {
                showUnmanagedSpace(in: store)
            }
            try? await browser.deleteSpace(space.id, dataDeleter: dataDeleter)
        }

        /// What the Work Space keeps on disk: its own directory in the core's
        /// storage, and the website data of its profile.
        private func protectedDirectories(of space: SpaceModel) -> [URL] {
            var directories: [URL] = []
            if let storage = browser?.core.storageDirectory {
                directories.append(Self.spaceDirectory(in: storage, space: space.id))
            }
            let store = BrowserLaunchEnvironment.current.websiteDataStoreIdentifier(forProfileID: space.ownProfileID)
            directories.append(
                URL.libraryDirectory.appending(
                    path: "WebKit/WebsiteDataStore/\(store.uuidString)", directoryHint: .isDirectory))
            return directories
        }

        /// Where the core keeps everything of a Space, as its Space store names it.
        private static func spaceDirectory(in storage: URL, space: UUID) -> URL {
            storage.appending(path: "Spaces/\(space.uuidString.uppercased())", directoryHint: .isDirectory)
        }

        /// The Work Space's downloads stay in its own directory, which the Files
        /// app never shows.
        private func downloadDirectory(forSpace spaceID: UUID) -> URL? {
            guard workSpace?.id == spaceID, let storage = browser?.core.storageDirectory else { return nil }
            return Self.spaceDirectory(in: storage, space: spaceID).appending(
                path: "Downloads", directoryHint: .isDirectory)
        }

        // MARK: - Actions - Windows

        /// Runs `window`, which `store` shows, under the managed account while
        /// it shows the Work Space and unmanaged otherwise. A window whose
        /// person cancels the account's checks leaves the Work Space.
        func windowShows(_ store: BrowserStore, isPrivate: Bool, in window: UIWindow) {
            windowStores[ObjectIdentifier(window)] = WeakStore(value: store)
            let managed = !isPrivate && store.shownSpace?.isManaged == true
            let accountID = managed ? managedAccountID ?? "" : ""
            IntuneMAMPolicyManager.instance().setUIPolicyAccountId(accountID, for: window) { result in
                guard managed, result != .success else { return }
                Task { @MainActor in self.showUnmanagedSpace(in: store) }
            }
        }

        /// The SDK needs `window` to run as `accountID`: the managed account
        /// shows the Work Space, an empty one another Space. A link from a
        /// managed app that asked for it opens in the Work Space.
        func switchWindow(_ window: UIWindow, to accountID: String, forLink: Bool) -> Bool {
            guard let store = windowStores[ObjectIdentifier(window)]?.value else { return false }
            if accountID.isEmpty {
                if store.shownSpace?.isManaged == true { showUnmanagedSpace(in: store) }
                return true
            }
            guard accountID == managedAccountID, let space = workSpace else { return false }
            store.selectSpace(space.id)
            if forLink { managedLinkStores.insert(ObjectIdentifier(store)) }
            return true
        }

        /// The Space a link from another app opens in the window `store`
        /// shows, when the SDK said it came from a managed app: the Work Space.
        func takeLinkSpace(for store: BrowserStore) -> UUID? {
            guard managedLinkStores.remove(ObjectIdentifier(store)) != nil else { return nil }
            return workSpace?.id
        }

        private func showUnmanagedSpace(in store: BrowserStore) {
            guard let other = store.spaceModels.first(where: { !$0.isManaged }) else { return }
            store.selectSpace(other.id)
        }
    }
#endif
