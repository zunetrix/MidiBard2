using System;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

using MidiBard.RemoteControl;
using MidiBard.Resources;

namespace MidiBard;

/// <summary>Ban / unban song requesters from the Connected Clients card.</summary>
internal sealed partial class RemoteControlSettingsWidget
{
    // Ban or unban the address of a connected client. A ban blocks song requests only.
    private void DrawClientBanButton(ActiveClient session)
    {
        using var id = ImRaii.PushId(session.Address);

        if (!SongRequestBans.CanBanAddress(session.Address))
        {
            using (ImRaii.Disabled())
                ImUi.IconButton(FontAwesomeIcon.Ban, "##ban", null);
            ImUi.ToolTip(
                "This address can't be banned: loopback is this computer, or every visitor when the tunnel\n" +
                "does not pass the visitor's address. Ban from the Song Requests queue instead (per browser).");
            return;
        }

        var bannedBy = SongRequestBans.Find(SongRequests.Bans, session.Address, null);
        if (bannedBy != null)
        {
            if (ImUi.IconButtonStyled(FontAwesomeIcon.Undo, ImUiTone.Success, "##unban", "Unban: this address can request songs again"))
                SongRequests.UnbanAddress(session.Address);
            return;
        }

        if (ImUi.IconButtonStyled(FontAwesomeIcon.Ban, ImUiTone.Danger, "##ban",
                "Ban: this address can no longer request songs (the pages still open)\n" +
                "and its pending requests are removed.\n" + Language.common_tooltip_confirm) &&
            ImGui.GetIO().KeyCtrl)
        {
            SongRequests.Ban(session.Address, null, session.Address);
        }
    }

    // Every ban, connected or not, so a ban can be lifted after the client goes idle.
    private void DrawBannedClients()
    {
        var bans = SongRequests.Bans;
        if (bans.Count == 0)
            return;

        ImGui.Spacing();
        ImUi.TextMuted($"Banned from song requests ({bans.Count})");

        using var table = ImRaii.Table("##BannedClientsTable", 4,
            ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp);
        if (!table) return;

        ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Address", ImGuiTableColumnFlags.WidthFixed, 200);
        ImGui.TableSetupColumn("Banned", ImGuiTableColumnFlags.WidthFixed, 80);
        ImGui.TableSetupColumn("##actions", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableHeadersRow();

        SongRequestBan? unban = null;
        for (var i = 0; i < bans.Count; i++)
        {
            var ban = bans[i];
            using var id = ImRaii.PushId(i);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(ban.Label);
            if (ban.RequesterId != null)
                ImUi.ToolTip($"Also banned by browser (tag #{SongRequestQueue.RequesterTag(ban.RequesterId)})");

            ImGui.TableNextColumn();
            if (ban.Address != null)
                ImGui.TextUnformatted(ban.Address);
            else
                ImGui.TextDisabled("(browser only)");

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(ban.BannedAtUtc.ToLocalTime().ToString("g"));

            ImGui.TableNextColumn();
            if (ImUi.IconButtonStyled(FontAwesomeIcon.Undo, ImUiTone.Success, "##unban", "Unban"))
                unban = ban;
        }

        if (unban != null)
            SongRequests.Unban(unban);
    }
}
