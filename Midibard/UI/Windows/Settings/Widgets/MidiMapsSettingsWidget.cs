using System;
using System.Collections.Generic;
using System.Linq;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Control;
using MidiBard.Control.MidiControl.Editing;
using MidiBard.Ipc;
using MidiBard.Util;

namespace MidiBard;

internal sealed class MidiMapsSettingsWidget : Widget
{
    private const string MapsOverviewHelp =
        "These settings tell MIDI editor operations how to recognize instruments and drum notes. Changing a map does not edit the current MIDI by itself. The maps are used by Map Instruments, Prepare for Playback, and drumkit split/transpose operations. Track names are recognized like playback does, with your own names from Settings > Performance > Track names.";

    private const string InstrumentMapHelp =
        "Choose which GM Program Change values should resolve to each Midibard track name. Used by Map Instruments and Prepare for Playback when Name source is Game instrument map. Source track names are read like playback reads them; add your own names in Settings > Performance > Track names.";

    private const string InstrumentTargetHelp =
        "The Midibard-supported track name that map operations write when this row matches. This target is fixed here.";

    private const string InstrumentOrderHelp =
        "Controls priority when more than one map could match. Earlier targets win.";

    private const string DrumkitSourceMapHelp =
        "Choose which source drum notes belong to each generated FFXIV drum track. Used by Map Instruments for drum-track naming and by drumkit split operations.";

    private const string DrumTargetHelp =
        "The generated Midibard drum track name for notes in this row.";

    private const string DrumTransposeMapHelp =
        "Choose what note each source drum note becomes after drumkit split/transpose operations. Notes not changed by the preset are shown as unchanged.";

    private const string DrumTransposePresetHelp =
        "Select the drum transpose preset to edit. Reset buttons restore BardForge-compatible defaults.";

    private static readonly MidiForgeDrumTransposePreset[] DrumTransposePresets =
        Enum.GetValues<MidiForgeDrumTransposePreset>();

    private static readonly string[] DrumTransposePresetLabels = DrumTransposePresets
        .Select(preset => preset switch
        {
            MidiForgeDrumTransposePreset.BardForge2 => "BardForge 2",
            MidiForgeDrumTransposePreset.MogAmp => "MogAmp",
            _ => "BardForge Default",
        })
        .ToArray();

    private int transposePresetIndex;

    private Configuration Config { get; }
    private IpcProvider IpcProvider { get; }

    public MidiMapsSettingsWidget(Configuration config, IpcProvider ipcProvider)
    {
        Config = config;
        IpcProvider = ipcProvider;
    }

    public override void Draw()
    {
        var maps = Config.MidiForgeMaps;
        MidiForgeMapDefaults.Normalize(maps);

        DrawActions(maps);
        ImGui.Spacing();

        if (!ImGui.BeginTabBar("##MidiMapsTabs"))
            return;

        if (ImGui.BeginTabItem("Instrument Map"))
        {
            DrawInstrumentMap(maps);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("Drumkit Source Map"))
        {
            DrawDrumkitSourceMap(maps);
            ImGui.EndTabItem();
        }

        if (ImGui.BeginTabItem("Drum Transpose Map"))
        {
            DrawDrumTransposeMap(maps);
            ImGui.EndTabItem();
        }

        ImGui.EndTabBar();
    }

    private void DrawActions(MidiForgeMapSettings maps)
    {
        if (ImUi.ButtonStyled("Save MIDI Maps", ImUiTone.Success))
            SaveMaps(maps);

        ImGui.SameLine();
        if (ImUi.ButtonStyled("Reset All MIDI Maps", ImUiTone.Danger))
        {
            Config.MidiForgeMaps = MidiForgeMapDefaults.CreateDefaultSettings();
            SaveMaps(Config.MidiForgeMaps);
        }

        ImGui.TextWrapped(MapsOverviewHelp);
    }

    private void DrawInstrumentMap(MidiForgeMapSettings maps)
    {
        if (ImGui.Button("Reset Instrument Map"))
        {
            var defaults = MidiForgeMapDefaults.CreateDefaultSettings();
            maps.InstrumentMaps = defaults.InstrumentMaps;
            SaveMaps(maps);
        }

        ImGui.TextDisabled(InstrumentMapHelp);

        using var table = ImRaii.Table(
            "##InstrumentMapTable",
            3,
            ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY,
            new System.Numerics.Vector2(0, 320f * ImGuiHelpers.GlobalScale));
        if (!table)
            return;

        ImGui.TableSetupColumn("Order", ImGuiTableColumnFlags.WidthFixed, 48f * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("FFXIV Target", ImGuiTableColumnFlags.WidthFixed, 320f * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("GM Programs", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableHeadersRow();

        var orderedEntries = maps.InstrumentMaps
            .OrderBy(entry => entry.TrackOrder)
            .ThenBy(entry => entry.TrackName)
            .Select((entry, index) => (entry, index))
            .ToArray();
        // which target has each program, built once per frame for every row's combo
        var programOwners = new Dictionary<int, MidiForgeInstrumentMapSettings>();
        foreach (var (map, _) in orderedEntries)
            foreach (var program in map.MidiPrograms ?? [])
                programOwners.TryAdd(program, map);

        foreach (var (entry, rowIndex) in orderedEntries)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawInstrumentOrderControls(maps, entry, rowIndex, orderedEntries.Length);

            ImGui.TableNextColumn();
            DrawInstrumentMapTarget(entry);

            ImGui.TableNextColumn();
            DrawProgramMultiSelect(maps, entry, rowIndex, programOwners);

        }
    }

    private static void DrawInstrumentMapTarget(MidiForgeInstrumentMapSettings entry)
    {
        DrawInstrumentIcon(ResolveInstrumentIconId(entry));
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        var targetName = string.IsNullOrWhiteSpace(entry.TrackName)
            ? entry.InstrumentName
            : entry.TrackName;
        ImGui.Text(targetName);

        var tooltip = InstrumentTargetHelp;
        if (!NamesMatchIgnoringSpacing(entry.InstrumentName, targetName))
            tooltip += $"\nDisplay name: {entry.InstrumentName}";
        if (MidiForgeMapOptionCatalog.TryGetInstrumentRangeLabel(entry.InstrumentId, out var rangeLabel))
            tooltip += $"\nApproximate sounding range: {rangeLabel}\nInformational only; map commands do not transpose to this range.";

        ImUi.ToolTip(tooltip);
    }

    private static bool NamesMatchIgnoringSpacing(string left, string right)
        => string.Equals(
            NormalizeNameForDisplayComparison(left),
            NormalizeNameForDisplayComparison(right),
            StringComparison.OrdinalIgnoreCase);

    private static string NormalizeNameForDisplayComparison(string value)
        => new string((value ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());

    private void DrawInstrumentOrderControls(
        MidiForgeMapSettings maps,
        MidiForgeInstrumentMapSettings entry,
        int rowIndex,
        int rowCount)
    {
        var buttonSize = new System.Numerics.Vector2(
            ImGui.GetTextLineHeightWithSpacing(),
            ImGui.GetTextLineHeightWithSpacing());
        using var spacing = ImRaii.PushStyle(
            ImGuiStyleVar.ItemSpacing,
            new System.Numerics.Vector2(2f * ImGuiHelpers.GlobalScale, 0));

        using (ImRaii.Disabled(rowIndex <= 0))
        {
            if (ImGui.Button($"↑##moveInstrumentMapUp{entry.InstrumentId}", buttonSize))
            {
                if (MidiForgeMapOptionCatalog.MoveInstrumentTarget(maps, entry.InstrumentId, -1))
                    SaveMaps(maps);
            }
            ImUi.ToolTip($"Move earlier.\n{InstrumentOrderHelp}");
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(rowIndex >= rowCount - 1))
        {
            if (ImGui.Button($"↓##moveInstrumentMapDown{entry.InstrumentId}", buttonSize))
            {
                if (MidiForgeMapOptionCatalog.MoveInstrumentTarget(maps, entry.InstrumentId, 1))
                    SaveMaps(maps);
            }
            ImUi.ToolTip($"Move later.\n{InstrumentOrderHelp}");
        }
    }

    // option labels with the GM family, so the search finds "brass" too: "56 - Trumpet (Brass)"
    private static readonly string[] ProgramOptionLabels = MidiForgeMapOptionCatalog.ProgramOptions
        .Select(option => $"{option.Label} ({option.Category})")
        .ToArray();

    private void DrawProgramMultiSelect(
        MidiForgeMapSettings maps,
        MidiForgeInstrumentMapSettings entry,
        int rowIndex,
        IReadOnlyDictionary<int, MidiForgeInstrumentMapSettings> programOwners)
    {
        var programOptions = MidiForgeMapOptionCatalog.ProgramOptions;
        var selected = entry.MidiPrograms?.ToHashSet() ?? new HashSet<int>();
        var options = new ImUi.MultiComboOption[programOptions.Count];
        for (var i = 0; i < programOptions.Count; i++)
        {
            var program = programOptions[i].ProgramNumber;
            var isSelected = selected.Contains(program);
            // a program can only belong to one target: the ones another target has are greyed out
            var owner = !isSelected && programOwners.TryGetValue(program, out var other) && other != entry ? other : null;
            options[i] = new ImUi.MultiComboOption(
                ProgramOptionLabels[i],
                isSelected,
                owner == null ? null : $"Already mapped to {owner.TrackName}");
        }

        ImGui.SetNextItemWidth(-1);
        var toggled = ImUi.MultiSearchCombo(
            $"##instrumentPrograms{entry.InstrumentId}_{rowIndex}",
            options,
            placeholder: "No GM programs",
            maxVisible: 14,
            showUncheckAll: true);
        if (toggled.Count == 0)
            return;

        foreach (var index in toggled)
        {
            var program = programOptions[index].ProgramNumber;
            if (!selected.Remove(program))
                selected.Add(program);
        }

        entry.MidiPrograms = selected.OrderBy(program => program).ToList();
        SaveMaps(maps);
    }

    // icon of each target (id, track name, instrument name): looked up once, not every frame for every row
    private static readonly Dictionary<(uint, string?, string?), uint> InstrumentIconCache = new();
    private static readonly IReadOnlyList<MidiForgeInstrumentMapSettings> DefaultInstrumentMaps =
        MidiForgeMapDefaults.CreateDefaultSettings().InstrumentMaps;

    private static uint ResolveInstrumentIconId(MidiForgeInstrumentMapSettings entry)
    {
        var instruments = InstrumentHelper.Instruments;
        if (instruments is null || instruments.Length == 0)
            return MidiEditorTrackNameOptions.DefaultIconId;

        var key = (entry.InstrumentId, entry.TrackName, entry.InstrumentName);
        if (!InstrumentIconCache.TryGetValue(key, out var iconId))
            InstrumentIconCache[key] = iconId = FindInstrumentIconId(entry, instruments);
        return iconId;
    }

    private static uint FindInstrumentIconId(MidiForgeInstrumentMapSettings entry, Instrument[] instruments)
    {
        var defaultEntry = DefaultInstrumentMaps.FirstOrDefault(map => map.InstrumentId == entry.InstrumentId);

        var candidates = new[]
            {
                entry.TrackName,
                entry.InstrumentName,
                defaultEntry?.TrackName,
                defaultEntry?.InstrumentName,
                InstrumentHelper.ToTrackName(entry.TrackName ?? string.Empty),
                InstrumentHelper.ToTrackName(entry.InstrumentName ?? string.Empty),
                InstrumentHelper.ToTrackName(defaultEntry?.TrackName ?? string.Empty),
                InstrumentHelper.ToTrackName(defaultEntry?.InstrumentName ?? string.Empty),
            }
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var instrument in instruments)
        {
            var displayName = instrument.FFXIVDisplayName ?? string.Empty;
            if (candidates.Any(candidate =>
                    string.Equals(candidate, displayName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(candidate, instrument.TrackName, StringComparison.OrdinalIgnoreCase)))
            {
                return instrument.IconId;
            }
        }

        return MidiEditorTrackNameOptions.DefaultIconId;
    }

    private static void DrawInstrumentIcon(uint iconId)
        => DalamudApi.TextureProvider.DrawIcon(
            iconId,
            ImGuiHelpers.ScaledVector2(ImGui.GetTextLineHeightWithSpacing()));

    private void DrawDrumkitSourceMap(MidiForgeMapSettings maps)
    {
        if (ImGui.Button("Reset Drumkit Source Map"))
        {
            var defaults = MidiForgeMapDefaults.CreateDefaultSettings();
            maps.DrumkitSourceMaps = defaults.DrumkitSourceMaps;
            SaveMaps(maps);
        }

        ImGui.TextDisabled(DrumkitSourceMapHelp);

        using var table = ImRaii.Table(
            "##DrumkitSourceMapTable",
            3,
            ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY,
            new System.Numerics.Vector2(0, 320f * ImGuiHelpers.GlobalScale));
        if (!table)
            return;

        ImGui.TableSetupColumn("Drum Track", ImGuiTableColumnFlags.WidthFixed, 220f * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Source Notes", ImGuiTableColumnFlags.WidthFixed, 300f * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Selected Notes", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableHeadersRow();

        // which drum target has each source note, built once per frame for every row's combo
        var noteOwners = new Dictionary<int, MidiForgeDrumInstrumentMapSettings>();
        foreach (var map in maps.DrumkitSourceMaps)
            foreach (var note in map.SourceNotes ?? [])
                noteOwners.TryAdd(note, map);

        foreach (var (entry, rowIndex) in maps.DrumkitSourceMaps.Select((entry, index) => (entry, index)))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawDrumTarget(entry);

            ImGui.TableNextColumn();
            DrawDrumNoteMultiSelect(maps, entry, rowIndex, noteOwners);

            ImGui.TableNextColumn();
            ImGui.TextWrapped(string.Join(", ", entry.SourceNotes.Select(FormatDrumNote)));
        }

    }

    private static void DrawDrumTarget(MidiForgeDrumInstrumentMapSettings entry)
    {
        var iconId = ResolveInstrumentIconId(new MidiForgeInstrumentMapSettings
        {
            InstrumentId = entry.InstrumentId,
            InstrumentName = entry.TrackName,
            TrackName = entry.TrackName,
        });

        DrawInstrumentIcon(iconId);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.Text(entry.TrackName);
        ImUi.ToolTip(DrumTargetHelp);
    }

    // "38 - D1 - Snare Drum 1": the search finds the number, the note and the drumkit instrument
    private static readonly string[] DrumNoteOptionLabels = MidiForgeMapOptionCatalog.DrumNoteOptions
        .Select(option => option.Label)
        .ToArray();

    private void DrawDrumNoteMultiSelect(
        MidiForgeMapSettings maps,
        MidiForgeDrumInstrumentMapSettings entry,
        int rowIndex,
        IReadOnlyDictionary<int, MidiForgeDrumInstrumentMapSettings> noteOwners)
    {
        var noteOptions = MidiForgeMapOptionCatalog.DrumNoteOptions;
        var selected = entry.SourceNotes?.ToHashSet() ?? new HashSet<int>();
        var options = new ImUi.MultiComboOption[noteOptions.Count];
        for (var i = 0; i < noteOptions.Count; i++)
        {
            var note = noteOptions[i].NoteNumber;
            var isSelected = selected.Contains(note);
            // a note can only belong to one target: the ones another target has are greyed out
            var owner = !isSelected && noteOwners.TryGetValue(note, out var other) && other != entry ? other : null;
            options[i] = new ImUi.MultiComboOption(
                DrumNoteOptionLabels[i],
                isSelected,
                owner == null ? null : $"Already in {owner.TrackName}");
        }

        ImGui.SetNextItemWidth(-1);
        var toggled = ImUi.MultiSearchCombo(
            $"##drumSourceNotes{rowIndex}_{entry.InstrumentId}",
            options,
            placeholder: "No source notes",
            maxVisible: 14,
            showUncheckAll: true);
        if (toggled.Count == 0)
            return;

        foreach (var index in toggled)
        {
            var note = noteOptions[index].NoteNumber;
            if (!selected.Remove(note))
                selected.Add(note);
        }

        entry.SourceNotes = selected.OrderBy(note => note).ToList();
        SaveMaps(maps);
    }

    private void DrawDrumTransposeMap(MidiForgeMapSettings maps)
    {
        if (ImGui.Button("Reset Current Transpose Preset"))
        {
            var resetPreset = DrumTransposePresets[Math.Clamp(transposePresetIndex, 0, DrumTransposePresets.Length - 1)];
            var defaults = MidiForgeMapDefaults.CreateDefaultSettings();
            var defaultPreset = defaults.DrumTransposePresets.First(item => item.Preset == resetPreset);
            maps.DrumTransposePresets.RemoveAll(item => item.Preset == resetPreset);
            maps.DrumTransposePresets.Add(CloneTransposePreset(defaultPreset));
            SaveMaps(maps);
        }

        ImGui.SameLine();
        if (ImGui.Button("Reset All Transpose Presets"))
        {
            var defaults = MidiForgeMapDefaults.CreateDefaultSettings();
            maps.DrumTransposePresets = defaults.DrumTransposePresets;
            SaveMaps(maps);
        }

        transposePresetIndex = Math.Clamp(transposePresetIndex, 0, DrumTransposePresetLabels.Length - 1);
        ImGui.SetNextItemWidth(220f * ImGuiHelpers.GlobalScale);
        ImGui.Combo(
            "Preset##midiMapsTransposePreset",
            ref transposePresetIndex,
            DrumTransposePresetLabels,
            DrumTransposePresetLabels.Length);
        ImUi.ToolTip(DrumTransposePresetHelp);

        var preset = DrumTransposePresets[transposePresetIndex];
        var provider = new ConfigurationEditorMidiMapProvider(maps);
        var targets = provider.GetDrumTransposeTargets(preset);
        var presetSettings = GetOrCreatePresetSettings(maps, preset);

        ImGui.TextDisabled(DrumTransposeMapHelp);

        using var table = ImRaii.Table(
            "##DrumTransposeMapTable",
            5,
            ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY,
            new System.Numerics.Vector2(0, 320f * ImGuiHelpers.GlobalScale));
        if (!table)
            return;

        ImGui.TableSetupColumn("Group", ImGuiTableColumnFlags.WidthFixed, 130f * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Input", ImGuiTableColumnFlags.WidthFixed, 160f * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Output Note", ImGuiTableColumnFlags.WidthFixed, 260f * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Output", ImGuiTableColumnFlags.WidthFixed, 180f * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableHeadersRow();

        foreach (var target in targets.OrderBy(target => target.Category).ThenBy(target => target.InputNote))
        {
            var entry = GetOrCreateTransposeEntry(presetSettings, target);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.Text(target.Category);

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.Text($"{target.InputNote} - {target.DrumkitInstrument}");

            ImGui.TableNextColumn();
            DrawOutputDrumNoteCombo(maps, entry, preset);

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.Text(FormatDrumNote(entry.OutputNote));

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(entry.InputNote == entry.OutputNote ? "unchanged" : "mapped");
        }
    }

    private void DrawOutputDrumNoteCombo(
        MidiForgeMapSettings maps,
        MidiForgeDrumTransposeMapEntry entry,
        MidiForgeDrumTransposePreset preset)
    {
        var noteOptions = MidiForgeMapOptionCatalog.DrumNoteOptions;
        var selectedIndex = Math.Clamp(entry.OutputNote, 0, 127);
        var selected = DrumNoteOptionLabels[selectedIndex];

        ImGui.SetNextItemWidth(-1);
        if (!ImUi.SearchCombo($"##transposeOutput{preset}{entry.InputNote}", DrumNoteOptionLabels, ref selected, maxVisible: 14))
            return;

        var index = Array.IndexOf(DrumNoteOptionLabels, selected);
        if (index < 0)
            return;

        entry.OutputNote = noteOptions[index].NoteNumber;
        SaveMaps(maps);
    }

    private static MidiForgeDrumTransposeMapEntry GetOrCreateTransposeEntry(
        MidiForgeDrumTransposePresetSettings presetSettings,
        MidiForgeDrumTransposeTarget target)
    {
        var entry = presetSettings.Entries.FirstOrDefault(entry => entry.InputNote == target.InputNote);
        if (entry is not null)
            return entry;

        entry = new MidiForgeDrumTransposeMapEntry
        {
            Category = target.Category,
            DrumkitInstrument = target.DrumkitInstrument,
            InputNote = target.InputNote,
            OutputNote = target.OutputNote,
        };
        presetSettings.Entries.Add(entry);
        return entry;
    }

    private static MidiForgeDrumTransposePresetSettings GetOrCreatePresetSettings(
        MidiForgeMapSettings maps,
        MidiForgeDrumTransposePreset preset)
    {
        var presetSettings = maps.DrumTransposePresets.FirstOrDefault(item => item.Preset == preset);
        if (presetSettings is not null)
            return presetSettings;

        var defaults = MidiForgeMapDefaults.CreateDefaultSettings();
        presetSettings = CloneTransposePreset(defaults.DrumTransposePresets.First(item => item.Preset == preset));
        maps.DrumTransposePresets.Add(presetSettings);
        MidiForgeMapDefaults.Normalize(maps);
        return maps.DrumTransposePresets.First(item => item.Preset == preset);
    }

    private static MidiForgeDrumTransposePresetSettings CloneTransposePreset(
        MidiForgeDrumTransposePresetSettings source)
        => new()
        {
            Preset = source.Preset,
            Entries = (source.Entries ?? new List<MidiForgeDrumTransposeMapEntry>())
                .Select(entry => new MidiForgeDrumTransposeMapEntry
                {
                    Category = entry.Category,
                    DrumkitInstrument = entry.DrumkitInstrument,
                    InputNote = entry.InputNote,
                    OutputNote = entry.OutputNote,
                })
                .ToList(),
        };

    private void SaveMaps(MidiForgeMapSettings maps)
    {
        MidiForgeMapDefaults.Normalize(maps);
        IpcProvider.SyncAllSettings();
    }

    private static string FormatDrumNote(int noteNumber)
        => $"{Math.Clamp(noteNumber, 0, 127)} - {MidiForgeMapDefaults.GetDrumkitInstrumentName(noteNumber)}";
}
