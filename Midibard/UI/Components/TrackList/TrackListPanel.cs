using System;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Control.CharacterControl;
using MidiBard.Control.MidiControl;
using MidiBard.Ipc;
using MidiBard.Managers;
using MidiBard.PartySync;
using MidiBard.Resources;

namespace MidiBard;

/// <summary>What the track list edits.</summary>
internal enum TrackListMode
{
    /// <summary>The tracks this client plays: <see cref="Configuration.TrackStatus"/>.</summary>
    Solo,

    /// <summary>The party leader's assignment of tracks to performers: the song's <see cref="MidiFileConfig"/>.</summary>
    Ensemble,
}

/// <summary>
/// The track selector: the tracks of the loaded song, in one list (it replaces the main window's Track Selection
/// and the Ensemble panel). Solo players check the tracks they play; the party leader assigns the tracks to the
/// performers, under the ensemble toolbar. Drawn in the main window, or in
/// <see cref="TrackListWindow"/> (tracks) / <see cref="EnsembleWindow"/>. Track details are in the tooltip of each track name.
/// </summary>
internal sealed partial class TrackListPanel
{
    private readonly Configuration _config;
    private readonly PlaybackSession _session;
    private readonly WindowManager _windows;
    private readonly IPartyService _party;
    private readonly Control.SoloInstruments.SoloInstrumentService _soloInstruments;

    public TrackListPanel(
        Configuration config,
        PlaybackSession session,
        WindowManager windows,
        InstrumentSwitcher instrumentSwitcher,
        IpcProvider ipcProvider,
        MidiFileConfigManager midiFileConfigManager,
        EnsembleManager ensembleManager,
        EnsembleController ensemble,
        Control.SongFlow.SongFlowCoordinator songFlow,
        IPartyService party,
        IPartySync partySync,
        Control.SoloInstruments.SoloInstrumentService soloInstruments)
    {
        _partySync = partySync;
        _soloInstruments = soloInstruments;
        _party = party;
        _config = config;
        _session = session;
        _windows = windows;
        _instrumentSwitcher = instrumentSwitcher;
        _ipcProvider = ipcProvider;
        _midiFileConfigManager = midiFileConfigManager;
        _ensembleManager = ensembleManager;
        _ensemble = ensemble;
        _songFlow = songFlow;
    }

    /// <summary>Ensemble assignment is the party leader's job; everyone else picks the tracks they play.</summary>
    public static bool CanAssignEnsemble => Plugin.Party.Current.IsPartyLeader;

    /// <summary>
    /// The party leader picked the solo list: they play alone while in a party. Session only, so the
    /// ensemble list is back the next time the plugin loads.
    /// </summary>
    public static bool SoloInParty { get; set; }

    /// <summary>Ensemble for the party leader (unless they picked <see cref="SoloInParty"/>), Solo for everyone else.</summary>
    public static TrackListMode Mode => CanAssignEnsemble && !SoloInParty ? TrackListMode.Ensemble : TrackListMode.Solo;

    /// <summary>True when there is something to list (a song is loaded).</summary>
    public bool HasContent => _session.IsLoaded && (_session.Current?.TrackInfos?.Length ?? 0) > 0;

    /// <summary>The list has a header line: the party leader's ensemble toolbar.</summary>
    public static bool HasHeader(TrackListMode mode) => mode == TrackListMode.Ensemble;

    /// <summary>
    /// The header line: the ensemble toolbar for the party leader, nothing in solo (<see cref="HasHeader"/>).
    /// Drawn on the current line.
    /// </summary>
    public void DrawHeader(TrackListMode mode)
    {
        if (!HasHeader(mode)) return;

        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, ImGuiHelpers.ScaledVector2(4, 4));
        DrawEnsembleToolbar();
    }

    /// <summary>
    /// The rows: the song's ensemble assignment (party leader) or the tracks this client plays. They fill the rest
    /// of the current window or child.
    /// </summary>
    /// <param name="mode">Which list: the main window and each window draw their own, so Tracks and Ensemble can
    /// show at the same time (Tracks in the main window, Ensemble in its window).</param>
    /// <param name="inline">Smaller controls, for the main window.</param>
    public void DrawRows(TrackListMode mode, bool inline)
    {
        using var id = ImRaii.PushId(inline ? "TrackListInline" : "TrackListWindow");
        using var modeId = ImRaii.PushId((int)mode);

        if (mode == TrackListMode.Ensemble)
        {
            DrawEnsembleTracks(inline);
            return;
        }

        if (!HasContent)
        {
            // same placeholder as the ensemble rows
            ImGui.Button(Language.ensemble_label_select_song, new Vector2(-1, ImGui.GetFrameHeight()));
            return;
        }

        DrawSoloTracks(inline);
    }

    /// <summary>The details of a track, for the tooltip of its name.</summary>
    /// <summary>
    /// The tooltip of a track name (both lists): the track name as title, then notes, range, duration and
    /// program changes as a label / value table.
    /// </summary>
    private void TrackDetailsToolTip(int trackIndex)
    {
        var infos = _session.Current?.TrackInfos;
        if (infos == null || trackIndex < 0 || trackIndex >= infos.Length)
            return;

        var info = infos[trackIndex];
        ImUi.ToolTip(() =>
        {
            ImGui.TextUnformatted($"{trackIndex + 1:00} {info.TrackName}");
            ImGui.Separator();
            ImUi.InfoTable("##trackDetails",
                (Language.tracklist_info_notes, info.NoteCount.ToString()),
                (Language.tracklist_info_range, info.NoteCount > 0 ? $"{info.LowestNote} - {info.HighestNote}" : ""),
                (Language.common_label_duration, FormatDuration(info.DurationMetric)),
                (Language.tracklist_info_programs, string.Join("\n", info.ProgramChangeEventsText.Distinct())));
        });
    }

    private static string FormatDuration(TimeSpan duration) =>
        duration.ToString(duration.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
}
