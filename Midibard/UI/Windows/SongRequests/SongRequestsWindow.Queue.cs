using System;
using System.Globalization;
using System.Linq;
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
    private const string QueueDragPayload = "DND_SONG_REQUEST";

    private void DrawQueueTab(SongRequestAdminStateResponse state)
    {
        DrawNowPlaying(state.NowPlaying);
        ImGuiHelpers.ScaledDummy(0, 2);
        DrawQueueToolbar(state);
        ImGuiHelpers.ScaledDummy(0, 2);

        if (state.Queue.Count == 0)
        {
            ImUi.TextMuted(Options.Enabled
                ? "No pending requests. Share the request page, or right-click a playlist song > Add to request queue."
                : "Requests are off. Open them to let people request songs from the active playlist.");
        }
        else
        {
            DrawQueueTable(state);
        }

        DrawSongCooldowns();
    }

    private void DrawNowPlaying(SongRequestNowPlayingResponse? nowPlaying)
    {
        if (nowPlaying == null)
        {
            ImUi.TextMuted("Nothing loaded.");
            return;
        }

        // The state refreshes every few seconds; move the position on in between while playing.
        var position = nowPlaying.PositionMs;
        if (nowPlaying.State == "playing")
            position += _sinceRefresh.ElapsedMilliseconds;
        position = Math.Clamp(position, 0, Math.Max(0, nowPlaying.DurationMs));

        ImUi.TextIcon(nowPlaying.State == "playing" ? FontAwesomeIcon.Play : FontAwesomeIcon.Pause, ImUi.MutedTextColor);
        ImGui.SameLine();
        ImGui.TextUnformatted(nowPlaying.Name);
        if (!string.IsNullOrWhiteSpace(nowPlaying.Artist))
        {
            ImGui.SameLine();
            ImUi.TextMuted(nowPlaying.Artist);
        }

        if (nowPlaying.RequestedBy != null)
        {
            ImGui.SameLine();
            ImUi.Badge("requested by " + nowPlaying.RequestedBy, ImUiTone.Info, FontAwesomeIcon.Inbox);
        }

        var fraction = nowPlaying.DurationMs > 0 ? (float)position / nowPlaying.DurationMs : 0f;
        ImUi.ProgressBarThin(fraction);
        ImUi.TextMuted($"{FormatDuration(position)} / {FormatDuration(nowPlaying.DurationMs)}" +
                       $"   ({FormatDuration(nowPlaying.DurationMs - position)} left)");
    }

    private void DrawQueueToolbar(SongRequestAdminStateResponse state)
    {
        var queue = state.Queue;
        var totalMs = queue.Sum(item => item.DurationMs);
        var people = queue.Select(item => item.RequesterTag).Distinct().Count();

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{queue.Count} in queue");
        ImGui.SameLine();
        ImUi.TextMuted($"· {FormatDuration(totalMs)} queued · {people} {(people == 1 ? "person" : "people")}");

        var clearWidth = ImUi.GetIconButtonWidth(FontAwesomeIcon.TrashAlt);
        ImGui.SameLine(ImGui.GetContentRegionMax().X - clearWidth);
        using (ImRaii.Disabled(queue.Count == 0))
        {
            if (ImUi.IconButtonStyled(FontAwesomeIcon.TrashAlt, ImUiTone.Danger, "##SongRequestsClearAll",
                    "Remove every pending request\n" + Language.common_tooltip_confirm) &&
                ImGui.GetIO().KeyCtrl)
            {
                _requests.Queue.Clear();
            }
        }
    }

    private void DrawQueueTable(SongRequestAdminStateResponse state)
    {
        var queue = state.Queue;
        var loadBlocker = _loadBlocker;

        // Leave room for the cooldowns line below the table.
        var height = ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing();
        using var table = ImRaii.Table("##SongRequestsQueue", 6,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings |
            ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY,
            new Vector2(-1, Math.Max(height, ImGui.GetFrameHeight() * 3)));
        if (!table)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("Song", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Requested by", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("When", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("Starts", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("##actions", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableHeadersRow();

        for (var index = 0; index < queue.Count; index++)
        {
            var item = queue[index];
            using var id = ImRaii.PushId((int)item.RequestId);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"{item.Position:000}");

            ImGui.TableNextColumn();
            DrawQueueSong(item, index, queue.Count);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(item.RequestedBy);
            var inGame = item.ClientAddress == SongRequestQueue.PerformerAddress;
            ImUi.ToolTip(inGame
                ? "Added in game"
                : $"Tag #{item.RequesterTag} (same tag = same browser)\nAddress: {item.ClientAddress}");

            ImGui.TableNextColumn();
            ImUi.TextMuted(FormatAgo(item.RequestedAt));

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(FormatStartsIn(item.StartsInMs));
            ImUi.ToolTip("Estimate: what is left of the current song, the songs before it and the gap between songs.");

            ImGui.TableNextColumn();
            DrawRowActions(item, index, queue.Count, loadBlocker);
        }
    }

    // Song name and artist: drag to reorder, right-click for the move menu (like the main window playlist).
    private void DrawQueueSong(SongRequestAdminQueueItemResponse item, int index, int count)
    {
        // An empty selectable over the whole cell carries drag & drop and the context menu; the text is drawn on top.
        var start = ImGui.GetCursorPos();
        ImGui.Selectable("##song", false, ImGuiSelectableFlags.AllowItemOverlap,
            new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetTextLineHeight()));
        ImUi.ToolTip($"{item.Name}\n{(string.IsNullOrWhiteSpace(item.Artist) ? "-" : item.Artist)} · {FormatDuration(item.DurationMs)}" +
                     "\n\n(Drag to reorder - right click for more options)");

        if (ImGui.BeginDragDropSource())
        {
            unsafe
            {
                var requestId = item.RequestId;
                ImGui.SetDragDropPayload(QueueDragPayload, new ReadOnlySpan<byte>(&requestId, sizeof(long)), ImGuiCond.None);
            }

            using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonInfoActive))
                ImGui.Button($"({item.Position:000}) {item.Name}");
            ImGui.EndDragDropSource();
        }

        using (ImRaii.PushColor(ImGuiCol.DragDropTarget, Style.Components.DragDropTarget))
        {
            if (ImGui.BeginDragDropTarget())
            {
                var payload = ImGui.AcceptDragDropPayload(QueueDragPayload);
                if (!payload.IsNull && payload.IsDelivery())
                {
                    unsafe
                    {
                        var draggedId = *(long*)payload.Data;
                        if (draggedId != item.RequestId)
                            _requests.Queue.Move(draggedId, index);
                    }
                }

                ImGui.EndDragDropTarget();
            }
        }

        DrawQueueContextMenu(item, index, count);

        var end = ImGui.GetCursorPos();
        ImGui.SetCursorPos(start);
        ImGui.TextUnformatted(item.Name);
        if (!string.IsNullOrWhiteSpace(item.Artist))
        {
            ImGui.SameLine();
            ImUi.TextMuted(item.Artist);
        }

        ImGui.SetCursorPos(end);
    }

    private void DrawQueueContextMenu(SongRequestAdminQueueItemResponse item, int index, int count)
    {
        ImGui.OpenPopupOnItemClick("##SongRequestRowMenu", ImGuiPopupFlags.MouseButtonRight);
        using var borderColor = ImRaii.PushColor(ImGuiCol.Border, Style.Components.TooltipBorderColor);
        using var popupBorder = ImRaii.PushStyle(ImGuiStyleVar.PopupBorderSize, 1f);
        using var popup = ImRaii.Popup("##SongRequestRowMenu");
        if (!popup)
            return;

        using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonInfoNormal)
                   .Push(ImGuiCol.ButtonHovered, Style.Components.ButtonInfoNormal)
                   .Push(ImGuiCol.ButtonActive, Style.Components.ButtonInfoNormal))
        {
            ImGui.Button($"({item.Position:000}) {item.Name}", new Vector2(ImGui.GetContentRegionAvail().X, 0));
        }

        ImGui.Separator();

        if (ImGui.MenuItem("Play next", false, index > 0))
            _requests.Queue.Move(item.RequestId, 0);
        if (ImGui.MenuItem("Move up", false, index > 0))
            _requests.Queue.Move(item.RequestId, index - 1);
        if (ImGui.MenuItem("Move down", false, index < count - 1))
            _requests.Queue.Move(item.RequestId, index + 1);
        if (ImGui.MenuItem("Move to bottom", false, index < count - 1))
            _requests.Queue.Move(item.RequestId, count - 1);
        ImGui.Separator();
        // Like the playlist context menu: picking "Remove" in the menu is the confirmation.
        if (ImGui.MenuItem("Remove"))
            _requests.Queue.Remove(item.RequestId);
    }

    private void DrawRowActions(SongRequestAdminQueueItemResponse item, int index, int count, string? loadBlocker)
    {
        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, ImGuiHelpers.ScaledVector2(2, 4));

        using (ImRaii.Disabled(_busy || loadBlocker != null))
        {
            if (ImUi.IconButtonStyled(FontAwesomeIcon.Play, ImUiTone.Success, "##play",
                    loadBlocker ?? "Load and start now (ensemble ready check when you lead the party, otherwise solo)"))
                LoadRequest(item, play: true);

            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.FileImport, "##load", loadBlocker ?? "Load only (then use Play or Ensemble)"))
                LoadRequest(item, play: false);
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(index == 0))
        {
            if (ImUi.IconButton(FontAwesomeIcon.AngleDoubleUp, "##next", "Play next"))
                _requests.Queue.Move(item.RequestId, 0);
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(index == count - 1))
        {
            if (ImUi.IconButton(FontAwesomeIcon.AngleDoubleDown, "##last", "Move to the end of the queue"))
                _requests.Queue.Move(item.RequestId, count - 1);
        }

        ImGui.SameLine();
        if (ImUi.IconButtonStyled(FontAwesomeIcon.Times, ImUiTone.Danger, "##remove", "Remove\n" + Language.common_tooltip_confirm) &&
            ImGui.GetIO().KeyCtrl)
        {
            _requests.Queue.Remove(item.RequestId);
        }
    }

    private void DrawSongCooldowns()
    {
        if (Options.SongCooldownMinutes <= 0)
            return;

        var cooldowns = _cooldowns;
        if (cooldowns.Count == 0)
            return;

        ImUi.TextMuted($"{cooldowns.Count} {(cooldowns.Count == 1 ? "song" : "songs")} in replay cooldown");
        if (ImGui.IsItemHovered())
        {
            using var tooltip = ImRaii.Tooltip();
            foreach (var (name, remaining) in cooldowns.Take(20))
                ImGui.TextUnformatted($"{FormatDuration((long)remaining.TotalMilliseconds)}  {name}");
            if (cooldowns.Count > 20)
                ImUi.TextMuted($"and {cooldowns.Count - 20} more");
        }
    }

    private static string FormatStartsIn(long ms)
    {
        if (ms <= 0)
            return "next";
        var time = TimeSpan.FromMilliseconds(ms);
        return time.TotalMinutes < 1 ? "< 1 min" : $"~{FormatDuration(ms)}";
    }

    private static string FormatAgo(string requestedAt)
    {
        if (!DateTime.TryParse(requestedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
            return "-";

        var ago = DateTime.UtcNow - at.ToUniversalTime();
        if (ago.TotalMinutes < 1)
            return "just now";
        if (ago.TotalHours < 1)
            return $"{(int)ago.TotalMinutes} min ago";
        return $"{(int)ago.TotalHours} h {ago.Minutes} min ago";
    }
}
