using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MidiBard.RemoteControl;

// Public page (/request, no token)
internal sealed record SongRequestCatalogResponse(
    int? PlaylistId,
    string? PlaylistName,
    string Signature,
    IReadOnlyList<SongRequestCatalogSongResponse> Songs);

internal sealed record SongRequestCatalogSongResponse(
    int SongId,
    string Name,
    string Artist,
    int ReleaseYear,
    long DurationMs,
    IReadOnlyList<string> Tags);

internal sealed record SongRequestPublicStateResponse(
    long Version,
    bool Enabled,
    bool Accepting,
    string? PlaylistName,
    string CatalogSignature,
    SongRequestNowPlayingResponse? NowPlaying,
    IReadOnlyList<SongRequestQueueItemResponse> Queue,
    IReadOnlyList<SongRequestCooldownResponse> SongCooldowns,
    SongRequestLimitsResponse Limits,
    SongRequestRequesterResponse You,
    string? Location = null,
    bool ShowStartTimes = true,
    SongRequestQueueOrder QueueOrder = SongRequestQueueOrder.Arrival);

internal sealed record SongRequestNowPlayingResponse(
    int? SongId,
    string Name,
    string Artist,
    string State,
    long PositionMs,
    long DurationMs,
    string? RequestedBy,
    bool Mine);

internal sealed record SongRequestQueueItemResponse(
    long RequestId,
    int Position,
    int SongId,
    string Name,
    string Artist,
    long DurationMs,
    string RequestedBy,
    bool Mine,
    long StartsInMs,
    int Votes = 0,
    bool VotedByMe = false,
    bool Pinned = false);

internal sealed record SongRequestCooldownResponse(
    int SongId,
    int AvailableInSeconds);

/// <summary>A song in replay cooldown, for the in-game window.</summary>
internal sealed record SongCooldownInfo(
    int SongId,
    string Name,
    System.TimeSpan Remaining);

internal sealed record SongRequestLimitsResponse(
    int MaxPendingPerRequester,
    int MaxQueueSize,
    int RequestCooldownSeconds,
    int SongCooldownMinutes,
    int MaxSongDurationSeconds,
    bool AllowCancelOwnRequests,
    bool AllowReorderOwnRequests = false,
    bool AllowVoting = false,
    int VotesToPlayNext = SongRequestOptions.DefaultVotesToPlayNext);

internal sealed record SongRequestRequesterResponse(
    string DefaultName,
    int Pending,
    int CooldownSeconds,
    long? VotedRequestId = null);

internal sealed record SongRequestCreateRequest(
    int SongId,
    string? Nickname);

internal sealed record SongRequestCancelRequest(long RequestId);

/// <summary>Swap one of your requests with your previous (-1) or next (+1) one.</summary>
internal sealed record SongRequestMoveOwnRequest(long RequestId, int Direction);

/// <summary>Vote for a request (again on the same one takes the vote back).</summary>
internal sealed record SongRequestVoteRequest(long RequestId);

/// <summary>Identity of the caller on the public page.</summary>
internal sealed record SongRequestCaller(
    string? RequesterId,
    string ClientAddress);

internal interface ISongRequestPublicApi
{
    Task<SongRequestCatalogResponse> GetCatalogAsync();

    Task<SongRequestPublicStateResponse> GetPublicStateAsync(
        SongRequestCaller caller,
        long? sinceVersion,
        int timeoutMs,
        CancellationToken cancellationToken);

    Task<SongRequestQueueItemResponse> CreateRequestAsync(
        SongRequestCaller caller,
        SongRequestCreateRequest request);

    Task CancelRequestAsync(
        SongRequestCaller caller,
        SongRequestCancelRequest request);

    Task MoveOwnRequestAsync(
        SongRequestCaller caller,
        SongRequestMoveOwnRequest request);

    Task VoteAsync(
        SongRequestCaller caller,
        SongRequestVoteRequest request);
}

// Request management (controller "Song requests" tab, token)
internal sealed record SongRequestAdminStateResponse(
    long Version,
    SongRequestOptions Settings,
    string? PlaylistName,
    SongRequestNowPlayingResponse? NowPlaying,
    IReadOnlyList<SongRequestAdminQueueItemResponse> Queue,
    SongRequestLinksResponse Links,
    SongRequestRestoredResponse? Restored = null);

/// <summary>A queue restored from the last session, waiting for the performer to keep it or start a new one.</summary>
internal sealed record SongRequestRestoredResponse(
    int Count,
    string SavedAt);

internal sealed record SongRequestAdminQueueItemResponse(
    long RequestId,
    int Position,
    int SongId,
    string Name,
    string Artist,
    long DurationMs,
    string RequestedBy,
    string RequesterTag,
    string ClientAddress,
    string RequestedAt,
    long StartsInMs,
    int Votes = 0,
    bool Pinned = false);

internal sealed record SongRequestLinksResponse(
    string LocalUrl,
    string? PublicUrl);

internal sealed record SongRequestRemoveRequest(long RequestId);

internal sealed record SongRequestMoveRequest(
    long RequestId,
    int ToIndex);

internal sealed record SongRequestClearRequest();

/// <summary>Start a new queue: pending requests, votes and cooldowns are dropped.</summary>
internal sealed record SongRequestResetRequest();

/// <summary>Rearrange the pending requests one per person per round.</summary>
internal sealed record SongRequestRebalanceRequest();

/// <summary>Keep the queue restored from the last session and resume it.</summary>
internal sealed record SongRequestKeepRestoredRequest();

/// <summary>Load one queued request now; with Play, also start solo playback.</summary>
internal sealed record SongRequestLoadRequest(
    long RequestId,
    bool Play);
