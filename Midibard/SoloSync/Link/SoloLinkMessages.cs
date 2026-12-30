using System.Collections.Generic;

namespace MidiBard.SoloSync.Link;

/// <summary>
/// One message between computers; exactly one of the parts is set. The clocks of the computers differ: the host
/// computer converts every instant on the way in and out, so each client only ever sees its own <see cref="SyncClock"/>.
/// </summary>
internal sealed record SoloLinkMessage
{
    // Remote to host
    public SoloHello? Hello { get; init; }
    public SoloPong? Pong { get; init; }
    public SoloSongReply? SongReply { get; init; }

    // Host to remote
    public SoloPing? Ping { get; init; }
    public SoloSongOffer? SongOffer { get; init; }
    public SoloSongData? Song { get; init; }

    /// <summary>The host does not take this client, and why: it does not try again.</summary>
    public string? Refused { get; init; }

    // Both ways
    public SoloMessage? Solo { get; init; }
}

/// <summary>The first message of a remote client; sent again when its job changes.</summary>
internal sealed record SoloHello
{
    /// <summary>Raised when old and new versions can't play together.</summary>
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;
    public SoloMember Member { get; init; } = new();
}

internal sealed record SoloPing(int Id);

internal sealed record SoloPong(int Id, double ClockMs);

/// <summary>Asks a computer whether it needs a song, before sending it.</summary>
internal sealed record SoloSongOffer(string Hash, string FileName, long Size);

internal sealed record SoloSongData(string Hash, string FileName, byte[] Data);

internal enum SoloSongState
{
    /// <summary>Host side only: on its way.</summary>
    Sending,

    /// <summary>The answer to an offer: send it.</summary>
    Wanted,
    AlreadyThere,
    Saved,
    Failed,
}

internal sealed record SoloSongReply(string Hash, SoloSongState State, string Problem = "");

/// <summary>A client that can take part, on any computer.</summary>
internal sealed record SoloMember
{
    public ulong Cid { get; init; }
    public string Name { get; init; } = "";
    public uint JobId { get; init; }

    /// <summary><see cref="SoloMachine.Id"/> of its computer.</summary>
    public string MachineId { get; init; } = "";
}

/// <summary>Who takes part, told by the client that shares the session with other computers.</summary>
internal sealed record SoloMembers
{
    /// <summary>The client that shares: without it, the ones of other computers are gone too.</summary>
    public ulong FromCid { get; init; }
    public IReadOnlyList<SoloMember> Members { get; init; } = [];
}

internal static class SoloClockShift
{
    /// <summary>The same message with every instant on a clock that is <paramref name="offsetMs"/> ahead.</summary>
    public static SoloMessage Shift(this SoloMessage message, double offsetMs) => message with
    {
        Session = message.Session is { State: SoloPlayState.Playing } session ? session with { TimeZeroMs = session.TimeZeroMs + offsetMs } : message.Session,
        Opening = message.Opening is { } opening ? opening with { StartMs = opening.StartMs + offsetMs } : null,
        Arrival = message.Arrival is { } arrival ? arrival with { StartMs = arrival.StartMs + offsetMs, ArrivalMs = arrival.ArrivalMs + offsetMs } : null,
        Anchor = message.Anchor is { } anchor ? anchor with { StartMs = anchor.StartMs + offsetMs, ArrivalMs = anchor.ArrivalMs + offsetMs } : null,
    };
}
