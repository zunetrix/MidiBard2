using MidiBard.SoloSync.Diagnostics;

namespace MidiBard.Tests.SoloSync;

public class SoloRecordingAnalyzerTests
{
    private const int Key = 12;
    private static readonly SoloTestPlan Plan = new() { StartAtMs = 100_000, Bursts = 4 };

    /// <summary>A performer whose slot grid is <paramref name="phases"/>[burst] ms after the first key of the burst.</summary>
    private static SoloRecording Performer(uint id, int[] phases, string machine = "PC1", double clockMs = 0)
    {
        var events = new List<SoloEvent>();
        var downs = Plan.Actions().Where(k => k.Kind == SoloTestActionKind.KeyDown).Select(k => k.TimeMs).ToList();
        for (var burst = 0; burst < Plan.Bursts; burst++)
        {
            var hits = downs.Skip(burst * Plan.HitsPerBurst).Take(Plan.HitsPerBurst).ToList();
            events.AddRange(hits.Select(h => new SoloEvent(h + clockMs, SoloEventKind.KeyDown) { Source = id, Key = Key }));

            var windowStart = hits[0] - 50 + phases[burst];
            var slots = hits.Select(h => (int)Math.Floor((h - windowStart) / 50)).ToHashSet();
            for (var packet = 0; packet <= slots.Max() / 10; packet++)
            {
                var notes = Enumerable.Range(0, 10)
                    .Select(i => slots.Contains(packet * 10 + i) ? (byte)(Key + 24) : (byte)0xFF).ToArray();
                events.Add(new SoloEvent(windowStart + (packet + 1) * 500 + clockMs, SoloEventKind.Sent) { Source = id, Notes = notes, Tones = new byte[10] });
            }
        }

        return new SoloRecording(machine, id, $"Bard {id}", events.OrderBy(e => e.TimeMs).ToList());
    }

    private static IEnumerable<SoloEvent> Arrivals(SoloRecording performer, double travelMs) => performer.Events
        .Where(e => e.Kind == SoloEventKind.Sent)
        .Select(e => e with { TimeMs = e.TimeMs + travelMs, Kind = SoloEventKind.Received });

    private static SoloRecording Listener(params SoloEvent[] events) =>
        new("PC1", 99, "Listener", events.OrderBy(e => e.TimeMs).ToList());

    [Fact]
    public void SlotGridShowsBetweenTheKeyAndTheSentPacket()
    {
        var a = Performer(1, [0, 0, 0, 0]);
        var b = Performer(2, [0, 20, 40, 10]);

        var report = SoloRecordingAnalyzer.Analyze([a, b]);

        report.Sends.ShouldAllBe(s => s.KeysNotSent == 0 && s.SlotMinusKey.P5 >= -50 && s.SlotMinusKey.P95 <= 0);
        report.Pairs.Single(p => p.Stage == SoloStage.Key).Difference.ShouldBe(new SoloStats(32, 0, 0, 0));

        var sent = report.Pairs.Single(p => p.Stage == SoloStage.SentSlot);
        sent.BurstMedians.Count.ShouldBe(4);
        sent.BurstMedians[0].ShouldBe(0);
        // Every difference is the phase, or the phase less one slot
        sent.Difference.P5.ShouldBeGreaterThanOrEqualTo(-40);
        sent.Difference.P95.ShouldBeLessThanOrEqualTo(40);
    }

    [Fact]
    public void TravelTimeAndItsEffectOnTheListener()
    {
        var a = Performer(1, [0, 0, 0, 0]);
        var b = Performer(2, [0, 0, 0, 0]);
        var listener = Listener([.. Arrivals(a, 80), .. Arrivals(b, 200)]);

        var report = SoloRecordingAnalyzer.Analyze([a, b, listener]);

        report.Transits.Count.ShouldBe(2);
        report.Transits.Single(t => t.Performer == "Bard 1").Transit.P50.ShouldBe(80, 0.001);
        report.Transits.ShouldAllBe(t => t.SameClock && t.Lost == 0 && t.Observer == "Listener");
        report.Pairs.Single(p => p.Stage == SoloStage.ReceivedSlot).Difference.P50.ShouldBe(120, 0.001);
    }

    [Fact]
    public void OtherComputer_GivesOnlyTheJitterAndNoClockComparison()
    {
        var a = Performer(1, [0, 0, 0, 0]);
        var b = Performer(2, [0, 0, 0, 0], machine: "PC2", clockMs: 5_000_000);
        var listener = Listener([.. Arrivals(b, -5_000_000 + 70)]);

        var report = SoloRecordingAnalyzer.Analyze([a, b, listener]);

        report.Pairs.ShouldNotContain(p => p.Stage == SoloStage.Key || p.Stage == SoloStage.SentSlot);
        var transit = report.Transits.Single();
        transit.SameClock.ShouldBeFalse();
        transit.Transit.P50.ShouldBe(0, 0.001);
    }

    [Fact]
    public void SoundsBelongToTheClosestPerformer()
    {
        SoloEvent Actor(uint id, float x) => new(0, SoloEventKind.Actor) { Source = id, Text = $"Bard {id}", X = x };
        SoloEvent Sound(double time, float x) => new(time, SoloEventKind.Sound) { Text = "sound/instruments/047harp.scd", X = x };

        var report = SoloRecordingAnalyzer.Analyze([Listener(
            Actor(1, 0), Actor(2, 4),
            Sound(1000, 0.1f), Sound(1030, 4f),
            Sound(2000, 0f), Sound(2030, 4.1f),
            Sound(2500, 2f),    // between both
            Sound(2600, 30f))]); // nobody there

        var pair = report.Pairs.Single();
        pair.Stage.ShouldBe(SoloStage.Sound);
        (pair.A, pair.B).ShouldBe(("Bard 1", "Bard 2"));
        pair.Difference.ShouldBe(new SoloStats(2, 30, 30, 30));
        report.UnattributedSounds.ShouldBe(2);
    }

    private static SoloEvent At(uint id) => new(0, SoloEventKind.Actor) { Source = id, Text = $"Bard {id}", X = id * 4 };
    private static SoloEvent Heard(double time, uint id) => new(time, SoloEventKind.Sound) { Text = "sound/instruments/047harp.scd", X = id * 4 };

    [Fact]
    public void ShortReport_NamesTheLatePerformer_AndLeavesOutOwnNotes()
    {
        var a = Performer(1, [0, 0, 0, 0]);
        var b = Performer(2, [0, 0, 0, 0]);
        var downs = Plan.Actions().Where(k => k.Kind == SoloTestActionKind.KeyDown).ToList();
        var listener = Listener([At(1), At(2), .. downs.SelectMany(k => new[]
        {
            Heard(k.TimeMs + 1700, 1), Heard(k.TimeMs + 1700 + (k.Burst == 1 ? 200 : 0), 2),
        })]);
        a = a with { Events = [At(1), At(2), .. a.Events, .. downs.SelectMany(k => new[] { Heard(k.TimeMs, 1), Heard(k.TimeMs + 1700, 2) })] };

        var report = SoloRecordingAnalyzer.Analyze([a, b, listener]);

        report.Heard.Single().Listener.ShouldBe("Listener");
        report.Heard.Single().Within(50).ShouldBe(75);
        report.Late.Single().ShouldBe(new SoloLateResult("Listener", 2, "Bard 2", 200));
        report.Pairs.ShouldNotContain(p => p.Stage == SoloStage.Sound && p.Observer == "Bard 1");
        report.ToString().ShouldContain("Bard 2 +200");
    }

    [Fact]
    public void CorrectedTest_ComparesTheHitsBeforeAndAfter()
    {
        var a = Performer(1, [0, 0, 0, 0]);
        var b = Performer(2, [0, 0, 0, 0]);
        a = a with { Events = [.. a.Events, new SoloEvent(101_300, SoloEventKind.Delay) { Key = 200 }] };
        var downs = Plan.Actions().Where(k => k.Kind == SoloTestActionKind.KeyDown).ToList();
        var listener = Listener([At(1), At(2), .. downs.SelectMany(k => new[]
        {
            Heard(k.TimeMs + 1700 + (k.Hit >= SoloTestPlan.FirstCorrectedHit ? 200 : 0), 1), Heard(k.TimeMs + 1900, 2),
        })]);

        var report = SoloRecordingAnalyzer.Analyze([a, b, listener]);

        report.Heard.Select(h => h.Within(50)).ShouldBe([0, 100]);
        report.Late.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void SilentEvents(bool works, bool audible)
    {
        var plan = new SoloTestPlan { Mode = SoloTestMode.Silent, StartAtMs = 10_000 };
        var release = plan.Actions().Where(a => a.Probe == SoloProbe.Release).ToList();
        var notes = plan.Actions().Where(a => a.Kind == SoloTestActionKind.KeyDown).Select(a => a.TimeMs).ToList();

        var events = new List<SoloEvent> { At(1) };
        events.AddRange(notes.Select(t => new SoloEvent(t, SoloEventKind.KeyDown) { Source = 1, Key = Key }));
        events.AddRange(release.Select(a => new SoloEvent(a.TimeMs, SoloEventKind.Probe) { Source = 1, Text = "Release", Key = (int)a.Goal }));
        events.AddRange((works ? notes.Concat(release.SelectMany(a => new[] { a.TimeMs, a.TimeMs + 500 })) : notes)
            .Select(t => new SoloEvent(t + 450, SoloEventKind.Sent) { Source = 1, Notes = [0xFE], Tones = [0] }));
        var performer = new SoloRecording("PC1", 1, "Bard 1", events.OrderBy(e => e.TimeMs).ToList());
        var listener = Listener([At(1), .. notes.Select(t => Heard(t + 1700, 1)),
            .. audible ? release.Where(a => a.Goal == SoloProbeGoal.Open).Select(a => Heard(a.TimeMs + 1700, 1)) : []]);

        var probe = SoloRecordingAnalyzer.Analyze([performer, listener]).Probes.Single();

        probe.ShouldBe(new SoloProbeResult("Bard 1", "Release", works ? 3 : 0, 3, works, audible ? 3 : 0));
    }

    [Fact]
    public void ALostNoteDoesNotShiftTheOthers()
    {
        var a = Performer(1, [0, 0, 0, 0]);
        var b = Performer(2, [0, 0, 0, 0]);
        var missing = b.Events.First(e => e.Kind == SoloEventKind.KeyDown);
        b = b with { Events = b.Events.Where(e => e != missing).ToList() };

        var keys = SoloRecordingAnalyzer.Analyze([a, b]).Pairs.Single(p => p.Stage == SoloStage.Key);

        keys.Difference.ShouldBe(new SoloStats(31, 0, 0, 0));
    }

    [Fact]
    public void AKeyThatNeverLeftIsCounted()
    {
        var a = Performer(1, [0, 0, 0, 0]);
        var firstPacket = a.Events.First(e => e.Kind == SoloEventKind.Sent);
        a = a with { Events = a.Events.Where(e => e != firstPacket).ToList() };

        SoloRecordingAnalyzer.Analyze([a]).Sends.Single().KeysNotSent.ShouldBe(1);
    }

    [Fact]
    public void FileKeepsTheRecording()
    {
        var recording = new SoloRecording("PC1", 0x10AB, "Bard; One",
        [
            new SoloEvent(1234.567, SoloEventKind.Sent) { Source = 0x10AB, Notes = [0xFF, 36], Tones = [0, 1] },
            new SoloEvent(1240, SoloEventKind.Sound) { Key = 60, Text = "sound/instruments/047harp.scd", X = -1.5f, Y = 2, Z = 3.25f },
        ]);

        using var writer = new StringWriter();
        SoloRecordingFile.Write(writer, recording);
        var read = SoloRecordingFile.Read(new StringReader(writer.ToString()));

        read.Name.ShouldBe("Bard, One");
        read.EntityId.ShouldBe(0x10ABu);
        read.Events.Count.ShouldBe(2);
        read.Events[0].TimeMs.ShouldBe(1234.567);
        read.Events[0].Notes.ShouldBe(new byte[] { 0xFF, 36 });
        read.Events[1].ShouldBeEquivalentTo(recording.Events[1]);
    }

    [Fact]
    public void PlanRestsLongEnoughToCloseTheSendSession()
    {
        var keys = Plan.Actions().ToList();

        keys.Count.ShouldBe(4 * 8 * 2);
        keys.Select(k => k.TimeMs).ShouldBeInOrder();
        keys[^1].TimeMs.ShouldBeLessThan(Plan.EndAtMs);
        Plan.RestMs.ShouldBeGreaterThan((int)SoloRecordingAnalyzer.BurstGapMs);
        (Plan.HitSpacingMs % 50).ShouldNotBe(0);
    }
}
