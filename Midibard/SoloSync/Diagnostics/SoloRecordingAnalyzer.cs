using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MidiBard.SoloSync.Diagnostics;

/// <summary>Where a note is on its way from the key to the listener.</summary>
internal enum SoloStage
{
    /// <summary>Key pressed on the performer's client.</summary>
    Key,
    /// <summary>Start of the slot the note got in the sent packet.</summary>
    SentSlot,
    /// <summary>Packet arrival on the observer plus the slot's place in the packet.</summary>
    ReceivedSlot,
    /// <summary>The observer's game started the sound.</summary>
    Sound,
}

/// <summary>Spread of a set of values in ms.</summary>
internal readonly record struct SoloStats(int Count, double P5, double P50, double P95)
{
    public static SoloStats From(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count == 0
            ? default
            : new SoloStats(sorted.Count, Percentile(sorted, 0.05), Percentile(sorted, 0.5), Percentile(sorted, 0.95));
    }

    private static double Percentile(List<double> sorted, double p)
    {
        var position = p * (sorted.Count - 1);
        var low = (int)Math.Floor(position);
        var high = (int)Math.Ceiling(position);
        return sorted[low] + (sorted[high] - sorted[low]) * (position - low);
    }

    public override string ToString() => Count == 0
        ? "no data"
        : string.Create(CultureInfo.InvariantCulture, $"p5 {P5,7:0.0}  p50 {P50,7:0.0}  p95 {P95,7:0.0}  (n={Count})");
}

/// <summary>From the key press to the slot it got in this client's own packets.</summary>
internal sealed record SoloSendResult(string Performer, SoloStats SlotMinusKey, int KeysNotSent);

/// <summary>Packets of a performer on their way to an observer. On different machines only the jitter has a meaning.</summary>
internal sealed record SoloTransitResult(string Performer, string Observer, bool SameClock, SoloStats Transit, int Lost);

/// <summary>
/// Onset difference between two performers that play the same part (positive: B is later), at one stage.
/// <see cref="BurstMedians"/> has one value per burst: a burst is one send session, with one slot grid.
/// </summary>
internal sealed record SoloPairResult(
    string A, string B, SoloStage Stage, string Observer, SoloStats Difference, IReadOnlyList<double> BurstMedians)
{
    /// <summary>Each difference, with the place of its hit in the burst.</summary>
    public IReadOnlyList<(int Hit, double Ms)> Hits { get; init; } = [];
}

/// <summary>What one listener heard: how far apart the performers were, two by two.</summary>
internal sealed record SoloHeardResult(string Listener, string Hits, IReadOnlyList<double> Distances)
{
    public double Within(double ms) => Distances.Count == 0 ? 0 : 100.0 * Distances.Count(d => d <= ms) / Distances.Count;
}

/// <summary>A performer that sounded clearly after the first one in a burst.</summary>
internal sealed record SoloLateResult(string Listener, int Burst, string Performer, double Ms);

/// <summary>What a silent event did for one performer.</summary>
internal sealed record SoloProbeResult(string Performer, string Probe, int Opened, int OpenTries, bool? KeptOpen, int Sounds);

internal sealed record SoloReport(
    IReadOnlyList<SoloSendResult> Sends,
    IReadOnlyList<SoloTransitResult> Transits,
    IReadOnlyList<SoloPairResult> Pairs,
    int UnattributedSounds)
{
    public IReadOnlyList<SoloHeardResult> Heard { get; init; } = [];
    public IReadOnlyList<SoloLateResult> Late { get; init; } = [];
    public IReadOnlyList<SoloProbeResult> Probes { get; init; } = [];

    /// <summary>The short report.</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        text.AppendLine("Solo sync report (ms)");
        if (Probes.Count > 0)
        {
            AppendProbes(text);
            return text.ToString();
        }

        text.AppendLine().AppendLine("Distance between performers, two by two, as heard by");
        foreach (var h in Heard)
        {
            var stats = SoloStats.From(h.Distances);
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  {h.Listener,-20} {h.Hits,-22} within 25: {h.Within(25),3:0}%  within 50: {h.Within(50),3:0}%  p95 {stats.P95,4:0}  max {(h.Distances.Count == 0 ? 0 : h.Distances.Max()),4:0}"));
        }

        text.AppendLine().AppendLine("Late performers, per burst");
        if (Late.Count == 0)
            text.AppendLine("  none");
        foreach (var burst in Late.GroupBy(l => (l.Listener, l.Burst)))
            text.AppendLine($"  {burst.Key.Listener}, burst {burst.Key.Burst}: {string.Join(", ", burst.Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Performer} +{l.Ms:0}")))}");

        text.AppendLine().AppendLine($"Keys not sent: {Sends.Sum(s => s.KeysNotSent)}   packets not matched: {Transits.Sum(t => t.Lost)}   sounds without a clear performer: {UnattributedSounds}");
        return text.ToString();
    }

    private void AppendProbes(StringBuilder text)
    {
        text.AppendLine().AppendLine("Silent events (good: opens and keeps the session, with no sound)");
        foreach (var p in Probes)
        {
            var opened = p.OpenTries == 0 ? "-" : $"{p.Opened} of {p.OpenTries}";
            var kept = p.KeptOpen switch { true => "yes", false => "no", null => "-" };
            text.AppendLine($"  {p.Performer,-20} {p.Probe,-11} opens: {opened,-7} keeps open: {kept,-4} extra sounds: {p.Sounds}");
        }
    }

    /// <summary>Every stage of every pair.</summary>
    public string ToDetailedString()
    {
        var text = new StringBuilder(ToString());

        text.AppendLine().AppendLine("Key press to its slot in the sent packet");
        foreach (var s in Sends)
            text.AppendLine($"  {s.Performer,-24} {s.SlotMinusKey}  keys not sent: {s.KeysNotSent}");

        text.AppendLine().AppendLine("Packet travel, sender to observer");
        foreach (var t in Transits)
            text.AppendLine($"  {t.Performer} -> {t.Observer}: {t.Transit}  not matched: {t.Lost}{(t.SameClock ? "" : "  (other computer: jitter above the fastest packet)")}");

        text.AppendLine().AppendLine("Difference between performers playing the same part (positive: the second is later)");
        foreach (var pair in Pairs.GroupBy(p => (p.A, p.B)))
        {
            text.AppendLine($"  {pair.Key.A} / {pair.Key.B}");
            foreach (var p in pair)
            {
                var where = p.Observer.Length > 0 ? $"{p.Stage} at {p.Observer}" : p.Stage.ToString();
                text.AppendLine($"    {where,-36} {p.Difference}");
                text.AppendLine($"    {"",-36} per burst: {string.Join(' ', p.BurstMedians.Select(b => b.ToString("0", CultureInfo.InvariantCulture)))}");
            }
        }

        return text.ToString();
    }
}

/// <summary>
/// Compares the recordings of the clients of one test and shows at which stage the performers drift apart.
/// Pure: no game access.
/// </summary>
internal static class SoloRecordingAnalyzer
{
    /// <summary>A longer silence starts a new burst (the game closes the send session after about 2.5 s).</summary>
    public const double BurstGapMs = 3000;

    /// <summary>Hits of two performers further apart than this are not the same hit (when a burst lost notes).</summary>
    private const double NearestHitMs = 350;

    private const double MaxKeyToPacketMs = 1100;
    private const double MaxTransitMs = 3000;

    /// <summary>How far from a performer (horizontally, in yalms) a sound can start and still be theirs.</summary>
    private const float SoundRadius = 2f;

    /// <summary>With two performers almost as close as each other, the sound is not attributed.</summary>
    private const float SoundMargin = 0.3f;

    private const string InstrumentPath = "sound/instruments/";

    private readonly record struct Onset(double TimeMs, double PacketMs, int Key);

    public static SoloReport Analyze(IReadOnlyList<SoloRecording> recordings)
    {
        // A client that saved twice counts once
        recordings = recordings.GroupBy(r => (r.Machine, r.EntityId)).Select(g => g.Last()).ToList();
        var names = Names(recordings);
        string Name(uint id) => names.GetValueOrDefault(id, id.ToString("X"));

        var keys = recordings.ToDictionary(r => r, KeyOnsets);
        var sent = recordings.ToDictionary(r => r, r => PacketOnsets(r.Events.Where(e => e.Kind == SoloEventKind.Sent), -SoloPacket.PeriodMs));
        var performers = recordings.Where(r => sent[r].Count > 0 || keys[r].Count > 0).ToList();

        var sends = performers.Select(r => AnalyzeSend(r.Name, keys[r], sent[r])).ToList();
        var transits = (
            from performer in performers
            from observer in recordings
            where observer != performer
            let result = AnalyzeTransit(performer, observer)
            where result != null
            select result).ToList();

        var pairs = new List<SoloPairResult>();
        for (var i = 0; i < performers.Count; i++)
        {
            for (var j = i + 1; j < performers.Count; j++)
            {
                var (a, b) = (performers[i], performers[j]);
                if (a.Machine != b.Machine)
                    continue;
                AddPair(pairs, a.Name, b.Name, SoloStage.Key, "", keys[a], keys[b]);
                AddPair(pairs, a.Name, b.Name, SoloStage.SentSlot, "", sent[a], sent[b]);
            }
        }

        // A performer plays its own notes at once and the others over a second later: only the others are compared
        var corrected = recordings.Any(r => r.Events.Any(e => e.Kind == SoloEventKind.Delay));
        var listeners = recordings.Where(r => !performers.Contains(r)).ToList();
        if (listeners.Count == 0)
            listeners = recordings.ToList();

        var late = new List<SoloLateResult>();
        var allSounds = new Dictionary<SoloRecording, Dictionary<uint, List<Onset>>>();
        var unattributed = 0;
        foreach (var observer in recordings)
        {
            var received = observer.Events.Where(e => e.Kind == SoloEventKind.Received)
                .GroupBy(e => e.Source)
                .ToDictionary(g => g.Key, g => PacketOnsets(g, 0));
            AddPairs(pairs, received, SoloStage.ReceivedSlot, observer.Name, Name);

            var sounds = SoundOnsets(observer, out var unknown);
            unattributed += unknown;
            allSounds[observer] = new(sounds);
            sounds.Remove(observer.EntityId);
            if (listeners.Contains(observer))
                late.AddRange(FindLate(observer.Name, sounds, corrected, Name));
            AddPairs(pairs, sounds, SoloStage.Sound, observer.Name, Name);
        }

        return new SoloReport(sends, transits, pairs, unattributed)
        {
            Heard = listeners.SelectMany(l => Heard(l.Name, pairs, corrected)).ToList(),
            Late = late,
            Probes = performers.SelectMany(p => AnalyzeProbes(p, allSounds)).ToList(),
        };
    }

    private static IEnumerable<SoloHeardResult> Heard(string listener, List<SoloPairResult> pairs, bool corrected)
    {
        var hits = pairs.Where(p => p.Stage == SoloStage.Sound && p.Observer == listener).SelectMany(p => p.Hits).ToList();
        if (!corrected)
            return [new SoloHeardResult(listener, "", hits.Select(h => Math.Abs(h.Ms)).ToList())];

        return
        [
            new SoloHeardResult(listener, "before the correction", hits.Where(h => h.Hit < SoloTestPlan.FirstCorrectedHit).Select(h => Math.Abs(h.Ms)).ToList()),
            new SoloHeardResult(listener, "corrected", hits.Where(h => h.Hit >= SoloTestPlan.FirstCorrectedHit).Select(h => Math.Abs(h.Ms)).ToList()),
        ];
    }

    private static IEnumerable<SoloLateResult> FindLate(string listener, Dictionary<uint, List<Onset>> sounds, bool corrected, Func<uint, string> name)
    {
        var bursts = Bursts(sounds.Values.SelectMany(o => o));
        for (var i = 0; i < bursts.Count; i++)
        {
            var (start, end) = (bursts[i][0], bursts[i][^1]);
            var medians = sounds
                .Select(s => (s.Key, Times: s.Value.Select(o => o.TimeMs).Where(t => t >= start && t <= end).Skip(corrected ? SoloTestPlan.FirstCorrectedHit : 0).ToList()))
                .Where(s => s.Times.Count > 0)
                .Select(s => (s.Key, Ms: SoloStats.From(s.Times).P50))
                .ToList();
            if (medians.Count == 0)
                continue;

            var first = medians.Min(m => m.Ms);
            foreach (var (id, ms) in medians.Where(m => m.Ms - first > SoloPacket.SlotMs).OrderBy(m => m.Ms))
                yield return new SoloLateResult(listener, i + 1, name(id), ms - first);
        }
    }

    private static IEnumerable<SoloProbeResult> AnalyzeProbes(SoloRecording performer, Dictionary<SoloRecording, Dictionary<uint, List<Onset>>> sounds)
    {
        var sent = performer.Events.Where(e => e.Kind == SoloEventKind.Sent).Select(e => e.TimeMs).ToList();
        // Others on the same clock; the performer itself would not hear what only the server plays back
        var heard = sounds.Where(s => s.Key != performer && s.Key.Machine == performer.Machine)
            .Select(s => s.Value.GetValueOrDefault(performer.EntityId, []))
            .ToList();
        int MaxHeard(double from, double to) => heard.Count == 0 ? 0 : heard.Max(h => h.Count(o => o.TimeMs >= from && o.TimeMs <= to));

        foreach (var probe in performer.Events.Where(e => e.Kind == SoloEventKind.Probe).GroupBy(e => e.Text))
        {
            var opens = probe.Where(e => e.Key == (int)SoloProbeGoal.Open).Select(e => e.TimeMs).ToList();
            var keeps = probe.Where(e => e.Key == (int)SoloProbeGoal.Keep).Select(e => e.TimeMs).ToList();
            var opened = opens.Count(t => sent.Any(s => s >= t && s <= t + MaxKeyToPacketMs));
            var extra = opens.Sum(t => MaxHeard(t, t + SoloTestPlan.OpenSpacingMs - 1));

            bool? kept = null;
            if (keeps.Count > 0)
            {
                var (from, to) = (keeps[0], keeps[^1]);
                var times = sent.Where(s => s > from && s < to).Prepend(from).Append(to).ToList();
                kept = times.Zip(times.Skip(1), (a, b) => b - a).Max() <= SoloGridTracker.SessionGapMs;
                // The notes around the probes are heard too
                var before = from - SoloTestPlan.KeepSpacingMs;
                extra += Math.Max(0, MaxHeard(before, to + SoloTestPlan.KeepSpacingMs + MaxTransitMs) - 2);
            }

            yield return new SoloProbeResult(performer.Name, probe.Key, opened, opens.Count, kept, extra);
        }
    }

    private static Dictionary<uint, string> Names(IEnumerable<SoloRecording> recordings)
    {
        var names = new Dictionary<uint, string>();
        foreach (var recording in recordings)
        {
            foreach (var actor in recording.Events.Where(e => e.Kind == SoloEventKind.Actor && e.Text.Length > 0))
                names[actor.Source] = actor.Text;
            names[recording.EntityId] = recording.Name;
        }

        return names;
    }

    private static List<Onset> KeyOnsets(SoloRecording recording) => recording.Events
        .Where(e => e.Kind == SoloEventKind.KeyDown)
        .Select(e => new Onset(e.TimeMs, e.TimeMs, e.Key))
        .ToList();

    private static List<Onset> PacketOnsets(IEnumerable<SoloEvent> packets, double offsetMs) => (
        from packet in packets
        from note in SoloPacket.ReadNotes(packet.Notes)
        select new Onset(packet.TimeMs + offsetMs + note.Slot * SoloPacket.SlotMs, packet.TimeMs, note.Key)).ToList();

    private static SoloSendResult AnalyzeSend(string name, List<Onset> keys, List<Onset> sent)
    {
        var differences = new List<double>();
        var used = new bool[sent.Count];
        foreach (var key in keys)
        {
            var match = -1;
            for (var i = 0; i < sent.Count; i++)
            {
                if (sent[i].PacketMs > key.TimeMs + MaxKeyToPacketMs)
                    break;
                if (!used[i] && sent[i].Key == key.Key && sent[i].PacketMs >= key.TimeMs)
                {
                    match = i;
                    break;
                }
            }

            if (match < 0)
                continue;
            used[match] = true;
            differences.Add(sent[match].TimeMs - key.TimeMs);
        }

        return new SoloSendResult(name, SoloStats.From(differences), keys.Count - differences.Count);
    }

    private static SoloTransitResult? AnalyzeTransit(SoloRecording performer, SoloRecording observer)
    {
        var received = observer.Events
            .Where(e => e.Kind == SoloEventKind.Received && e.Source == performer.EntityId && e.Notes.Any(SoloPacket.IsNote))
            .ToList();
        var sent = performer.Events
            .Where(e => e.Kind == SoloEventKind.Sent && e.Notes.Any(SoloPacket.IsNote))
            .ToList();
        if (received.Count == 0 || sent.Count == 0)
            return null;

        // Packets carry no number: match them by content, in order. Only one clock lets the time rule out a match.
        var sameClock = performer.Machine == observer.Machine;
        var transits = new List<double>();
        var next = 0;
        foreach (var packet in sent)
        {
            for (var i = next; i < received.Count; i++)
            {
                var transit = received[i].TimeMs - packet.TimeMs;
                if (sameClock && transit > MaxTransitMs)
                    break;
                if (sameClock && transit < 0 || !received[i].Notes.AsSpan().SequenceEqual(packet.Notes))
                    continue;
                transits.Add(transit);
                next = i + 1;
                break;
            }
        }

        if (!sameClock && transits.Count > 0)
        {
            var fastest = transits.Min();
            transits = transits.Select(t => t - fastest).ToList();
        }

        return new SoloTransitResult(performer.Name, observer.Name, sameClock, SoloStats.From(transits), sent.Count - transits.Count);
    }

    private static Dictionary<uint, List<Onset>> SoundOnsets(SoloRecording observer, out int unattributed)
    {
        unattributed = 0;
        var actors = observer.Events.Where(e => e.Kind == SoloEventKind.Actor)
            .GroupBy(e => e.Source)
            .ToDictionary(g => g.Key, g => g.ToList());

        var result = new Dictionary<uint, List<Onset>>();
        foreach (var sound in observer.Events.Where(e => e.Kind == SoloEventKind.Sound && e.Text.StartsWith(InstrumentPath, StringComparison.OrdinalIgnoreCase)))
        {
            var closest = actors
                .Select(a => (Id: a.Key, Distance: Distance(sound, a.Value.LastOrDefault(p => p.TimeMs <= sound.TimeMs) ?? a.Value[0])))
                .OrderBy(a => a.Distance)
                .Take(2)
                .ToList();

            if (closest.Count == 0 || closest[0].Distance > SoundRadius
                || closest.Count > 1 && closest[1].Distance - closest[0].Distance < SoundMargin)
            {
                unattributed++;
                continue;
            }

            if (!result.TryGetValue(closest[0].Id, out var list))
                result[closest[0].Id] = list = [];
            list.Add(new Onset(sound.TimeMs, sound.TimeMs, sound.Key));
        }

        return result;
    }

    private static float Distance(SoloEvent a, SoloEvent b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

    private static void AddPairs(List<SoloPairResult> pairs, Dictionary<uint, List<Onset>> sources, SoloStage stage, string observer, Func<uint, string> name)
    {
        // By name, as in the key and sent stages (recordings are compared in the order given)
        var ids = sources.Keys.ToList();
        for (var i = 0; i < ids.Count; i++)
        {
            for (var j = i + 1; j < ids.Count; j++)
            {
                var (a, b) = (ids[i], ids[j]);
                if (pairs.Any(p => p.A == name(b) && p.B == name(a)))
                    (a, b) = (b, a);
                AddPair(pairs, name(a), name(b), stage, observer, sources[a], sources[b]);
            }
        }
    }

    private static void AddPair(List<SoloPairResult> pairs, string a, string b, SoloStage stage, string observer, List<Onset> onsetsA, List<Onset> onsetsB)
    {
        var burstsB = Bursts(onsetsB);
        var all = new List<(int Hit, double Ms)>();
        var medians = new List<double>();
        foreach (var burst in Bursts(onsetsA))
        {
            var other = burstsB.MinBy(o => Math.Abs(o[0] - burst[0]));
            if (other == null || Math.Abs(other[0] - burst[0]) > BurstGapMs)
                continue;

            var differences = burst.Count == other.Count
                ? burst.Select((time, i) => (Hit: i, Ms: other[i] - time)).ToList()
                : NearestDifferences(burst, other);
            if (differences.Count == 0)
                continue;

            all.AddRange(differences);
            medians.Add(SoloStats.From(differences.Select(d => d.Ms)).P50);
        }

        if (all.Count > 0)
            pairs.Add(new SoloPairResult(a, b, stage, observer, SoloStats.From(all.Select(d => d.Ms)), medians) { Hits = all });
    }

    /// <summary>One of the two lost notes: only hits that are each other's closest are compared.</summary>
    private static List<(int Hit, double Ms)> NearestDifferences(List<double> a, List<double> b) => (
        from hit in Enumerable.Range(0, a.Count)
        let time = a[hit]
        let closest = b.MinBy(t => Math.Abs(t - time))
        where Math.Abs(closest - time) <= NearestHitMs && a.MinBy(t => Math.Abs(t - closest)) == time
        select (hit, closest - time)).ToList();

    private static List<List<double>> Bursts(IEnumerable<Onset> onsets)
    {
        var bursts = new List<List<double>>();
        foreach (var time in onsets.Select(o => o.TimeMs).Order())
        {
            if (bursts.Count == 0 || time - bursts[^1][^1] > BurstGapMs)
                bursts.Add([]);
            bursts[^1].Add(time);
        }

        return bursts;
    }
}
