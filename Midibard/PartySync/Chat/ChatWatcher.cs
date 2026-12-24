using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;

using Dalamud.Game.Text;
using Dalamud.Interface.ImGuiNotification;

using MidiBard.Control.MidiControl;
using MidiBard.Control.SongFlow;
using MidiBard.Managers;
using MidiBard.OnlineLibrary;
using MidiBard.Resources;
using MidiBard.Structs;

namespace MidiBard.PartySync;

/// <summary>
/// Runs the party chat commands of play on multiple devices ("mb &lt;command&gt;", see <see cref="PartyChatProtocol"/>).
/// They come from the party leader, except the few open to every member. <see cref="PartyChatSender"/> sends them.
/// </summary>
[AutoConstruct]
internal sealed partial class ChatWatcher : IDisposable
{
    private readonly IPartyService _party;
    private readonly Configuration _config;
    private readonly PlaybackSession _session;
    private readonly SongFlowCoordinator _songFlow;
    private readonly SongPlayer _songPlayer;
    private readonly EnsembleController _ensemble;
    private readonly EnsembleManager _ensembleManager;
    private readonly PlaylistManager _playlistManager;
    private readonly TrackSetupReceiver _trackSetup;
    private readonly PlaylistSongLocator _songs;
    private readonly MidiFileConfigManager _midiFileConfigManager;
    private readonly OnlineLibraryService _onlineLibrary;
    private readonly PartyChatSender _sender;
    private readonly IUiNavigator _ui;

    private readonly Dictionary<string, (Action<string[]> Run, bool NeedsOption)> _commands = new(StringComparer.OrdinalIgnoreCase);

    // the last song the party asked for
    private Task _songLoad = Task.CompletedTask;

    // party chat only; tokens are split on whitespace
    private readonly ChatCommandRouter _router = new(DalamudApi.ChatGui, DalamudApi.PluginLog)
    {
        ChannelFilter = type => type == XivChatType.Party,
        TextSelector = message => message.Message.ToString(),
    };

    [AutoPostConstruct]
    private void RegisterCommands()
    {
        // turns the option on, so it runs while the option is off
        Register(PartyChatProtocol.PlayOnMultipleDevices, HandlePlayOnMultipleDevices, needsOption: false);
        // has its own setting
        Register(PartyChatProtocol.ArmSync, HandleArmSync, needsOption: false);

        Register(PartyChatProtocol.Load, HandleLoad);
        Register(TrackSetup.Command, args => _trackSetup.Receive(args, _songLoad));
        Register(PartyChatProtocol.Play, _ => _songFlow.PlayPause());
        // every client applies the stop it received: re-broadcasting would make each one send a close
        Register(PartyChatProtocol.Stop, _ => _songFlow.Stop(unequipInstrument: true, broadcast: false));
        Register(PartyChatProtocol.Close, _ => _songFlow.Close());
        Register(PartyChatProtocol.Ensemble, HandleEnsemble);
        Register(PartyChatProtocol.Speed, HandleSpeed);
        Register(PartyChatProtocol.Transpose, HandleTranspose);
        Register(PartyChatProtocol.Playlist, HandlePlaylist);
        Register(PartyChatProtocol.UpdateDefaultPerformer, _ => _midiFileConfigManager.LoadDefaultPerformer());
        Register(PartyChatProtocol.DownloadSong, HandleDownloadSong);

        _router.Register(PartyChatProtocol.Prefix, HandleMessage);
    }

    private void Register(string command, Action<string[]> run, bool needsOption = true) =>
        _commands[command] = (run, needsOption);

    public void Dispose()
    {
        _router.Dispose();
    }

    private void HandleMessage(ChatCommandContext context)
    {
        if (context.Args.Length == 0 || context.Message is not { } message ||
            !_commands.TryGetValue(context.Args[0], out var command))
        {
            return;
        }

        if (command.NeedsOption && !_config.playOnMultipleDevices)
            return;

        var party = _party.Current;
        var sender = PartyChatProtocol.ResolveSender(
            ChatSender.GetPlayerLinkName(message.Sender),
            ChatSender.FromText(message.Sender.TextValue),
            party);

        var args = context.Args[1..];
        if (sender is not { } member ||
            (!member.IsLeader && !PartyChatProtocol.IsOpenToMembers(context.Args[0], args)))
        {
            DalamudApi.PluginLog.Debug($"[ChatWatcher] Ignored '{context.Args[0]}': not from the party leader");
            return;
        }

        // a member's pick must not cut a running performance
        if (!member.IsLeader && context.Args[0].Equals(PartyChatProtocol.Load, StringComparison.OrdinalIgnoreCase) &&
            AgentPerformanceMetronome.IsEnsembleModeRunning)
        {
            return;
        }

        if (member.ContentId == party.LocalContentId && _sender.TryTakeEcho(message.Message.ToString()))
            return;

        command.Run(args);
    }

    private void HandlePlayOnMultipleDevices(string[] args)
    {
        if (args.Length < 1)
            return;

        if (args[0].Equals("on", StringComparison.OrdinalIgnoreCase))
            _config.playOnMultipleDevices = true;
        else if (args[0].Equals("off", StringComparison.OrdinalIgnoreCase))
            _config.playOnMultipleDevices = false;
    }

    private void HandleLoad(string[] args)
    {
        if (args.Length < 1 || !int.TryParse(args[0], out var songNumber))
            return;

        var songIndex = _songs.Find(songNumber, args.Length > 1 ? args[1].ToLowerInvariant() : null);
        if (songIndex < 0)
        {
            DalamudApi.PluginLog.Warning($"[ChatWatcher] Song not in this playlist: {string.Join(' ', args)}");
            DalamudApi.ShowNotification(string.Format(Language.pmd_song_not_found, songNumber), NotificationType.Warning, 8000);
            return;
        }

        _songPlayer.StopLrc();
        // the song came from the party: do not send it again
        _songLoad = _playlistManager.LoadPlayback(songIndex, sync: false);
        _ui.OpenMainWindow(focus: false);
    }

    private void HandleEnsemble(string[] args)
    {
        if (args.Length < 1)
            return;

        // only the leader can begin the ready check
        if (args[0].Equals("start", StringComparison.OrdinalIgnoreCase) && _party.Current.IsPartyLeader)
            _ensemble.BeginReadyCheck();
        // every client closes on its own (unequipping ends the ensemble), so no close follows
        else if (args[0].Equals("stop", StringComparison.OrdinalIgnoreCase))
            _songFlow.Close();
    }

    private void HandleSpeed(string[] args)
    {
        if (args.Length >= 1 &&
            float.TryParse(args[0].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var speed))
        {
            _config.PlaySpeed = Math.Max(0.1f, speed);
        }
    }

    private void HandleTranspose(string[] args)
    {
        if (args.Length >= 1 && int.TryParse(args[0], out var transpose))
            _session.SetTransposeGlobal(transpose);
    }

    private void HandlePlaylist(string[] args)
    {
        if (args.Length >= 1 && args[0].Equals("reload", StringComparison.OrdinalIgnoreCase))
            _playlistManager.LoadLastPlaylist();
    }

    private void HandleDownloadSong(string[] args)
    {
        if (args.Length == 0 || !Uri.TryCreate(args[0], UriKind.Absolute, out var url))
            return;

        // The URL comes from another player's chat message: only accept HTTPS downloads from the known library hosts.
        if (!_onlineLibrary.Endpoints.IsTrustedDownload(url))
        {
            DalamudApi.PluginLog.Warning("Ignored download from untrusted URL: {url}", url);
            return;
        }

        // the leader's track setup may arrive before the download ends: it waits for this
        _songLoad = _onlineLibrary.DownloadToPlayback(url);
    }

    private void HandleArmSync(string[] args)
    {
        if (!_config.UseHeartbeatSync) return;

        // Resolve the Name@World string to a local EntityId.
        // 0 = accept any performer (fallback when name not found or not provided).
        uint targetEntityId = args.Length >= 1 ? FindEntityIdByNameWorld(args[0]) : 0;
        _ensembleManager.ArmHeartbeatSync(targetEntityId);
    }

    public static uint FindEntityIdByNameWorld(string nameWorld)
    {
        foreach (var actor in DalamudApi.ObjectTable.PlayerObjects)
        {
            var fullName = actor?.GetPlayerNameWorld();
            if (fullName == null) continue;

            if (fullName.StartsWith(nameWorld, StringComparison.InvariantCultureIgnoreCase))
                return actor.EntityId;
        }

        DalamudApi.PluginLog.Warning($"[HeartbeatSync] Could not find EntityId for '{nameWorld}' in ObjectTable");
        return 0;
    }
}

