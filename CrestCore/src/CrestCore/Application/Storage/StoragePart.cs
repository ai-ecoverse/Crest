namespace CrestCore.Application;

/// A row of the stored `checkpoint` table, named by its part: the session
/// without history, the sync journal, and in a file of shared Spaces each
/// Space's history. Earlier releases wrote these names. A recovery checkpoint
/// also names the recovery copies of its Spaces' files.
internal sealed record StoragePart(string Name) {
    #region Static Variables

    public static readonly StoragePart Core = new("core");
    public static readonly StoragePart Journal = new("journal");
    /// In a recovery checkpoint, the identity of its Spaces' recovery copies.
    public static readonly StoragePart Recovery = new("recovery");

    private const string HistoryPrefix = "history.";

    #endregion

    #region Variables

    /// Whether this part holds one Space's history.
    public bool IsHistory => Name.StartsWith(HistoryPrefix, StringComparison.Ordinal);

    #endregion

    #region Actions - Naming

    /// A Space's history part, spelled with the upper-case identity Swift wrote.
    public static StoragePart History(Guid spaceId) => new(HistoryPrefix + spaceId.ToString("D").ToUpperInvariant());

    #endregion
}
