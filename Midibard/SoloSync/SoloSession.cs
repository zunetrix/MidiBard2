using System.Collections.Generic;
using System.Linq;

using MidiBard.SoloSync.Link;

namespace MidiBard.SoloSync;

internal enum SoloPlayState
{
    Stopped,
    Playing,
    Paused,

    /// <summary>The host ended the session: every client leaves it.</summary>
    Closed,
}

/// <summary>What changes the notes of a song. The host sends it, so every client makes the same score.</summary>
internal sealed record SoloSongSettings
{
    public AntiStackType AntiStack { get; init; }
    public bool Align { get; init; }
    public double AlignOffset { get; init; }
    public int Transpose { get; init; }
    public bool AdaptOutOfRange { get; init; } = true;
    public double Speed { get; init; } = 1;

    /// <summary>Delay each note by its instrument's attack time, as in an ensemble.</summary>
    public bool Compensate { get; init; } = true;

    /// <summary>Time a bard needs to change the instrument during the song (0.43-0.86 s in the first logs).</summary>
    public int SwitchMs { get; init; } = 1500;

    /// <summary>What everyone plays before the song starts, so it starts already corrected.</summary>
    public SoloLeadInKind LeadIn { get; init; } = SoloLeadInKind.SingleNote;

    /// <summary>Correct the first packet's delay of each bard (see <see cref="SoloTiming"/>); off = common start only.</summary>
    public bool Correct { get; init; } = true;
}

/// <summary>Who plays a track of the song, and how.</summary>
internal sealed record SoloTrack
{
    /// <summary>Position among the tracks that have notes.</summary>
    public int Index { get; init; }

    /// <summary>Content id of the bard; 0 = nobody.</summary>
    public ulong Cid { get; init; }
    public uint Instrument { get; init; }
    public int Transpose { get; init; }
}

/// <summary>
/// The whole state of a Solo Sync session. The host sends it at every change with a higher <see cref="Epoch"/>; older
/// ones are ignored. Notes never leave the clients: each one plays its own from the common start instant.
/// </summary>
internal sealed record SoloSession
{
    public string Id { get; init; } = "";
    public ulong HostCid { get; init; }
    public int Epoch { get; init; }

    /// <summary>Changes when the clients have to load and equip again.</summary>
    public int LoadId { get; init; }

    /// <summary>On the host's computer; the others get only the file name and find the song by <see cref="SongHash"/>.</summary>
    public string FilePath { get; init; } = "";

    /// <summary>SHA-256 of the file.</summary>
    public string SongHash { get; init; } = "";
    public long SongSize { get; init; }
    public SoloSongSettings Settings { get; init; } = new();
    public IReadOnlyList<SoloTrack> Tracks { get; init; } = [];
    public SoloPlayState State { get; init; }

    /// <summary>While playing: when position 0 of the song is, on the host's <see cref="SyncClock"/>.</summary>
    public double TimeZeroMs { get; init; }

    /// <summary>While not playing: where the song is. While playing: where it started from.</summary>
    public double PositionMs { get; init; }

    /// <summary>While playing: the lead-in of this start (<see cref="SoloSongSettings.LeadIn"/>, off after a seek).</summary>
    public SoloLeadInKind LeadIn { get; init; }

    /// <summary>Where the lead-in ends: the first note from <see cref="PositionMs"/> on.</summary>
    public double LeadInEndMs { get; init; }

    /// <summary>
    /// The song was stopped and the bards put their instruments away, until it plays or is prepared again. Another number
    /// at each stop, so each one does it once; 0 = they hold them.
    /// </summary>
    public int PutAwayId { get; init; }

    /// <summary>The tracks <paramref name="cid"/> plays.</summary>
    public IReadOnlyList<SoloTrack> GetPart(ulong cid)
        => Tracks.Where(t => t.Cid == cid && cid != 0).OrderBy(t => t.Index).ToList();
}

internal enum SoloBardState
{
    Loading,
    Ready,
    Playing,
    Problem,

    /// <summary>Taking another instrument.</summary>
    Switching,
}

/// <summary>What a client tells the others about itself, when it changes.</summary>
internal sealed record SoloBardStatus
{
    public ulong Cid { get; init; }
    public SoloBardState State { get; init; }
    public string Problem { get; init; } = "";

    /// <summary>The problem is that its computer does not have the song.</summary>
    public bool MissingSong { get; init; }

    /// <summary>How much the correction moves this bard's keys (ms); null while it is not measured.</summary>
    public int? CorrectionMs { get; init; }

    /// <summary>
    /// Notes left out because they were too late (the game froze, or the correction moved the bard ahead), the
    /// instrument was not ready or the bard had to rest (<see cref="SoloAnchor.Restart"/>).
    /// </summary>
    public int Skipped { get; init; }

    /// <summary>Notes that can't be played: there is no time to change the instrument for them.</summary>
    public int Unplayable { get; init; }

    /// <summary>Instrument changes in this bard's part.</summary>
    public int Switches { get; init; }

    /// <summary>How many of them the song already passed.</summary>
    public int SwitchesDone { get; init; }

    /// <summary>How long the last instrument change of this song took; null before the first one.</summary>
    public int? LastSwitchMs { get; init; }
}

/// <summary>A performer's send session opened: the others look for its first packet.</summary>
internal sealed record SoloOpening
{
    public uint Entity { get; init; }

    /// <summary>Start of slot 0 (<see cref="SoloGridTracker.GetSessionStartMs"/>); also identifies the session.</summary>
    public double StartMs { get; init; }
}

/// <summary>When a client got the first packet of an opened session. Reported again when the sound of the session moves.</summary>
internal sealed record SoloArrival
{
    public uint Entity { get; init; }
    public double StartMs { get; init; }

    /// <summary>
    /// The arrival, or the one that fits its sound (<see cref="SoloArrivalWatch.BufferMs"/> later) when the packet was put
    /// behind others.
    /// </summary>
    public double ArrivalMs { get; init; }

    /// <summary>The client that measured it.</summary>
    public uint Reporter { get; init; }

    /// <summary>The client that measured it plays no track: it stands for the audience.</summary>
    public bool FromListener { get; init; }
}

/// <summary>What the host decided for an opened session: the performer places its notes with it.</summary>
internal sealed record SoloAnchor
{
    public uint Entity { get; init; }
    public double StartMs { get; init; }
    public double ArrivalMs { get; init; }
    public double ReferenceMs { get; init; }

    /// <summary>No correction fits (<see cref="SoloTiming.MaxArrivalMs"/>): the performer rests until its session closes and starts another.</summary>
    public bool Restart { get; init; }
}

/// <summary>One message between the clients; exactly one of the parts is set.</summary>
internal sealed record SoloMessage
{
    public string SessionId { get; init; } = "";
    public SoloSession? Session { get; init; }
    public SoloBardStatus? Status { get; init; }
    public SoloOpening? Opening { get; init; }
    public SoloArrival? Arrival { get; init; }
    public SoloAnchor? Anchor { get; init; }

    /// <summary>Not about a session: handled by <see cref="SoloNetwork"/>.</summary>
    public SoloMembers? Members { get; init; }

    /// <summary>The sender takes part (again) and knows nothing: everyone tells it their state, and the host the session.</summary>
    public bool Join { get; init; }
}
