using System;
using System.Collections.Generic;

namespace MidiBard.PartySync;

/// <summary>
/// The messages this client sent and already applied: party chat echoes them back, and running a song load twice
/// (or an older one after a newer one) would change the song again. Commands typed by hand are not in here, so they
/// run on the sender too.
/// </summary>
internal sealed class SentMessages
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(10);

    private readonly List<(string Text, DateTime SentAt)> _sent = [];
    private readonly object _lock = new();

    public void Add(string text, DateTime now)
    {
        lock (_lock)
            _sent.Add((text, now));
    }

    /// <summary>True (once per sent message) when <paramref name="text"/> is the echo of a message sent recently.</summary>
    public bool TryTakeEcho(string text, DateTime now)
    {
        lock (_lock)
        {
            _sent.RemoveAll(s => now - s.SentAt > Lifetime);
            var index = _sent.FindIndex(s => string.Equals(s.Text, text, StringComparison.Ordinal));
            if (index < 0)
                return false;

            _sent.RemoveAt(index);
            return true;
        }
    }
}
