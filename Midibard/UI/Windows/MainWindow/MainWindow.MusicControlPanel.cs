using System;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Control;
using MidiBard.Extensions.DryWetMidi;
using MidiBard.Resources;
using MidiBard.Structs;

namespace MidiBard;

internal partial class MainWindow
{
    private const float DefaultPlaySpeed = 1f;
    private const float DefaultSecondsBetweenTracks = 3f;

    private static uint UIcurrentInstrument;

    private void RefreshUICurrentInstrument()
    {
        UIcurrentInstrument = PerformanceState.CurrentInstrument;
        if (PerformanceState.PlayingGuitar)
        {
            UIcurrentInstrument = GuitarInstruments.FromTone(AgentPerformanceMode.CurrentGroupTone);
        }
    }

    // Rebuilt whenever Language.Culture changes so labels stay in sync with runtime language switches
    private static System.Globalization.CultureInfo? s_toneLabelsCulture;
    private static string[]? s_toneModeToolTips;
    private static string[]? s_toneModeLabels;

    private static void EnsureToneModeCacheValid()
    {
        if (s_toneLabelsCulture == Language.Culture) return;
        s_toneLabelsCulture = Language.Culture;
        s_toneModeToolTips =
        [
            Language.perf_tone_mode_off_tooltip,
            Language.perf_tone_mode_standard_tooltip,
            Language.perf_tone_mode_simple_tooltip,
            Language.perf_tone_mode_override_by_track_tooltip,
            Language.perf_tone_mode_program_electric_guitar_tooltip,
        ];
        s_toneModeLabels =
        [
            Language.perf_tone_mode_off,
            Language.perf_tone_mode_standard,
            Language.perf_tone_mode_simple,
            Language.perf_tone_mode_override_by_track,
            Language.perf_tone_mode_program_electric_guitar,
        ];
    }

    /// <summary>
    /// Width of the music control inputs: room for the widest value, the play speed with its bpm
    /// ("10.00 (999.9 bpm)"), and the - / + buttons.
    /// </summary>
    private static float MusicControlWidth
    {
        get
        {
            var style = ImGui.GetStyle();
            var text = ImGui.CalcTextSize(" 10.00 (999.9 bpm)").X + style.FramePadding.X * 2;
            var stepButtons = (ImGui.GetFrameHeight() + style.ItemInnerSpacing.X) * 2;
            return MathF.Max(150 * ImGuiHelpers.GlobalScale, text + stepButtons);
        }
    }

    /// <summary>
    /// The Music controls tab of the main window: the performance options changed while playing, in cards.
    /// The ones set once and seldom touched stay in Settings > Performance.
    /// </summary>
    internal void DrawMusicControlPanel()
    {
        using var fieldsWidth = ImUi.SettingFieldsWidth(MusicControlWidth);

        if (LyricsPlayer.LyricsLoaded())
        {
            using (ImUi.Card(Language.main_music_card_lyrics, FontAwesomeIcon.AlignLeft))
                LRCDeltaTime();
            ImGui.Spacing();
        }

        using (ImUi.Card(Language.main_music_card_playback, FontAwesomeIcon.Play))
            DrawPlaybackControls();

        ImGui.Spacing();

        using (ImUi.Card(Language.main_music_card_instrument, FontAwesomeIcon.Music))
            DrawInstrumentControls();

        ImGui.Spacing();

        using (ImUi.Card(Language.main_music_card_notes, FontAwesomeIcon.FileAudio))
            DrawNoteControls();

        if (InputDeviceManager.Devices.Length > 0)
        {
            ImGui.Spacing();
            using (ImUi.Card(Language.main_music_card_midi_input, FontAwesomeIcon.Keyboard))
                DrawMidiInputDevice();
        }
    }

    private void DrawPlaybackControls()
    {
        if (ImUi.SettingFloat(Language.setting_perf_play_speed, ref Config.PlaySpeed, 0.1f, 10f, DefaultPlaySpeed, 0.1f,
                _session.Current?.GetBpmLabel() ?? "%.2f", Language.setting_perf_play_speed_tooltip))
            SetPlaySpeed(Config.PlaySpeed);

        if (ImUi.SettingInt(Language.setting_perf_transpose, ref Config.TransposeGlobal, int.MinValue, int.MaxValue, 0, 12,
                Language.setting_perf_transpose_tooltip))
            ApplyTransposeGlobal(Config.TransposeGlobal);

        if (ImUi.SettingFloat(Language.setting_perf_delay_between_songs, ref Config.SecondsBetweenTracks, 0f, float.MaxValue,
                DefaultSecondsBetweenTracks, 0.5f, "%.2f s", Language.setting_perf_song_delay_tooltip))
            IpcProvider.SyncAllSettings();

        EnsureToneModeCacheValid();
        if (ImUi.SettingEnum(Language.setting_perf_tone_mode, ref Config.GuitarToneMode, s_toneModeLabels,
                Language.setting_perf_tone_mode_tooltip, toolTips: s_toneModeToolTips))
            IpcProvider.SyncAllSettings();
    }

    private void DrawInstrumentControls()
    {
        DefaultInstrumentSelector.Draw(Config, IpcProvider);

        if (ImUi.SettingToggle(Language.setting_perf_auto_switch_instrument_trackname, ref Config.bmpTrackNames,
                Language.setting_perf_auto_switch_instrument_trackname_tooltip,
                action: new ImUiSettingAction(FontAwesomeIcon.Tags, Language.track_names_open, () => PerformanceSettingsWidget.RevealTrackNames(Windows))))
            IpcProvider.SyncAllSettings();

        if (ImUi.SettingEnum(Language.setting_perf_solo_switch, ref Config.SoloInstrumentSwitch,
                [Language.perf_tone_mode_off, Language.perf_solo_switch_by_track, Language.perf_solo_switch_by_program],
                Language.setting_perf_solo_switch_tooltip,
                toolTips: [Language.perf_solo_switch_off_tooltip, Language.perf_solo_switch_by_track_tooltip, Language.perf_solo_switch_by_program_tooltip]))
            IpcProvider.SyncAllSettings();

        if (_soloInstruments.WaitsForStop)
            ImUi.TextMuted(Language.perf_solo_switch_moving);
        else if (_soloPlans.GetPlan() is { } plan)
            ImUi.TextMuted(string.Format(Language.perf_solo_switch_summary, plan.Switches.Count, plan.LeftOut));
    }

    private void DrawNoteControls()
    {
        if (ImUi.SettingToggle(Language.setting_perf_auto_adapt_notes, ref Config.AdaptNotesOOR, Language.setting_perf_auto_adapt_notes_tooltip))
            IpcProvider.SyncAllSettings();

        if (ImUi.SettingToggle(Language.setting_perf_auto_align_midi, ref Config.AlignMidi, Language.setting_perf_auto_align_midi_tooltip))
            IpcProvider.SyncAllSettings();

        using var options = ImUi.SettingDependents(Config.AlignMidi);
        var alignOffset = (float)Config.AlignMidiStartOffset;
        if (ImUi.SettingFloat(Language.setting_perf_align_offset, ref alignOffset, 0f, 10f, 0f, 0.1f, "%.2f s", Language.setting_perf_align_offset_tooltip))
        {
            Config.AlignMidiStartOffset = alignOffset;
            IpcProvider.SyncAllSettings();
        }
    }

    private void DrawMidiInputDevice()
    {
        var inputDevices = InputDeviceManager.Devices;
        using var row = ImUi.SettingRow(Language.setting_perf_midi_input, Language.setting_perf_midi_input_tooltip);
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - ImUi.GetIconButtonWidth(FontAwesomeIcon.Random) - ImGui.GetStyle().ItemSpacing.X);
        using (var combo = ImRaii.Combo("##MusicMidiInput",
                   InputDeviceManager.CurrentInputDevice.DeviceName()))
        {
            if (combo)
            {
                if (ImGui.Selectable($"{Language.common_label_none}##device", InputDeviceManager.CurrentInputDevice is null))
                    InputDeviceManager.SetDevice(null);

                for (var i = 0; i < inputDevices.Length; i++)
                {
                    var device = inputDevices[i];
                    if (ImGui.Selectable($"{device.Name}##{i}", device.Name == InputDeviceManager.CurrentInputDevice?.Name))
                        InputDeviceManager.SetDevice(device);
                }
            }
        }
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            InputDeviceManager.SetDevice(null);

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Random, "##MusicLiveInput", "Live input: play the device on several clients"))
            Windows.Toggle<LiveInputWindow>();

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Users, "##MusicSoloSync", "Solo Sync: many clients play one song solo, in sync"))
            Windows.Toggle<SoloSyncWindow>();
    }

    private void SetPlaySpeed(float speed)
    {
        Config.PlaySpeed = speed;
        _session.Current?.SetSpeed(speed);
    }

    private void ApplyTransposeGlobal(int value)
    {
        _session.SetTransposeGlobal(value);
        IpcProvider.GlobalTranspose(Config.TransposeGlobal);
    }

    private void LRCDeltaTime()
    {
        const string earlier = "-50ms", later = "+50ms";
        var style = ImGui.GetStyle();
        var width = ImGui.CalcTextSize(earlier).X + ImGui.CalcTextSize(later).X + style.FramePadding.X * 4 + style.ItemSpacing.X;

        using var row = ImUi.SettingRow(
            $"{string.Format(Language.lyrics_sync_label, LyricsPlayer.SyncMs.ToString("+0;-0;0"))}###LyricsSync", Language.lyrics_sync_tooltip, width);
        if (ImGui.Button(earlier))
            LyricsPlayer.SyncMs -= 50;

        ImGui.SameLine();
        if (ImGui.Button(later))
            LyricsPlayer.SyncMs += 50;
    }
}
