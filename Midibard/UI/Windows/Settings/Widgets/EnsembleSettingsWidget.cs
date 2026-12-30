using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Ipc;
using MidiBard.Managers;
using MidiBard.PartySync;
using MidiBard.Resources;
using MidiBard.Util;

namespace MidiBard;

internal sealed partial class EnsembleSettingsWidget : Widget
{
    private static CultureInfo? _labelsCulture;
    private static string[]? _compensationModeLabels;

    private static void EnsureLabelsValid()
    {
        if (_labelsCulture == Language.Culture) return;
        _labelsCulture = Language.Culture;
        _compensationModeLabels =
        [
            Language.ensemble_comp_mode_none,
            Language.ensemble_comp_mode_manual,
            Language.ensemble_comp_mode_default,
        ];
    }

    private Configuration Config { get; }
    private IpcProvider IpcProvider { get; }
    private WindowManager Windows { get; }
    private FileDialogService FileDialogService { get; }
    private MidiFileConfigManager MidiFileConfigManager { get; }
    private EnsembleManager EnsembleManager { get; }
    private PartyChatSender PartyChat { get; }
    private IPartySync PartySync { get; }
    private PlaylistSongLocator PlaylistSongs { get; }

    public EnsembleSettingsWidget(Configuration config, IpcProvider ipcProvider, WindowManager windows, FileDialogService fileDialogService, MidiFileConfigManager midiFileConfigManager, EnsembleManager ensembleManager, PartyChatSender partyChat, IPartySync partySync, PlaylistSongLocator playlistSongs)
    {
        Config = config;
        IpcProvider = ipcProvider;
        Windows = windows;
        FileDialogService = fileDialogService;
        MidiFileConfigManager = midiFileConfigManager;
        EnsembleManager = ensembleManager;
        PartyChat = partyChat;
        PartySync = partySync;
        PlaylistSongs = playlistSongs;
    }

    public override void Draw()
    {
        EnsureLabelsValid();

        DrawSyncCard();
        ImGui.Spacing();
        DrawTimingsCard();
        ImGui.Spacing();
        DrawMultipleDevicesCard();
        ImGui.Spacing();
        DrawInstrumentsCard();
        ImGui.Spacing();
        DrawGameSettingsCard();
        ImGui.Spacing();
        DrawTrackAssignmentCard();
        ImGui.Spacing();
        DrawEnsembleMembersSettings();
        ImGui.Spacing();
        DrawDefaultPlaylistOptions();
    }

    /// <summary>Keeping the clients together: settings sync, heartbeat sync.</summary>
    private void DrawSyncCard()
    {
        var cfg = Config;
        using (ImUi.Card($"{Language.ensemble_settings_card_sync}###EnsembleSyncCard", FontAwesomeIcon.Sync))
        {
            using (ImUi.SettingRow(Language.main_btn_sync_settings, width: ImUi.GetIconButtonWidth(FontAwesomeIcon.ExchangeAlt)))
            {
                if (ImUi.IconButtonStyled(FontAwesomeIcon.ExchangeAlt, ImUiTone.Success, "##BtnSyncSettings", Language.main_btn_sync_settings))
                {
                    IpcProvider.SyncAllSettings();
                    DalamudApi.ShowNotification(Language.ensemble_settings_settings_synced, NotificationType.Info, 5000);
                }
            }

            if (ImUi.SettingToggle(Language.setting_ensemble_sync_clients, ref cfg.SyncClients, Language.setting_ensemble_sync_clients_tooltip))
                IpcProvider.SyncAllSettings();

            if (ImUi.SettingToggle(Language.setting_general_save_config_after_sync, ref cfg.SaveConfigAfterSync, Language.setting_general_save_config_after_sync_tooltip))
                IpcProvider.SyncAllSettings();

            if (ImUi.SettingToggle(Language.setting_ensemble_monitor, ref cfg.MonitorOnEnsemble, Language.setting_ensemble_monitor_tooltip))
                IpcProvider.SyncAllSettings();

            if (ImUi.SettingToggle(Language.ensemble_settings_enable_playmode, ref cfg.EnableEnsemblePlayMode, Language.ensemble_settings_enable_playmode_tooltip))
                IpcProvider.SyncAllSettings();

            if (ImUi.SettingToggle(Language.ensemble_settings_use_heartbeat, ref cfg.UseHeartbeatSync, Language.ensemble_settings_heartbeat_help))
                IpcProvider.SyncAllSettings();

            using (var options = ImUi.SettingDependents(cfg.UseHeartbeatSync, hideWhenOff: true))
            {
                if (options.Visible)
                    DrawHeartbeatSettings();
            }
        }
    }

    private void DrawHeartbeatSettings()
    {
        var cfg = Config;

        if (ImUi.SettingDrag(Language.ensemble_settings_heartbeat_start_delay, ref cfg.HeartbeatStartDelay, 0.001f, 0f, 10f, 4f, "%.3fs",
                Language.ensemble_settings_heartbeat_start_delay_tooltip,
                new ImUiSettingAction(FontAwesomeIcon.SatelliteDish, Language.ensemble_settings_sync_from_ping, SetHeartbeatDelayFromPing, ImUiTone.Primary)))
            IpcProvider.SyncAllSettings();

        if (EnsembleManager.HeartbeatSyncArmed)
        {
            ImGui.Spacing();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Style.Colors.GrassGreen, Language.ensemble_settings_armed_waiting);
            ImGui.SameLine();
            if (ImUi.ButtonStyled($"{Language.ensemble_settings_disarm}##DisarmHeartbeatSync", ImUiTone.Danger))
                EnsembleManager.DisarmHeartbeatSync();
            return;
        }

        if (ImUi.SettingText(Language.ensemble_settings_listen_to_character, ref cfg.HeartbeatSyncListenToCharacterName, 128,
                action: new ImUiSettingAction(FontAwesomeIcon.Crosshairs, Language.ensemble_settings_set_from_target,
                    () => cfg.HeartbeatSyncListenToCharacterName = DalamudApi.ObjectTable.LocalPlayer?.TargetObject?.GetPlayerNameWorld() ?? string.Empty)))
            IpcProvider.SyncAllSettings();

        ImGui.Spacing();
        if (ImUi.ButtonStyled($"{Language.heartbeat_arm}##ArmHeartbeatSync", ImUiTone.Primary))
            EnsembleManager.ArmAndBroadcastHeartbeatSync();
        ImUi.ToolTip(Language.ensemble_settings_arm_tooltip);
    }

    private void SetHeartbeatDelayFromPing()
    {
        var cfg = Config;
        Task.Run(async () =>
        {
            var offset = await PingHelper.GetFfxivPingOffsetSecondsAsync();
            if (offset != null)
            {
                cfg.HeartbeatStartDelay = 4.0f - offset.Value;
                IpcProvider.SyncAllSettings();
                DalamudApi.PluginLog.Information($"Ping detected. HeartbeatStartDelay updated to: {cfg.HeartbeatStartDelay:F3}s");
                DalamudApi.ShowNotification(string.Format(Language.ensemble_settings_ping_synced, cfg.HeartbeatStartDelay), NotificationType.Success, 5000);
            }
            else
            {
                DalamudApi.ShowNotification(Language.ensemble_settings_ping_failed, NotificationType.Error, 5000);
            }
        });
    }

    /// <summary>When the notes sound: the metronome delay, the end of the ensemble, the instrument compensation.</summary>
    private void DrawTimingsCard()
    {
        var cfg = Config;
        using (ImUi.Card($"{Language.ensemble_settings_card_timings}###EnsembleTimingsCard", FontAwesomeIcon.Stopwatch))
        {
            if (ImUi.SettingDrag(Language.setting_ensemble_indicator_delay, ref cfg.EnsembleIndicatorDelay, 0.1f, 0f, 10f, 4f, "%.1fs",
                    Language.ensemble_settings_indicator_delay_tooltip))
                IpcProvider.SyncAllSettings();

            if (ImUi.SettingDrag(Language.ensemble_settings_stop_delay, ref cfg.EnsembleStopDelay, 1f, 0f, 10f, 3f, "%.1fs",
                    Language.ensemble_settings_stop_delay_tooltip))
                IpcProvider.SyncAllSettings();

            if (ImUi.SettingEnum(Language.setting_ensemble_compensation_mode, ref cfg.CompensationMode, _compensationModeLabels,
                    """
                    Ensemble instrument compensation mode selection:

                    None:
                    No instrument delay compensation for instruments is performed during ensemble mode.

                    Manual:
                    Allows you to adjust the delay compensation value for each instrument.

                    Default:
                    New default instrument delay compensation mode, with different compensation times for notes of different pitches.
                    """,
                    new ImUiSettingAction(FontAwesomeIcon.SlidersH, Language.ensemble_settings_instrument_compensations,
                        () => Windows.Toggle<InstrumentCompensationWindow>(), Enabled: cfg.CompensationMode == CompensationModes.ByInstrument)))
                IpcProvider.SyncAllSettings();
        }
    }

    /// <summary>Equipping and unequipping the instruments around an ensemble.</summary>
    private void DrawInstrumentsCard()
    {
        var cfg = Config;
        using (ImUi.Card($"{Language.ensemble_settings_card_instruments}###EnsembleInstrumentsCard", FontAwesomeIcon.Guitar))
        {
            if (ImUi.SettingToggle(Language.setting_ensemble_update_instrument_on_begin, ref cfg.UpdateInstrumentBeforeReadyCheck, Language.ensemble_settings_update_instruments_tooltip))
                IpcProvider.SyncAllSettings();

            using (ImUi.SettingDependents(cfg.UpdateInstrumentBeforeReadyCheck))
            {
                if (ImUi.SettingDrag(Language.ensemble_settings_pre_ready_delay, ref cfg.PreReadyCheckDelayMs, 1f, 0, 3000, 500,
                        help: Language.ensemble_settings_pre_ready_delay_tooltip))
                    IpcProvider.SyncAllSettings();
            }

            if (ImUi.SettingToggle(Language.ensemble_settings_unequip_on_end, ref cfg.UnequipInstrumentsOnEnsembleEnd))
                IpcProvider.SyncAllSettings();
        }
    }

    /// <summary>Game settings changed during performance mode and restored afterward.</summary>
    private void DrawGameSettingsCard()
    {
        var cfg = Config;
        using (ImUi.Card($"{Language.ensemble_settings_card_game_settings}###EnsembleGameSettingsCard", FontAwesomeIcon.Cogs))
        {
            if (ImUi.SettingToggle(Language.ensemble_settings_auto_afk, ref cfg.AutoSetOffAFKSwitchingTime, Language.ensemble_settings_auto_afk_tooltip))
                IpcProvider.SyncAllSettings();

            if (ImUi.SettingToggle(Language.ensemble_settings_auto_fps, ref cfg.AutoSetFps, Language.ensemble_settings_auto_fps_tooltip))
                IpcProvider.SyncAllSettings();

            if (ImUi.SettingToggle(Language.ensemble_settings_auto_limit_fps, ref cfg.AutoSetLimitFpsWhenInactive, Language.ensemble_settings_auto_limit_fps_tooltip))
                IpcProvider.SyncAllSettings();

            if (ImUi.SettingToggle(Language.ensemble_settings_auto_object_limit, ref cfg.AutoSetDisplayObjectLimit, Language.ensemble_settings_auto_object_limit_tooltip))
                IpcProvider.SyncAllSettings();

            DrawCharacterGameSettings();
        }
    }

    /// <summary>
    /// Where the ensemble track assignment comes from, in this order: the song's JSON file, the track assignment
    /// rules, the default performer, then each client's own track selection.
    /// </summary>
    private void DrawTrackAssignmentCard()
    {
        using var card = ImUi.CollapsibleCard($"{Language.ensemble_settings_card_track_assignment}###EnsembleTrackAssignmentCard", FontAwesomeIcon.UserCog, defaultOpen: false);
        if (!card.Open) return;

        var cfg = Config;
        ImUi.TextMuted(Language.ensemble_settings_assign_order);
        ImGui.Spacing();

        using (ImUi.Card($"{Language.ensemble_settings_card_json}###EnsembleJsonCard", FontAwesomeIcon.FileCode, style: ImUiCardStyle.Outlined))
        {
            if (ImUi.SettingToggle(Language.ensemble_settings_ignore_json, ref cfg.IgnoreJsonConfigFile, Language.ensemble_settings_ignore_json_tooltip))
                IpcProvider.SyncAllSettings();

            if (ImUi.SettingToggle(Language.ensemble_settings_ignore_json_check, ref cfg.IgnoreJsonConfigFileCheck, Language.ensemble_settings_ignore_json_check_tooltip))
                IpcProvider.SyncAllSettings();
        }

        ImGui.Spacing();
        using (ImUi.Card($"{Language.ensemble_settings_card_rules}###EnsembleRulesCard", FontAwesomeIcon.Random, style: ImUiCardStyle.Outlined))
            DrawTrackAssignmentRules();

        ImGui.Spacing();
        using (ImUi.Card(Language.setting_ensemble_default_performer, FontAwesomeIcon.UsersLine, style: ImUiCardStyle.Outlined))
        {
            if (ImUi.SettingToggle(Language.setting_ensemble_ignore_default_performer, ref cfg.IgnoreDefaultPerformer, Language.ensemble_settings_ignore_default_performer_tooltip))
                IpcProvider.SyncAllSettings();

            DrawDefaultPerformerOptions();
        }
    }

    // Default performer editor: the tracks text of the row being edited, and the performer to add
    private ulong _editingPerformerCid;
    private string _editingPerformerTracks = string.Empty;

    private void DrawDefaultPerformerOptions()
    {
        using (ImUi.SettingRow(Language.setting_ensemble_default_performer_folder, """
            The default performer is a configuration file used by the ensemble to assign default tracks to bards.
            Edit it below, or assign tracks in the ensemble panel and use Export to Default Performer.
            This way, every time you load a song, the bards will always have the same tracks assigned. If a specific JSON configuration file exists for the song, it will override this configuration.
            """, FolderButtonsWidth))
        {
            if (ImUi.IconButton(FontAwesomeIcon.FolderOpen, "##BtnOpenDefaultPerformerFolder", Language.common_action_open_folder))
                WindowsApi.OpenFolder(Config.defaultPerformerFolder);

            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.FolderPlus, "##BtnChangeDefaultPerformerFolder", Language.common_action_change_folder))
            {
                FileDialogService.FileDialogManager.OpenFolderDialog(Language.ensemble_settings_set_default_performer_folder, (result, filePath) =>
                {
                    if (!result) return;
                    MidiFileConfigManager.SetDefaultPerformerFolder(filePath);
                    IpcProvider.SyncAllSettings();
                    IpcProvider.UpdateDefaultPerformer(MidiFileConfigManager.defaultPerformer);
                }, Config.defaultPerformerFolder);
            }

            ImGui.SameLine();
            if (ImUi.GuardIconButton(FontAwesomeIcon.RedoAlt, "##BtnResetDefaultPerformerFolder", tooltip: Language.ensemble_settings_reset_default_performer, tone: ImUiTone.Danger))
                MidiFileConfigManager.ResetDefaultPerformer();
        }
        ImUi.SettingPath(Config.defaultPerformerFolder);

        ImGui.Spacing();
        ImGui.Text(Language.setting_ensemble_default_performer_tracks);
        ImUi.HelpMarker(Language.ensemble_settings_tracks_help);
        DrawDefaultPerformerEditor();
    }

    // the open, change and reset buttons of a folder row
    private static float FolderButtonsWidth =>
        ImUi.GetIconButtonsWidth(FontAwesomeIcon.FolderOpen, FontAwesomeIcon.FolderPlus, FontAwesomeIcon.RedoAlt);

    /// <summary>The default performer's performers and tracks: edit the tracks, swap, remove, add.</summary>
    private void DrawDefaultPerformerEditor()
    {
        MidiFileConfigManager.defaultPerformer ??= new DefaultPerformer();
        var mapping = MidiFileConfigManager.defaultPerformer.TrackMappingDict;
        var names = GetKnownPerformerNames();
        var memberOrder = Config.EnsembleMemberConfigs
            .SelectMany(m => new[] { m.Cid }.Concat(m.LinkedEnsembleMembers?.Select(l => l.Cid) ?? []));
        var performers = DefaultPerformerEditing.OrderPerformers(mapping, memberOrder);

        var changed = false;
        ulong? toRemove = null;
        (ulong, ulong)? toSwap = null;

        if (performers.Count == 0)
        {
            ImUi.TextMuted(Language.common_label_empty);
        }
        else if (ImGui.BeginTable("##DefaultPerformerTable", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings))
        {
            ImGui.TableSetupColumn(Language.common_label_name, ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableSetupColumn(Language.main_tracks, ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableSetupColumn(Language.common_label_actions, ImGuiTableColumnFlags.WidthFixed);

            for (var i = 0; i < performers.Count; i++)
            {
                var cid = performers[i];
                using var id = ImRaii.PushId(i);
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(names.GetValueOrDefault(cid, string.Format(Language.ensemble_settings_unknown_cid, cid)));

                ImGui.TableNextColumn();
                var text = _editingPerformerCid == cid ? _editingPerformerTracks : DefaultPerformerEditing.FormatTracks(mapping[cid]);
                ImGui.SetNextItemWidth(-1);
                if (ImGui.InputText("##tracks", ref text, 128))
                {
                    _editingPerformerCid = cid;
                    _editingPerformerTracks = text;
                }
                if (ImGui.IsItemDeactivatedAfterEdit())
                {
                    mapping[cid] = DefaultPerformerEditing.ParseTracks(_editingPerformerTracks);
                    _editingPerformerCid = 0;
                    changed = true;
                }

                ImGui.TableNextColumn();
                using (ImRaii.Disabled(i == 0))
                {
                    if (ImUi.IconButton(FontAwesomeIcon.ArrowUp, "##swapUp", Language.ensemble_settings_swap_up))
                        toSwap = (cid, performers[i - 1]);
                }
                ImGui.SameLine();
                using (ImRaii.Disabled(i == performers.Count - 1))
                {
                    if (ImUi.IconButton(FontAwesomeIcon.ArrowDown, "##swapDown", Language.ensemble_settings_swap_down))
                        toSwap = (cid, performers[i + 1]);
                }
                ImGui.SameLine();
                if (ImUi.GuardIconButton(FontAwesomeIcon.TrashAlt, "##remove", tone: ImUiTone.Danger))
                    toRemove = cid;
            }

            ImGui.EndTable();
        }

        if (toSwap is var (first, second))
        {
            DefaultPerformerEditing.SwapTracks(mapping, first, second);
            changed = true;
        }

        if (toRemove is ulong removed)
        {
            mapping.Remove(removed);
            changed = true;
        }

        var candidates = names.Where(pair => !mapping.ContainsKey(pair.Key)).ToList();
        using (ImRaii.Disabled(candidates.Count == 0))
        {
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.5f);
            var picked = string.Empty;
            var options = candidates.Select(pair => pair.Value).ToList();
            if (ImUi.SearchCombo("##AddDefaultPerformer", options, ref picked, Language.ensemble_settings_add_performer))
            {
                var index = options.IndexOf(picked);
                if (index >= 0 && DefaultPerformerEditing.AddPerformer(mapping, candidates[index].Key))
                    changed = true;
            }
        }
        ImUi.ToolTip(Language.ensemble_settings_add_performer_tooltip);

        if (changed)
            MidiFileConfigManager.SaveEditedDefaultPerformer();
    }

    /// <summary>Names of the performers we know: the configured ensemble members, then the party.</summary>
    private Dictionary<ulong, string> GetKnownPerformerNames()
    {
        var names = new Dictionary<ulong, string>();
        foreach (var member in Config.EnsembleMemberConfigs)
        {
            names.TryAdd(member.Cid, member.Name);
            foreach (var linked in member.LinkedEnsembleMembers ?? [])
                names.TryAdd(linked.Cid, linked.Name);
        }

        foreach (var partyMember in Plugin.Party.Current.Members.Select(m => (Cid: m.ContentId, m.Name, World: m.HomeWorld)))
        {
            if (partyMember.Cid != 0)
                names.TryAdd(partyMember.Cid, $"{partyMember.Name}@{partyMember.World}");
        }

        return names;
    }

    private void DrawDefaultPlaylistOptions()
    {
        using var card = ImUi.CollapsibleCard($"{Language.ensemble_settings_card_playlist}###EnsemblePlaylistCard", FontAwesomeIcon.List, defaultOpen: false);
        if (!card.Open) return;

        using (ImUi.SettingRow(Language.setting_ensemble_playlist_folder, """
            Folder where the song database and playlists are stored.
            Clients with separate configuration folders must set the same playlist folder so they can share a single database file.
            """, FolderButtonsWidth))
        {
            if (ImUi.IconButton(FontAwesomeIcon.FolderOpen, "##BtnOpenPlaylistFolder", Language.common_action_open_folder))
                WindowsApi.OpenFolder(Config.defaultPlaylistFolder);

            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.FolderPlus, "##BtnChangePlaylistFolder", Language.common_action_change_folder))
            {
                FileDialogService.FileDialogManager.OpenFolderDialog(Language.ensemble_settings_set_playlist_folder, (result, filePath) =>
                {
                    if (result) _ = ChangeDatabaseFolderAsync(filePath);
                }, Config.defaultPlaylistFolder);
            }

            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.RedoAlt, "##BtnResetPlaylistFolder", Language.ensemble_settings_reset_playlist_folder))
                _ = ChangeDatabaseFolderAsync(DalamudApi.PluginInterface.ConfigDirectory.FullName);
        }
        ImUi.SettingPath(Config.defaultPlaylistFolder);
    }

    private Task ChangeDatabaseFolderAsync(string newFolderPath)
    {
        return Task.Run(async () =>
        {
            const string dbFileName = "midibard.db";
            const string logFileName = "midibard-log.db";

            var currentFolder = Config.defaultPlaylistFolder ?? DalamudApi.PluginInterface.GetPluginConfigDirectory();

            if (string.Equals(Path.GetFullPath(newFolderPath), Path.GetFullPath(currentFolder), StringComparison.OrdinalIgnoreCase))
            {
                DalamudApi.ShowNotification(Language.ensemble_settings_db_already_here, NotificationType.Info, 5000);
                return;
            }

            var newDbPath = Path.Combine(newFolderPath, dbFileName);
            if (File.Exists(newDbPath))
            {
                DalamudApi.ShowNotification(Language.ensemble_settings_db_exists, NotificationType.Warning, 5000);
                return;
            }

            IpcProvider.BroadcastDisconnectDatabase();
            await Task.Delay(2500);

            var currentDbPath = Path.Combine(currentFolder, dbFileName);
            var currentLogPath = Path.Combine(currentFolder, logFileName);
            var newLogPath = Path.Combine(newFolderPath, logFileName);

            try
            {
                BackupService.MoveDatabaseFiles(currentDbPath, newDbPath, currentLogPath, newLogPath);

                Config.defaultPlaylistFolder = newFolderPath;
                IpcProvider.SyncAllSettings();
                await Task.Delay(300);

                DalamudApi.ShowNotification(string.Format(Language.ensemble_settings_db_moved, newFolderPath), NotificationType.Success, 5000);
            }
            catch (Exception ex)
            {
                DalamudApi.PluginLog.Error(ex, "[Database] Failed to move database to new folder");
                DalamudApi.ShowNotification(Language.ensemble_settings_db_move_failed, NotificationType.Error, 5000);
            }
            finally
            {
                IpcProvider.BroadcastReconnectDatabase();
            }
        });
    }

    private void DrawTrackAssignmentRules()
    {
        var rules = Config.TrackAssignment;

        if (ImUi.SettingToggle(Language.ensemble_settings_ta_enable, ref rules.Enabled, Language.ensemble_settings_ta_enable_help))
            IpcProvider.SyncAllSettings();

        using var options = ImUi.SettingDependents(rules.Enabled);

        if (ImUi.SettingToggle(Language.ensemble_settings_ta_unmatched, ref rules.AssignUnmatchedTracksSequentially, Language.ensemble_settings_ta_unmatched_help))
            IpcProvider.SyncAllSettings();

        if (ImUi.SettingToggle(Language.ensemble_settings_ta_compact, ref rules.CompactAbsentMembers, Language.ensemble_settings_ta_compact_help))
            IpcProvider.SyncAllSettings();

        if (ImUi.SettingToggle(Language.ensemble_settings_ta_stop_max, ref rules.StopAssignmentAfterMaxPerformers, Language.ensemble_settings_ta_stop_max_help))
            IpcProvider.SyncAllSettings();

        if (ImUi.SettingInt(Language.ensemble_settings_max_performers, ref rules.MaxPerformers, 1, 32, 8))
            IpcProvider.SyncAllSettings();

        ImGui.Spacing();
        if (ImUi.ButtonStyled($"{Language.ensemble_settings_edit_global_rules}##OpenGlobalCaptureRules", ImUiTone.Primary))
            Windows.Get<TrackAssignmentRulesWindow>().OpenForGlobalRules();
        ImUi.ToolTip(Language.ensemble_settings_global_rules_tooltip);
    }

    private void DrawEnsembleMembersSettings()
    {
        using var card = ImUi.CollapsibleCard(Language.setting_ensemble_party_members, FontAwesomeIcon.Users, defaultOpen: false);
        if (!card.Open) return;

        using (ImRaii.PushIndent())
        {
            var partyMembers = Plugin.Party.Current.Members.Select(m => (Cid: m.ContentId, m.Name, World: m.HomeWorld)).ToList();
            ImGui.Text(Language.setting_ensemble_display_order);
            ImUi.HelpMarker("""
            The order used to show bards in the ensemble panel (Drag to reorder)

            Linked members let you automatically apply the same JSON configuration to multiple performers.
            Any track assigned to the parent member is also assigned to the linked member.
            """);

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            var cfg = Config;
            // (parent, member, link): applied after the table, since they move members between the lists
            var pendingLinks = new List<(ulong parentCid, ulong memberCid, bool link)>();

            if (ImGui.BeginTable("##EnsembleMemberTable", 4,
                    ImGuiTableFlags.RowBg | ImGuiTableFlags.PadOuterX |
                    ImGuiTableFlags.NoSavedSettings | ImGuiTableFlags.BordersInnerV))
            {
                ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed);
                ImGui.TableSetupColumn(Language.common_label_name, ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn(Language.ensemble_settings_col_linked, ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn(Language.ensemble_settings_col_options, ImGuiTableColumnFlags.WidthFixed);
                ImGui.TableHeadersRow();

                for (int i = 0; i < cfg.EnsembleMemberConfigs.Count; i++)
                {
                    var member = cfg.EnsembleMemberConfigs[i];
                    ImGui.PushID(i);
                    ImGui.TableNextRow();

                    ImGui.TableNextColumn();
                    ImGui.Text($"{i + 1:00}");

                    ImGui.TableNextColumn();
                    ImGui.Selectable($"{member.Name}");

                    if (ImGui.BeginDragDropSource())
                    {
                        unsafe
                        {
                            ImGui.SetDragDropPayload("DND_ENSEMBLE_MEMBER", new System.ReadOnlySpan<byte>(&i, sizeof(int)), ImGuiCond.None);
                            ImGui.Button($"({i + 1}) {member.Name}");
                        }
                        ImGui.EndDragDropSource();
                    }

                    using (ImRaii.PushColor(ImGuiCol.DragDropTarget, Style.Components.DragDropTarget))
                    {
                        if (ImGui.BeginDragDropTarget())
                        {
                            var payload = ImGui.AcceptDragDropPayload("DND_ENSEMBLE_MEMBER");
                            bool isDropping;
                            unsafe { isDropping = !payload.IsNull; }

                            if (isDropping && payload.IsDelivery())
                            {
                                int originalIndex;
                                unsafe { originalIndex = *(int*)payload.Data; }
                                int offset = i - originalIndex;
                                if (offset != 0 && originalIndex + offset >= 0)
                                {
                                    cfg.EnsembleMemberConfigs.MoveItemToIndex(originalIndex, originalIndex + offset);
                                    IpcProvider.SyncAllSettings();
                                }
                            }
                            ImGui.EndDragDropTarget();
                        }
                    }

                    ImGui.TableNextColumn();
                    DrawLinkedMembersCombo(cfg, member, pendingLinks);

                    ImGui.TableNextColumn();
                    using (ImRaii.Disabled(!cfg.TrackAssignment.Enabled))
                    {
                        var hasActiveRules = member.TrackAssignmentEnabled && member.TrackRules?.Count > 0;
                        using (ImRaii.PushColor(ImGuiCol.Text, Style.Colors.Blue, hasActiveRules))
                        {
                            if (ImUi.IconButton(FontAwesomeIcon.SlidersH, $"##EditTrackRules_{i}", Language.ensemble_settings_edit_individual_rules))
                            {
                                Windows.Get<TrackAssignmentRulesWindow>().OpenForMember(member);
                                Windows.Open<TrackAssignmentRulesWindow>(focus: false);
                            }
                        }
                    }

                    ImGui.SameLine();
                    if (ImUi.IconButton(FontAwesomeIcon.ArrowAltCircleUp, $"##MoveUpMember_{i}"))
                    {
                        cfg.EnsembleMemberConfigs.MoveItemToIndex(i, i - 1);
                        IpcProvider.SyncAllSettings();
                    }
                    ImGui.SameLine();
                    if (ImUi.IconButton(FontAwesomeIcon.ArrowCircleDown, $"##MoveDownMember_{i}"))
                    {
                        cfg.EnsembleMemberConfigs.MoveItemToIndex(i, i + 1);
                        IpcProvider.SyncAllSettings();
                    }
                    ImGui.SameLine();
                    if (ImUi.GuardIconButton(FontAwesomeIcon.TrashAlt, $"##RemoveMember_{i}", tone: ImUiTone.Danger))
                    {
                        cfg.EnsembleMemberConfigs.SafeRemoveAt(i);
                        IpcProvider.SyncAllSettings();
                    }

                    ImGui.PopID();
                }
                ImGui.EndTable();
            }

            // scheduled actions
            foreach (var (parentCid, memberCid, link) in pendingLinks)
            {
                if (link) cfg.LinkEnsembleMember(memberCid, parentCid);
                else cfg.UnlinkEnsembleMember(parentCid, memberCid);
            }
            if (pendingLinks.Count > 0)
                IpcProvider.SyncAllSettings();

            ImGui.Spacing();

            bool allPartyMembersInConfig = partyMembers.All(p => ContainsCidDeep(cfg.EnsembleMemberConfigs, p.Cid));
            using (ImRaii.Disabled(allPartyMembersInConfig))
            {
                using var row = ImUi.SettingRow(Language.setting_ensemble_available_party_members);
                if (ImGui.BeginCombo("##PartyMemberSelectList", Language.ensemble_settings_select_member))
                {
                    foreach (var partyMember in partyMembers)
                    {
                        if (!ContainsCidDeep(cfg.EnsembleMemberConfigs, partyMember.Cid))
                        {
                            var playerInfo = $"{partyMember.Name}@{partyMember.World}";
                            if (ImGui.Selectable($"{playerInfo}##{partyMember.Cid}", false))
                            {
                                cfg.AddEnsembleMemberConfig(new EnsembleMemberConfig
                                {
                                    Cid = partyMember.Cid,
                                    Name = playerInfo,
                                });
                                IpcProvider.SyncAllSettings();
                            }
                        }
                    }
                    ImGui.EndCombo();
                }
            }
        }
    }

    // private unsafe void ChangeEnsembleSoundSettings()
    // {
    //     var perfModule = PerformanceModule.Instance();
    //     if (perfModule == null) return;
    //     bool muteOthers = perfModule->Settings1.HasFlag(PerformanceModule.PerformanceSetting1Flag.MuteOtherPerformers);
    //     bool playbackTypeAllMembers = perfModule->Settings1.HasFlag(PerformanceModule.PerformanceSetting1Flag.PlaybackTypeAllMembers);

    //     DalamudApi.PluginLog.Warning($"muteOthers: {muteOthers}");
    //     DalamudApi.PluginLog.Warning($"playbackTypeAllMembers: {playbackTypeAllMembers}");
    //     // disable MuteOtherPerformers
    //     perfModule->Settings1 &= ~PerformanceModule.PerformanceSetting1Flag.MuteOtherPerformers;
    //     // set PlaybackTypeAllMembers
    //     perfModule->Settings1 |= PerformanceModule.PerformanceSetting1Flag.PlaybackTypeAllMembers;
    // }

    /// <summary>
    /// Multi-select combo of the members linked to <paramref name="parent"/>: its linked members checked, the other
    /// members unchecked. Checking links that member to <paramref name="parent"/> (it leaves the table and follows
    /// the parent's tracks), unchecking moves it back to the table. Members with linked members of their own, and
    /// members linked to another parent, are greyed out (links are one level deep).
    /// </summary>
    private static void DrawLinkedMembersCombo(Configuration cfg, EnsembleMemberConfig parent,
        List<(ulong parentCid, ulong memberCid, bool link)> pendingLinks)
    {
        var cids = new List<ulong>();
        var options = new List<ImUi.MultiComboOption>();

        foreach (var linked in parent.LinkedEnsembleMembers)
        {
            cids.Add(linked.Cid);
            options.Add(new ImUi.MultiComboOption(linked.Name, true));
        }
        foreach (var other in cfg.EnsembleMemberConfigs)
        {
            if (other == parent) continue;
            cids.Add(other.Cid);
            options.Add(new ImUi.MultiComboOption(other.Name, false,
                other.LinkedEnsembleMembers.Count > 0 ? Language.ensemble_settings_linked_has_own : null));
        }
        foreach (var other in cfg.EnsembleMemberConfigs)
        {
            if (other == parent) continue;
            foreach (var linked in other.LinkedEnsembleMembers)
            {
                cids.Add(linked.Cid);
                options.Add(new ImUi.MultiComboOption(linked.Name, false,
                    string.Format(Language.ensemble_settings_linked_to, other.Name)));
            }
        }

        ImGui.SetNextItemWidth(-1);
        foreach (var index in ImUi.MultiSearchCombo("##LinkedMembers", options, Language.ensemble_settings_linked_none,
                     showAll: false, showUncheckAll: true, uncheckAllLabel: Language.tracklist_uncheck_all))
            pendingLinks.Add((parent.Cid, cids[index], !options[index].Checked));
    }

    private static bool ContainsCidDeep(List<EnsembleMemberConfig> list, ulong cid)
    {
        foreach (var config in list)
        {
            if (config.Cid == cid) return true;
            if (config.LinkedEnsembleMembers?.Any(m => m.Cid == cid) ?? false) return true;
        }
        return false;
    }
}
