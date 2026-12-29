namespace MidiBard.SoloSync;

/// <summary>
/// Whether this client is in a Solo Sync session, readable from any thread. Kept apart from <see cref="SoloSyncService"/>
/// so the normal playback can ask without depending on it.
/// </summary>
internal sealed class SoloSyncState
{
    private volatile bool _isActive;

    /// <summary>In a session, playing or not: the normal playback must not press keys or change the instrument.</summary>
    public bool IsActive
    {
        get => _isActive;
        internal set => _isActive = value;
    }
}
