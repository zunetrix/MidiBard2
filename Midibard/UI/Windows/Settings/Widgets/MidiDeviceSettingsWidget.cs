using System.Linq;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Extensions.DryWetMidi;
using MidiBard.Ipc;
using MidiBard.Resources;

namespace MidiBard;

internal sealed class MidiDeviceSettingsWidget : Widget
{
    private int _selectedDeviceIndex = -1;

    private Configuration Config { get; }
    private IpcProvider IpcProvider { get; }
    private InputDeviceManager InputDeviceManager { get; }
    private WindowManager Windows { get; }

    public MidiDeviceSettingsWidget(Configuration config, IpcProvider ipcProvider, InputDeviceManager inputDeviceManager, WindowManager windows)
    {
        Config = config;
        IpcProvider = ipcProvider;
        InputDeviceManager = inputDeviceManager;
        Windows = windows;
    }

    public override void Draw()
    {
        var cfg = Config;
        var mgr = InputDeviceManager;

        bool useMidi = cfg.UseMidiInputDevice;
        using (ImUi.Card("MIDI Input", FontAwesomeIcon.Plug))
        {
            if (ImUi.SettingToggle(Language.setting_perf_enable_midi_device, ref useMidi, Language.setting_perf_enable_midi_device_tooltip))
            {
                cfg.UseMidiInputDevice = useMidi;
                // The OnConfigurationChanged event will trigger the InputDeviceManager to start/stop the thread
                Config.SaveInBackground();
                IpcProvider.SyncAllSettings();
            }

            // Manual scan
            using (ImUi.SettingDependents(useMidi))
            using (ImUi.SettingRow(Language.setting_midi_device_scan_devices, width: ImUi.GetIconButtonWidth(FontAwesomeIcon.Sync)))
            {
                if (ImUi.IconButtonStyled(FontAwesomeIcon.Sync, ImUiTone.Success, "##MidiScanBtn", Language.setting_midi_device_scan_devices))
                    mgr.TriggerManualScan();
            }

            // Same shortcut as the music control panel of the main window
            using (ImUi.SettingRow("Live Perform", "Play the device on several clients", ImUi.GetIconButtonWidth(FontAwesomeIcon.Random)))
            {
                if (ImUi.IconButtonStyled(FontAwesomeIcon.Random, ImUiTone.Primary, "##MidiOpenLiveInput", "Live Perform: play the device on several clients"))
                    Windows.Toggle<LiveInputWindow>();
            }
        }

        ImGui.Spacing();

        using (ImUi.Card(Language.setting_midi_devices_title, FontAwesomeIcon.Keyboard))
        {
            using (ImRaii.Disabled(!useMidi))
            {
                var devices = InputDeviceManager.Devices;
                var deviceNames = devices.Select(d => d.DeviceName()).ToArray();

                // Keep the combo index in sync with whatever is currently active.
                var current = InputDeviceManager.CurrentInputDevice;
                var currentName = current?.DeviceName() ?? string.Empty;
                var currentIdx = current is null ? -1 : System.Array.IndexOf(deviceNames, currentName);
                if (currentIdx != _selectedDeviceIndex)
                    _selectedDeviceIndex = currentIdx;

                var previewLabel = current is null ? "None" : currentName;
                using (ImUi.SettingRow(Language.setting_midi_devices_title))
                using (var combo = ImRaii.Combo("##MidiDeviceCombo", previewLabel))
                {
                    if (combo)
                    {
                        // "None" option - disconnects the current device.
                        bool noneSelected = current is null;
                        if (ImGui.Selectable("None##device_none", noneSelected))
                        {
                            mgr.DisposeCurrentInputDevice();
                            cfg.LastUsedMidiDeviceName = string.Empty;
                            _selectedDeviceIndex = -1;
                            Config.SaveInBackground();
                        }

                        for (int i = 0; i < devices.Length; i++)
                        {
                            bool isSelected = i == _selectedDeviceIndex;
                            if (ImGui.Selectable($"{deviceNames[i]}##device_{i}", isSelected))
                            {
                                _selectedDeviceIndex = i;
                                mgr.SetDevice(devices[i]);
                                Config.SaveInBackground();
                            }
                        }
                    }
                }

                ImGui.Spacing();

                // Status row
                if (current is not null)
                {
                    bool listening = mgr.IsListeningForEvents;

                    ImGui.Text(Language.main_status_listening_midi_device);
                    ImGui.SameLine();
                    using (ImRaii.PushColor(ImGuiCol.Text, listening
                        ? Style.Colors.GrassGreen
                        : Style.Colors.Yellow))
                    {
                        ImGui.Text(currentName);
                    }

                    ImGui.SameLine();
                    var badge = listening ? "(listening)" : "(not listening)";
                    using (ImRaii.PushColor(ImGuiCol.Text, listening
                        ? Style.Colors.GrassGreen
                        : Style.Colors.Yellow))
                    {
                        ImGui.Text(badge);
                    }

                    ImGui.Spacing();

                    // Disconnect button
                    if (ImUi.ButtonStyled($"{Language.setting_midi_device_disconnect_devices}##MidiDeviceDisconnect", ImUiTone.Danger))
                    {
                        mgr.DisposeCurrentInputDevice();
                        cfg.LastUsedMidiDeviceName = string.Empty;
                        _selectedDeviceIndex = -1;
                        Config.SaveInBackground();
                    }
                }
                else
                {
                    using (ImRaii.PushColor(ImGuiCol.Text, Style.Colors.Gray))
                        ImGui.Text(Language.setting_midi_device_status_not_connected);
                }
            }
        }
    }
}
