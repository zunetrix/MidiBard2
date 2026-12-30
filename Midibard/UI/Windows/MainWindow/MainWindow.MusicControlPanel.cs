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
        ImGui.SetNextItemWidth(MusicControlWidth);
        if (ImGui.InputFloat($"{Language.setting_perf_play_speed}##MusicPlaySpeed", ref Config.PlaySpeed, 0.1f, 0.5f,
                _session.Current?.GetBpmLabel(), ImGuiInputTextFlags.AutoSelectAll))
            SetPlaySpeed(Config.PlaySpeed.Clamp(0.1f, 10f));
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            SetPlaySpeed(DefaultPlaySpeed);
        ImUi.ToolTip(Language.setting_perf_play_speed_tooltip);
        if (ResetButton("##MusicPlaySpeedReset", Math.Abs(Config.PlaySpeed - DefaultPlaySpeed) > 0.001f))
            SetPlaySpeed(DefaultPlaySpeed);

        ImGui.SetNextItemWidth(MusicControlWidth);
        if (ImGui.InputInt($"{Language.setting_perf_transpose}##MusicTranspose", ref Config.TransposeGlobal, 12))
            ApplyTransposeGlobal(Config.TransposeGlobal);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            ApplyTransposeGlobal(0);
        ImUi.ToolTip(Language.setting_perf_transpose_tooltip);
        if (ResetButton("##MusicTransposeReset", Config.TransposeGlobal != 0))
            ApplyTransposeGlobal(0);

        ImGui.SetNextItemWidth(MusicControlWidth);
        if (ImGui.InputFloat($"{Language.setting_perf_delay_between_songs}##MusicSongGap", ref Config.SecondsBetweenTracks, 0.5f, 0.5f,
                $"{Config.SecondsBetweenTracks:f2} s", ImGuiInputTextFlags.AutoSelectAll))
            SetSecondsBetweenTracks(Math.Max(0, Config.SecondsBetweenTracks));
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            SetSecondsBetweenTracks(DefaultSecondsBetweenTracks);
        ImUi.ToolTip(Language.setting_perf_song_delay_tooltip);
        if (ResetButton("##MusicSongGapReset", Math.Abs(Config.SecondsBetweenTracks - DefaultSecondsBetweenTracks) > 0.001f))
            SetSecondsBetweenTracks(DefaultSecondsBetweenTracks);

        EnsureToneModeCacheValid();
        ImGui.SetNextItemWidth(MusicControlWidth);
        if (ImUi.EnumCombo($"{Language.setting_perf_tone_mode}##MusicToneMode", ref Config.GuitarToneMode,
                labelsOverride: s_toneModeLabels, toolTips: s_toneModeToolTips))
            IpcProvider.SyncAllSettings();
        ImUi.ToolTip(Language.setting_perf_tone_mode_tooltip);
    }

    private void DrawInstrumentControls()
    {
        DefaultInstrumentSelector.Draw(Config, IpcProvider);

        if (ImGui.Checkbox($"{Language.setting_perf_auto_switch_instrument_trackname}##MusicTrackNameSwitch", ref Config.bmpTrackNames))
            IpcProvider.SyncAllSettings();
        ImUi.ToolTip(Language.setting_perf_auto_switch_instrument_trackname_tooltip);

        ImGui.SameLine();
        if (ImUi.IconButtonStyled(FontAwesomeIcon.InfoCircle, ImUiTone.Info, "##MusicTrackNames", Language.track_names_open))
            PerformanceSettingsWidget.RevealTrackNames(Windows);

        ImGui.SetNextItemWidth(MusicControlWidth);
        if (ImUi.EnumCombo($"{Language.setting_perf_solo_switch}##MusicSoloSwitch", ref Config.SoloInstrumentSwitch,
                labelsOverride: [Language.perf_tone_mode_off, Language.perf_solo_switch_by_track, Language.perf_solo_switch_by_program],
                toolTips: [Language.perf_solo_switch_off_tooltip, Language.perf_solo_switch_by_track_tooltip, Language.perf_solo_switch_by_program_tooltip]))
            IpcProvider.SyncAllSettings();
        ImUi.ToolTip(Language.setting_perf_solo_switch_tooltip);

        if (_soloInstruments.WaitsForStop)
            ImUi.TextMuted(Language.perf_solo_switch_moving);
        else if (_soloPlans.GetPlan() is { } plan)
            ImUi.TextMuted(string.Format(Language.perf_solo_switch_summary, plan.Switches.Count, plan.LeftOut));
    }

    private void DrawNoteControls()
    {
        if (ImGui.Checkbox($"{Language.setting_perf_auto_adapt_notes}##MusicAdaptNotes", ref Config.AdaptNotesOOR))
            IpcProvider.SyncAllSettings();
        ImUi.ToolTip(Language.setting_perf_auto_adapt_notes_tooltip);

        if (ImGui.Checkbox($"{Language.setting_perf_auto_align_midi}##MusicAlignMidi", ref Config.AlignMidi))
            IpcProvider.SyncAllSettings();
        ImUi.ToolTip(Language.setting_perf_auto_align_midi_tooltip);

        if (!Config.AlignMidi)
            return;

        using var indent = ImRaii.PushIndent();
        ImGui.SetNextItemWidth(MusicControlWidth);
        if (ImGui.InputDouble($"{Language.setting_perf_align_offset}##MusicAlignOffset", ref Config.AlignMidiStartOffset, 0.1f, 0.1f,
                $"{Config.AlignMidiStartOffset:f2} s", ImGuiInputTextFlags.AutoSelectAll))
            SetAlignOffset(Math.Clamp(Config.AlignMidiStartOffset, 0, 10));
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            SetAlignOffset(0);
        ImUi.ToolTip(Language.setting_perf_align_offset_tooltip);
        if (ResetButton("##MusicAlignOffsetReset", Config.AlignMidiStartOffset != 0))
            SetAlignOffset(0);
    }

    private void DrawMidiInputDevice()
    {
        var inputDevices = InputDeviceManager.Devices;
        ImGui.SetNextItemWidth(MusicControlWidth);
        using (var combo = ImRaii.Combo($"{Language.setting_perf_midi_input}##MusicMidiInput",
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
        ImUi.ToolTip(Language.setting_perf_midi_input_tooltip);

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Random, "##MusicLiveInput", "Live input: play the device on several clients"))
            Windows.Toggle<LiveInputWindow>();

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Users, "##MusicSoloSync", "Solo Sync: many clients play one song solo, in sync"))
            Windows.Toggle<SoloSyncWindow>();
    }

    // The undo button after a control, only while its value is not the default.
    private static bool ResetButton(string id, bool changed)
    {
        if (!changed)
            return false;
        ImGui.SameLine();
        return ImUi.IconButton(FontAwesomeIcon.Undo, id, Language.common_action_reset);
    }

    private void SetPlaySpeed(float speed)
    {
        Config.PlaySpeed = speed;
        _session.Current?.SetSpeed(speed);
    }

    private void SetSecondsBetweenTracks(float seconds)
    {
        Config.SecondsBetweenTracks = seconds;
        IpcProvider.SyncAllSettings();
    }

    private void SetAlignOffset(double seconds)
    {
        Config.AlignMidiStartOffset = seconds;
        IpcProvider.SyncAllSettings();
    }

    private void ApplyTransposeGlobal(int value)
    {
        _session.SetTransposeGlobal(value);
        IpcProvider.GlobalTranspose(Config.TransposeGlobal);
    }

    private void LRCDeltaTime()
    {
        if (ImGui.Button("-50ms"))
            LyricsPlayer.SyncMs -= 50;

        ImGui.SameLine();
        if (ImGui.Button("+50ms"))
            LyricsPlayer.SyncMs += 50;

        ImGui.SameLine();
        ImGui.Text(string.Format(Language.lyrics_sync_label, LyricsPlayer.SyncMs.ToString("+0;-0;0")));
        ImUi.ToolTip(Language.lyrics_sync_tooltip);
    }
}
