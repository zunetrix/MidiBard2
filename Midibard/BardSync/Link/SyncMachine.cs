using System;
using System.Security.Cryptography;
using System.Text;

namespace MidiBard.BardSync.Link;

/// <summary>Tells the clients of one computer (same clock, same received songs) from those of another.</summary>
internal static class SyncMachine
{
    /// <summary>A hash: the other computers never see the name of this one.</summary>
    public static string Id { get; } = CreateId();

    // Only the name: nothing is read from the system's settings, and it is the same in every Wine prefix
    private static string CreateId()
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"MidiBard Bard Sync/{Environment.MachineName}")))[..16];
}
