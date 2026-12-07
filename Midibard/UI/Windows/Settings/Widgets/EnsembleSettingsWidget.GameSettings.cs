using System;
using System.Collections.Generic;
using System.Linq;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Resources;

namespace MidiBard;

/// <summary>Per-character exceptions to the performance game settings (Game Settings card).</summary>
internal sealed partial class EnsembleSettingsWidget
{
    private enum GameSetting { AfkSwitchingTime, Fps, FpsInactive, DisplayObjectLimit }

    private static readonly GameSetting[] GameSettingColumns =
        [GameSetting.AfkSwitchingTime, GameSetting.Fps, GameSetting.FpsInactive, GameSetting.DisplayObjectLimit];

    /// <summary>
    /// One row per ensemble character (linked ones included), plus this character and any character that
    /// still has exceptions. Each cell cycles Default (follows the global checkbox) → On → Off.
    /// </summary>
    private void DrawCharacterGameSettings()
    {
        var cfg = Config;
        ImGui.Spacing();

        // closed by default (the list grows with the ensemble); the badge counts characters with exceptions
        var withExceptions = cfg.CharacterGameSettings.Count(c => c.HasOverrides);
        using var card = ImUi.CollapsibleCard($"{Language.ensemble_settings_game_per_character}###CharacterGameSettingsCard",
            FontAwesomeIcon.UserCog,
            badge: withExceptions > 0 ? withExceptions.ToString() : null,
            badgeTone: ImUiTone.Primary,
            defaultOpen: false,
            style: ImUiCardStyle.Outlined);
        if (!card.Open) return;

        ImUi.TextMuted(Language.ensemble_settings_game_per_character_hint);
        ImGui.Spacing();

        var rows = GetGameSettingsCharacters();
        if (rows.Count == 0)
        {
            ImUi.TextMuted(Language.ensemble_settings_game_no_characters);
            return;
        }

        using var table = ImRaii.Table("##CharacterGameSettings", 1 + GameSettingColumns.Length,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.PadOuterX | ImGuiTableFlags.NoSavedSettings | ImGuiTableFlags.BordersInnerV);
        if (!table) return;

        ImGui.TableSetupColumn(Language.common_label_name, ImGuiTableColumnFlags.WidthStretch);
        foreach (var setting in GameSettingColumns)
            ImGui.TableSetupColumn(ShortLabel(setting), ImGuiTableColumnFlags.WidthFixed);

        // header with the full setting name in the tooltip
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        ImGui.TableNextColumn();
        ImGui.TableHeader(Language.common_label_name);
        foreach (var setting in GameSettingColumns)
        {
            ImGui.TableNextColumn();
            ImGui.TableHeader(ShortLabel(setting));
            ImUi.ToolTip(LongLabel(setting));
        }

        var global = PerformanceGameSettings.Global(cfg);
        var selfCid = DalamudApi.PlayerState.ContentId;

        foreach (var (cid, name) in rows)
        {
            using var id = ImRaii.PushId(cid.ToString());
            var entry = cfg.CharacterGameSettings.FirstOrDefault(c => c.Cid == cid);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (cid == selfCid)
            {
                ImGui.TextUnformatted(name);
                ImGui.SameLine();
                ImUi.TextMuted(Language.ensemble_settings_game_this_character);
            }
            else
            {
                ImGui.TextUnformatted(name);
            }

            foreach (var setting in GameSettingColumns)
            {
                ImGui.TableNextColumn();
                var value = entry == null ? null : Get(entry, setting);
                var next = DrawTriStateCell(setting.ToString(), value, GetGlobal(global, setting));
                if (next != value)
                {
                    SetCharacterGameSetting(cid, name, setting, next);
                    entry = cfg.CharacterGameSettings.FirstOrDefault(c => c.Cid == cid);
                }
            }
        }
    }

    /// <returns>The new value when the cell was clicked (Default → On → Off → Default), otherwise <paramref name="value"/>.</returns>
    private static bool? DrawTriStateCell(string id, bool? value, bool globalValue)
    {
        var (text, tone) = value switch
        {
            true => (Language.ensemble_settings_game_on, ImUiTone.Success),
            false => (Language.ensemble_settings_game_off, ImUiTone.Danger),
            null => (Language.ensemble_settings_game_default, ImUiTone.Default),
        };

        ImGui.AlignTextToFramePadding();
        using (ImRaii.PushId(id))
            ImUi.Badge(text, tone);
        var clicked = ImGui.IsItemClicked();
        if (ImGui.IsItemHovered())
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

        var effective = value ?? globalValue;
        ImUi.ToolTip(string.Format(Language.ensemble_settings_game_cell_tooltip,
            effective ? Language.ensemble_settings_game_on : Language.ensemble_settings_game_off));

        if (!clicked) return value;
        return value switch
        {
            null => true,
            true => false,
            false => null,
        };
    }

    private void SetCharacterGameSetting(ulong cid, string name, GameSetting setting, bool? value)
    {
        var list = Config.CharacterGameSettings;
        var entry = list.FirstOrDefault(c => c.Cid == cid);
        if (entry == null)
        {
            if (value == null) return;
            entry = new CharacterGameSettings { Cid = cid, Name = name };
            list.Add(entry);
        }

        entry.Name = name;
        Set(entry, setting, value);
        if (!entry.HasOverrides)
            list.Remove(entry);

        IpcProvider.SyncAllSettings();
    }

    /// <summary>Ensemble characters (linked included), this character, and characters with exceptions; no duplicates.</summary>
    private List<(ulong Cid, string Name)> GetGameSettingsCharacters()
    {
        var rows = new List<(ulong Cid, string Name)>();
        var seen = new HashSet<ulong>();

        void Add(ulong cid, string? name)
        {
            if (cid == 0 || !seen.Add(cid)) return;
            rows.Add((cid, string.IsNullOrWhiteSpace(name) ? cid.ToString() : name));
        }

        foreach (var member in Config.EnsembleMemberConfigs)
        {
            Add(member.Cid, member.Name);
            foreach (var linked in member.LinkedEnsembleMembers ?? [])
                Add(linked.Cid, linked.Name);
        }

        Add(DalamudApi.PlayerState.ContentId, DalamudApi.PlayerState.CharacterName);

        foreach (var entry in Config.CharacterGameSettings)
            Add(entry.Cid, entry.Name);

        return rows;
    }

    private static bool? Get(CharacterGameSettings entry, GameSetting setting) => setting switch
    {
        GameSetting.AfkSwitchingTime => entry.AutoSetOffAFKSwitchingTime,
        GameSetting.Fps => entry.AutoSetFps,
        GameSetting.FpsInactive => entry.AutoSetLimitFpsWhenInactive,
        GameSetting.DisplayObjectLimit => entry.AutoSetDisplayObjectLimit,
        _ => throw new ArgumentOutOfRangeException(nameof(setting)),
    };

    private static void Set(CharacterGameSettings entry, GameSetting setting, bool? value)
    {
        switch (setting)
        {
            case GameSetting.AfkSwitchingTime: entry.AutoSetOffAFKSwitchingTime = value; break;
            case GameSetting.Fps: entry.AutoSetFps = value; break;
            case GameSetting.FpsInactive: entry.AutoSetLimitFpsWhenInactive = value; break;
            case GameSetting.DisplayObjectLimit: entry.AutoSetDisplayObjectLimit = value; break;
        }
    }

    private static bool GetGlobal(PerformanceGameSettings global, GameSetting setting) => setting switch
    {
        GameSetting.AfkSwitchingTime => global.AutoSetOffAFKSwitchingTime,
        GameSetting.Fps => global.AutoSetFps,
        GameSetting.FpsInactive => global.AutoSetLimitFpsWhenInactive,
        GameSetting.DisplayObjectLimit => global.AutoSetDisplayObjectLimit,
        _ => false,
    };

    private static string ShortLabel(GameSetting setting) => setting switch
    {
        GameSetting.AfkSwitchingTime => Language.ensemble_settings_game_col_afk,
        GameSetting.Fps => Language.ensemble_settings_game_col_fps,
        GameSetting.FpsInactive => Language.ensemble_settings_game_col_fps_inactive,
        GameSetting.DisplayObjectLimit => Language.ensemble_settings_game_col_objects,
        _ => setting.ToString(),
    };

    private static string LongLabel(GameSetting setting) => setting switch
    {
        GameSetting.AfkSwitchingTime => Language.ensemble_settings_auto_afk,
        GameSetting.Fps => Language.ensemble_settings_auto_fps,
        GameSetting.FpsInactive => Language.ensemble_settings_auto_limit_fps,
        GameSetting.DisplayObjectLimit => Language.ensemble_settings_auto_object_limit,
        _ => setting.ToString(),
    };
}
