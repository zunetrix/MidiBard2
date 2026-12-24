using MidiBard.Control.MidiControl;
using MidiBard.Control.MidiControl.PlaybackInstance;

namespace MidiBard.PartySync;

/// <summary>
/// Whether the loaded song's track setup was edited since the instruments were last updated. Another song (or
/// loading it again) starts clean.
/// </summary>
[AutoConstruct]
internal sealed partial class PendingTrackEdits
{
    private readonly PlaybackSession _session;

    private BardPlayback? _edited;

    public bool Any => _edited != null && ReferenceEquals(_edited, _session.Current);

    public void Mark() => _edited = _session.Current;

    public void Clear() => _edited = null;
}
