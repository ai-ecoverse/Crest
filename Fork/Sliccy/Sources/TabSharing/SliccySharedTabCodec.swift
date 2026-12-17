#if SLICCY
    import CloudKit
    import Foundation

    // MARK: - Types

    /// A tab another device shares: its identity there, its address, its title,
    /// and whether it is the one in front.
    struct SliccySharedTab: Codable, Equatable, Hashable, Sendable, Identifiable {
        var id: String
        var url: String
        var title: String
        var active: Bool?
    }

    /// One Space's tabs on iPhone and iPad, or one SLICC instance's on a Mac.
    struct SliccySharedTabGroup: Codable, Equatable, Hashable, Sendable, Identifiable {
        var id: String
        var name: String
        var tabs: [SliccySharedTab]
    }

    /// A `SliccyDevice` record's encrypted payload.
    struct SliccySharedDevicePayload: Codable, Equatable, Sendable {
        var name: String
        var groups: [SliccySharedTabGroup]
    }

    /// Another device's tabs, as its `SliccyDevice` record holds them.
    struct SliccySharedDevice: Identifiable, Equatable, Sendable {
        var id: String
        var platform: String
        var modifiedAt: Date
        var name: String
        var groups: [SliccySharedTabGroup]

        var isMac: Bool { platform == "mac" }
        var tabCount: Int { groups.reduce(0) { $0 + $1.tabs.count } }
    }

    /// A `SliccyTabRequest` record's encrypted payload.
    struct SliccySharedTabRequestPayload: Codable, Equatable, Sendable {
        var url: String
        var title: String
        var group: String?
        var from: String
    }

    /// A tab one device asked another to open.
    struct SliccySharedTabRequest: Identifiable, Equatable, Sendable {
        var id: String
        var targetDevice: String
        var sourceDevice: String
        var createdAt: Date
        var payload: SliccySharedTabRequestPayload
    }

    /// What a record of the zone holds, once read.
    enum SliccySharedRecord: Equatable, Sendable {
        case device(SliccySharedDevice)
        case request(SliccySharedTabRequest)
    }

    /// The records Sliccy Browser shares tabs with Sliccy on the Mac through, in
    /// their own zone of this app's container, beside the zone Crest syncs
    /// Spaces in, which Crest's sync engine alone reads. Sliccy's
    /// `docs/TAB-SYNC.md` (ai-ecoverse/sliccy-app) describes the contract, which
    /// both apps read and write alike: plain fields carry only what places a
    /// record, and names, titles and addresses travel as encrypted values.
    enum SliccySharedTabCodec {
        // MARK: - Static Variables

        static let zoneID = CKRecordZone.ID(zoneName: "SliccyTabs")
        static let deviceType = "SliccyDevice"
        static let requestType = "SliccyTabRequest"
        /// The newest schema this build reads; records of a newer one are skipped.
        static let schema = 1
        static let maxGroups = 64
        static let maxTabs = 500
        static let maxURLBytes = 8 * 1024
        static let maxTitleBytes = 512
        static let maxNameBytes = 256
        static let maxIDBytes = 128
        /// A device that hasn't written for this long is no longer shown.
        static let deviceLifetime: TimeInterval = 30 * 24 * 60 * 60
        /// A request its device hasn't taken by then is deleted unopened.
        static let requestLifetime: TimeInterval = 7 * 24 * 60 * 60
        /// How far another device's clock may run ahead.
        static let clockSkew: TimeInterval = 5 * 60

        private enum Field {
            static let schemaVersion = "schemaVersion"
            static let platform = "platform"
            static let modifiedAt = "modifiedAt"
            static let targetDevice = "targetDevice"
            static let sourceDevice = "sourceDevice"
            static let createdAt = "createdAt"
            static let payload = "payload"
        }

        // MARK: - Actions - Names

        static func deviceRecordID(_ id: String) -> CKRecord.ID {
            CKRecord.ID(recordName: "device:" + id, zoneID: zoneID)
        }

        static func requestRecordID(_ id: String) -> CKRecord.ID {
            CKRecord.ID(recordName: "request:" + id, zoneID: zoneID)
        }

        /// A lowercase UUID, which device and request identities are.
        static func identity(_ value: String) -> String? {
            UUID(uuidString: value).map { $0.uuidString.lowercased() }
        }

        // MARK: - Actions - Values

        /// An address another device can open: http or https with a host, no
        /// credentials and no control characters, within the size limit.
        static func webAddress(_ value: String) -> String? {
            guard value.utf8.count <= maxURLBytes,
                !value.unicodeScalars.contains(where: CharacterSet.controlCharacters.contains),
                let url = URL(string: value), ["http", "https"].contains(url.scheme?.lowercased() ?? ""),
                !(url.host ?? "").isEmpty, url.user == nil, url.password == nil
            else { return nil }
            return value
        }

        /// Text cut to `limit` UTF-8 bytes on a character boundary, without
        /// control characters.
        static func text(_ value: String, limit: Int) -> String {
            let clean = String(value.unicodeScalars.filter { !CharacterSet.controlCharacters.contains($0) })
            guard clean.utf8.count > limit else { return clean }
            var result = ""
            for character in clean {
                guard result.utf8.count + String(character).utf8.count <= limit else { break }
                result.append(character)
            }
            return result
        }

        /// `payload` within the contract's limits: openable addresses only,
        /// bounded text, at most `maxGroups` groups and `maxTabs` tabs in all.
        static func bounded(_ payload: SliccySharedDevicePayload) -> SliccySharedDevicePayload {
            var budget = maxTabs
            var seen = Set<String>()
            var groups: [SliccySharedTabGroup] = []
            for group in payload.groups.prefix(maxGroups) {
                let id = text(group.id, limit: maxIDBytes)
                guard !id.isEmpty, seen.insert(id).inserted, budget > 0 else { continue }
                var tabIDs = Set<String>()
                let tabs = group.tabs.compactMap { tab -> SliccySharedTab? in
                    let tabID = text(tab.id, limit: maxIDBytes)
                    guard !tabID.isEmpty, tabIDs.insert(tabID).inserted, let url = webAddress(tab.url) else {
                        return nil
                    }
                    return SliccySharedTab(
                        id: tabID, url: url, title: text(tab.title, limit: maxTitleBytes),
                        active: tab.active == true ? true : nil)
                }.prefix(budget)
                budget -= tabs.count
                groups.append(.init(id: id, name: text(group.name, limit: maxNameBytes), tabs: Array(tabs)))
            }
            return .init(name: text(payload.name, limit: maxNameBytes), groups: groups)
        }

        // MARK: - Actions - Records

        static func deviceRecord(
            device: String, platform: String, modifiedAt: Date, payload: SliccySharedDevicePayload
        ) throws -> CKRecord {
            let record = CKRecord(recordType: deviceType, recordID: deviceRecordID(device))
            record[Field.schemaVersion] = schema as NSNumber
            record[Field.platform] = platform as NSString
            record[Field.modifiedAt] = modifiedAt as NSDate
            record.encryptedValues[Field.payload] = try encoder.encode(bounded(payload)) as NSData
            return record
        }

        static func requestRecord(_ request: SliccySharedTabRequest) throws -> CKRecord {
            let record = CKRecord(recordType: requestType, recordID: requestRecordID(request.id))
            record[Field.schemaVersion] = schema as NSNumber
            record[Field.targetDevice] = request.targetDevice as NSString
            record[Field.sourceDevice] = request.sourceDevice as NSString
            record[Field.createdAt] = request.createdAt as NSDate
            record.encryptedValues[Field.payload] = try encoder.encode(request.payload) as NSData
            return record
        }

        /// What `record` holds, or nil for one this build can't read: another
        /// zone or type, a name that isn't its type's, a newer schema, a missing
        /// field, or a payload that doesn't decode.
        static func decode(_ record: CKRecord) -> SliccySharedRecord? {
            guard record.recordID.zoneID == zoneID,
                let version = (record[Field.schemaVersion] as? NSNumber)?.intValue, (1...schema).contains(version),
                let data = record.encryptedValues[Field.payload] as? Data, data.count <= 1024 * 1024
            else { return nil }
            let name = record.recordID.recordName
            switch record.recordType {
            case deviceType:
                guard name.hasPrefix("device:"), let id = identity(String(name.dropFirst("device:".count))),
                    deviceRecordID(id) == record.recordID,
                    let platform = record[Field.platform] as? String,
                    let modifiedAt = record[Field.modifiedAt] as? Date,
                    let payload = try? JSONDecoder().decode(SliccySharedDevicePayload.self, from: data)
                else { return nil }
                let shown = bounded(payload)
                return .device(
                    .init(
                        id: id, platform: text(platform, limit: 32), modifiedAt: modifiedAt, name: shown.name,
                        groups: shown.groups))
            case requestType:
                guard name.hasPrefix("request:"), let id = identity(String(name.dropFirst("request:".count))),
                    requestRecordID(id) == record.recordID,
                    let target = (record[Field.targetDevice] as? String).flatMap(identity),
                    let source = (record[Field.sourceDevice] as? String).flatMap(identity),
                    let createdAt = record[Field.createdAt] as? Date,
                    var payload = try? JSONDecoder().decode(SliccySharedTabRequestPayload.self, from: data),
                    webAddress(payload.url) != nil
                else { return nil }
                payload.title = text(payload.title, limit: maxTitleBytes)
                payload.from = text(payload.from, limit: maxNameBytes)
                payload.group = payload.group.map { text($0, limit: maxIDBytes) }
                return .request(
                    .init(id: id, targetDevice: target, sourceDevice: source, createdAt: createdAt, payload: payload))
            default:
                return nil
            }
        }

        private static var encoder: JSONEncoder {
            let encoder = JSONEncoder()
            encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
            return encoder
        }
    }
#endif
