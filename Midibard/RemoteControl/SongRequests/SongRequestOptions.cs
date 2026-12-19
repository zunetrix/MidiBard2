using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace MidiBard.RemoteControl;

/// <summary>How new requests are placed and which one plays next.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SongRequestQueueOrder>))]
public enum SongRequestQueueOrder
{
    /// <summary>First come, first served.</summary>
    Arrival,

    /// <summary>One song per person per round: someone with five requests does not hold up everyone else.</summary>
    Fair,

    /// <summary>The next request is drawn at random.</summary>
    Random,
}

/// <summary>
/// Persisted settings for the public song-request page.
/// Edited from the request admin page (token protected) or from the in-game settings.
/// </summary>
public sealed class SongRequestOptions
{
    public const int MaxNameLength = 24;
    public const int MaxLocationLength = 120;
    public const int MaxLocationTemplateLength = 200;
    public const int DefaultVotesToPlayNext = 2;

    /// <summary>
    /// Song requests are on: the queue works in game, and the public /request page and its API
    /// (no token required) are served while the Remote Control server runs.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>When false the page stays online but new requests are refused.</summary>
    public bool AcceptingRequests { get; set; } = true;

    /// <summary>
    /// The performer's switch between automatic and manual requests; the public page does not show it.
    /// Running (false): a request starts on its own when nothing plays, plays after the current song in
    /// every play mode, and Next takes it. Paused (true): nothing starts on its own, the play mode decides
    /// (or playback stops with <see cref="RequestsOnly"/>), and the performer loads requests from the queue
    /// by hand. New requests are still accepted.
    /// </summary>
    public bool QueuePaused { get; set; }

    /// <summary>Pending requests one person (browser) may hold at once.</summary>
    public int MaxPendingPerRequester { get; set; } = 2;

    /// <summary>Pending requests one network address may hold at once. 0 = no limit.</summary>
    public int MaxPendingPerAddress { get; set; } = 6;

    /// <summary>Total pending requests in the queue.</summary>
    public int MaxQueueSize { get; set; } = 30;

    /// <summary>Seconds one person must wait between two requests. 0 = no wait.</summary>
    public int RequestCooldownSeconds { get; set; } = 30;

    /// <summary>Minutes before a song that just played can be requested again. 0 = no wait.</summary>
    public int SongCooldownMinutes { get; set; } = 30;

    /// <summary>Longest song that may be requested, in seconds. 0 = no limit.</summary>
    public int MaxSongDurationSeconds { get; set; }

    /// <summary>Let people cancel their own pending requests.</summary>
    public bool AllowCancelOwnRequests { get; set; } = true;

    /// <summary>Let people change the order of their own pending requests (only among their own slots).</summary>
    public bool AllowReorderOwnRequests { get; set; } = true;

    /// <summary>How new requests are placed and which one plays next.</summary>
    public SongRequestQueueOrder QueueOrder { get; set; } = SongRequestQueueOrder.Arrival;

    /// <summary>
    /// Let people vote for the request that plays next (one vote per person per round). The request with
    /// the most votes, at least <see cref="VotesToPlayNext"/>, goes first; votes reset when a request starts.
    /// </summary>
    public bool AllowVoting { get; set; }

    /// <summary>Votes a request needs before it jumps ahead of the queue order.</summary>
    public int VotesToPlayNext { get; set; } = DefaultVotesToPlayNext;

    /// <summary>
    /// Play only queued requests: when the queue is empty, playback stops instead of
    /// continuing the playlist with the play mode.
    /// </summary>
    public bool RequestsOnly { get; set; }

    /// <summary>
    /// Where the performance takes place, shown on the public page while
    /// <see cref="SongRequestService.ShowLocationOnPage"/> is on (not saved). Free text.
    /// </summary>
    public string? PerformanceLocation { get; set; }

    /// <summary>{Token} template used to fill <see cref="PerformanceLocation"/> from the game (see GameLocation.Tokens).</summary>
    public string LocationTemplate { get; set; } = Util.GameLocation.DefaultTemplate;

    /// <summary>
    /// Adjectives for the names of people who did not type one ("Sleepy Chocobo #A3F2").
    /// Null or empty = <see cref="GuestNameGenerator.DefaultAdjectives"/>.
    /// </summary>
    public List<string>? GuestNameAdjectives { get; set; }

    /// <summary>Nouns for generated names. Null or empty = <see cref="GuestNameGenerator.DefaultNouns"/>.</summary>
    public List<string>? GuestNameNouns { get; set; }

    public SongRequestOptions Normalized()
    {
        return new SongRequestOptions
        {
            Enabled = Enabled,
            AcceptingRequests = AcceptingRequests,
            QueuePaused = QueuePaused,
            MaxPendingPerRequester = Math.Clamp(MaxPendingPerRequester, 1, 50),
            MaxPendingPerAddress = Math.Clamp(MaxPendingPerAddress, 0, 200),
            MaxQueueSize = Math.Clamp(MaxQueueSize, 1, 500),
            RequestCooldownSeconds = Math.Clamp(RequestCooldownSeconds, 0, 3600),
            SongCooldownMinutes = Math.Clamp(SongCooldownMinutes, 0, 24 * 60),
            MaxSongDurationSeconds = Math.Clamp(MaxSongDurationSeconds, 0, 6 * 3600),
            AllowCancelOwnRequests = AllowCancelOwnRequests,
            AllowReorderOwnRequests = AllowReorderOwnRequests,
            QueueOrder = Enum.IsDefined(QueueOrder) ? QueueOrder : SongRequestQueueOrder.Arrival,
            AllowVoting = AllowVoting,
            VotesToPlayNext = Math.Clamp(VotesToPlayNext, 2, 50),
            RequestsOnly = RequestsOnly,
            PerformanceLocation = Clip(PerformanceLocation, MaxLocationLength),
            LocationTemplate = string.IsNullOrWhiteSpace(LocationTemplate)
                ? Util.GameLocation.DefaultTemplate
                : Clip(LocationTemplate, MaxLocationTemplateLength)!,
            GuestNameAdjectives = GuestNameGenerator.CleanWords(GuestNameAdjectives),
            GuestNameNouns = GuestNameGenerator.CleanWords(GuestNameNouns),
        };
    }

    private static string? Clip(string? value, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength].TrimEnd();
    }
}
