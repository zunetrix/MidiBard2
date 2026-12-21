namespace MidiBard.LiveInput;

/// <summary>
/// The live session this client follows, readable from any thread. Kept apart from <see cref="LiveInputService"/>
/// so the ensemble code can ask "is a live ensemble running" without depending on the service.
/// </summary>
internal sealed class LiveSessionState
{
    private volatile LiveSessionInfo? _session;
    private volatile bool _isHost;

    /// <summary>The running session, or null.</summary>
    public LiveSessionInfo? Session => _session is { Active: true } session ? session : null;

    public bool IsActive => Session != null;

    /// <summary>This client forwards its source's events to the others.</summary>
    public bool IsHost => _isHost && IsActive;

    /// <summary>A live session in ensemble mode: an ensemble start plays no song.</summary>
    public bool IsEnsemble => Session?.Mode == LiveMode.Ensemble;

    internal void Set(LiveSessionInfo? session, bool isHost)
    {
        _session = session;
        _isHost = isHost;
    }
}
