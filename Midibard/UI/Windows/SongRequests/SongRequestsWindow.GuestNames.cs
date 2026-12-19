using System.Collections.Generic;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.RemoteControl;

namespace MidiBard;

internal sealed partial class SongRequestsWindow
{
    // Fixed fake requester IDs, so the preview shows the same names until the lists change.
    private static readonly string[] GuestNamePreviewIds =
        ["preview-guest-0001", "preview-guest-0002", "preview-guest-0003", "preview-guest-0004"];

    private const int GuestWordsTextLength = GuestNameGenerator.MaxWords * (GuestNameGenerator.MaxWordLength + 2);

    // Edit buffers; null = read again from the options (first draw, after a commit or a reset).
    private string? _guestAdjectivesText;
    private string? _guestNounsText;

    // Names for people who did not type a nickname: "Adjective Noun #TAG", words from these lists.
    private void DrawGuestNames()
    {
        var options = Options;
        ImUi.TextMuted("People who don't type a nickname get a name like \"Sleepy Chocobo #A3F2\".");
        ImUi.TextMuted("The tag stays the same for the same browser and tells apart equal names.");
        ImGuiHelpers.ScaledDummy(0, 2);

        _guestAdjectivesText ??= JoinWords(options.GuestNameAdjectives, GuestNameGenerator.DefaultAdjectives);
        _guestNounsText ??= JoinWords(options.GuestNameNouns, GuestNameGenerator.DefaultNouns);

        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var columnWidth = (ImGui.GetContentRegionAvail().X - spacing) / 2;
        var boxSize = new Vector2(columnWidth, ImGui.GetTextLineHeight() * 8);

        using (ImRaii.Group())
        {
            ImGui.TextUnformatted("Adjectives (one per line)");
            ImGui.InputTextMultiline("##SongRequestsGuestAdjectives", ref _guestAdjectivesText, GuestWordsTextLength, boxSize);
            if (ImGui.IsItemDeactivatedAfterEdit())
                CommitGuestWords();
        }

        ImGui.SameLine();
        using (ImRaii.Group())
        {
            ImGui.TextUnformatted("Nouns (one per line)");
            ImGui.InputTextMultiline("##SongRequestsGuestNouns", ref _guestNounsText, GuestWordsTextLength, boxSize);
            if (ImGui.IsItemDeactivatedAfterEdit())
                CommitGuestWords();
        }

        var custom = options.GuestNameAdjectives != null || options.GuestNameNouns != null;
        using (ImRaii.Disabled(!custom))
        {
            if (ImUi.IconButton(FontAwesomeIcon.Undo, "##SongRequestsGuestNamesReset", "Reset both lists to the default words"))
            {
                _requests.UpdateOptions(o =>
                {
                    o.GuestNameAdjectives = null;
                    o.GuestNameNouns = null;
                });
                _guestAdjectivesText = null;
                _guestNounsText = null;
            }
        }

        ImUi.HelpMarker(
            $"Up to {GuestNameGenerator.MaxWords} words per list, {GuestNameGenerator.MaxWordLength} characters each. " +
            "An empty list uses the default words.\n" +
            "Changing the lists renames everyone who has no nickname; requests already in the queue keep their name.");

        ImGui.SameLine();
        ImGui.TextDisabled("Preview:");
        ImGui.SameLine();
        ImGui.TextWrapped(string.Join(", ", PreviewGuestNames(options)));
    }

    private void CommitGuestWords()
    {
        var adjectives = GuestNameGenerator.ParseWords(_guestAdjectivesText);
        var nouns = GuestNameGenerator.ParseWords(_guestNounsText);
        _requests.UpdateOptions(o =>
        {
            // The default list as typed is stored as "no custom list", so later default changes still apply.
            o.GuestNameAdjectives = SameWords(adjectives, GuestNameGenerator.DefaultAdjectives) ? null : adjectives;
            o.GuestNameNouns = SameWords(nouns, GuestNameGenerator.DefaultNouns) ? null : nouns;
        });
        _guestAdjectivesText = null;
        _guestNounsText = null;
    }

    private static IEnumerable<string> PreviewGuestNames(SongRequestOptions options)
    {
        foreach (var id in GuestNamePreviewIds)
            yield return SongRequestQueue.DefaultRequesterName(id, options);
    }

    private static string JoinWords(IReadOnlyList<string>? custom, IReadOnlyList<string> defaults)
        => string.Join("\n", custom is { Count: > 0 } ? custom : defaults);

    private static bool SameWords(IReadOnlyList<string>? words, IReadOnlyList<string> defaults)
    {
        if (words == null || words.Count != defaults.Count)
            return words == null;
        for (var i = 0; i < words.Count; i++)
        {
            if (words[i] != defaults[i])
                return false;
        }

        return true;
    }
}
