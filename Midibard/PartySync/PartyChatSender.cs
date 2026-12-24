using System;

namespace MidiBard.PartySync;

/// <summary>Sends the party chat commands of play on multiple devices (<see cref="PartyChatProtocol"/>).</summary>
[AutoConstruct]
internal sealed partial class PartyChatSender
{
    private readonly IPartyService _party;
    private readonly Configuration _config;

    private readonly SentMessages _applied = new();

    /// <summary>The local player leads the party and plays on multiple devices: the others obey its commands.</summary>
    public bool CanCommandParty => _config.playOnMultipleDevices && _party.Current.IsPartyLeader;

    /// <summary>True when a received message is the echo of one this client sent and already applied.</summary>
    public bool TryTakeEcho(string message) => _applied.TryTakeEcho(message.Trim(), DateTime.UtcNow);

    /// <summary>
    /// Sends "/p mb &lt;command&gt;" as if typed: every party member with play on multiple devices on, this client
    /// included, runs it.
    /// </summary>
    public void SendCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command) || !_party.Current.IsInParty)
            return;

        Chat.SendMessage($"/p {PartyChatProtocol.Prefix} {command.Trim()}");
    }

    /// <summary>Sends a command this client already applied: its echo is ignored.</summary>
    public void SendApplied(string command)
    {
        _applied.Add($"{PartyChatProtocol.Prefix} {command}", DateTime.UtcNow);
        SendCommand(command);
    }

    /// <summary>Turns play on multiple devices on or off for the party. Leader only, whatever this client's own setting.</summary>
    public void SendPlayOnMultipleDevices(bool isOn)
    {
        if (_party.Current.IsPartyLeader)
            SendCommand($"{PartyChatProtocol.PlayOnMultipleDevices} {(isOn ? "on" : "off")}");
    }

    /// <summary>Tells the other devices to load a song; this client loads it on its own.</summary>
    /// <param name="song">The song as <see cref="PlaylistSongLocator.Reference"/> gives it.</param>
    public void SendLoad(string song)
    {
        if (CanCommandParty)
            SendApplied($"{PartyChatProtocol.Load} {song}");
    }

    /// <summary>The same for a member who does not lead the party; the leader sends <see cref="SendLoad"/>.</summary>
    public void SendMemberLoad(string song)
    {
        if (_config.playOnMultipleDevices && _party.Current is { IsInParty: true, IsPartyLeader: false })
            SendApplied($"{PartyChatProtocol.Load} {song}");
    }

    /// <summary>Every client, this one included, stops and unequips; false when nothing was sent.</summary>
    public bool SendClose()
    {
        if (!CanCommandParty)
            return false;

        SendCommand(PartyChatProtocol.Close);
        return true;
    }

    /// <summary>Tells the other devices to download and load a song; this client downloads it on its own.</summary>
    public void SendDownloadSong(string url)
    {
        if (CanCommandParty)
            SendApplied($"{PartyChatProtocol.DownloadSong} {url}");
    }

    /// <summary>
    /// Arms the heartbeat sync of the party members on other machines. Uses the character name instead of the
    /// entity id, to keep internal ids out of party chat.
    /// </summary>
    public void SendArmSync()
    {
        if (!_config.UseHeartbeatSync)
            return;

        var localPlayer = DalamudApi.ObjectTable.LocalPlayer;
        if (localPlayer == null)
            return;

        var nameWorld = localPlayer.GetPlayerNameWorld() ?? localPlayer.Name.TextValue;
        SendCommand($"{PartyChatProtocol.ArmSync} \"{nameWorld}\"");
    }
}
