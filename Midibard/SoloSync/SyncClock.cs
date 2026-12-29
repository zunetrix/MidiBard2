using System.Diagnostics;

namespace MidiBard.SoloSync;

/// <summary>
/// Milliseconds on the performance counter (QPC): the same clock for every process of one machine, never moved by
/// wall clock changes. Values of different machines can't be compared without a measured offset.
/// </summary>
internal static class SyncClock
{
    public static double NowMs => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
}
