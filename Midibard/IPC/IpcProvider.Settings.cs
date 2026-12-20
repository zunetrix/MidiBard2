using System.Globalization;

using MidiBard.Managers;

namespace MidiBard.Ipc;

internal partial class IpcProvider
{
    /// <summary>
    /// The "don't show the changelog again" choice. Every client on this PC shares the config file, so all of them take it,
    /// with or without Sync Clients: a client that kept the old value would write it back on its next save.
    /// </summary>
    public void SyncChangelogSeen(string version)
    {
        var message = IpcMessage.Create(IpcMessageType.ChangelogSeen, version).Serialize();
        _bus.Broadcast(message, includeSelf: false);
    }

    /// <summary>
    /// The performance keyboard scale and mode (Wide or mini), to every client on this PC: the "apply to all clients"
    /// button of Settings > Performance is an explicit request, so it is sent with or without Sync Clients.
    /// A null value is left as it is on the other clients.
    /// </summary>
    public void SyncKeyboardSettings(float? scale, bool? wide)
    {
        var message = IpcMessage.Create(IpcMessageType.KeyboardSettings,
            scale?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            wide?.ToString() ?? string.Empty).Serialize();
        _bus.Broadcast(message, includeSelf: false);
    }

    public void SyncAllSettings()
    {
        _config.Save();
        if (!Plugin.Party.Current.IsPartyLeader) return;
        var message = IpcMessage.Create(
            IpcMessageType.SyncAllSettings,
            _config.JsonSerialize(),
            _config.SaveConfigAfterSync.ToString()
        ).Serialize();
        BroadCast(message, includeSelf: false);
    }

    public void UpdateDefaultPerformer(DefaultPerformer defaultPerformer)
    {
        var message = IpcMessage.Create(IpcMessageType.UpdateDefaultPerformer, defaultPerformer.JsonSerialize()).Serialize();
        BroadCast(message, includeSelf: true);
    }

    public void SetOption(string option, int value, bool includeSelf)
    {
        var message = IpcMessage.Create(IpcMessageType.SetOption, option, value.ToString()).Serialize();
        BroadCast(message, includeSelf: includeSelf);
    }

    public void ShowWindow(WindowsApi.ShowWindowCommand option)
    {
        var message = IpcMessage.Create(IpcMessageType.ShowWindow, option).Serialize();
        BroadCast(message);
    }
}
