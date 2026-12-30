using System;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.RemoteControl;

namespace MidiBard;

internal sealed partial class SongRequestsWindow
{
    // Settings tab: request limits, then the performance location and iframe embedding of the public page.
    private void DrawSettingsTab()
    {
        using (ImUi.Card("Playback", FontAwesomeIcon.Play))
            DrawPlaybackSettings();

        ImGuiHelpers.ScaledDummy(0, 2);

        using (ImUi.Card("Request limits", FontAwesomeIcon.SlidersH))
            DrawRequestLimits();

        ImGuiHelpers.ScaledDummy(0, 2);

        using (var location = ImUi.CollapsibleCard("Performance location###SongRequestsLocationCard", FontAwesomeIcon.MapMarkerAlt,
                   defaultOpen: false))
        {
            if (location.Open)
                DrawPerformanceLocation(_config);
        }

        ImGuiHelpers.ScaledDummy(0, 2);

        using (var guestNames = ImUi.CollapsibleCard("Guest names###SongRequestsGuestNamesCard", FontAwesomeIcon.UserTag,
                   defaultOpen: false))
        {
            if (guestNames.Open)
                DrawGuestNames();
        }

        ImGuiHelpers.ScaledDummy(0, 2);

        using (var embed = ImUi.CollapsibleCard("Embed on other sites###SongRequestsEmbedCard", FontAwesomeIcon.Code,
                   defaultOpen: false))
        {
            if (embed.Open)
                DrawEmbedOrigins();
        }
    }

    // How requests play: requests-only and the queue pause (same switches as the window header).
    private void DrawPlaybackSettings()
    {
        var options = Options;
        using (ImRaii.Disabled(!options.Enabled))
        {
            var requestsOnly = options.RequestsOnly;
            if (ImUi.SettingToggle("Play only requests", ref requestsOnly, RequestsOnlyHelp))
                _requests.UpdateOptions(o => o.RequestsOnly = requestsOnly);

            var paused = options.QueuePaused;
            if (ImUi.SettingToggle("Pause the queue (play requests by hand)", ref paused, QueuePauseHelp))
                _requests.UpdateOptions(o => o.QueuePaused = paused);
        }
    }

    // Limits for the public page; same fields and ranges as the controller's "Song requests" tab
    // (SongRequestOptions.Normalized clamps them again). Requests added in game ignore them.
    private void DrawRequestLimits()
    {
        var options = Options;
        ImUi.TextMuted("Songs you add in game ignore these limits.");
        ImGuiHelpers.ScaledDummy(0, 2);

        IntRule("Requests per person", "Pending requests one browser can hold.",
            options.MaxPendingPerRequester, 1, 50, DefaultOptions.MaxPendingPerRequester, (o, v) => o.MaxPendingPerRequester = v);

        IntRule("Requests per network", "Pending requests one IP address can hold. 0 = no limit.",
            options.MaxPendingPerAddress, 0, 200, DefaultOptions.MaxPendingPerAddress, (o, v) => o.MaxPendingPerAddress = v);

        IntRule("Queue size", "Total pending requests.",
            options.MaxQueueSize, 1, 500, DefaultOptions.MaxQueueSize, (o, v) => o.MaxQueueSize = v);

        IntRule("Wait between requests (s)", "How long one person waits before the next request. 0 = no wait.",
            options.RequestCooldownSeconds, 0, 3600, DefaultOptions.RequestCooldownSeconds, (o, v) => o.RequestCooldownSeconds = v);

        IntRule("Replay cooldown (min)", "A song that just played can't be requested again for this long. 0 = off.",
            options.SongCooldownMinutes, 0, 24 * 60, DefaultOptions.SongCooldownMinutes, (o, v) => o.SongCooldownMinutes = v);

        var maxMinutes = options.MaxSongDurationSeconds / 60f;
        if (ImUi.SettingFloat("Longest song (min)", ref maxMinutes, 0f, 360f, DefaultOptions.MaxSongDurationSeconds / 60f, 0.5f, "%.1f",
                "Songs longer than this can't be requested. 0 = no limit."))
        {
            var seconds = (int)Math.Round(maxMinutes * 60f);
            _requests.UpdateOptions(o => o.MaxSongDurationSeconds = seconds);
        }

        var allowCancel = options.AllowCancelOwnRequests;
        if (ImUi.SettingToggle("Let people cancel their own requests", ref allowCancel))
            _requests.UpdateOptions(o => o.AllowCancelOwnRequests = allowCancel);

        var allowReorder = options.AllowReorderOwnRequests;
        if (ImUi.SettingToggle("Let people reorder their own requests", ref allowReorder,
                "They choose which of their songs comes first, only among their own places in the queue: nobody passes anyone else."))
            _requests.UpdateOptions(o => o.AllowReorderOwnRequests = allowReorder);

        var voting = options.AllowVoting;
        if (ImUi.SettingToggle("Let people vote for the next request", ref voting,
                "One vote per person. The most voted request goes first once it has enough votes; votes reset when a request starts."))
            _requests.UpdateOptions(o => o.AllowVoting = voting);

        using (ImUi.SettingDependents(voting))
        {
            IntRule("Votes to play next", "Votes a request needs before it jumps ahead of the queue order.",
                options.VotesToPlayNext, 2, 50, DefaultOptions.VotesToPlayNext, (o, v) => o.VotesToPlayNext = v);
        }
    }

    private static readonly SongRequestOptions DefaultOptions = new();

    private void IntRule(string label, string help, int value, int min, int max, int defaultValue, Action<SongRequestOptions, int> apply)
    {
        if (ImUi.SettingInt(label, ref value, min, max, defaultValue, help: help))
            _requests.UpdateOptions(o => apply(o, value));
    }
}
