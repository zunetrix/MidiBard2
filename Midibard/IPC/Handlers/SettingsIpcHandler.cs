using System.Globalization;

using MidiBard.Control.MidiControl;
using MidiBard.Managers;

namespace MidiBard.Ipc;

/// <summary>Applies the settings messages: the synced config, the default performer, game options and the window.</summary>
[AutoConstruct]
internal sealed partial class SettingsIpcHandler : IIpcHandler
{
    private readonly Configuration _config;
    private readonly PlaylistNavigator _navigator;
    private readonly PlaylistManager _playlistManager;
    private readonly EnsembleTiming _timing;
    private readonly MidiFileConfigManager _midiFileConfigManager;
    private readonly PlaybackSession _session;
    private readonly IUiNavigator _ui;
    private readonly WindowManager _windows;

    [IpcHandle(IpcMessageType.SyncAllSettings)]
    private void HandleSyncAllSettings(IpcMessage message)
    {
        var previousPlayMode = (PlayMode)_config.PlayMode;
        _config.UpdateFromJson(message.StringData[0]);
        _navigator.OnPlayModeChanged(previousPlayMode, (PlayMode)_config.PlayMode);
        if (bool.TryParse(message.StringData[1], out var save) && save)
            _config.Save();

        // Invalidate the compensation cache so new InstrumentCompensationOverrides take effect immediately.
        _timing.InvalidateCompensationCache();

        // The leader entered Temp mode: switch to the temp playlist too, so the songs it pushes next
        // land there. Leaving Temp mode needs nothing here: the leader sends LoadPlaylist with its
        // saved playlist, and loading it ends Temp mode.
        if (_config.TempPlaylistMode && _navigator.CurrentPlaylist?.IsTemp != true)
            _playlistManager.EnterTempPlaylist();
    }

    [IpcHandle(IpcMessageType.ChangelogSeen)]
    private void HandleChangelogSeen(IpcMessage message)
    {
        // the sender saved the file; keep the value in memory so this client does not write the old one back
        _config.LastSeenChangelogVersion = message.StringData[0];
        if (!Changelog.HasUnseen(_config))
            _windows.Close<ChangelogWindow>();
    }

    [IpcHandle(IpcMessageType.UpdateDefaultPerformer)]
    private void HandleUpdateDefaultPerformer(IpcMessage message)
    {
        _midiFileConfigManager.defaultPerformer = message.StringData[0].JsonDeserialize<DefaultPerformer>();
        if (_session.IsLoaded)
            _session.Current.MidiFileConfig = _session.Current.ReloadMidiFileConfig(_session.Current.MidiFileConfig);
    }

    [IpcHandle(IpcMessageType.SetOption)]
    private void HandleSetOption(IpcMessage message)
    {
        DalamudApi.GameConfig.System.Set(message.StringData[0], uint.Parse(message.StringData[1]));
    }

    [IpcHandle(IpcMessageType.KeyboardSettings)]
    private void HandleKeyboardSettings(IpcMessage message)
    {
        float? scale = float.TryParse(message.StringData[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedScale) ? parsedScale : null;
        bool? wide = bool.TryParse(message.StringData[1], out var parsedWide) ? parsedWide : null;
        // the scale changes an open keyboard at once, otherwise it is saved for the next time it opens;
        // the mode always shows the next time the keyboard opens
        DalamudApi.Framework.RunOnTick(() =>
        {
            if (wide is { } w)
                Playlib.SetKeyboardWideMode(w);
            if (scale is { } s)
                Playlib.SetKeyboardScale(s);
        });
    }

    [IpcHandle(IpcMessageType.ShowWindow)]
    private void HandleShowWindow(IpcMessage message)
    {
        var nCmdShow = message.DataStruct<WindowsApi.ShowWindowCommand>();
        var hWnd = DalamudApi.PluginInterface.UiBuilder.WindowHandlePtr;
        var isIconic = WindowsApi.IsIconic(hWnd);
        switch (nCmdShow)
        {
            case WindowsApi.ShowWindowCommand.SW_RESTORE when isIconic:
                _ui.OpenMainWindow(focus: false);
                WindowsApi.ShowWindow(hWnd, nCmdShow);
                break;
            case WindowsApi.ShowWindowCommand.SW_MINIMIZE when !isIconic:
                _ui.CloseMainWindow();
                WindowsApi.ShowWindow(hWnd, nCmdShow);
                break;
        }
    }
}
