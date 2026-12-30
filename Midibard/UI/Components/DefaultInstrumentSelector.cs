using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Ipc;
using MidiBard.Resources;
using MidiBard.Util;

namespace MidiBard;

/// <summary>
/// The default instrument (for tracks whose name names none) and its Force option, as setting rows.
/// </summary>
internal static class DefaultInstrumentSelector
{
    /// <summary>Draws the combo row and the Force row. Changes are synced to the other clients.</summary>
    public static void Draw(Configuration config, IpcProvider ipc)
    {
        using (ImUi.SettingRow(Language.setting_perf_default_instrument, Language.setting_perf_default_instrument_tooltip))
        {
            if (DrawCombo(ref config.DefaultInstrumentId))
                ipc.SyncAllSettings();
        }

        using (ImUi.SettingDependents(config.DefaultInstrumentId != 0))
        {
            if (ImUi.SettingToggle(Language.setting_perf_force_default_instrument, ref config.ForceDefaultInstrument, Language.setting_perf_force_default_instrument_tooltip))
                ipc.SyncAllSettings();
        }
    }

    /// <summary>The instrument name as shown here: "None" for 0, no colon in the guitar names.</summary>
    public static string GetName(uint instrumentId)
    {
        var instruments = InstrumentHelper.Instruments;
        if (instrumentId == 0 || instruments == null || instrumentId >= instruments.Length) return Language.common_label_none;
        return instruments[instrumentId].TrackName;
    }

    private static bool DrawCombo(ref uint instrumentId)
    {
        using var combo = ImRaii.Combo("##DefaultInstrumentCombo", GetName(instrumentId), ImGuiComboFlags.HeightLarge);
        if (!combo) return false;

        var changed = false;
        var instruments = InstrumentHelper.Instruments;
        var iconSize = new System.Numerics.Vector2(ImGui.GetTextLineHeightWithSpacing());
        for (uint i = 0; i < instruments.Length; i++)
        {
            using var id = ImRaii.PushId((int)i);
            var selected = instrumentId == i;

            // the selectable spans the row, the icon is drawn over it
            var start = ImGui.GetCursorPos();
            if (ImGui.Selectable($"##instrument", selected, ImGuiSelectableFlags.None, new System.Numerics.Vector2(0, iconSize.Y)))
            {
                instrumentId = i;
                changed = true;
            }
            if (selected && ImGui.IsWindowAppearing())
                ImGui.SetScrollHereY();

            ImGui.SetCursorPos(start);
            if (i == 0) ImGui.Dummy(iconSize);
            else DalamudApi.TextureProvider.DrawIcon(instruments[i].IconId, iconSize);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(GetName(i));
        }

        return changed;
    }
}
