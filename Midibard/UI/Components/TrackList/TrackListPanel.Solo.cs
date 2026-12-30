using System;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Control.CharacterControl;
using MidiBard.Control.SoloInstruments;
using MidiBard.Resources;
using MidiBard.Structs;
using MidiBard.Util;

namespace MidiBard;

internal sealed partial class TrackListPanel
{
    private readonly InstrumentSwitcher _instrumentSwitcher;

    /// <summary>
    /// The tracks this client plays (<see cref="Configuration.TrackStatus"/>): checkbox and name, instrument, transpose.
    /// </summary>
    private void DrawSoloTracks(bool inline)
    {
        var trackInfos = _session.Current.TrackInfos;
        using var rows = ImRaii.Child("##SoloTracks", new Vector2(-1, 0), false, inline ? ImGuiWindowFlags.None : ImGuiWindowFlags.HorizontalScrollbar);
        if (!rows) return;

        using var table = ImRaii.Table("##soloTracksTable", 3, ImGuiTableFlags.SizingFixedFit);
        if (!table) return;

        ImGui.TableSetupColumn("track", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableSetupColumn("instrument", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("transpose", ImGuiTableColumnFlags.WidthFixed);

        var allEnabled = true;
        var noneEnabled = true;
        for (var i = 0; i < trackInfos.Length; i++)
        {
            allEnabled &= _config.TrackStatus[i].Enabled;
            noneEnabled &= !_config.TrackStatus[i].Enabled;
        }

        bool? setAll = null;
        for (var i = 0; i < trackInfos.Length; i++)
            setAll ??= DrawSoloTrack(i, allEnabled, noneEnabled, inline ? 23f : 33f);

        if (setAll is { } enabled)
        {
            for (var i = 0; i < trackInfos.Length; i++)
                _config.TrackStatus[i].Enabled = enabled;
            SwitchToFirstEnabledTrackInstrument();
        }
    }

    /// <returns>The value picked in the right-click menu (check / uncheck all), or null.</returns>
    private bool? DrawSoloTrack(int i, bool allEnabled, bool noneEnabled, float iconSize)
    {
        bool? setAll = null;
        using var id = ImRaii.PushId(i);
        try
        {
            var status = _config.TrackStatus[i];
            var colors = ImGui.GetStyle().Colors;
            using var color = ImRaii.PushColor(ImGuiCol.Text, colors[(int)(status.Enabled ? ImGuiCol.Text : ImGuiCol.TextDisabled)]);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            var trackName = _session.Current.TrackInfos[i].TrackName;
            if (ImGui.Checkbox($"{i + 1:00} {trackName}", ref _config.TrackStatus[i].Enabled))
                SwitchToFirstEnabledTrackInstrument();
            TrackDetailsToolTip(i);
            setAll = DrawAllTracksContextMenu(allEnabled, noneEnabled);

            ImGui.TableNextColumn();
            DrawSoloInstrument(i, iconSize);

            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(ImGui.GetFrameHeight() * 3.4f);
            ImUi.InputIntWithReset("##TransposeByTrack", ref _config.TrackStatus[i].Transpose, 12, () => 0);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e.ToString());
        }

        return setAll;
    }

    /// <summary>
    /// The instrument of a track: automatic, or picked by hand for this song (outlined; a right click goes back to
    /// automatic). The guitars are one instrument per tone.
    /// </summary>
    private void DrawSoloInstrument(int track, float iconSize)
    {
        var playback = _session.Current;
        if (track >= playback.PickedInstruments.Length) return;

        var picked = playback.PickedInstruments[track] != null;
        var automatic = playback.GetAutoInstrumentId(track);
        var details = picked ? Language.tracklist_instrument_picked : Language.tracklist_instrument_auto;
        if (!picked && _config is { SoloInstrumentSwitch: SoloInstrumentSwitch.ByProgramChange, ForceDefaultInstrument: false } && !ProgramInstruments.IsDrum(automatic))
        {
            var programs = string.Join(", ", playback.GetProgramInstruments(track).Instruments.Select(id => InstrumentHelper.Instruments[id].TrackName));
            if (programs != "")
                details = $"{string.Format(Language.tracklist_instrument_programs, programs)}\n{details}";
        }

        var size = ImGuiHelpers.ScaledVector2(iconSize);
        var min = ImGui.GetCursorScreenPos();
        var before = playback.GetSoloInstrumentId();
        var instrument = playback.GetTrackInstrumentId(track);
        if (InstrumentPicker.Draw("##soloInstrumentPicker", ref instrument, size, details))
        {
            playback.PickedInstruments[track] = instrument == 0 ? null : instrument;
            OnSoloInstrumentPicked(before);
        }

        if (picked)
            ImGui.GetWindowDrawList().AddRect(min, min + size, ImGui.ColorConvertFloat4ToU32(_config.themeColor), 3 * ImGuiHelpers.GlobalScale, ImDrawFlags.None, 2 * ImGuiHelpers.GlobalScale);
    }

    // With the instrument switch the running song follows the new choice by itself
    private void OnSoloInstrumentPicked(uint? before)
    {
        if (!_session.IsRunning)
            SwitchToFirstEnabledTrackInstrument();
        else if (_config.SoloInstrumentSwitch == SoloInstrumentSwitch.Off && !AgentPerformanceMetronome.IsEnsembleModeRunning
                 && _session.Current.GetSoloInstrumentId() is { } instrument && instrument != before)
            _instrumentSwitcher.SwitchToContinue(instrument);
    }

    /// <summary>
    /// The right-click menu of a track checkbox (both lists): check or uncheck every track.
    /// Returns the value to give every track, or null when nothing was picked.
    /// </summary>
    private static bool? DrawAllTracksContextMenu(bool allEnabled, bool noneEnabled)
    {
        using var menu = ImUi.ContextMenu("##allTracksContext");
        if (!menu)
            return null;

        if (ImGui.MenuItem(Language.tracklist_check_all, "", false, !allEnabled))
            return true;
        if (ImGui.MenuItem(Language.tracklist_uncheck_all, "", false, !noneEnabled))
            return false;
        return null;
    }

    /// <summary>
    /// Equips the instrument the stopped song needs first: with the instrument switch, the one of its first note; without it,
    /// the one of the first enabled track.
    /// </summary>
    private void SwitchToFirstEnabledTrackInstrument()
    {
        if (_session.IsRunning) return;
        if (_config.SoloInstrumentSwitch != SoloInstrumentSwitch.Off)
        {
            _soloInstruments.Equip();
            return;
        }

        if (_session.Current.GetSoloInstrumentId() is { } instrument)
            _instrumentSwitcher.SwitchToAsync(instrument);
    }
}
