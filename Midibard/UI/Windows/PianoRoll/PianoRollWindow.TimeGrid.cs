using System;
using System.Collections.Generic;
using System.Numerics;

using Melanchall.DryWetMidi.Interaction;

using MidiBard.Extensions.DryWetMidi;

namespace MidiBard;

internal partial class PianoRollWindow
{
    // Time grid line cache. Every input of RebuildGridLineCache must be part of the key.
    private TimeGridCacheKey? _gridCacheKey;
    private IReadOnlyList<TimeGridLine> _cachedGridLines = Array.Empty<TimeGridLine>();

    private readonly record struct TimeGridCacheKey(
        TempoMap TempoMap,
        double StartTime,
        double EndTime,
        float PixelsPerSecond,
        float RollX,
        BeatSubdivision BeatDivision,
        bool NoteValueGrid,
        bool ShowSeconds)
    {
        public bool Matches(in TimeGridCacheKey other) =>
            ReferenceEquals(TempoMap, other.TempoMap)
            && Math.Abs(StartTime - other.StartTime) <= 0.001
            && Math.Abs(EndTime - other.EndTime) <= 0.001
            && Math.Abs(PixelsPerSecond - other.PixelsPerSecond) <= 0.01f
            && Math.Abs(RollX - other.RollX) <= 0.5f
            && BeatDivision == other.BeatDivision
            && NoteValueGrid == other.NoteValueGrid
            && ShowSeconds == other.ShowSeconds;
    }

    private readonly record struct TimeGridLine(double TimeSeconds, bool IsBar, bool IsBeat, bool IsSub, string? Label);

    /// <summary>
    /// The lines of one bar on a note-value grid: beat lines at the beats, sub lines every <paramref name="step"/> ticks
    /// from the bar start (those on a beat are drawn as the beat).
    /// </summary>
    private static void AddNoteValueGridLines(List<TimeGridLine> lines, TempoMap tempoMap, int bar, long barTicks,
        long step, long endTicks, double viewStart, double viewEnd)
    {
        long nextBarTicks = TimeConverter.ConvertFrom(new BarBeatTicksTimeSpan(bar + 1, 0), tempoMap);
        var beatTicks = new HashSet<long>();
        var timeSignature = tempoMap.GetTimeSignatureAtTime(TimeConverter.ConvertTo<MetricTimeSpan>(barTicks, tempoMap));
        for (int beat = 1; beat < timeSignature.Numerator; beat++)
        {
            long t = TimeConverter.ConvertFrom(new BarBeatTicksTimeSpan(bar, beat), tempoMap);
            if (t > endTicks) break;
            beatTicks.Add(t);
            double sec = TimeConverter.ConvertTo<MetricTimeSpan>(t, tempoMap).TotalMicroseconds / 1_000_000.0;
            if (sec >= viewStart && sec <= viewEnd)
                lines.Add(new TimeGridLine(sec, false, true, false, null));
        }

        // A very fine grid zoomed far out would add thousands of lines a bar: skip the subs then (beats and bars stay)
        if ((nextBarTicks - barTicks) / step > 512)
            return;

        for (long t = barTicks + step; t < nextBarTicks && t <= endTicks; t += step)
        {
            if (beatTicks.Contains(t)) continue;
            double sec = TimeConverter.ConvertTo<MetricTimeSpan>(t, tempoMap).TotalMicroseconds / 1_000_000.0;
            if (sec < viewStart) continue;
            if (sec > viewEnd) break;
            lines.Add(new TimeGridLine(sec, false, false, true, null));
        }
    }

    internal void DrawTimeGrid(PianoRenderContext ctx, TempoMap? tempoMap, PianoRollState state)
    {
        if (tempoMap == null) return;

        var view = ctx.View;
        var key = new TimeGridCacheKey(
            tempoMap,
            view.StartTime,
            view.EndTime,
            view.PixelsPerSecond,
            ctx.RollX,
            state.BeatDivision,
            state.NoteValueGrid,
            state.ShowSeconds);
        if (_gridCacheKey is not { } cached || !cached.Matches(key))
        {
            RebuildGridLineCache(ctx, tempoMap, state);
            _gridCacheKey = key;
        }

        DrawCachedGridLines(ctx, state);
    }

    private void RebuildGridLineCache(PianoRenderContext ctx, TempoMap tempoMap, PianoRollState state)
    {
        var lines = new List<TimeGridLine>();
        double viewStart = ctx.View.StartTime;
        double viewEnd = ctx.View.EndTime;

        long startTicks = TimeConverter.ConvertFrom(viewStart.ToMetricTimeSpan(), tempoMap);
        long endTicks = TimeConverter.ConvertFrom(viewEnd.ToMetricTimeSpan(), tempoMap);

        var startBarSpan = TimeConverter.ConvertTo<BarBeatTicksTimeSpan>(startTicks, tempoMap);
        int currentBar = (int)startBarSpan.Bars;

        // Collect bars and beats
        while (true)
        {
            var barTime = new BarBeatTicksTimeSpan(currentBar, 0);
            long barTicks = TimeConverter.ConvertFrom(barTime, tempoMap);

            if (barTicks > endTicks)
                break;

            var barMetric = TimeConverter.ConvertTo<MetricTimeSpan>(barTicks, tempoMap);
            double barSeconds = barMetric.TotalMicroseconds / 1_000_000.0;

            if (barSeconds >= viewStart)
                lines.Add(new TimeGridLine(barSeconds, true, false, false, (currentBar + 1).ToString()));

            long? noteStep = state.NoteValueStepTicks(tempoMap);
            if (noteStep is { } noteStepTicks && state.BeatDivision != BeatSubdivision.Bars)
                AddNoteValueGridLines(lines, tempoMap, currentBar, barTicks, noteStepTicks, endTicks, viewStart, viewEnd);
            else if (state.BeatDivision != BeatSubdivision.Bars)
            {
                var timeSignature = tempoMap.GetTimeSignatureAtTime(barMetric);
                int beatsPerBar = timeSignature.Numerator;
                int subdivisionFactor = (int)state.BeatDivision;

                for (int beat = 0; beat < beatsPerBar; beat++)
                {
                    var beatTime = new BarBeatTicksTimeSpan(currentBar, beat);
                    long beatTicks = TimeConverter.ConvertFrom(beatTime, tempoMap);

                    if (beatTicks > endTicks)
                        break;

                    var beatMetric = TimeConverter.ConvertTo<MetricTimeSpan>(beatTicks, tempoMap);
                    double beatSeconds = beatMetric.TotalMicroseconds / 1_000_000.0;

                    if (beatSeconds < viewStart)
                        continue;

                    lines.Add(new TimeGridLine(beatSeconds, false, true, false, null));

                    if (subdivisionFactor > 1)
                    {
                        double nextBeatSeconds = GetNextBeatSeconds(tempoMap, currentBar, beat, beatsPerBar);
                        double beatDuration = nextBeatSeconds - beatSeconds;
                        double step = beatDuration / subdivisionFactor;

                        for (int s = 1; s < subdivisionFactor; s++)
                        {
                            double subSec = beatSeconds + (step * s);
                            if (subSec < viewStart || subSec > viewEnd)
                                continue;
                            lines.Add(new TimeGridLine(subSec, false, false, true, null));
                        }
                    }
                }
            }

            currentBar++;
        }

        // Collect second overlay
        if (state.ShowSeconds)
        {
            int startSec = (int)Math.Floor(viewStart);
            int endSec = (int)Math.Ceiling(viewEnd);

            for (int sec = startSec; sec <= endSec; sec++)
            {
                var metric = sec.ToMetricTimeSpan();
                long ticks = TimeConverter.ConvertFrom(metric, tempoMap);
                var metricBack = TimeConverter.ConvertTo<MetricTimeSpan>(ticks, tempoMap);
                double exactSeconds = metricBack.TotalMicroseconds / 1_000_000.0;

                int minutes = sec / 60;
                int seconds = sec % 60;
                lines.Add(new TimeGridLine(exactSeconds, false, false, false, $"{minutes:D1}:{seconds:D2}"));
            }
        }

        _cachedGridLines = lines;
    }

    private void DrawCachedGridLines(PianoRenderContext ctx, PianoRollState state)
    {
        uint beatColor = state.GridLineColorU32;
        uint subColor = state.GridSubColorU32;

        foreach (var line in _cachedGridLines)
        {
            float x = ctx.GetTimeX(line.TimeSeconds);

            if (line.IsBar)
            {
                ctx.DrawList.AddLine(
                    new Vector2(x, ctx.Y),
                    new Vector2(x, ctx.Y + ctx.Height),
                    BarLineU32,
                    2f);

                if (line.Label != null)
                    ctx.DrawList.AddText(new Vector2(x + 4, ctx.Y + 4), 0xFFFFFFFF, line.Label);
            }
            else if (line.IsBeat)
            {
                ctx.DrawList.AddLine(
                    new Vector2(x, ctx.Y),
                    new Vector2(x, ctx.Y + ctx.Height),
                    beatColor,
                    line.IsSub ? 1f : 3f);
            }
            else if (line.IsSub)
            {
                ctx.DrawList.AddLine(
                    new Vector2(x, ctx.Y),
                    new Vector2(x, ctx.Y + ctx.Height),
                    subColor,
                    1f);
            }
            else // second
            {
                ctx.DrawList.AddLine(
                    new Vector2(x, ctx.Y),
                    new Vector2(x, ctx.Y + ctx.Height),
                    SecondLineU32);

                if (line.Label != null)
                    ctx.DrawList.AddText(new Vector2(x + 3, ctx.Y + ctx.Height - 18), 0x88FFFFFF, line.Label);
            }
        }
    }

    private static double GetNextBeatSeconds(TempoMap tempoMap, int barIndex, int beatIndex, int beatsPerBar)
    {
        BarBeatTicksTimeSpan nextTime;

        if (beatIndex < beatsPerBar - 1)
            nextTime = new BarBeatTicksTimeSpan(barIndex, beatIndex + 1);
        else
            nextTime = new BarBeatTicksTimeSpan(barIndex + 1, 0);

        long nextTicks = TimeConverter.ConvertFrom(nextTime, tempoMap);
        var nextMetric = TimeConverter.ConvertTo<MetricTimeSpan>(nextTicks, tempoMap);

        return nextMetric.TotalMicroseconds / 1_000_000.0;
    }
}
