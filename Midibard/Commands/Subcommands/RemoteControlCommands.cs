using System;

using MidiBard.RemoteControl;

namespace MidiBard;

/// <summary>/midibard subcommands: remote control server and tunnel.</summary>
/// <remarks>
/// Both switches are process-local (not saved, not IPC-synced), like the checkboxes in Settings > Remote control.
/// No argument toggles.
/// </remarks>
[AutoConstruct]
internal sealed partial class RemoteControlCommands : ISubcommandGroup
{
    private const string Root = PluginCommandManager.Root;

    /// <summary>Usage lines, also shown in the help of the Settings > Remote control checkboxes.</summary>
    public const string RemoteUsage = $"{Root} remote [on|off|toggle]";
    public const string TunnelUsage = $"{Root} tunnel [on|off|toggle]";

    private readonly Configuration _config;
    private readonly RemoteControlHost _remoteControl;

    public void Register(SubcommandRegistry r)
    {
        r.Add("remote", ctx => Dispatch(ctx, SetServer, () => _config.RemoteControlEnabled))
            .WithUsage(RemoteUsage)
            .Describe("Turn the remote control server on or off on this client (no argument toggles)");
        r.Add("tunnel", ctx => Dispatch(ctx, SetTunnel, () => _config.TunnelEnabled))
            .WithUsage(TunnelUsage)
            .Describe("Turn the tunnel on or off on this client; on also starts the remote server (no argument toggles)");
    }

    private static void Dispatch(CommandContext ctx, Action<bool> set, Func<bool> isOn)
    {
        if (!ctx.Has(1))
        {
            set(!isOn());
            return;
        }

        ctx.Switch(1, () => set(true), () => set(false), () => set(!isOn()));
    }

    private void SetServer(bool enabled)
    {
        _config.RemoteControlEnabled = enabled;
        _remoteControl.RefreshServer();
        // the tunnel runs only while the server listens: restart it with the server, or stop it
        _remoteControl.RefreshTunnel();
        PrintServerStatus();
        if (_config.TunnelEnabled)
            PrintTunnelStatus();
    }

    private void SetTunnel(bool enabled)
    {
        if (enabled && string.IsNullOrWhiteSpace(_config.TunnelCommand))
        {
            Chat.PrintError("No tunnel command is set. Set one in Settings > Remote control > Tunnel settings.");
            return;
        }

        _config.TunnelEnabled = enabled;
        if (enabled && !_config.RemoteControlEnabled)
        {
            _config.RemoteControlEnabled = true;
            _remoteControl.RefreshServer();
            PrintServerStatus();
        }

        _remoteControl.RefreshTunnel();
        PrintTunnelStatus();
    }

    private void PrintServerStatus()
    {
        if (_config.RemoteControlEnabled && !_remoteControl.IsListening)
            Chat.PrintError($"Remote control server: {_remoteControl.StatusText}");
        else
            Chat.Print($"Remote control server: {_remoteControl.StatusText}");
    }

    private void PrintTunnelStatus() => Chat.Print($"Tunnel: {_remoteControl.TunnelStatusText}");
}
