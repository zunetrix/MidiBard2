using System;
using System.Collections.Generic;
using System.Linq;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

using MidiBard.Playlist;
using MidiBard.Resources;

using ZuneCommon.Ui;

namespace MidiBard;

/// <summary>
/// Tags column filter of the song tables: a multi-select combo of the tags, with a clear button while any is
/// checked. A song matches when it has every checked tag.
/// </summary>
internal static class TagFilterCombo
{
    /// <summary>Draws the filter; returns true when the checked tags changed.</summary>
    public static bool Draw(string id, IReadOnlyList<string> availableTags, HashSet<string> filter)
    {
        // checked tags that are no longer in the list stay visible, so they can be unchecked
        var tags = availableTags.Concat(filter.Where(t => !availableTags.Contains(t, StringComparer.OrdinalIgnoreCase))).ToList();
        var options = tags.Select(tag => new ImUi.MultiComboOption(tag, filter.Contains(tag))).ToList();

        var clearWidth = filter.Count > 0 ? ImUi.GetIconButtonWidth(FontAwesomeIcon.Times) + ImGui.GetStyle().ItemSpacing.X : 0;
        // a width of 0 draws a zero-width frame, not the default width: fill the cell when there is no clear button
        ImGui.SetNextItemWidth(clearWidth > 0 ? -clearWidth : -1);
        var changed = false;
        foreach (var index in ImUi.MultiSearchCombo(id, options, Language.common_input_hint_filter,
                     maxVisible: 10, showAll: false, showUncheckAll: true, uncheckAllLabel: Language.tracklist_uncheck_all))
        {
            if (options[index].Checked) filter.Remove(tags[index]);
            else filter.Add(tags[index]);
            changed = true;
        }

        if (filter.Count > 0)
        {
            ImGui.SameLine();
            if (ImUi.IconButtonStyled(FontAwesomeIcon.Times, ImUiTone.Danger, $"{id}Clear", Language.common_tooltip_clear_filter))
            {
                filter.Clear();
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>True when <paramref name="filter"/> is empty or the song has every tag in it.</summary>
    public static bool Matches(Song song, HashSet<string> filter) =>
        filter.Count == 0 ||
        filter.All(tag => song.Tags.Any(t => string.Equals(t.Name, tag, StringComparison.OrdinalIgnoreCase)));

    public static HashSet<string> NewFilter() => new(StringComparer.OrdinalIgnoreCase);
}
