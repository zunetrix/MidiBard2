using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace MidiBard.RemoteControl;

/// <summary>
/// Someone who may not send song requests. Matched by network address, by browser
/// (requester id), or both: either one blocks the caller.
/// </summary>
public sealed class SongRequestBan
{
    /// <summary>Resolved client address (Cloudflare / X-Forwarded-For aware). Null = any.</summary>
    public string? Address { get; set; }

    /// <summary>The browser's requester id from the request page. Null = any.</summary>
    public string? RequesterId { get; set; }

    /// <summary>Name shown in the list (nickname or address).</summary>
    public string Label { get; set; } = string.Empty;

    public DateTime BannedAtUtc { get; set; }

    public bool Matches(string? address, string? requesterId) =>
        (Address != null && string.Equals(Address, address, StringComparison.OrdinalIgnoreCase)) ||
        (RequesterId != null && string.Equals(RequesterId, requesterId, StringComparison.Ordinal));
}

internal static class SongRequestBans
{
    /// <summary>
    /// Loopback and the in-game marker can't be banned: behind a tunnel that sends no client
    /// address header every caller shows up as loopback, so a ban would block everyone.
    /// </summary>
    public static bool CanBanAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || address == SongRequestQueue.PerformerAddress)
            return false;
        return !(IPAddress.TryParse(address, out var ip) && IPAddress.IsLoopback(ip));
    }

    public static SongRequestBan? Find(IEnumerable<SongRequestBan> bans, string? address, string? requesterId) =>
        bans.FirstOrDefault(ban => ban.Matches(address, requesterId));
}
