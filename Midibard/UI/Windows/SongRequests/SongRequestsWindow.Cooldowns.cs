using System;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.RemoteControl;
using MidiBard.Resources;

namespace MidiBard;

internal sealed partial class SongRequestsWindow
{
    // Songs that played recently and cannot be requested again yet, with a reset per song or for all.
    private void DrawCooldownsTab()
    {
        if (Options.SongCooldownMinutes <= 0)
        {
            ImUi.TextMuted("Replay cooldown is off: songs can be requested again as soon as they finish.");
            ImUi.TextMuted("Set \"Replay cooldown (min)\" in the Settings tab to turn it on.");
            return;
        }

        var cooldowns = _cooldowns;
        // The list is read with the state; count down in between.
        var elapsed = DateTime.UtcNow - _cooldownsReadAt;

        ImGui.AlignTextToFramePadding();
        ImUi.TextMuted(cooldowns.Count == 0
            ? "No song is in replay cooldown."
            : $"{cooldowns.Count} {(cooldowns.Count == 1 ? "song" : "songs")} can't be requested yet " +
              $"(replay cooldown: {Options.SongCooldownMinutes} min).");

        var resetWidth = ImUi.GetIconButtonWidth(FontAwesomeIcon.Undo);
        ImGui.SameLine(ImGui.GetContentRegionMax().X - resetWidth);
        using (ImRaii.Disabled(cooldowns.Count == 0))
        {
            if (ImUi.IconButtonStyled(FontAwesomeIcon.Undo, ImUiTone.Danger, "##SongRequestsResetAllCooldowns",
                    "Reset every cooldown: all songs can be requested again\n" + Language.common_tooltip_confirm) &&
                ImGui.GetIO().KeyCtrl)
            {
                var count = _requests.ResetAllSongCooldowns();
                _stateVersion = -1;
                _message.ShowSuccess($"Reset {count} {(count == 1 ? "cooldown" : "cooldowns")}.");
            }
        }

        if (cooldowns.Count == 0)
            return;

        ImGuiHelpers.ScaledDummy(0, 2);

        using var table = ImRaii.Table("##SongRequestsCooldowns", 3,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings |
            ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY,
            new Vector2(-1, Math.Max(ImGui.GetContentRegionAvail().Y, ImGui.GetFrameHeight() * 3)));
        if (!table)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Song", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Available in", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("##actions", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableHeadersRow();

        foreach (var cooldown in cooldowns)
        {
            var remaining = cooldown.Remaining - elapsed;
            if (remaining <= TimeSpan.Zero)
                continue;

            using var id = ImRaii.PushId(cooldown.SongId);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(cooldown.Name);

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(FormatDuration((long)remaining.TotalMilliseconds));

            ImGui.TableNextColumn();
            if (ImUi.IconButton(FontAwesomeIcon.Undo, "##reset", "Reset: the song can be requested again now"))
            {
                _requests.ResetSongCooldown(cooldown.SongId);
                _stateVersion = -1;
            }
        }
    }
}
