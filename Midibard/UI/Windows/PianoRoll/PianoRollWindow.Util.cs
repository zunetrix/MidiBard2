using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using Melanchall.DryWetMidi.Interaction;

using MidiBard.Control.MidiControl.PlaybackInstance;
using MidiBard.Control.SoloInstruments;
using MidiBard.Extensions.Time;

namespace MidiBard;

/// <summary>What the window knows of the loaded song: notes, program changes, voice limit points.</summary>
internal partial class PianoRollWindow
{
    // The song shown; its data does not change while it is loaded
    private BardPlayback? _playback;
    private TempoMap? _tempoMap;
    private List<PianoRollProgramChange> _programChanges = [];

    // Of the shown tracks, rebuilt when they change (_analysisKey)
    private readonly PianoRollNoteCounts _shownNotes = new();
    private List<PianoRollProgramChange> _shownProgramChanges = [];
    private int? _analysisKey;
    private int _focusedTrack = -1;

    private void RefreshSong()
    {
        var playback = _session.Current;
        if (ReferenceEquals(playback, _playback))
            return;

        _playback = playback;
        _analysisKey = null;
        _followedTime = -1;
        _selectedProgramChange = null;
        State.SelectedVoiceLimitItem = -1;
        State.AutoFollowPlayback = Settings.FollowPlayback;

        var path = playback?.FilePath;
        var oldTracks = path != null && path == State.LastLoadedFilePath ? State.Tracks : null;
        State.LastLoadedFilePath = path;
        State.Tracks = null;
        _programChanges = [];
        _tempoMap = playback?.TempoMap;
        if (playback?.TrackInfos == null || _tempoMap == null)
            return;

        try
        {
            _maxTime = playback.GetDuration<MetricTimeSpan>().GetTotalSeconds();
            State.Tracks = playback.TrackChunks.Select((chunk, index) => new TrackDisplayState
            {
                TrackInfo = playback.TrackInfos[index],
                Notes = chunk.GetNotes()
                    .Select(n => (ToSeconds(n.Time), ToSeconds(n.EndTime), (int)n.NoteNumber))
                    .ToArray(),
                UseTrackNameTranspose = Settings.UseTrackNameTranspose,
                UseAutoAdapt = Settings.UseAutoAdapt,
            }).ToArray();
            _programChanges = playback.TrackChunks
                .SelectMany((chunk, index) => PianoRollProgramChanges.Find(chunk)
                    .Select(c => new PianoRollProgramChange(index, ToSeconds(c.Tick), c.Program, ProgramInstruments.Resolve(new(c.Program)))))
                .OrderBy(c => c.Seconds)
                .ToList();
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "error when reading the song for the track visualization");
            State.Tracks = null;
            return;
        }

        if (oldTracks?.Length == State.Tracks.Length)
        {
            // the same song again: keep what the user chose
            for (var i = 0; i < oldTracks.Length; i++)
            {
                State.Tracks[i].Visible = oldTracks[i].Visible;
                State.Tracks[i].Color = oldTracks[i].Color;
                State.Tracks[i].UseTrackNameTranspose = oldTracks[i].UseTrackNameTranspose;
                State.Tracks[i].UseAutoAdapt = oldTracks[i].UseAutoAdapt;
            }
        }
        else
        {
            State.CameraTime = 0;
            _focusedTrack = -1;
            ShowAssignedTracks(playback);
            _pitchFit.Request(PianoRollPitchMode.FitPlayableRange);
        }

        RefreshTrackAutoColors(State.Tracks);

        double ToSeconds(long tick) => TimeConverter.ConvertTo<MetricTimeSpan>(tick, _tempoMap).GetTotalSeconds();
    }

    /// <summary>In an ensemble only the tracks somebody plays are shown at first; every track when there is none.</summary>
    private void ShowAssignedTracks(BardPlayback playback)
    {
        var assigned = playback.MidiFileConfig?.Tracks?
            .Where(t => t is { Enabled: true, AssignedCids.Count: > 0 })
            .Select(t => t.Index)
            .ToHashSet();
        if (assigned == null || !State.Tracks.Any(t => assigned.Contains(t.TrackInfo.Index)))
            return;
        foreach (var track in State.Tracks)
            track.Visible = assigned.Contains(track.TrackInfo.Index);
    }

    /// <summary>The focused track, or every visible one.</summary>
    private bool IsShownInFront(TrackDisplayState track)
        => track.Visible && (!HasFocus || track.TrackInfo.Index == _focusedTrack);

    private bool HasFocus => (uint)_focusedTrack < (uint)State.Tracks.Length && State.Tracks[_focusedTrack].Visible;

    /// <summary>Voice limit points (every visible track counts, they sound together), notes and program changes of the tracks in front.</summary>
    private void RefreshAnalysis()
    {
        var hash = new HashCode();
        hash.Add(State.MaxVoiceLimit);
        hash.Add(State.GroupVoiceLimitRegions);
        hash.Add(_focusedTrack);
        foreach (var track in State.Tracks)
        {
            hash.Add(track.Visible);
            hash.Add(track.UseTrackNameTranspose);
            hash.Add(track.UseAutoAdapt);
        }
        var key = hash.ToHashCode();
        if (key == _analysisKey) return;
        _analysisKey = key;

        State.VoiceLimitRegions = ComputeVoiceLimitRegions(State.Tracks, State.MaxVoiceLimit, State.GroupVoiceLimitRegions);
        _shownNotes.Clear();
        foreach (var track in State.Tracks)
            if (IsShownInFront(track)) _shownNotes.Add(track);
        _shownProgramChanges = _programChanges.Where(c => IsShownInFront(State.Tracks[c.Track])).ToList();
    }

    internal static void RefreshTrackAutoColors(TrackDisplayState[] tracks)
    {
        int count = tracks.Length;
        for (int i = 0; i < count; i++)
        {
            var t = tracks[i];
            var color = t.Color ?? GetTrackColor(t.TrackInfo.Index, count);
            t.AutoColorU32 = ImGui.ColorConvertFloat4ToU32(color);
        }
    }

    internal static List<(double start, double end, int noteCount)> ComputeVoiceLimitRegions(
        TrackDisplayState[] tracks, int maxSimultaneousNotes, bool groupRegions = false)
    {
        var result = new List<(double start, double end, int noteCount)>();

        var events = new List<(double time, int delta)>();

        foreach (var track in tracks)
        {
            if (!track.Visible) continue;
            foreach (var note in track.Notes)
            {
                events.Add((note.Item1, +1));
                events.Add((note.Item2, -1));
            }
        }

        if (events.Count == 0)
            return result;

        events = events
            .OrderBy(e => e.time)
            .ThenBy(e => e.delta)
            .ToList();

        int activeNotes = 0;
        double? regionStart = null;
        int maxNoteCountInRegion = 0;

        foreach (var ev in events)
        {
            int previous = activeNotes;
            activeNotes += ev.delta;

            if (previous < maxSimultaneousNotes && activeNotes >= maxSimultaneousNotes)
            {
                regionStart = ev.time;
                maxNoteCountInRegion = activeNotes;
            }

            if (regionStart.HasValue && activeNotes > maxNoteCountInRegion)
            {
                maxNoteCountInRegion = activeNotes;
            }

            if (previous >= maxSimultaneousNotes && activeNotes < maxSimultaneousNotes && regionStart.HasValue)
            {
                result.Add((regionStart.Value, ev.time, maxNoteCountInRegion));
                regionStart = null;
                maxNoteCountInRegion = 0;
            }
        }

        if (regionStart.HasValue)
        {
            result.Add((regionStart.Value, events.Last().time, maxNoteCountInRegion));
        }

        if (groupRegions && result.Count > 0)
        {
            var groupedResult = new List<(double start, double end, int noteCount)>();
            var currentGroup = result[0];

            for (int i = 1; i < result.Count; i++)
            {
                var region = result[i];
                if (region.start - currentGroup.end < 1.0)
                {
                    if (region.noteCount > currentGroup.noteCount)
                    {
                        currentGroup = region;
                    }
                }
                else
                {
                    groupedResult.Add(currentGroup);
                    currentGroup = region;
                }
            }
            groupedResult.Add(currentGroup);
            return groupedResult;
        }

        return result;
    }

    internal void DrawSplitter(string id, ref float leftWidth, float minWidth, float maxWidth)
    {
        using (ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(0, 0)))
        {
            ImGui.InvisibleButton(id, ImGuiHelpers.ScaledVector2(5, -1));
            if (ImGui.IsItemHovered())
                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);

            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                leftWidth += ImGui.GetIO().MouseDelta.X;
                leftWidth = MathF.Max(minWidth, MathF.Min(leftWidth, maxWidth));
            }
        }
    }
}
