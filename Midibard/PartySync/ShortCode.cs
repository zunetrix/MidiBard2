using System;
using System.Text;

namespace MidiBard.PartySync;

/// <summary>Short codes for names in party chat commands: the same on every client, and nothing to store.</summary>
internal static class ShortCode
{
    private const string Digits = "0123456789abcdefghijklmnopqrstuvwxyz";

    /// <param name="length">Characters of the code, 6 at most (what a 32-bit hash fills).</param>
    public static string Of(string text, int length)
    {
        // FNV-1a: string.GetHashCode changes with every process
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(text))
            hash = unchecked((hash ^ b) * 16777619u);

        Span<char> code = stackalloc char[length];
        for (var i = 0; i < code.Length; i++)
        {
            code[i] = Digits[(int)(hash % 36)];
            hash /= 36;
        }

        return new string(code);
    }
}
