using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Control.SongFlow;
using MidiBard.Ipc;
using MidiBard.Managers;
using MidiBard.PartySync;
using MidiBard.Resources;
using MidiBard.Structs;

namespace MidiBard;

internal sealed partial class TrackListPanel
{
    private static bool isOthersClientsMuted = false;

    private readonly IpcProvider _ipcProvider;
    private readonly MidiFileConfigManager _midiFileConfigManager;
    private readonly EnsembleManager _ensembleManager;
    private readonly EnsembleController _ensemble;
    private readonly IPartySync _partySync;
    private readonly SongFlowCoordinator _songFlow;

    // Party list cache
    private List<(ulong Cid, string Name, string World)>? _orderedPartyList;
    private string[]? _partyNamesList;
    private string[]? _partyOptions;
    // a new snapshot is published only when the party changed
    private PartySnapshot? _lastParty;
    private bool _lastShowConfigured = false;
    private int _lastConfigHash = 0;

    private void EnsurePartyCacheValid()
    {
        var hc = new HashCode();
        if (_config.ShowAllConfiguredMembersInTrackAssign)
        {
            hc.Add(_config.EnsembleMemberConfigs.Count);
            foreach (var cfg in _config.EnsembleMemberConfigs)
            {
                hc.Add(cfg.Cid);
                if (cfg.LinkedEnsembleMembers != null)
                {
                    hc.Add(cfg.LinkedEnsembleMembers.Count);
                    foreach (var l in cfg.LinkedEnsembleMembers)
                        hc.Add(l.Cid);
                }
            }
        }
        int configHash = hc.ToHashCode();

        if (_partyNamesList != null &&
            ReferenceEquals(_lastParty, _party.Current) &&
            _lastShowConfigured == _config.ShowAllConfiguredMembersInTrackAssign &&
            _lastConfigHash == configHash)
        {
            return;
        }

        _lastParty = _party.Current;
        _lastShowConfigured = _config.ShowAllConfiguredMembersInTrackAssign;
        _lastConfigHash = configHash;

        _orderedPartyList = new[] { (Cid: 0UL, Name: "", World: "") }
            .Concat(PerformerCandidates.Get(_config, _config.ShowAllConfiguredMembersInTrackAssign)
                .Select(p => (p.Cid, p.Name, p.World)))
            .ToList();

        _partyNamesList = _orderedPartyList
            .Select(p => p.Cid != 0 ? (string.IsNullOrEmpty(p.World) ? p.Name : $"{p.Name}·{p.World}") : "")
            .ToArray();

        _partyOptions = _partyNamesList.ToArray();
        _partyOptions[0] = "";
    }

    private void DrawEnsembleToolbar()
    {
        var ensembleRunning = AgentPerformanceMetronome.IsEnsembleModeRunning;
        var isEnsembleButtonsDisabled = !_session.IsLoaded || ensembleRunning || _session.IsRunning;
        var hasConfigFile = _midiFileConfigManager.TrackAssignSource == TrackAssignSource.JsonFile;

        if (!ensembleRunning)
        {
            using (ImRaii.Disabled(isEnsembleButtonsDisabled))
            {
                if (ImUi.IconButton(FontAwesomeIcon.UserCheck, "##btnEnsembleStart", Language.ensemble_action_ready_check, size: Style.Dimensions.ButtonLarge))
                {
                    _songFlow.BeginEnsembleReadyCheck();
                }
            }
        }
        else
        {
            if (ImUi.IconButton(FontAwesomeIcon.Stop, "##btnEnsembleStop", Language.ensemble_action_stop, size: Style.Dimensions.ButtonLarge))
            {
                _ensemble.BroadcastUnequipInstruments();
            }
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(isEnsembleButtonsDisabled))
        {
            // lit while edits wait for this button
            var pending = _partySync.PendingUpdate;
            var label = pending != null
                ? $"{pending}\n{Language.ensemble_action_update_instruments}"
                : Language.ensemble_action_update_instruments;
            using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonSuccessNormal, pending != null)
                .Push(ImGuiCol.ButtonHovered, Style.Components.ButtonSuccessHovered, pending != null)
                .Push(ImGuiCol.ButtonActive, Style.Components.ButtonSuccessActive, pending != null))
            {
                if (ImUi.IconButton(FontAwesomeIcon.Guitar, "##btnUpdateInstrument", label, size: Style.Dimensions.ButtonLarge))
                {
                    _ensemble.BroadcastEquipInstruments();
                }
            }

            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                _ensemble.BroadcastUnequipInstruments();
            }
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(isEnsembleButtonsDisabled || !_config.UseHeartbeatSync))
        {
            bool armed = _ensembleManager.HeartbeatSyncArmed;
            // FontAwesomeIcon.StopCircle
            var icon = armed ? FontAwesomeIcon.Wifi : FontAwesomeIcon.PlayCircle;
            var label = armed ? Language.heartbeat_disarm : Language.heartbeat_arm;
            using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonSuccessNormal, armed)
           .Push(ImGuiCol.ButtonHovered, Style.Components.ButtonSuccessHovered, armed)
           .Push(ImGuiCol.ButtonActive, Style.Components.ButtonSuccessActive, armed))
            {
                if (ImUi.IconButton(icon, "##ArmAndBroadcastHeartbeatSync", label, size: Style.Dimensions.ButtonLarge))
                {
                    if (armed)
                    {
                        _ensembleManager.DisarmHeartbeatSync();
                        return;
                    }
                    _ensembleManager.ArmAndBroadcastHeartbeatSync();
                }
            }
        }

        // Track assignment button: its icon and tooltip tell where the assignment came from (JSON file, default
        // performer, rules, track status); its popup has the JSON config file actions and the compensation.
        ImGui.SameLine();
        var assignSource = _session.IsLoaded ? _midiFileConfigManager.TrackAssignSource : TrackAssignSource.None;
        var (assignIcon, assignLabel) = TrackAssignSourceInfo(assignSource);
        using (ImRaii.Disabled(isEnsembleButtonsDisabled))
        {
            if (ImUi.IconButton(assignIcon, "##EnsembleJsonConfig", $"{assignLabel}\n{Language.tracklist_json_config}", size: Style.Dimensions.ButtonLarge))
                ImGui.OpenPopup("##popupEnsembleJsonConfig");
        }

        using (ImUi.PushPopupBorder())
        {

            if (ImGui.BeginPopup("##popupEnsembleJsonConfig"))
            {
                ImUi.TextMuted(assignLabel);
                ImGui.Separator();

                if (assignSource == TrackAssignSource.DefaultPerformer &&
                    ImUi.IconMenuItem(FontAwesomeIcon.Undo, Language.tracklist_reset_default_performer))
                {
                    _midiFileConfigManager.ResetDefaultPerformer();
                }

                if (ImUi.IconMenuItem(FontAwesomeIcon.FolderOpen, Language.tracklist_config_open_folder, hasConfigFile, Language.ensemble_action_open_midi_config_dir))
                {
                    var fileInfo = _midiFileConfigManager.GetMidiConfigFileInfo(_session.Current.FilePath);
                    WindowsApi.OpenFolder(fileInfo.Directory.FullName);
                }

                if (ImUi.IconMenuItem(FontAwesomeIcon.Edit, Language.tracklist_config_edit_file, hasConfigFile, Language.ensemble_action_open_midi_config_file))
                {
                    var fileInfo = _midiFileConfigManager.GetMidiConfigFileInfo(_session.Current.FilePath);
                    WindowsApi.OpenFile(fileInfo.FullName);
                }

                if (ImUi.IconMenuItem(FontAwesomeIcon.Cogs, Language.tracklist_config_compensation, tooltip: Language.tracklist_instrument_compensation))
                {
                    _windows.Toggle<InstrumentCompensationWindow>();
                }

                if (ImUi.IconMenuItem(FontAwesomeIcon.TrashAlt, Language.tracklist_config_delete, hasConfigFile, Language.ensemble_action_delete_config) &&
                    _session.IsLoaded)
                {
                    _midiFileConfigManager.GetMidiConfigFileInfo(_session.Current.FilePath).Delete();
                    _session.Current.MidiFileConfig = _midiFileConfigManager.GetMidiConfigFromTrack(_session.Current.TrackInfos);
                    _session.Current.MidiFileConfig = _session.Current.ReloadMidiFileConfig(_session.Current.MidiFileConfig);
                    _ipcProvider.UpdateInstrument(false);
                    _partySync.OnTracksEdited(mayChangeInstruments: true);
                }

                ImGui.EndPopup();
            }
        }

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.WindowMinimize, "##popBtnWindowMinimize", Language.ensemble_action_minimize_clients, size: Style.Dimensions.ButtonLarge))
        {
            _ipcProvider.ShowWindow(WindowsApi.ShowWindowCommand.SW_MINIMIZE);
        }
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
        {
            _ipcProvider.ShowWindow(WindowsApi.ShowWindowCommand.SW_RESTORE);
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(isEnsembleButtonsDisabled || !hasConfigFile))
        {
            if (ImUi.IconButton(FontAwesomeIcon.FileExport, "##btnExportDefaultPerformer", Language.ensemble_action_save_default_performers, size: Style.Dimensions.ButtonLarge))
                _midiFileConfigManager.ExportToDefaultPerformer();
        }

        ImGui.SameLine();
        var muteButtonText = isOthersClientsMuted ? Language.ensemble_action_unmute_clients : Language.ensemble_action_mute_clients;
        var muteButtonIcon = isOthersClientsMuted ? FontAwesomeIcon.VolumeMute : FontAwesomeIcon.VolumeUp;
        if (ImUi.IconButton(muteButtonIcon, "##btnMuteOtherClients", muteButtonText, size: Style.Dimensions.ButtonLarge))
        {
            _ipcProvider.SetOption("IsSndMaster", isOthersClientsMuted ? 0 : 1, false);
            DalamudApi.GameConfig.System.Set("IsSndMaster", 0);
            isOthersClientsMuted ^= true;
        }

        ImGui.SameLine();
        var showAllText = _config.ShowAllConfiguredMembersInTrackAssign ? Language.tracklist_showing_all_members : Language.tracklist_show_party_members;
        var showAllIcon = _config.ShowAllConfiguredMembersInTrackAssign ? FontAwesomeIcon.UsersRays : FontAwesomeIcon.UsersViewfinder;
        if (ImUi.IconButton(showAllIcon, "##btnShowAllConfiguredMembers", showAllText, size: Style.Dimensions.ButtonLarge))
        {
            _config.ShowAllConfiguredMembersInTrackAssign ^= true;
            _config.Save();
            _ipcProvider.SyncAllSettings();
        }

    }

    /// <summary>The icon and description of where the track assignment came from (first line only).</summary>
    private static (FontAwesomeIcon Icon, string Label) TrackAssignSourceInfo(TrackAssignSource source) => source switch
    {
        TrackAssignSource.JsonFile => (FontAwesomeIcon.FileCode, Language.tracklist_assign_json),
        // the label's second line was "click to reset": the popup has a reset button instead
        TrackAssignSource.DefaultPerformer => (FontAwesomeIcon.UsersLine, Language.tracklist_assign_default_performer.Split('\n')[0]),
        TrackAssignSource.Rules => (FontAwesomeIcon.UserCog, Language.tracklist_assign_rules),
        TrackAssignSource.TrackStatus => (FontAwesomeIcon.CheckSquare, Language.tracklist_assign_track_status),
        _ => (FontAwesomeIcon.SlidersH, Language.tracklist_assign_none),
    };

    private void DrawEnsembleTracks(bool inline)
    {
        // small controls in the main window, larger ones in the track list window
        var instrumentIconSize = inline ? 23f : 33f;
        using var childItem = ImRaii.Child("##EnsembleTracks", new Vector2(-1, 0), false, inline ? ImGuiWindowFlags.None : ImGuiWindowFlags.HorizontalScrollbar);
        if (!childItem) return;
        using var framePadding = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, ImGui.GetStyle().FramePadding * 2.5f * ImGuiHelpers.GlobalScale, !inline);

        if (!_session.IsLoaded)
        {
            ImGui.Button(Language.ensemble_label_select_song, new Vector2(-1, ImGui.GetFrameHeight()));
        }
        else
        {
            try
            {
                var changed = false;
                // applied at once, unlike the changes that may need another instrument
                var transposeChanged = false;
                var fileConfig = _session.Current.MidiFileConfig;

                EnsurePartyCacheValid();
                var orderedPartyList = _orderedPartyList!;
                var partyNamesList = _partyNamesList!;
                // the search combo's options: the empty first entry (no performer) gets a visible label
                var partyOptions = _partyOptions!;

                if (ImGui.BeginTable("fileConfig.Tracks", 4, ImGuiTableFlags.SizingFixedFit))
                {
                    ImGui.TableSetupColumn("checkbox", ImGuiTableColumnFlags.WidthStretch, 1);
                    ImGui.TableSetupColumn("instrument", ImGuiTableColumnFlags.WidthFixed);
                    ImGui.TableSetupColumn("transpose", ImGuiTableColumnFlags.WidthFixed);
                    ImGui.TableSetupColumn("playername", ImGuiTableColumnFlags.WidthStretch, 1.2f);

                    var allEnabled = fileConfig.Tracks.All(t => t.Enabled);
                    var noneEnabled = !fileConfig.Tracks.Any(t => t.Enabled);
                    bool? setAll = null;

                    foreach (var dbTrack in fileConfig.Tracks)
                    {
                        using (ImRaii.PushColor(ImGuiCol.Text, dbTrack.Enabled ? ImGui.GetStyle().Colors[(int)ImGuiCol.Text] : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
                        {
                            ImGui.PushID(dbTrack.Index);
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn();
                            ImGui.AlignTextToFramePadding();
                            changed |= ImGui.Checkbox($"{dbTrack.Index + 1:00} {dbTrack.Name}", ref dbTrack.Enabled);
                            TrackDetailsToolTip(dbTrack.Index);
                            setAll ??= DrawAllTracksContextMenu(allEnabled, noneEnabled);

                            ImGui.TableNextColumn();
                            changed |= InstrumentPicker.Draw($"##ensembleInstrumentPicker", ref dbTrack.Instrument, ImGuiHelpers.ScaledVector2(instrumentIconSize));

                            ImGui.TableNextColumn();
                            ImGui.SetNextItemWidth(ImGui.GetFrameHeight() * 3.4f);
                            transposeChanged |= ImUi.InputIntWithReset($"##ensembleTransposeTrack", ref dbTrack.Transpose, 12, () => 0);

                            ImGui.TableNextColumn();
                            ImGui.SetNextItemWidth(-1);

                            var firstMidiFileCid = MidiFileConfig.GetFirstCidInParty(dbTrack, _config.EnsembleMemberConfigs);

                            // When showing all configured members, GetFirstCidInParty may return 0 for
                            // members not currently in the game party. Fall back to matching any AssignedCid
                            // against the expanded orderedPartyList which includes EnsembleMemberConfig members.
                            if (firstMidiFileCid == 0 && _config.ShowAllConfiguredMembersInTrackAssign)
                            {
                                firstMidiFileCid = dbTrack.AssignedCids
                                    .FirstOrDefault(cid => orderedPartyList.Any(p => p.Cid == cid));
                            }

                            var selectedIdx = firstMidiFileCid == 0 ? 0 : orderedPartyList.FindIndex(i => i.Cid != 0 && i.Cid == firstMidiFileCid);

                            var selectedName = selectedIdx > 0 ? partyNamesList[selectedIdx] : "";
                            if (ImUi.SearchCombo("##partymemberSelect", partyOptions, ref selectedName, searchHint: Language.common_label_search, border: false)
                                && (selectedIdx = Array.IndexOf(partyOptions, selectedName)) >= 0)
                            {
                                if (selectedIdx >= 1)
                                {
                                    var currentCid = orderedPartyList[selectedIdx].Cid;
                                    if (firstMidiFileCid is ulong cid && cid > 0 && currentCid != cid)
                                    {
                                        // character changed, delete the old one
                                        dbTrack.AssignedCids.Remove(cid);
                                        changed = true;
                                    }

                                    if (currentCid > 0)
                                    {
                                        // add character
                                        if (!dbTrack.AssignedCids.Contains(currentCid))
                                        {
                                            dbTrack.AssignedCids.Insert(0, currentCid);
                                            changed = true;
                                        }
                                    }
                                }
                                else
                                {
                                    // choose empty, remove all the characters in the same party
                                    foreach (var member in orderedPartyList)
                                    {
                                        if (member.Cid != 0 && dbTrack.AssignedCids.Contains(member.Cid))
                                        {
                                            dbTrack.AssignedCids.Remove(member.Cid);
                                        }
                                    }

                                    changed = true;
                                }
                            }

                            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                            {
                                // choose empty, remove all the characters in the same party
                                foreach (var member in orderedPartyList)
                                {
                                    if (member.Cid != 0 && dbTrack.AssignedCids.Contains(member.Cid))
                                    {
                                        dbTrack.AssignedCids.Remove(member.Cid);
                                    }
                                }
                                changed = true;
                            }

                            ImUi.ToolTip(Language.ensemble_tooltip_assign_track);
                            ImGui.PopID();
                        }
                    }

                    ImGui.EndTable();

                    if (setAll is { } enabled)
                    {
                        foreach (var track in fileConfig.Tracks)
                            track.Enabled = enabled;
                        changed = true;
                    }
                }

                if (changed || transposeChanged)
                {
                    _midiFileConfigManager.Save(fileConfig, _session.Current.FilePath);
                    _ipcProvider.UpdateMidiFileConfig(fileConfig);
                    _partySync.OnTracksEdited(mayChangeInstruments: changed);
                }
            }
            catch (Exception e)
            {
                ImGui.Text(e.ToString());
            }
        }
    }
}
