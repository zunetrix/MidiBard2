using System;

using MidiBard.SoloSync.Link;

namespace MidiBard.Tests.SoloSync;

public class SoloClockEstimatorTests
{
    [Fact]
    public void EqualWaysGiveTheExactOffset()
    {
        var clock = new SoloClockEstimator();

        Ping(clock, 1000, offsetMs: 500, upMs: 20, downMs: 20);

        clock.OffsetMs.ShouldBe(500, 0.001);
        clock.RoundTripMs.ShouldBe(40, 0.001);
    }

    [Fact]
    public void SlowPingsAreIgnored()
    {
        var clock = new SoloClockEstimator();
        var random = new Random(1);
        for (var i = 0; i < 6; i++)
        {
            Ping(clock, i * 1000, offsetMs: -250, upMs: 30, downMs: 30);
            Ping(clock, i * 1000 + 500, offsetMs: -250, upMs: 90 + random.Next(200), downMs: 30);
        }

        clock.OffsetMs.ShouldBe(-250, 0.001);
    }

    [Fact]
    public void AnUnevenTunnelStaysWithinItsJitter()
    {
        var clock = new SoloClockEstimator();
        var random = new Random(2);
        for (var i = 0; i < 32; i++)
            Ping(clock, i * 1000, offsetMs: 123456, upMs: 40 + Math.Pow(random.NextDouble(), 3) * 100, downMs: 40 + Math.Pow(random.NextDouble(), 3) * 100);

        clock.OffsetMs.ShouldBe(123456, 5);
    }

    [Fact]
    public void OldPingsAreForgotten()
    {
        var clock = new SoloClockEstimator();
        Ping(clock, 0, offsetMs: 100, upMs: 5, downMs: 5);
        for (var i = 1; i <= 32; i++)
            Ping(clock, i * 1000, offsetMs: 300, upMs: 30, downMs: 30);

        clock.OffsetMs.ShouldBe(300, 0.001);
        clock.RoundTripMs.ShouldBe(60, 0.001);
    }

    [Fact]
    public void ImpossiblePingsAreIgnored()
    {
        var clock = new SoloClockEstimator();

        clock.Add(1000, 1500, 900);
        clock.Add(1000, double.NaN, 1100);

        clock.Count.ShouldBe(0);
    }

    private static void Ping(SoloClockEstimator clock, double sentMs, double offsetMs, double upMs, double downMs)
        => clock.Add(sentMs, sentMs + upMs + offsetMs, sentMs + upMs + downMs);
}
