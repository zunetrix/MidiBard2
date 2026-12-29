using System.Collections.Generic;

namespace MidiBard.SoloSync.Diagnostics;

/// <summary>
/// A test every local client plays at the same instants: bursts of single hits with a long rest between them. The
/// rest closes the game's send session, so each burst gets a new slot grid. The hit spacing is not a multiple of
/// 50 ms, so the hits of one burst fall on different points of the slot.
/// </summary>
internal sealed record SoloTestPlan
{
    public const int HoldMs = 200;

    /// <summary>Folder every client saves its recording to.</summary>
    public string Folder { get; init; } = "";

    /// <summary>First hit, in <see cref="SyncClock"/> time (same machine only).</summary>
    public double StartAtMs { get; init; }

    public int Bursts { get; init; } = 10;
    public int HitsPerBurst { get; init; } = 8;
    public int HitSpacingMs { get; init; } = 713;
    public int RestMs { get; init; } = 6000;
    public int MidiNote { get; init; } = 60;

    /// <summary>Stops the running test instead of starting one.</summary>
    public bool Cancel { get; init; }

    public double BurstPeriodMs => HitsPerBurst * HitSpacingMs + RestMs;
    public double EndAtMs => StartAtMs + Bursts * BurstPeriodMs - RestMs;

    public IEnumerable<(double TimeMs, bool Down)> KeyEvents()
    {
        for (var burst = 0; burst < Bursts; burst++)
        {
            for (var hit = 0; hit < HitsPerBurst; hit++)
            {
                var time = StartAtMs + burst * BurstPeriodMs + hit * HitSpacingMs;
                yield return (time, true);
                yield return (time + HoldMs, false);
            }
        }
    }
}
