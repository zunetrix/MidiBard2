using System.Linq;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.RemoteControl;
using MidiBard.Util;

namespace MidiBard;

internal sealed partial class SongRequestsWindow
{
    private static readonly string LocationTokensHelp =
        "Build the location text from where your character is.\n" +
        "Tokens are replaced when you press the location button:\n\n" +
        string.Join("\n", GameLocation.Tokens.Select(t => $"{t.Token,-22} {t.Description}")) +
        "\n\nEmpty tokens are dropped together with leftover separators and empty ( ).\n" +
        "Default: " + GameLocation.DefaultTemplate;

    // Where the performance happens: free text shown on the public page, filled on demand from the game.
    private void DrawPerformanceLocation(Configuration cfg)
    {
        var options = cfg.SongRequests ??= new SongRequestOptions();
        var loggedIn = DalamudApi.ObjectTable.LocalPlayer != null;

        ImUi.TextMuted("Tells viewers where to come and watch.");

        var show = _requests.ShowLocationOnPage;
        if (ImUi.SettingToggle("Show on the request page", ref show,
                "Not saved: it turns off when the plugin reloads (game restart included), " +
                "so a location from an earlier performance is never shown by mistake. The text below is kept."))
            _requests.SetShowLocationOnPage(show);

        var location = options.PerformanceLocation ?? string.Empty;
        if (ImUi.SettingTextWide("Location", ref location, SongRequestOptions.MaxLocationLength, "e.g. Gilgamesh · Mist, Ward 5, Plot 12",
                action: new ImUiSettingAction(FontAwesomeIcon.MapMarkerAlt,
                    loggedIn ? "Fill with your current location (uses the format below)" : "Log in to read your location",
                    () => FillLocation(cfg), Enabled: loggedIn)))
        {
            options.PerformanceLocation = location;
            _locationEdited = true;
        }
        if (_locationEdited && !ImUi.SettingFieldActive)
        {
            _locationEdited = false;
            CommitLocationOptions(cfg);
        }

        DrawLocationTemplate(cfg, loggedIn);
    }

    // saved once the edit of the field is done
    private bool _locationEdited;
    private bool _locationTemplateEdited;

    private void FillLocation(Configuration cfg)
    {
        if (GameLocationReader.GetCurrent() is not { } current || cfg.SongRequests is not { } options)
            return;
        options.PerformanceLocation = current.Format(options.LocationTemplate);
        CommitLocationOptions(cfg);
    }

    private void DrawLocationTemplate(Configuration cfg, bool loggedIn)
    {
        // read here: the row above may have replaced the options object
        var options = cfg.SongRequests!;
        var template = options.LocationTemplate;

        if (ImUi.SettingTextWide("Location format", ref template, SongRequestOptions.MaxLocationTemplateLength, GameLocation.DefaultTemplate,
                LocationTokensHelp,
                new ImUiSettingAction(FontAwesomeIcon.Undo, "Reset to the default format", () =>
                {
                    options.LocationTemplate = GameLocation.DefaultTemplate;
                    _locationTemplateEdited = true;
                }, Enabled: options.LocationTemplate != GameLocation.DefaultTemplate)))
        {
            options.LocationTemplate = template;
            _locationTemplateEdited = true;
        }
        if (_locationTemplateEdited && !ImUi.SettingFieldActive)
        {
            _locationTemplateEdited = false;
            CommitLocationOptions(cfg);
            options = cfg.SongRequests!;
        }

        // Live preview with the current location, so the format can be tuned before filling the field.
        var preview = loggedIn ? GameLocationReader.GetCurrent()?.Format(options.LocationTemplate) : null;
        ImGui.TextDisabled("Preview:");
        ImGui.SameLine();
        if (preview != null)
            ImGui.TextWrapped(preview);
        else
            ImGui.TextDisabled("log in to preview");
    }

    // Location edits only change text shown on the page: normalize, save and refresh the page, no auto-start.
    private void CommitLocationOptions(Configuration cfg)
    {
        cfg.SongRequests = (cfg.SongRequests ?? new SongRequestOptions()).Normalized();
        _config.SaveInBackground();
        _requests.Queue.NotifyChanged();
    }
}
