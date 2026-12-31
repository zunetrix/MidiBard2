using System;

namespace MidiBard.BardSync.Link;

/// <summary>
/// What the host gives to the other computers: the address of its tunnel and the key of this sharing, as one text
/// (<c>https://name.trycloudflare.com/#key</c>). The key is after the #, so a browser never sends it anywhere.
/// </summary>
internal sealed record SyncInvite(string Address, string Key)
{
    public override string ToString() => $"{Address}/#{Key}";

    public static SyncInvite? Parse(string? text)
    {
        if (!Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            return null;
        var key = uri.Fragment.TrimStart('#');
        return key.Length == 0 ? null : new SyncInvite(uri.GetLeftPart(UriPartial.Path).TrimEnd('/'), key);
    }
}
