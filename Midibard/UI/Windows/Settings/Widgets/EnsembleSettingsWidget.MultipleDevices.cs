using System;
using System.Globalization;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.PartySync;
using MidiBard.Resources;

namespace MidiBard;

internal sealed partial class EnsembleSettingsWidget
{
    // party command panel inputs (song numbers are 1-based, as typed in chat)
    private int _pmdSwitchTo = 1;
    private float _pmdSpeed = 1f;
    private int _pmdTranspose;
    private string _pmdDownloadUrl = string.Empty;

    /// <summary>Play on multiple devices: the toggle and a panel that sends the party commands.</summary>
    private void DrawMultipleDevicesCard()
    {
        var cfg = Config;
        using (ImUi.Card($"{Language.ensemble_settings_card_pmd}###EnsemblePmdCard", FontAwesomeIcon.NetworkWired))
        {
            if (ImGui.Checkbox($"{Language.setting_ensemble_play_on_multiple_devices}##playOnMultipleDevices", ref cfg.playOnMultipleDevices))
                PartyChat.SendPlayOnMultipleDevices(cfg.playOnMultipleDevices);
            ImUi.HelpMarker(Language.setting_ensemble_play_on_multiple_devices_help);

            if (!cfg.playOnMultipleDevices)
                return;

            ImGuiHelpers.ScaledDummy(0, 4);
            DrawPartyCommands();
        }
    }

    private void DrawPartyCommands()
    {
        using var card = ImUi.CollapsibleCard($"{Language.pmd_commands_title}###PmdPartyCommands", FontAwesomeIcon.CommentDots,
            defaultOpen: false, style: ImUiCardStyle.Outlined);
        if (!card.Open) return;

        var inParty = Plugin.Party.Current.IsInParty;
        ImUi.TextMuted(inParty ? Language.pmd_commands_help : Language.pmd_commands_not_in_party);
        ImGuiHelpers.ScaledDummy(0, 2);

        using var disabled = ImRaii.Disabled(!inParty);

        // commands without arguments, grouped like the player buttons
        CommandButton(FontAwesomeIcon.Play, "play", Language.pmd_cmd_play);
        CommandButton(FontAwesomeIcon.Stop, "stop", Language.pmd_cmd_stop);
        CommandButton(FontAwesomeIcon.PowerOff, "close", Language.pmd_cmd_close);
        GroupGap();
        CommandButton(FontAwesomeIcon.UserCheck, "ensemble start", Language.pmd_cmd_startensemble);
        CommandButton(FontAwesomeIcon.StopCircle, "ensemble stop", Language.pmd_cmd_stopensemble);
        GroupGap();
        using (ImRaii.Disabled(!PartyChat.CanCommandParty))
        {
            if (ImUi.IconButton(FontAwesomeIcon.Guitar, "##PmdCmd_tracks", $"/p {PartyChatProtocol.Prefix} {TrackSetup.Command} ...\n{Language.pmd_cmd_tracks}"))
                PartySync.SendTracks();
        }

        ImGui.SameLine();
        CommandButton(FontAwesomeIcon.UserCog, "updatedefaultperformer", Language.pmd_cmd_updatedefaultperformer);
        CommandButton(FontAwesomeIcon.Sync, "playlist reload", Language.pmd_cmd_reloadplaylist, last: true);

        ImGuiHelpers.ScaledDummy(0, 4);

        var inputWidth = 90f * ImGuiHelpers.GlobalScale;
        using var table = ImRaii.Table("##PmdArgCommands", 3, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoSavedSettings);
        if (!table) return;

        ImGui.TableSetupColumn("##cmd", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("##args", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("##send", ImGuiTableColumnFlags.WidthFixed);

        CommandRow("load", Language.pmd_cmd_switchto);
        ImGui.SetNextItemWidth(inputWidth);
        ImGui.InputInt("##PmdSwitchTo", ref _pmdSwitchTo);
        _pmdSwitchTo = Math.Max(1, _pmdSwitchTo);
        SendCell("load", $"load {PlaylistSongs.Reference(_pmdSwitchTo - 1)}", Language.pmd_cmd_switchto);

        CommandRow("speed", Language.pmd_cmd_speed);
        ImGui.SetNextItemWidth(inputWidth);
        ImGui.InputFloat("##PmdSpeed", ref _pmdSpeed, 0.1f, 0.5f, "%.2f");
        _pmdSpeed = Math.Clamp(_pmdSpeed, 0.1f, 10f);
        SendCell("speed", $"speed {_pmdSpeed.ToString("0.##", CultureInfo.InvariantCulture)}", Language.pmd_cmd_speed);

        CommandRow("transpose", Language.pmd_cmd_transpose);
        ImGui.SetNextItemWidth(inputWidth);
        ImGui.InputInt("##PmdTranspose", ref _pmdTranspose);
        SendCell("transpose", $"transpose {_pmdTranspose}", Language.pmd_cmd_transpose);

        CommandRow("downloadsong", Language.pmd_cmd_downloadsong);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##PmdDownloadUrl", "https://...", ref _pmdDownloadUrl, 500);
        using (ImRaii.Disabled(string.IsNullOrWhiteSpace(_pmdDownloadUrl)))
            SendCell("downloadsong", $"downloadsong {_pmdDownloadUrl.Trim()}", Language.pmd_cmd_downloadsong);
    }

    /// <summary>An icon button that sends a command without arguments; the tooltip names the command.</summary>
    private void CommandButton(FontAwesomeIcon icon, string command, string description, bool last = false)
    {
        using (ImRaii.Disabled(!CanSend(command)))
        {
            if (ImUi.IconButton(icon, $"##PmdCmd_{command}", $"/p {PartyChatProtocol.Prefix} {command}\n{description}"))
                PartyChat.SendCommand(command);
        }

        if (!last)
            ImGui.SameLine();
    }

    /// <summary>The party obeys this client for the command: it leads, or the command is open to every member.</summary>
    private static bool CanSend(string commandLine)
    {
        var tokens = commandLine.Split(' ');
        return Plugin.Party.Current.IsPartyLeader || PartyChatProtocol.IsOpenToMembers(tokens[0], tokens[1..]);
    }

    private static void GroupGap() => ImGui.SameLine(0, 12f * ImGuiHelpers.GlobalScale);

    /// <summary>Starts a table row for a command with arguments: the command name, then the argument cell.</summary>
    private static void CommandRow(string command, string description)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(command);
        ImUi.ToolTip(description);
        ImGui.TableNextColumn();
    }

    private void SendCell(string id, string commandLine, string description)
    {
        ImGui.TableNextColumn();
        using var disabled = ImRaii.Disabled(!CanSend(commandLine));
        if (ImUi.IconButton(FontAwesomeIcon.PaperPlane, $"##PmdSend_{id}", $"/p {PartyChatProtocol.Prefix} {commandLine}\n{description}"))
            PartyChat.SendCommand(commandLine);
    }
}
