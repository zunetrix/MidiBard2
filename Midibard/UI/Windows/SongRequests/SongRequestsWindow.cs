using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

using MidiBard.RemoteControl;

namespace MidiBard;

/// <summary>
/// In-game management of the song request queue: status and playback toggles, the queue
/// (play, load, reorder, remove, clear) with start-time estimates, and its settings
/// (request limits, performance location).
/// Same operations as the controller's "Song requests" tab; songs are added from the
/// main window's playlist context menu.
/// </summary>
internal sealed partial class SongRequestsWindow : ThemedWindow
{
    // The state is rebuilt when the queue or playback changes, and at least this often (estimates, cooldowns).
    private const long RefreshIntervalMs = 5000;

    private readonly Configuration _config;
    private readonly SongRequestService _requests;
    private readonly RemoteControlService _remote;
    private readonly WindowManager _windows;

    private readonly MessageBanner _message = new();

    private SongRequestAdminStateResponse? _state;
    private long _stateVersion = -1;
    private readonly Stopwatch _sinceRefresh = new();
    private string? _loadBlocker;
    private IReadOnlyList<SongCooldownInfo> _cooldowns = Array.Empty<SongCooldownInfo>();
    private DateTime _cooldownsReadAt = DateTime.UtcNow;

    // A load/play is running: the row buttons wait for it.
    private bool _busy;

    public SongRequestsWindow(Configuration config, SongRequestService requests, RemoteControlService remote, WindowManager windows)
        : base($"{Plugin.Name} Song Requests###SongRequestsWindow")
    {
        _config = config;
        _requests = requests;
        _remote = remote;
        _windows = windows;
        PanelWindowState.AddDockBackButton(this, config, PanelWindowState.Requests);
        Size = ImGuiHelpers.ScaledVector2(620, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void PreDraw()
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = ImGuiHelpers.ScaledVector2(420, 300),
        };
        base.PreDraw();
    }

    public override void OnOpen()
    {
        base.OnOpen();
        _stateVersion = -1;
        // opened here (menu, notice, /midibard requests): the view stays in this window until docked back
        _config.SetDetached(PanelWindowState.Requests, true);
    }

    private SongRequestOptions Options => _config.SongRequests ??= new SongRequestOptions();

    public override void Draw() => DrawContent();

    /// <summary>The window's content, also drawn by the main window's Requests view while docked there.</summary>
    internal void DrawContent()
    {
        RefreshState();
        var state = _state;
        if (state == null)
            return;

        DrawRestoredNotice(state);
        DrawStatus(state);
        _message.Draw();
        ImGuiHelpers.ScaledDummy(0, 2);

        using (var tabBar = ImRaii.TabBar("##SongRequestsTabs"))
        {
            if (tabBar)
            {
                var queueLabel = state.Queue.Count > 0 ? $"Queue ({state.Queue.Count})" : "Queue";
                using (var queueTab = ImRaii.TabItem(queueLabel + "###SongRequestsQueueTab"))
                {
                    if (queueTab)
                    {
                        ImGuiHelpers.ScaledDummy(0, 2);
                        DrawQueueTab(state);
                    }
                }

                var cooldownsLabel = _cooldowns.Count > 0 ? $"Cooldowns ({_cooldowns.Count})" : "Cooldowns";
                using (var cooldownsTab = ImRaii.TabItem(cooldownsLabel + "###SongRequestsCooldownsTab"))
                {
                    if (cooldownsTab)
                    {
                        ImGuiHelpers.ScaledDummy(0, 2);
                        DrawCooldownsTab();
                    }
                }

                using (var settingsTab = ImRaii.TabItem("Settings###SongRequestsSettingsTab"))
                {
                    if (settingsTab)
                    {
                        ImGuiHelpers.ScaledDummy(0, 2);
                        DrawSettingsTab();
                    }
                }
            }
        }
    }

    private void RefreshState()
    {
        if (_state != null &&
            _stateVersion == _requests.Queue.Version &&
            _sinceRefresh.ElapsedMilliseconds < RefreshIntervalMs)
        {
            return;
        }

        try
        {
            _state = _requests.GetManagementState();
            // Building the state can drop requests whose song left the playlist; read the version after it.
            _stateVersion = _requests.Queue.Version;
            // Refreshed with the state, not every frame: playback events bump the queue version too,
            // so Play/Load become available as soon as the song stops.
            _loadBlocker = _remote.SongRequestLoadBlocker();
            _cooldowns = Options.SongCooldownMinutes > 0
                ? _requests.ActiveSongCooldowns()
                : Array.Empty<SongCooldownInfo>();
            _cooldownsReadAt = DateTime.UtcNow;
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[SongRequests] Could not read the request queue.");
        }

        _sinceRefresh.Restart();
    }

    // Status line, open/pause, playback toggles and totals
    private void DrawStatus(SongRequestAdminStateResponse state)
    {
        var options = Options;
        var serverOn = _config.RemoteControlEnabled;

        // Badge: OPEN green, PAUSED yellow, OFF red. The text adds the detail.
        var (badge, badgeTone) = !options.Enabled
            ? ("OFF", ImUiTone.Danger)
            : !options.AcceptingRequests
                ? ("PAUSED", ImUiTone.Warning)
                : ("OPEN", ImUiTone.Success);

        // A Remote Control server that is off shows on the settings shortcut below (color and tooltip).
        var text = !options.Enabled
            ? "Requests are off"
            : !options.AcceptingRequests
                ? "People can browse but not add songs"
                : $"Taking requests from {state.PlaylistName ?? "the active playlist"}";

        ImGui.AlignTextToFramePadding();
        ImUi.StatusBadge(badge, badgeTone);
        if (options.Enabled && options.QueuePaused)
        {
            ImGui.SameLine();
            ImUi.StatusBadge("QUEUE PAUSED", ImUiTone.Warning);
        }

        ImGui.SameLine();
        ImUi.TextMuted(text);

        // Shortcut to the Remote Control settings (server, tunnel, URLs); highlighted while the server is off.
        var settingsWidth = ImUi.GetIconButtonWidth(FontAwesomeIcon.Wifi);
        ImGui.SameLine(ImGui.GetContentRegionMax().X - settingsWidth);
        if (ImUi.IconButton(FontAwesomeIcon.Wifi, "##SongRequestsRemoteSettings",
                serverOn
                    ? "Remote Control settings (server, tunnel, request page URLs)"
                    : "The Remote Control server is off: the request page can't be reached.\nOpen the Remote Control settings to turn it on.",
                serverOn ? null : ImUi.ToneColor(ImUiTone.Warning)))
        {
            _windows.Get<SettingsWindow>().OpenPage(SettingsWindow.RemoteControlPage);
        }

        if (ImUi.ButtonStyled(options.Enabled ? "Turn off" : "Open requests",
                options.Enabled ? ImUiTone.Default : ImUiTone.Primary))
        {
            var enable = !options.Enabled;
            _requests.UpdateOptions(o => o.Enabled = enable);
        }

        if (options.Enabled)
        {
            ImGui.SameLine();
            if (ImUi.ButtonStyled(options.AcceptingRequests ? "Pause requests" : "Resume requests"))
            {
                var accepting = !options.AcceptingRequests;
                _requests.UpdateOptions(o => o.AcceptingRequests = accepting);
            }

            ImUi.ToolTip("Paused requests: the page stays online but nobody can add songs. The queue keeps playing.");

            ImGui.SameLine();
            if (ImUi.ButtonStyled(options.QueuePaused ? "Resume queue" : "Pause queue",
                    options.QueuePaused ? ImUiTone.Warning : ImUiTone.Default))
            {
                var paused = !options.QueuePaused;
                _requests.UpdateOptions(o => o.QueuePaused = paused);
            }

            ImUi.ToolTip(options.QueuePaused
                ? "The queue is paused: requests are kept but nothing plays on its own.\n" +
                  "Resume to let the queue play by itself again."
                : "Pause the queue to play requests by hand. The current song finishes normally.");
            ImUi.HelpMarker(QueuePauseHelp);
        }
    }

    internal const string QueuePauseHelp =
        "Queue running: a request starts on its own when nothing is playing and plays after the current song,\n" +
        "in every play mode (even Single). Next also takes the next request.\n\n" +
        "Queue paused: nothing starts on its own. After a song the play mode decides (or playback stops with\n" +
        "\"Play only requests\"), and Next follows the playlist. Play songs outside the queue, or load a request\n" +
        "by hand with its play button in the queue.\n\n" +
        "New requests are still accepted while paused. The public page shows no pause, it only hides the start times.\n" +
        "In an ensemble the play mode applies only with ensemble play mode on; otherwise the song plays once.";

    private void DrawRequestsOnlyCheckbox(string id)
    {
        var requestsOnly = Options.RequestsOnly;
        if (ImGui.Checkbox($"Play only requests##{id}", ref requestsOnly))
            _requests.UpdateOptions(o => o.RequestsOnly = requestsOnly);
        ImUi.ToolTip(RequestsOnlyHelp);
    }

    private const string RequestsOnlyHelp = "When the queue is empty or paused, stop after each song instead of continuing the playlist.";

    // A queue restored from the last session: it stays on hold until the performer keeps it or starts a new one.
    private void DrawRestoredNotice(SongRequestAdminStateResponse state)
    {
        if (state.Restored is not { } restored)
            return;

        var savedAt = DateTime.TryParse(restored.SavedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
            ? at.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
            : restored.SavedAt;

        // Short lines: the window (or the main window's Requests view) can be narrow.
        ImUi.TextIcon(FontAwesomeIcon.History, ImUi.ToneColor(ImUiTone.Warning));
        ImGui.SameLine();
        ImGui.TextColored(ImUi.ToneColor(ImUiTone.Warning),
            $"Queue restored: {restored.Count} {(restored.Count == 1 ? "request" : "requests")}");
        ImUi.ToolTip("Requests from the last session. They wait until you continue this queue or start a new one.");
        ImUi.TextMuted($"Saved {savedAt}. On hold until you choose:");

        if (ImUi.ButtonStyled("Continue this queue", ImUiTone.Primary))
            _requests.KeepRestoredQueue();
        ImUi.ToolTip("Keep the restored requests. They play again, unless you paused the queue.");

        ImGui.SameLine();
        if (ImUi.ButtonStyled("Start a new queue"))
            _requests.StartNewQueue();
        ImUi.ToolTip("Drop the restored requests, votes and cooldowns and start from zero.");

        ImGui.Separator();
        ImGuiHelpers.ScaledDummy(0, 2);
    }

    // Load (and optionally start) one request through the same path as the controller.
    private void LoadRequest(SongRequestAdminQueueItemResponse item, bool play)
    {
        _busy = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _remote.LoadSongRequestAsync(new SongRequestLoadRequest(item.RequestId, play));
                var started = result.Started switch
                {
                    "ensemble" => " Ensemble ready check started.",
                    "solo" => " Playing solo.",
                    _ => string.Empty,
                };
                _message.ShowSuccess($"Loaded \"{item.Name}\".{started}");
            }
            catch (RemoteControlException e)
            {
                _message.ShowError(e.Message);
            }
            catch (Exception e)
            {
                DalamudApi.PluginLog.Error(e, "[SongRequests] Could not load the request.");
                _message.ShowError("Could not load the request. See the log for details.");
            }
            finally
            {
                _busy = false;
                _stateVersion = -1;
            }
        });
    }

    private static string FormatDuration(long ms) => ImUi.FormatPlaybackTime(TimeSpan.FromMilliseconds(Math.Max(0, ms)));
}
