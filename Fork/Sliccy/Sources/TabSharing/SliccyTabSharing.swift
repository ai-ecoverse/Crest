#if SLICCY
    import CloudKit
    import Foundation
    import Observation
    import SwiftUI
    import UIKit

    /// Sliccy Browser's side of tab sharing with Sliccy on the Mac. It publishes
    /// the web tabs of every Space nobody locked, with addresses Super Copy
    /// cleaned, shows the tabs Sliccy shares from the SLICC instances on each
    /// Mac, and opens the tabs another device sends here. It runs only while
    /// the app is in front, and reads and writes only the `SliccyTabs` zone,
    /// never the records Crest syncs Spaces through.
    @MainActor
    @Observable
    final class SliccyTabSharing {
        // MARK: - Static Variables

        static let shared = SliccyTabSharing()
        static let deviceIDKey = "sliccy.tabs.deviceId"
        /// Republished at least this often while unchanged, so other devices
        /// see it is current.
        static let heartbeat: TimeInterval = 24 * 60 * 60
        /// How often it syncs while the app is in front.
        static let interval: Duration = .seconds(30)

        // MARK: - Variables

        /// Other devices' tabs, most recently updated first.
        private(set) var devices: [SliccySharedDevice] = []
        /// Why the last sync failed, or nil once one worked.
        private(set) var failure: String?
        var macs: [SliccySharedDevice] { devices.filter(\.isMac) }

        @ObservationIgnored let deviceID: String
        @ObservationIgnored private var browser: BrowserStore?
        @ObservationIgnored private var database: CKDatabase?
        @ObservationIgnored private var token: CKServerChangeToken?
        @ObservationIgnored private var known: [String: SliccySharedDevice] = [:]
        @ObservationIgnored private var delivered: Set<String> = []
        @ObservationIgnored private var published: (payload: SliccySharedDevicePayload, at: Date)?
        @ObservationIgnored private var loop: Task<Void, Never>?
        @ObservationIgnored private var isSyncing = false
        @ObservationIgnored private var isActive = true

        private var platform: String {
            #if os(visionOS)
                "visionos"
            #else
                "ios"
            #endif
        }

        // MARK: - Initializers

        private init(defaults: UserDefaults = .standard) {
            if let existing = defaults.string(forKey: Self.deviceIDKey).flatMap(SliccySharedTabCodec.identity) {
                deviceID = existing
            } else {
                deviceID = UUID().uuidString.lowercased()
                defaults.set(deviceID, forKey: Self.deviceIDKey)
            }
        }

        // MARK: - Actions - Lifecycle

        /// Starts sharing over `browser`'s Spaces in the app's CloudKit
        /// container. An isolated launch, or a build without a container,
        /// shares nothing.
        func start(browser: BrowserStore) {
            guard loop == nil, !BrowserLaunchEnvironment.current.requiresIsolation,
                let container = BrowserCloudSyncConfiguration.configured()?.containerIdentifier
            else { return }
            self.browser = browser
            database = CKContainer(identifier: container).privateCloudDatabase
            loop = Task { [weak self] in
                while !Task.isCancelled {
                    guard let self else { return }
                    if self.isActive { await self.sync() }
                    do { try await Task.sleep(for: Self.interval) } catch { return }
                }
            }
        }

        /// Syncs when the app comes to the front, and publishes once more as it
        /// leaves, so the Mac sees the tabs it had.
        func appPhaseDidChange(to phase: ScenePhase) {
            isActive = phase == .active
            guard loop != nil, phase != .inactive else { return }
            Task { await sync() }
        }

        func sync() async {
            guard !isSyncing, database != nil else { return }
            isSyncing = true
            defer { isSyncing = false }
            await fetch()
            await publish()
        }

        // MARK: - Actions - Sending

        /// Asks `device` to open `url`, in `group` there when given.
        @discardableResult
        func send(_ url: URL, title: String, to device: String, group: String? = nil) async -> Bool {
            guard let database, let address = SliccySharedTabCodec.webAddress(url.absoluteString),
                let target = SliccySharedTabCodec.identity(device), target != deviceID
            else { return false }
            let request = SliccySharedTabRequest(
                id: UUID().uuidString.lowercased(), targetDevice: target, sourceDevice: deviceID, createdAt: Date(),
                payload: .init(
                    url: address, title: SliccySharedTabCodec.text(title, limit: SliccySharedTabCodec.maxTitleBytes),
                    group: group, from: UIDevice.current.name))
            guard let record = try? SliccySharedTabCodec.requestRecord(request) else { return false }
            return await save(record, in: database)
        }

        // MARK: - Actions - Publishing

        /// The web tabs of every Space nobody locked, one group each, with the
        /// addresses Super Copy cleans, as any address leaving the app is.
        private func groups(of browser: BrowserStore) -> [SliccySharedTabGroup] {
            (browser.workspaceModel?.spaces.models ?? []).filter { $0.settings.accessPolicy == .open }.map { space in
                let selected = browser.selectedTabID(in: space.id)
                let tabs = space.tabs.models.filter(\.isWebPage).compactMap { tab -> SliccySharedTab? in
                    guard let address = tab.address, let cleaned = browser.core.linkToCopy(address).url else {
                        return nil
                    }
                    return SliccySharedTab(
                        id: tab.id.uuidString.lowercased(), url: cleaned.absoluteString, title: tab.shownTitle,
                        active: tab.id == selected ? true : nil)
                }
                return SliccySharedTabGroup(id: space.id.uuidString.lowercased(), name: space.settings.name, tabs: tabs)
            }
        }

        private func publish() async {
            guard let browser, let database else { return }
            let now = Date()
            let payload = SliccySharedTabCodec.bounded(
                .init(name: UIDevice.current.name, groups: groups(of: browser)))
            if let published, published.payload == payload, now.timeIntervalSince(published.at) < Self.heartbeat {
                return
            }
            guard
                let record = try? SliccySharedTabCodec.deviceRecord(
                    device: deviceID, platform: platform, modifiedAt: now, payload: payload)
            else { return }
            if await save(record, in: database) { published = (payload, now) }
        }

        /// Saves `record` over the server's copy, which only this device writes,
        /// making the zone first when it isn't there.
        private func save(_ record: CKRecord, in database: CKDatabase) async -> Bool {
            for attempt in 0..<2 {
                do {
                    let (saved, _) = try await database.modifyRecords(
                        saving: [record], deleting: [], savePolicy: .changedKeys)
                    _ = try saved[record.recordID]?.get()
                    failure = nil
                    return true
                } catch let error as CKError where error.code == .zoneNotFound && attempt == 0 {
                    do {
                        _ = try await database.modifyRecordZones(
                            saving: [CKRecordZone(zoneID: SliccySharedTabCodec.zoneID)], deleting: [])
                    } catch {
                        failure = Self.describe(error)
                        return false
                    }
                } catch {
                    failure = Self.describe(error)
                    return false
                }
            }
            return false
        }

        // MARK: - Actions - Fetching

        private func fetch() async {
            guard let database else { return }
            var more = true
            while more {
                do {
                    let changes = try await database.recordZoneChanges(
                        inZoneWith: SliccySharedTabCodec.zoneID, since: token)
                    for case .success(let modification) in changes.modificationResultsByID.values {
                        switch SliccySharedTabCodec.decode(modification.record) {
                        case .device(let device) where device.id != deviceID: known[device.id] = device
                        case .request(let request): await take(request, in: database)
                        default: break
                        }
                    }
                    for deletion in changes.deletions where deletion.recordID.recordName.hasPrefix("device:") {
                        known[String(deletion.recordID.recordName.dropFirst("device:".count))] = nil
                    }
                    token = changes.changeToken
                    more = changes.moreComing
                    failure = nil
                } catch let error as CKError where error.code == .changeTokenExpired {
                    token = nil
                    known = [:]
                } catch let error as CKError where error.code == .zoneNotFound {
                    // Nobody shared yet; the first publish makes the zone.
                    token = nil
                    known = [:]
                    more = false
                } catch {
                    failure = Self.describe(error)
                    more = false
                }
            }
            let now = Date()
            devices = known.values.filter {
                let age = now.timeIntervalSince($0.modifiedAt)
                return age >= -SliccySharedTabCodec.clockSkew && age <= SliccySharedTabCodec.deviceLifetime
            }.sorted { $0.modifiedAt != $1.modifiedAt ? $0.modifiedAt > $1.modifiedAt : $0.id < $1.id }
        }

        /// Opens a tab sent here once, in the Space the sender chose when this
        /// device has it unlocked, then deletes the request. Any device deletes
        /// a request nobody took in time.
        private func take(_ request: SliccySharedTabRequest, in database: CKDatabase) async {
            let age = Date().timeIntervalSince(request.createdAt)
            let recordID = SliccySharedTabCodec.requestRecordID(request.id)
            if age > SliccySharedTabCodec.requestLifetime {
                _ = try? await database.modifyRecords(saving: [], deleting: [recordID])
                return
            }
            guard request.targetDevice == deviceID, age >= -SliccySharedTabCodec.clockSkew,
                !delivered.contains(request.id), let browser, let url = URL(string: request.payload.url)
            else { return }
            delivered.insert(request.id)
            let chosen = request.payload.group.flatMap(UUID.init(uuidString:)).flatMap(browser.spaceModel)
            let space = chosen?.settings.accessPolicy == .open ? chosen : browser.shownSpace
            if let space { browser.openBackgroundTab(url: url, in: space.id) }
            _ = try? await database.modifyRecords(saving: [], deleting: [recordID])
        }

        private static func describe(_ error: Error) -> String {
            switch (error as? CKError)?.code {
            case .notAuthenticated:
                String(localized: "Sign in to iCloud in Settings to see the tabs on your Mac.")
            case .networkFailure, .networkUnavailable:
                String(localized: "iCloud isn’t reachable. Tabs will sync when this device is online.")
            case .quotaExceeded:
                String(localized: "iCloud storage is full, so tabs can’t sync.")
            default:
                String(localized: "iCloud couldn’t sync tabs.")
            }
        }
    }
#endif
