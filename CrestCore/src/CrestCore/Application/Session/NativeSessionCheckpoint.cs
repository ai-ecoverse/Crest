using System.Buffers;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

using CrestCore.Contracts;

namespace CrestCore.Application;

/// An immutable, encodable revision of the session: the `core` part holds the
/// Spaces and their records without history, and each Space's history is its
/// own part, named by the Space's identity. Selection is window state, so no
/// part carries it. Storage keeps each Space's record and history in the
/// Space's own file and a core part that names them; tests read these parts
/// to see the stored format.
internal sealed class NativeSessionCheckpoint {
    #region Static Variables

    internal const string CorePart = "core";
    private const string RecordPrefix = "record.";

    #endregion

    #region Variables

    private readonly SessionState session;
    private readonly ConcurrentDictionary<string, byte[]> parts = new();

    #endregion

    #region Constructors

    internal NativeSessionCheckpoint(SessionState session) => this.session = session;

    #endregion

    #region Actions - Checkpoint

    /// The part named `core`, or a Space's history named by its identity.
    public byte[] Read(string part) => parts.GetOrAdd(part, Encode);

    /// The session without history.
    internal byte[] Core() => Read(CorePart);

    /// One Space's history.
    internal byte[] History(Guid spaceId) => Read(spaceId.ToString());

    /// One Space's record without its history, as the Space's own file keeps it.
    internal byte[] SpaceRecord(Guid spaceId) => Read(RecordPrefix + spaceId);

    /// The core part of a session file that keeps each Space in its own file:
    /// the session without its Spaces' records, naming each Space and the
    /// revisions of its file in `references`, in the session's order.
    internal byte[] StoredCore(IReadOnlyList<JsonObject> references) {
        var value = StoredSessionCodec.Encode(session with { Spaces = [] });
        value[StoredSessionCodec.Key.Spaces] = new JsonArray([.. references]);
        return Utf8(value);
    }

    private byte[] Encode(string part) {
        if (part.StartsWith(RecordPrefix, StringComparison.Ordinal)) {
            var recordId = Guid.Parse(part.AsSpan(RecordPrefix.Length));
            return Utf8(StoredSessionCodec.Encode(session.Spaces.Single(space => space.Id == recordId) with { History = [] }));
        }
        if (part != CorePart) {
            var spaceId = Guid.Parse(part);
            return StoredSessionCodec.EncodeHistoryUtf8(session.Spaces.Single(space => space.Id == spaceId).History);
        }
        return Utf8(StoredSessionCodec.Encode(
            session with { Spaces = session.Spaces.Select(space => space with { History = [] }).ToArray() }));
    }

    private static byte[] Utf8(JsonNode value) {
        var buffer = new ArrayBufferWriter<byte>(4096);
        using (var writer = new Utf8JsonWriter(buffer)) value.WriteTo(writer);
        return buffer.WrittenSpan.ToArray();
    }

    #endregion
}
