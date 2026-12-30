using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Control;
using MidiBard.Ipc;
using MidiBard.Resources;
using MidiBard.Util;

namespace MidiBard;

/// <summary>
/// The performance options that are set once and seldom touched, and the track names that switch the instrument.
/// The ones changed while playing (speed, transpose, delay between songs, tone mode, default instrument, note
/// options) are in the main window's Music controls tab (MainWindow.MusicControlPanel).
/// </summary>
internal sealed class PerformanceSettingsWidget : Widget
{
    private static CultureInfo? _labelsCulture;
    private static string[]? _antiStackNoteLabels;

    // set by RevealTrackNames: open the Track names card and scroll to it on the next draw
    private static bool _revealTrackNames;

    private bool _trackNamesOpen;
    private string _testTrackName = string.Empty;
    private string _newAlias = string.Empty;
    private string? _newAliasError;

    private static void EnsureLabelsValid()
    {
        if (_labelsCulture == Language.Culture) return;
        _labelsCulture = Language.Culture;
        _antiStackNoteLabels =
        [
            Language.perf_anti_stack_off,
            Language.perf_anti_stack_keep_first,
            Language.perf_anti_stack_keep_shortest,
            Language.perf_anti_stack_keep_longest,
        ];
    }

    private Configuration Config { get; }
    private IpcProvider IpcProvider { get; }
    public PerformanceSettingsWidget(Configuration config, IpcProvider ipcProvider)
    {
        Config = config;
        IpcProvider = ipcProvider;
    }

    /// <summary>Opens Settings > Performance with the Track names card open.</summary>
    public static void RevealTrackNames(WindowManager windows)
    {
        _revealTrackNames = true;
        windows.Get<SettingsWindow>().OpenPage(SettingsWindow.PerformancePage);
    }

    public override void Draw()
    {
        EnsureLabelsValid();
        var cfg = Config;

        using (ImUi.Card("Instruments", FontAwesomeIcon.Music))
        {
            ImUi.SettingToggle(Language.setting_perf_auto_switch_instrument_filename, ref cfg.autoSwitchInstrumentBySongName,
                Language.setting_perf_auto_switch_instrument_filename_tooltip);
            ImUi.SettingToggle(Language.setting_perf_auto_transpose_filename, ref cfg.autoTransposeBySongName,
                Language.setting_perf_auto_transpose_filename_tooltip);
        }

        ImGui.Spacing();

        if (_revealTrackNames)
        {
            _revealTrackNames = false;
            _trackNamesOpen = true;
            ImGui.SetScrollHereY(0f);
        }

        using (var card = ImUi.CollapsibleCard($"{Language.track_names_title}###TrackNamesCard", ref _trackNamesOpen, FontAwesomeIcon.Tags))
        {
            if (card.Open)
                DrawTrackNames();
        }

        ImGui.Spacing();

        using (ImUi.Card("MIDI Processing", FontAwesomeIcon.FileAudio))
        {
            if (ImUi.SettingEnum(Language.setting_perf_anti_note_stack, ref cfg.AntiStackType, _antiStackNoteLabels))
                IpcProvider.SyncAllSettings();
        }

        ImGui.Spacing();

        using (ImUi.Card(Language.setting_perf_keyboard_scale, FontAwesomeIcon.Keyboard))
        {
            DrawKeyboardScale();
        }
    }

    #region Track names

    // The names that switch the instrument: the built-in ones, and the user's own (Configuration.TrackNameAliases).
    private void DrawTrackNames()
    {
        ImUi.TextMuted(Language.name_ref_help.Split('\n')[0]);
        ImUi.HelpMarker(Language.name_ref_help + "\n\n" + Language.track_names_yours_help);

        DrawTrackNameTest();
        ImGui.Spacing();

        if (ImUi.IconButton(FontAwesomeIcon.Copy, "##CopyAllReferenceNamesBtn", Language.name_ref_copy_all))
        {
            var result = string.Join(Environment.NewLine,
                InstrumentHelper.Instruments
                    .Where(instrument => instrument.Row.RowId > 0)
                    .Select(instrument => $"{instrument.Row.RowId} - {GetFixedName(instrument)}"));
            ImGui.SetClipboardText(result);
            DalamudApi.ShowNotification(Language.name_ref_copied, NotificationType.Info, 3000);
        }

        ImGui.SameLine();
        using (ImRaii.Disabled(!ImUi.IsGuardHeld()))
        {
            // tooltip below: it also shows while the button is disabled
            if (ImUi.IconButton(FontAwesomeIcon.Undo, "##ResetTrackNameAliases"))
            {
                Config.TrackNameAliases = TrackNameParser.CreateDefaultAliases();
                SaveAliases();
            }
        }
        ImUi.ToolTip($"{Language.track_names_reset}\n{ImUi.DefaultGuardHint(ImUiGuardKey.Ctrl)}");

        ImGui.SameLine();
        DrawAddNamesFrom();

        ImGui.Spacing();
        DrawTrackNameTable();
    }

    // Other languages' instrument names as other names: Japanese, German and French from the game data, Chinese
    // from the names the Chinese community writes. Names already there (or fixed) are skipped.
    private void DrawAddNamesFrom()
    {
        if (ImGui.Button($"{Language.track_names_add_profile}##AddNamesFrom"))
            ImGui.OpenPopup("##AddNamesFromPopup");
        ImUi.ToolTip(Language.track_names_add_profile_tooltip);

        using var popup = ImUi.Popup("##AddNamesFromPopup");
        if (!popup)
            return;

        Dictionary<uint, List<string>>? names = null;
        if (ImGui.Selectable("日本語"))
            names = InstrumentHelper.GetGameInstrumentNames(Dalamud.Game.ClientLanguage.Japanese);
        if (ImGui.Selectable("Deutsch"))
            names = InstrumentHelper.GetGameInstrumentNames(Dalamud.Game.ClientLanguage.German);
        if (ImGui.Selectable("Français"))
            names = InstrumentHelper.GetGameInstrumentNames(Dalamud.Game.ClientLanguage.French);
        if (ImGui.Selectable("中文"))
            names = TrackNameParser.CreateChineseAliases();
        if (names == null)
            return;

        var added = Config.AddTrackNameAliases(names);
        if (added > 0)
            SaveAliases();
        DalamudApi.ShowNotification(
            added > 0 ? string.Format(Language.track_names_profile_added, added) : Language.track_names_profile_none,
            NotificationType.Info, 3000);
    }

    // Type a track name and see what playback makes of it: the instrument and the octave modifier.
    private void DrawTrackNameTest()
    {
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.5f);
        ImGui.InputTextWithHint("##TestTrackName", Language.name_ref_test_hint, ref _testTrackName, 128);
        ImGui.SameLine();
        if (string.IsNullOrWhiteSpace(_testTrackName))
        {
            ImUi.TextMuted(Language.name_ref_test_label);
            return;
        }

        if (TrackNameParser.GetInstrumentId(_testTrackName) is not { } instrumentId)
        {
            ImUi.TextMuted(Language.name_ref_test_none);
            return;
        }

        if (instrumentId < InstrumentHelper.Instruments.Length)
        {
            DalamudApi.TextureProvider.DrawIcon(InstrumentHelper.Instruments[instrumentId].IconId, ImGuiHelpers.ScaledVector2(20, 20));
            ImGui.SameLine();
        }

        var name = InstrumentHelper.GetTrackName(instrumentId);
        var octaves = TrackNameParser.GetTranspose(_testTrackName) / 12;
        ImGui.TextUnformatted(octaves == 0
            ? name
            : $"{name}  ({string.Format(Language.name_ref_test_octave, octaves.ToString("+0;-0"))})");
    }

    private void DrawTrackNameTable()
    {
        using var table = ImRaii.Table("##TrackNamesTable", 4,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings);
        if (!table) return;

        var iconSize = ImGuiHelpers.ScaledVector2(24, 24);
        ImGui.TableSetupColumn("##icon", ImGuiTableColumnFlags.WidthFixed, iconSize.X);
        // the default name column fits the longest name
        var nameWidth = InstrumentHelper.Instruments
            .Where(instrument => instrument.Row.RowId > 0)
            .Select(instrument => ImGui.CalcTextSize(GetFixedName(instrument)).X)
            .DefaultIfEmpty(0f)
            .Max();
        nameWidth = MathF.Max(nameWidth, ImGui.CalcTextSize(Language.name_ref_col_name).X);
        var actionsWidth = ImUi.GetIconButtonWidth(FontAwesomeIcon.Copy) + ImGui.GetStyle().ItemSpacing.X
            + ImUi.GetIconButtonWidth(FontAwesomeIcon.Plus);
        ImGui.TableSetupColumn(Language.name_ref_col_name, ImGuiTableColumnFlags.WidthFixed, nameWidth);
        ImGui.TableSetupColumn(Language.track_names_col_yours, ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("##actions", ImGuiTableColumnFlags.WidthFixed, actionsWidth);
        ImGui.TableHeadersRow();

        foreach (var instrument in InstrumentHelper.Instruments)
        {
            var rowId = instrument.Row.RowId;
            if (rowId == 0) continue;

            using var id = ImRaii.PushId((int)rowId);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            DalamudApi.TextureProvider.DrawIcon(instrument.IconId, iconSize);
            ImUi.ToolTip($"{rowId}");

            var fixedName = GetFixedName(instrument);
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(fixedName);

            ImGui.TableNextColumn();
            DrawAliasChips(rowId);

            ImGui.TableNextColumn();
            DrawTrackNameActions(rowId, fixedName);
        }
    }

    // The user's names of one instrument, as chips with a remove button.
    private void DrawAliasChips(uint instrumentId)
    {
        var aliases = Config.TrackNameAliases ??= TrackNameParser.CreateDefaultAliases();
        aliases.TryGetValue(instrumentId, out var names);

        // the game's name in the client language: fixed like the English name, shown but not removable
        var clientName = TrackNameParser.GetClientName(instrumentId);
        if (clientName != null)
        {
            ImUi.Badge(clientName, ImUiTone.Default, tooltip: Language.track_names_client_name);
        }

        var removeWidth = ImUi.GetIconButtonWidth(FontAwesomeIcon.Times);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        for (var i = 0; i < (names?.Count ?? 0); i++)
        {
            var alias = names![i];
            if (i > 0 || clientName != null)
                ImUi.SameLineIfFits(ImUi.CalcBadgeSize(alias).X + removeWidth + spacing);

            using (ImRaii.Group())
            {
                ImUi.Badge(alias, ImUiTone.Info);
                ImGui.SameLine(0, 2 * ImGuiHelpers.GlobalScale);
                if (ImUi.IconButton(FontAwesomeIcon.Times, $"##RemoveAlias{i}", string.Format(Language.track_names_remove, alias)))
                {
                    names.RemoveAt(i);
                    if (names.Count == 0)
                        aliases.Remove(instrumentId);
                    SaveAliases();
                    return;
                }
            }
        }

    }

    // Copy the default name, add a name (popup).
    private void DrawTrackNameActions(uint instrumentId, string fixedName)
    {
        if (ImUi.IconButton(FontAwesomeIcon.Copy, "##CopyName", Language.name_ref_copy))
        {
            ImGui.SetClipboardText(fixedName);
            DalamudApi.ShowNotification(Language.name_ref_copied, NotificationType.Info, 3000);
        }

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Plus, "##AddAlias", Language.track_names_add))
        {
            _newAlias = string.Empty;
            _newAliasError = null;
            ImGui.OpenPopup("##AddAliasPopup");
        }

        using var popup = ImUi.Popup("##AddAliasPopup");
        if (!popup)
            return;

        var aliases = Config.TrackNameAliases ??= TrackNameParser.CreateDefaultAliases();

        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(200 * ImGuiHelpers.GlobalScale);
        var submitted = ImGui.InputTextWithHint("##NewAlias", Language.track_names_add_hint, ref _newAlias, 64,
            ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.IsItemEdited())
            _newAliasError = null;

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Check, "##ConfirmAlias", Language.track_names_add) || submitted)
        {
            _newAliasError = GetAliasError(_newAlias, instrumentId, aliases);
            if (_newAliasError == null)
            {
                if (!aliases.TryGetValue(instrumentId, out var list))
                    aliases[instrumentId] = list = new List<string>();
                list.Add(_newAlias.Trim());
                SaveAliases();
                ImGui.CloseCurrentPopup();
                return;
            }
            ImGui.SetKeyboardFocusHere(-1);
        }

        if (_newAliasError != null)
            ImGui.TextColored(ImUi.ToneColor(ImUiTone.Danger), _newAliasError);
    }

    // the English name every track name can use; the game's name when the instrument has none (unknown id)
    private static string GetFixedName(Instrument instrument)
    {
        var name = TrackNameParser.GetCanonicalName(instrument.Row.RowId);
        return name.Length > 0 ? name : instrument.TrackName;
    }

    private static string? GetAliasError(string alias, uint instrumentId, IReadOnlyDictionary<uint, List<string>> aliases)
    {
        var name = alias.Trim();
        return TrackNameParser.CheckAlias(name, instrumentId, aliases, out var owner) switch
        {
            TrackNameAliasProblem.None => null,
            TrackNameAliasProblem.Empty => Language.track_names_problem_empty,
            TrackNameAliasProblem.BuiltIn => string.Format(Language.track_names_problem_builtin, name),
            TrackNameAliasProblem.Duplicate => string.Format(Language.track_names_problem_duplicate, name),
            _ => string.Format(Language.track_names_problem_taken, name, InstrumentHelper.GetTrackName(owner)),
        };
    }

    // The aliases changed: hand them to the parser, save and sync to the other clients.
    private void SaveAliases()
    {
        Config.ApplyTrackNameAliases();
        IpcProvider.SyncAllSettings();
    }

    #endregion

    // Scale and mode (Wide/mini) of the in-game performance keyboard. Changes here apply to this client only; the
    // "apply to all clients" button sends the current values to the others. Read live from the game, which persists
    // them itself; with the keyboard closed the scale is read from and written to the game's saved window settings.
    private void DrawKeyboardScale()
    {
        var available = Playlib.TryGetKeyboardScale(out var scale);
        var inner = ImGui.GetStyle().ItemInnerSpacing.X;
        var resetWidth = ImUi.GetIconButtonWidth(FontAwesomeIcon.Undo) + inner;
        var plusWidth = ImUi.GetIconButtonWidth(FontAwesomeIcon.Plus) + inner;
        using (ImRaii.Disabled(!available))
        using (ImUi.SettingRow(Language.setting_perf_keyboard_scale,
                   available ? Language.setting_perf_keyboard_scale_tooltip : Language.setting_perf_keyboard_scale_unavailable,
                   ImUi.SettingControlWidth + resetWidth))
        {
            var start = ImGui.GetCursorPos();
            if (available && MathF.Abs(scale - Playlib.DefaultKeyboardScale) > 0.001f
                && ImUi.IconButton(FontAwesomeIcon.Undo, "##ResetKeyboardScale", Language.setting_perf_keyboard_scale_reset))
                Playlib.SetKeyboardScale(Playlib.DefaultKeyboardScale);

            ImGui.SetCursorPos(start + new Vector2(resetWidth, 0));
            if (ImUi.IconButton(FontAwesomeIcon.Minus, "##KeyboardScaleDown", string.Format(Language.setting_perf_keyboard_scale_down, KeyboardScaleStep)))
                StepKeyboardScale(scale, -KeyboardScaleStep);

            ImGui.SameLine(0, inner);
            ImGui.SetNextItemWidth(MathF.Max(1f, ImGui.GetContentRegionAvail().X - plusWidth));
            if (ImGui.SliderFloat("##KeyboardScale", ref scale, Playlib.MinKeyboardScale, Playlib.MaxKeyboardScale, "%.2f"))
                Playlib.SetKeyboardScale(scale);
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
                Playlib.SetKeyboardScale(Playlib.DefaultKeyboardScale);

            ImGui.SameLine(0, inner);
            if (ImUi.IconButton(FontAwesomeIcon.Plus, "##KeyboardScaleUp", string.Format(Language.setting_perf_keyboard_scale_up, KeyboardScaleStep)))
                StepKeyboardScale(scale, KeyboardScaleStep);
        }

        var modeAvailable = Playlib.TryGetKeyboardWideMode(out var wide);
        if (modeAvailable && ImUi.SettingToggle(Language.setting_perf_keyboard_wide, ref wide, Language.setting_perf_keyboard_wide_tooltip))
            Playlib.SetKeyboardWideMode(wide);

        ImGui.Spacing();
        using (ImRaii.Disabled(!available && !modeAvailable))
        {
            if (ImGuiComponents.IconButtonWithText(FontAwesomeIcon.SyncAlt, Language.setting_perf_keyboard_apply_all))
                IpcProvider.SyncKeyboardSettings(available ? scale : null, modeAvailable ? wide : null);
        }
        ImUi.ToolTip(Language.setting_perf_keyboard_apply_all_tooltip);
    }

    private const float KeyboardScaleStep = 0.05f;

    // One step of the - / + buttons, rounded to the step so repeated clicks land on 0.05 multiples.
    private static void StepKeyboardScale(float scale, float delta)
    {
        var stepped = MathF.Round((scale + delta) / KeyboardScaleStep) * KeyboardScaleStep;
        Playlib.SetKeyboardScale(Math.Clamp(stepped, Playlib.MinKeyboardScale, Playlib.MaxKeyboardScale));
    }
}
