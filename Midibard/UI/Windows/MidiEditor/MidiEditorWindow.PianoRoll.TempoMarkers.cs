using System;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;

using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

namespace MidiBard;

internal partial class MidiEditorWindow
{
    private void DrawTempoMarkers(PianoRenderContext ctx)
    {
        if (_file == null || _previewTempoMap == null) return;

        if (!ReferenceEquals(_tempoMarkerCacheFile, _file) || _tempoMarkerCacheVersion != _file.Version)
            RebuildTempoMarkerCache();

        foreach (var marker in _tempoMarkers)
            PianoRollCanvas.DrawLabeledTimeLine(ctx, marker.TimeSeconds, $"{marker.Bpm} BPM", PianoRollCanvas.TempoMarkerColor);
    }

    private void DrawTimeSignatureMarkers(PianoRenderContext ctx)
    {
        if (_file == null || _previewTempoMap == null) return;

        if (!ReferenceEquals(_timeSigMarkerCacheFile, _file) || _timeSigMarkerCacheVersion != _file.Version)
            RebuildTimeSigMarkerCache();

        foreach (var marker in _timeSigMarkers)
            PianoRollCanvas.DrawLabeledTimeLine(ctx, marker.TimeSeconds, $"{marker.Numerator}/{marker.Denominator}", PianoRollCanvas.TimeSigMarkerColor, row: 1);
    }

    private void RebuildTempoMarkerCache()
    {
        if (_file == null || _previewTempoMap == null)
        {
            _tempoMarkers = Array.Empty<PreviewTempoMarker>();
            _tempoMarkerCacheFile = null;
            _tempoMarkerCacheVersion = -1;
            return;
        }

        var tmap = _previewTempoMap;
        var conductor = _file.Tracks.FirstOrDefault(track => track.IsConductorTrack);

        if (conductor is null)
        {
            _tempoMarkers = Array.Empty<PreviewTempoMarker>();
        }
        else
        {
            _tempoMarkers = conductor.EnumerateCurrentTimedEvents()
                .Where(te => te.Event is SetTempoEvent)
                .Select(te => new PreviewTempoMarker(
                    TimeConverter.ConvertTo<MetricTimeSpan>(te.Time, tmap).TotalMicroseconds / 1_000_000.0,
                    (int)(60_000_000.0 / ((SetTempoEvent)te.Event).MicrosecondsPerQuarterNote),
                    te.Time))
                .ToList();
        }

        _tempoMarkerCacheFile = _file;
        _tempoMarkerCacheVersion = _file.Version;
    }

    private void RebuildTimeSigMarkerCache()
    {
        if (_file == null || _previewTempoMap == null)
        {
            _timeSigMarkers = Array.Empty<PreviewTimeSignatureMarker>();
            _timeSigMarkerCacheFile = null;
            _timeSigMarkerCacheVersion = -1;
            return;
        }

        var tmap = _previewTempoMap;
        var conductor = _file.Tracks.FirstOrDefault(track => track.IsConductorTrack);

        if (conductor is null)
        {
            _timeSigMarkers = Array.Empty<PreviewTimeSignatureMarker>();
        }
        else
        {
            _timeSigMarkers = conductor.EnumerateCurrentTimedEvents()
                .Where(te => te.Event is TimeSignatureEvent)
                .Select(te =>
                {
                    var ts = (TimeSignatureEvent)te.Event;
                    return new PreviewTimeSignatureMarker(
                        TimeConverter.ConvertTo<MetricTimeSpan>(te.Time, tmap).TotalMicroseconds / 1_000_000.0,
                        ts.Numerator,
                        ts.Denominator,
                        te.Time);
                })
                .ToList();
        }

        _timeSigMarkerCacheFile = _file;
        _timeSigMarkerCacheVersion = _file.Version;
    }
}
