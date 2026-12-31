using System.Collections.Generic;

namespace MidiBard.BardSync.Link;

/// <summary>
/// One message between computers; exactly one of the parts is set. The clocks of the computers differ: the host
/// computer converts every instant on the way in and out, so each client only ever sees its own <see cref="SyncClock"/>.
/// </summary>
internal sealed record SyncLinkMessage
{
    // Remote to host
    public SyncHello? Hello { get; init; }
    public SyncPong? Pong { get; init; }
    public SyncSongReply? SongReply { get; init; }

    // Host to remote
    public SyncPing? Ping { get; init; }
    public SyncSongOffer? SongOffer { get; init; }
    public SyncSongData? Song { get; init; }

    /// <summary>The host does not take this client, and why: it does not try again.</summary>
    public string? Refused { get; init; }

    // Both ways
    public SyncMessage? Message { get; init; }
}

/// <summary>The first message of a remote client; sent again when its job changes.</summary>
internal sealed record SyncHello
{
    /// <summary>Raised when old and new versions can't play together.</summary>
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    public SyncMember Member { get; init; } = new();
}

internal sealed record SyncPing(int Id);

internal sealed record SyncPong(int Id, double ClockMs);

/// <summary>Asks a computer whether it needs a song, before sending it.</summary>
internal sealed record SyncSongOffer(string Hash, string FileName, long Size);

internal sealed record SyncSongData(string Hash, string FileName, byte[] Data);

internal enum SyncSongState
{
    /// <summary>Host side only: on its way.</summary>
    Sending,

    /// <summary>The answer to an offer: send it.</summary>
    Wanted,
    AlreadyThere,
    Saved,
    Failed,
}

internal sealed record SyncSongReply(string Hash, SyncSongState State, string Problem = "");

/// <summary>A client that can take part, on any computer.</summary>
internal sealed record SyncMember
{
    public ulong Cid { get; init; }
    public string Name { get; init; } = "";
    public uint JobId { get; init; }

    /// <summary><see cref="SyncMachine.Id"/> of its computer.</summary>
    public string MachineId { get; init; } = "";
}

/// <summary>Who takes part, told by the client that shares the session with other computers.</summary>
internal sealed record SyncMembers
{
    /// <summary>The client that shares: without it, the ones of other computers are gone too.</summary>
    public ulong FromCid { get; init; }
    public IReadOnlyList<SyncMember> Members { get; init; } = [];
}

internal static class SyncClockShift
{
    /// <summary>The same message with every instant on a clock that is <paramref name="offsetMs"/> ahead.</summary>
    public static SyncMessage Shift(this SyncMessage message, double offsetMs) => message with
    {
        Session = message.Session is { State: SyncPlayState.Playing } session ? session with { TimeZeroMs = session.TimeZeroMs + offsetMs } : message.Session,
        Opening = message.Opening is { } opening ? opening with { StartMs = opening.StartMs + offsetMs } : null,
        Arrival = message.Arrival is { } arrival ? arrival with { StartMs = arrival.StartMs + offsetMs, ArrivalMs = arrival.ArrivalMs + offsetMs } : null,
        Anchor = message.Anchor is { } anchor ? anchor with { StartMs = anchor.StartMs + offsetMs, ArrivalMs = anchor.ArrivalMs + offsetMs } : null,
    };
}
