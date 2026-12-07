using Dalamud.Bindings.ImGui;

using MidiBard.RemoteControl;

namespace MidiBard;

internal sealed partial class SongRequestsWindow
{
    // Sites allowed to show the public /request page inside an iframe (CSP frame-ancestors).
    private void DrawEmbedOrigins()
    {
        var cfg = _config;
        ImUi.TextMuted("Sites that may show the request page inside an iframe.");
        ImUi.HelpMarker(
            "Sites that may show the public /request page inside an iframe, e.g. https://example.com\n" +
            "Separate several sites with spaces or commas. Leave empty to block every iframe.\n" +
            "Only the /request page is affected: the controller and token pages can never be embedded.\n" +
            "https only (http is accepted for localhost). A wildcard such as https://*.example.com lets\n" +
            "every site under that domain embed the page - prefer the exact address.");

        var origins = cfg.SongRequestEmbedOrigins ?? string.Empty;
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (ImGui.InputTextWithHint("##SongRequestEmbedOrigins", "https://example.com", ref origins, 1024))
            cfg.SongRequestEmbedOrigins = origins;
        if (ImGui.IsItemDeactivatedAfterEdit())
            cfg.SaveInBackground();

        if (string.IsNullOrWhiteSpace(cfg.SongRequestEmbedOrigins))
            return;

        // Show what is actually sent, so typos and rejected entries are visible.
        var policy = FrameAncestorsPolicy.Build(cfg.SongRequestEmbedOrigins);
        if (policy == FrameAncestorsPolicy.None)
            ImGui.TextColored(Style.Colors.Red, "No valid site - iframes stay blocked.");
        else
            ImGui.TextDisabled("frame-ancestors " + policy);
    }
}
