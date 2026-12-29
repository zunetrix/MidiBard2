using System.Collections.Generic;
using System.Linq;

namespace MidiBard.SoloSync.Diagnostics;

internal enum SoloTestMode
{
    /// <summary>Everyone presses at the same instant.</summary>
    Sync,
    /// <summary>As <see cref="Sync"/>, but the listener measures who arrives late and the others wait for them.</summary>
    Anchor,
    /// <summary>Looks for an event that opens the send session, or keeps it open, without a sound.</summary>
    Silent,
}

internal enum SoloProbe
{
    /// <summary>Does nothing: shows what happens without a probe.</summary>
    None,
    /// <summary>Releases a key that is not pressed.</summary>
    Release,
    /// <summary>Changes the guitar tone without a note (guitars only).</summary>
    GuitarTone,
}

internal enum SoloProbeGoal
{
    Open,
    Keep,
}

internal enum SoloTestActionKind
{
    KeyDown,
    KeyUp,
    Probe,
}

/// <summary>Something to do at an instant. <see cref="Burst"/> and <see cref="Hit"/> count from 0.</summary>
internal readonly record struct SoloTestAction(
    double TimeMs, SoloTestActionKind Kind, int Burst = 0, int Hit = 0, SoloProbe Probe = SoloProbe.None, SoloProbeGoal Goal = SoloProbeGoal.Open);

/// <summary>
/// A test every local client plays at the same instants: bursts of single hits with a long rest between them. The
/// rest closes the game's send session, so each burst gets a new start on every listener. The hit spacing is not a
/// multiple of 50 ms, so the hits of one burst fall on different points of the slot.
/// </summary>
internal sealed record SoloTestPlan
{
    public const int HoldMs = 200;

    /// <summary>First hit of a burst played with the correction; the ones before it show the uncorrected difference.</summary>
    public const int FirstCorrectedHit = 2;

    // Silent mode: openings are further apart than the session lasts (about 3 s)
    public const int OpenTries = 3;
    public const int OpenSpacingMs = 5000;
    public const int KeepProbes = 8;
    public const int KeepSpacingMs = 1000;

    public SoloTestMode Mode { get; init; }

    /// <summary>Folder every client saves its recording to; also identifies the test.</summary>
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

    public double EndAtMs => Mode == SoloTestMode.Silent
        ? SilentActions().Last().TimeMs
        : StartAtMs + Bursts * BurstPeriodMs - RestMs;

    /// <summary>The burst being played at <paramref name="nowMs"/>, and when its first hit is due.</summary>
    public (int Burst, double StartMs) BurstAt(double nowMs)
    {
        var burst = (int)System.Math.Floor((nowMs - StartAtMs) / BurstPeriodMs);
        return (burst, StartAtMs + burst * BurstPeriodMs);
    }

    /// <summary>What a performer does, in time order.</summary>
    public IEnumerable<SoloTestAction> Actions() => Mode == SoloTestMode.Silent ? SilentActions() : BurstActions();

    private IEnumerable<SoloTestAction> BurstActions()
    {
        for (var burst = 0; burst < Bursts; burst++)
        {
            for (var hit = 0; hit < HitsPerBurst; hit++)
            {
                var time = StartAtMs + burst * BurstPeriodMs + hit * HitSpacingMs;
                yield return new SoloTestAction(time, SoloTestActionKind.KeyDown, burst, hit);
                yield return new SoloTestAction(time + HoldMs, SoloTestActionKind.KeyUp, burst, hit);
            }
        }
    }

    // For each probe: alone after a rest (does it open the session?), then between two notes (does it keep it open?)
    private IEnumerable<SoloTestAction> SilentActions()
    {
        var time = StartAtMs;
        foreach (var probe in new[] { SoloProbe.None, SoloProbe.Release, SoloProbe.GuitarTone })
        {
            for (var i = 0; i < OpenTries && probe != SoloProbe.None; i++, time += OpenSpacingMs)
                yield return new SoloTestAction(time, SoloTestActionKind.Probe, Probe: probe, Goal: SoloProbeGoal.Open);

            yield return new SoloTestAction(time, SoloTestActionKind.KeyDown);
            yield return new SoloTestAction(time + HoldMs, SoloTestActionKind.KeyUp);
            for (var i = 0; i < KeepProbes; i++)
            {
                time += KeepSpacingMs;
                yield return new SoloTestAction(time, SoloTestActionKind.Probe, Probe: probe, Goal: SoloProbeGoal.Keep);
            }

            time += KeepSpacingMs;
            yield return new SoloTestAction(time, SoloTestActionKind.KeyDown);
            yield return new SoloTestAction(time + HoldMs, SoloTestActionKind.KeyUp);
            time += RestMs;
        }
    }
}

/// <summary>How long each performer waits in one burst, measured by the listener.</summary>
internal sealed record SoloTestDelays
{
    public string Folder { get; init; } = "";
    public int Burst { get; init; }
    public Dictionary<uint, int> DelaysMs { get; init; } = [];
}
