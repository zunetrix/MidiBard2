namespace MidiBard.BardSync;

/// <summary>
/// Whether this client is in a Bard Sync session, readable from any thread. Kept apart from <see cref="BardSyncService"/>
/// so the normal playback can ask without depending on it.
/// </summary>
internal sealed class BardSyncState
{
    private volatile bool _isActive;

    /// <summary>In a session, playing or not: the normal playback must not press keys or change the instrument.</summary>
    public bool IsActive
    {
        get => _isActive;
        internal set => _isActive = value;
    }
}
