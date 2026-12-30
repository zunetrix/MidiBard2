using System;
using System.Security.Cryptography;
using System.Text;

using Microsoft.Win32;

namespace MidiBard.SoloSync.Link;

/// <summary>Tells the clients of one computer (same clock, same received songs) from those of another.</summary>
internal static class SoloMachine
{
    /// <summary>A hash: the other computers never see the name of this one.</summary>
    public static string Id { get; } = CreateId();

    private static string CreateId()
    {
        string? windowsId = null;
        try
        {
            windowsId = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", null) as string;
        }
        catch (Exception)
        {
            // The name alone still works
        }

        var source = $"MidiBard Solo Sync/{Environment.MachineName}/{windowsId}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..16];
    }
}
