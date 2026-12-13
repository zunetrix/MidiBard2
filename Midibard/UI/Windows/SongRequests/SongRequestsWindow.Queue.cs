using System;
using System.Globalization;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.RemoteControl;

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
                ? "No pending requests. \nShare the request page, or right-click a playlist song > Add to request queue."
                : "Requests are off. Open them to let people request songs from the active playlist.");
        }
        else
        {
            DrawQueueTable(state);
        }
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

        DrawQueueOrderControls();

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{queue.Count} in queue");
        ImGui.SameLine();
        ImUi.TextMuted($"· {FormatDuration(totalMs)} queued · {people} {(people == 1 ? "person" : "people")}");

        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var clearWidth = ImUi.GetIconButtonWidth(FontAwesomeIcon.TrashAlt);
        var newWidth = ImUi.GetIconButtonWidth(FontAwesomeIcon.Redo);
        ImGui.SameLine(ImGui.GetContentRegionMax().X - clearWidth - newWidth - spacing);
        if (ImUi.GuardIconButton(FontAwesomeIcon.Redo, "##SongRequestsNewQueue",
                tooltip: "Start a new queue: drop the pending requests, votes and every song and requester cooldown.\nBans and settings stay.",
                tone: ImUiTone.Danger))
        {
            _requests.StartNewQueue();
            _message.ShowSuccess("Started a new request queue.");
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(queue.Count == 0))
        {
            if (ImUi.GuardIconButton(FontAwesomeIcon.TrashAlt, "##SongRequestsClearAll", tooltip: "Remove every pending request", tone: ImUiTone.Danger))
            {
                _requests.Queue.Clear();
            }
        }
    }

    private static readonly string[] QueueOrderLabels = { "Arrival", "Fair (one per person)", "Random" };

    private static readonly string[] QueueOrderTooltips =
    {
        "First come, first served.",
        "One song per person per round: someone with five requests does not hold up everyone else.\nThe rest of their songs come after everyone had one.",
        "The next request is drawn at random.",
    };

    // Queue order and voting: switched any time; a new order rearranges the pending requests.
    private void DrawQueueOrderControls()
    {
        var options = Options;

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Order");
        ImGui.SameLine();
        var order = options.QueueOrder;
        ImGui.SetNextItemWidth(170 * ImGuiHelpers.GlobalScale);
        if (ImUi.EnumCombo("##SongRequestsQueueOrder", ref order, toolTips: QueueOrderTooltips, labelsOverride: QueueOrderLabels))
            _requests.UpdateOptions(o => o.QueueOrder = order);
        ImUi.ToolTip(QueueOrderTooltips[(int)options.QueueOrder] +
                     "\n\nChanging the order rearranges the pending requests (Arrival and Random: request order).");

        if (options.QueueOrder != SongRequestQueueOrder.Random)
        {
            ImGui.SameLine();
            if (ImUi.IconButton(FontAwesomeIcon.Random, "##SongRequestsRebalance",
                    "Rearrange now: one song per person per round (pinned songs stay on top)."))
            {
                _requests.Queue.RebalanceFairly();
            }
        }

        ImGui.SameLine();
        ImGui.TextDisabled("|");
        ImGui.SameLine();
        var voting = options.AllowVoting;
        if (ImGui.Checkbox("Voting##SongRequestsVoting", ref voting))
            _requests.UpdateOptions(o => o.AllowVoting = voting);
        ImUi.ToolTip(
            $"People vote for the request that plays next (one vote each). The most voted request with at least {options.VotesToPlayNext} votes goes first;\n" +
            "votes reset when a request starts. Songs you pin (Play next) still go before it. The vote threshold is in Settings.");
    }

    private void DrawQueueTable(SongRequestAdminStateResponse state)
    {
        var queue = state.Queue;
        var loadBlocker = _loadBlocker;

        var height = ImGui.GetContentRegionAvail().Y;
        var voting = Options.AllowVoting;
        using var table = ImRaii.Table("##SongRequestsQueue", voting ? 7 : 6,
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
        if (voting)
            ImGui.TableSetupColumn("Votes", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("Starts", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("##actions", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableHeadersRow();

        for (var index = 0; index < queue.Count; index++)
        {
            var item = queue[index];
            using var id = ImRaii.PushId((int)item.RequestId);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (item.Pinned)
            {
                ImUi.TextIcon(FontAwesomeIcon.Thumbtack, ImUi.ToneColor(ImUiTone.Info));
                ImUi.ToolTip("Pinned: plays next, before votes and the queue order.");
            }
            else
            {
                ImGui.TextUnformatted($"{item.Position:000}");
            }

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

            if (voting)
            {
                ImGui.TableNextColumn();
                if (item.Votes > 0)
                    ImGui.TextUnformatted(item.Votes.ToString(CultureInfo.InvariantCulture));
                else
                    ImUi.TextMuted("-");
            }

            ImGui.TableNextColumn();
            if (_requests.IsQueueOnHold)
                ImUi.TextMuted(Options.QueuePaused ? "paused" : "on hold");
            else if (Options.QueueOrder == SongRequestQueueOrder.Random && !item.Pinned)
                ImUi.TextMuted("random");
            else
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
                     "\n\n(Drag to reorder - right click for more options)" +
                     (item.Votes > 0 ? $"\n{item.Votes} {(item.Votes == 1 ? "vote" : "votes")}" : string.Empty));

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
        using var popup = ImUi.ContextMenu("##SongRequestRowMenu");
        if (!popup)
            return;

        using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonInfoNormal)
                   .Push(ImGuiCol.ButtonHovered, Style.Components.ButtonInfoNormal)
                   .Push(ImGuiCol.ButtonActive, Style.Components.ButtonInfoNormal))
        {
            ImGui.Button($"({item.Position:000}) {item.Name}", new Vector2(ImGui.GetContentRegionAvail().X, 0));
        }

        ImGui.Separator();

        if (ImGui.MenuItem("Play next (pin)", false, !item.Pinned))
            _requests.Queue.PinToTop(item.RequestId);
        if (item.Pinned && ImGui.MenuItem("Unpin"))
            _requests.Queue.Move(item.RequestId, Math.Max(index, 1));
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

        var inGame = item.ClientAddress == SongRequestQueue.PerformerAddress;
        bool ban;
        using (ImRaii.Disabled(inGame))
            ban = ImUi.GuardMenuItem($"Ban {item.RequestedBy}", inGame ? null
                : "Blocks new requests from this browser and address (the page still opens).\nUnban in Settings > Remote Control > Connected Clients.");
        if (ban)
        {
            var removed = _requests.BanRequester(item.RequestId);
            if (removed != null)
                _message.ShowSuccess($"Banned {item.RequestedBy}: {removed} pending {(removed == 1 ? "request" : "requests")} removed.");
        }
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
        using (ImRaii.Disabled(item.Pinned))
        {
            if (ImUi.IconButton(FontAwesomeIcon.AngleDoubleUp, "##next", "Play next (pinned: before votes and the queue order)"))
                _requests.Queue.PinToTop(item.RequestId);
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(index == count - 1))
        {
            if (ImUi.IconButton(FontAwesomeIcon.AngleDoubleDown, "##last", "Move to the end of the queue"))
                _requests.Queue.Move(item.RequestId, count - 1);
        }

        ImGui.SameLine();
        if (ImUi.GuardIconButton(FontAwesomeIcon.Times, "##remove", tooltip: "Remove", tone: ImUiTone.Danger))
        {
            _requests.Queue.Remove(item.RequestId);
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
