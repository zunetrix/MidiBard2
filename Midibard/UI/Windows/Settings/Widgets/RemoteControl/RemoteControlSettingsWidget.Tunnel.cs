using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Resources;

namespace MidiBard;

internal sealed partial class RemoteControlSettingsWidget
{
    // Tunnel on/off lives in the Server section, next to the server toggle it depends on.
    private void DrawTunnelToggle(Configuration cfg)
    {
        using (ImRaii.Disabled(!cfg.RemoteControlEnabled))
        {
            var tunnelEnabled = cfg.TunnelEnabled;
            if (ImUi.SettingToggle(Language.setting_tunnel_enable_on_client + "##TunnelEnabled", ref tunnelEnabled,
                    $"{Language.setting_tunnel_enable_tooltip}\n\n{RemoteControlCommands.TunnelUsage}"))
            {
                cfg.TunnelEnabled = tunnelEnabled;
                RemoteControl.RefreshTunnel();
            }
        }

        if (!cfg.RemoteControlEnabled)
            ImGui.TextDisabled(EnableServerFirstHint);
    }

    // Tunnel command: set once, so it sits in its own collapsed section.
    private void DrawTunnelSection(Configuration cfg)
    {
        using var card = ImUi.CollapsibleCard(Language.setting_tunnel_title + " settings##RemoteTunnelHeader", FontAwesomeIcon.NetworkWired, defaultOpen: false);
        if (!card.Open) return;

        var tunnelCmd = cfg.TunnelCommand ?? string.Empty;
        var committed = RemoteControlUi.TunnelCommandEditor(ref tunnelCmd, UiText, FileDialogs.FileDialogManager);
        cfg.TunnelCommand = tunnelCmd;
        if (committed)
            ApplyTunnelCommand(cfg);

        ImGui.Spacing();
    }

    private void ApplyTunnelCommand(Configuration cfg)
    {
        IpcProvider.SyncAllSettings();
        if (cfg.TunnelEnabled && cfg.RemoteControlEnabled)
            RemoteControl.RefreshTunnel();
    }
}
