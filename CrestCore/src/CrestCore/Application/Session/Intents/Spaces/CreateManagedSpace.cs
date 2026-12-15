using CrestCore.Application;
using CrestCore.Domain;

namespace CrestCore.Contracts;

/// Adds the Space of the account the device's management enrolled, after the
/// others: Work, with one Start Page tab and a profile of its own, which keeps
/// its organization's data on this device, apart from every other Space; see
/// `SpaceState.IsManaged`. Only the workspace this device keeps in its file
/// holds one, and only one.
public sealed record CreateManagedSpace(Guid WorkspaceId, Guid SpaceId) : SessionIntent(WorkspaceId) {
    #region Actions - Session

    internal override SessionEdit? Edit(NativeSessionAuthority workspace, SessionTurn turn) {
        workspace.RequireOwnedSpaces();
        if (!workspace.Kind.KeepsFile) throw new Rejected(new ManagedSpaceKeepsApart(SpaceId));
        if (turn.Basis.Spaces.FirstOrDefault(space => space.IsManaged) is { } managed) throw new Rejected(new ManagedSpaceExists(managed.Id));
        if (turn.Basis.Space(SpaceId) is not null) throw new Rejected(new SpaceAlreadyExists(SpaceId));
        if (turn.Basis.Spaces.Count >= SessionState.MaximumSpaces) throw new Rejected(new SpaceLimitReached(SessionState.MaximumSpaces));
        var space = SpaceTemplate.Managed.Make(SpaceId, turn.Ids.Next(), turn.Ids.Next, turn.Basis.Spaces.Count + 1, turn.Now)
            with { IsManaged = true };
        // The Space never syncs, so no journal reads the edit.
        return new(turn.Basis with { Spaces = [.. turn.Basis.Spaces, space] }, Staging: null);
    }

    #endregion
}
