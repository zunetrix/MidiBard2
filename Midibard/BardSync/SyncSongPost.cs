namespace MidiBard.BardSync;

/// <summary>
/// When the host posts the song to chat: once, when the song itself starts (after the wait and the lead-in of the start).
/// A resume or a seek after that does not post again.
/// </summary>
internal sealed class SyncSongPost
{
    private bool _done;

    /// <summary>The song was stopped or changed: its next start posts again.</summary>
    public void Reset() => _done = false;

    /// <summary>True only once, when the song has played for <paramref name="delayMs"/>.</summary>
    public bool IsDue(SyncSession session, double nowMs, double delayMs)
    {
        if (_done || session.State != SyncPlayState.Playing || nowMs - session.TimeZeroMs < session.PositionMs + delayMs)
            return false;
        _done = true;
        return true;
    }
}
