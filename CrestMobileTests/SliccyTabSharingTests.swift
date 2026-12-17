#if SLICCY
    import CloudKit
    import XCTest

    @testable import CrestMobile

    /// Sliccy Browser's tab sharing with Sliccy on the Mac: nothing reaches
    /// iCloud while the person keeps sync off, only unlocked Spaces are
    /// shared, a tab sent here is acknowledged only once it opened, and a page
    /// of changes that failed is read again.
    @MainActor
    final class SliccyTabSharingTests: XCTestCase {
        // MARK: - Static Variables

        private static let pad = "0b9b6f1e-2c3d-4e5f-8a9b-0c1d2e3f4a5b"
        private static let mac = "6f1e0c7a-8d55-4c1b-9a51-1f9e1d2c3b4a"

        // MARK: - Actions - Tests

        func testSyncTurnedOffTransfersNoTabsAndRemovesThisDevicesRecord() async throws {
            let database = SliccyMemoryTabDatabase()
            let sharing = SliccyTabSharing(deviceID: Self.pad, deviceName: "iPad")
            var allowed = SliccySharingAuthorization.off
            sharing.attach(browser: makeBrowser(), database: database, authorization: { allowed })

            await sharing.sync()
            let sent = await sharing.send(URL(string: "https://example.com/")!, title: "", to: Self.mac)

            XCTAssertFalse(sent)
            XCTAssertTrue(database.saves.isEmpty)
            XCTAssertTrue(database.asked.isEmpty, "nothing is fetched while sync is off")
            XCTAssertEqual(database.deletes.map(\.recordName), ["device:\(Self.pad)"])

            allowed = .allowed
            await sharing.sync()
            XCTAssertEqual(database.saves.map(\.recordID.recordName), ["device:\(Self.pad)"])

            allowed = .off
            await sharing.sync()
            XCTAssertNil(database.records["device:\(Self.pad)"])
            XCTAssertTrue(sharing.devices.isEmpty)
        }

        func testAPendingAccountDecisionTransfersNothingAndForgetsTheLastAccount() async throws {
            let database = SliccyMemoryTabDatabase()
            let mac = try SliccySharedTabCodec.deviceRecord(
                device: Self.mac, platform: "mac", modifiedAt: Date(),
                payload: .init(
                    name: "Mac",
                    groups: [
                        .init(
                            id: "i", name: "seven",
                            tabs: [.init(id: "t", url: "https://e.test/", title: "", active: nil)])
                    ]))
            database.records[mac.recordID.recordName] = mac
            let sharing = SliccyTabSharing(deviceID: Self.pad, deviceName: "iPad")
            var allowed = SliccySharingAuthorization.allowed
            sharing.attach(browser: makeBrowser(), database: database, authorization: { allowed })
            await sharing.sync()
            XCTAssertEqual(sharing.macs.map(\.id), [Self.mac])

            // The account changed and the person hasn't settled it: nothing is
            // read from or written to the new account, not even a deletion.
            sharing.accountDidChange()
            allowed = .paused
            let asked = database.asked.count
            let saved = database.saves.count
            await sharing.sync()
            let sent = await sharing.send(URL(string: "https://example.com/")!, title: "", to: Self.mac)
            XCTAssertFalse(sent)
            XCTAssertEqual(database.asked.count, asked)
            XCTAssertEqual(database.saves.count, saved)
            XCTAssertTrue(database.deletes.isEmpty)
            XCTAssertTrue(sharing.devices.isEmpty, "the last account's devices are forgotten")

            // Once the core syncs with the account, sharing reads its zone from the start.
            allowed = .allowed
            await sharing.sync()
            XCTAssertNil(database.asked.last ?? nil, "the last account's change token is dropped")
            XCTAssertEqual(database.saves.count, saved + 1, "this device publishes to the account afresh")
        }

        func testSharingFollowsTheCoresSyncWithTheCurrentAccount() async throws {
            let core = CrestCore()
            let cloudSync = BrowserCloudSyncController(
                core: core, configuration: nil, remoteService: nil, transportFactory: nil)
            // A device that can't reach iCloud never syncs with an account.
            XCTAssertNotEqual(SliccySharingAuthorization.of(cloudSync, core: core), .allowed)
            cloudSync.isEnabled = false
            XCTAssertEqual(SliccySharingAuthorization.of(cloudSync, core: core), .off)
        }

        func testOnlyUnlockedSpacesAreShared() async throws {
            let database = SliccyMemoryTabDatabase()
            let sharing = SliccyTabSharing(deviceID: Self.pad, deviceName: "iPad")
            sharing.attach(
                browser: makeBrowser(locked: true), database: database, authorization: { .allowed })

            await sharing.sync()

            let record = try XCTUnwrap(database.records["device:\(Self.pad)"])
            guard case .device(let device) = SliccySharedTabCodec.decode(record) else {
                return XCTFail("The device record doesn't decode")
            }
            XCTAssertEqual(device.groups.map(\.name), ["Work"])
            XCTAssertEqual(device.groups.first?.tabs.map(\.url), ["https://example.com/work"])
        }

        func testATabSentHereIsAcknowledgedOnlyOnceItOpened() async throws {
            let database = SliccyMemoryTabDatabase()
            let sharing = SliccyTabSharing(deviceID: Self.pad, deviceName: "iPad")
            let request = try SliccySharedTabCodec.requestRecord(
                .init(
                    id: "5d1c9a1e-0000-4000-8000-000000000001", targetDevice: Self.pad, sourceDevice: Self.mac,
                    createdAt: Date(),
                    payload: .init(url: "https://example.com/sent", title: "", group: nil, from: "Mac")))
            database.records[request.recordID.recordName] = request

            // Every Space is locked, so no Space can take it: it stays for later.
            sharing.attach(
                browser: makeBrowser(locked: true, onlyLocked: true), database: database, authorization: { .allowed })
            await sharing.sync()
            await sharing.sync()
            XCTAssertNotNil(database.records[request.recordID.recordName])
            XCTAssertTrue(database.deletes.isEmpty)

            // In a window with an unlocked Space, the next sync opens it and deletes it.
            let browser = makeBrowser()
            sharing.windowDidBecomeActive(browser)
            await sharing.sync()
            XCTAssertNil(database.records[request.recordID.recordName])
            let space = try XCTUnwrap(browser.shownSpace)
            XCTAssertTrue(space.tabs.models.contains { $0.url == "https://example.com/sent" })
        }

        func testAPageThatFailedIsReadAgain() async throws {
            let database = SliccyMemoryTabDatabase()
            let sharing = SliccyTabSharing(deviceID: Self.pad, deviceName: "iPad")
            sharing.attach(browser: makeBrowser(), database: database, authorization: { .allowed })
            database.failsNextPage = true

            await sharing.sync()
            await sharing.sync()

            XCTAssertEqual(database.asked, [nil, nil], "the failed page's token isn't committed")
        }

        func testAPayloadStaysWithinWhatEveryReaderTakes() throws {
            let query = String(repeating: "q", count: 6_000)
            let tabs = (0..<200).map {
                SliccySharedTab(id: "t\($0)", url: "https://example.com/\($0)?q=\(query)", title: "Tab", active: nil)
            }
            let payload = SliccySharedTabCodec.bounded(
                .init(name: "iPad", groups: [.init(id: "space", name: "Work", tabs: tabs)]))
            let record = try SliccySharedTabCodec.deviceRecord(
                device: Self.pad, platform: "ios", modifiedAt: Date(), payload: payload)

            let data = try XCTUnwrap(record.encryptedValues["payload"] as? Data)
            XCTAssertLessThanOrEqual(data.count, SliccySharedTabCodec.maxPayloadBytes)
            XCTAssertGreaterThan(payload.groups[0].tabs.count, 50)
            XCTAssertNotNil(SliccySharedTabCodec.decode(record))
        }

        // MARK: - Actions - Fixtures

        private func makeBrowser(locked: Bool = false, onlyLocked: Bool = false) -> BrowserStore {
            let work = SpaceState.Seed(
                name: "Work",
                tabs: [TabState.Seed(title: "Work", url: URL(string: "https://example.com/work"), placement: .current)])
            let secret = SpaceState.Seed(
                name: "Secret",
                tabs: [
                    TabState.Seed(title: "Secret", url: URL(string: "https://example.com/secret"), placement: .current)
                ],
                accessPolicy: .deviceOwnerAuthentication)
            let spaces = onlyLocked ? [secret] : locked ? [work, secret] : [work]
            return BrowserStore(seed: SessionState.Seed(spaces: spaces), showing: spaces[0].id)
        }
    }

    /// The zone in memory, which counts what was asked of it.
    @MainActor
    private final class SliccyMemoryTabDatabase: SliccySharedTabDatabase {
        var records: [String: CKRecord] = [:]
        var saves: [CKRecord] = []
        var deletes: [CKRecord.ID] = []
        var asked: [Data?] = []
        var failsNextPage = false

        func changes(since token: Data?) async throws -> SliccySharedTabChanges {
            asked.append(token)
            if failsNextPage {
                failsNextPage = false
                throw CKError(.networkFailure)
            }
            return SliccySharedTabChanges(
                records: token == nil ? Array(records.values) : [], deletions: [], token: Data("page".utf8),
                moreComing: false)
        }

        func save(_ record: CKRecord) async throws {
            saves.append(record)
            records[record.recordID.recordName] = record
        }

        func delete(_ recordID: CKRecord.ID) async throws {
            deletes.append(recordID)
            records[recordID.recordName] = nil
        }
    }
#endif
