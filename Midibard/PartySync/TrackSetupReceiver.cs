using System;
using System.Linq;
using System.Threading.Tasks;

using Dalamud.Interface.ImGuiNotification;

using MidiBard.Control.CharacterControl;
using MidiBard.Control.MidiControl;
using MidiBard.Managers;
using MidiBard.Resources;
using MidiBard.Util;

namespace MidiBard.PartySync;

/// <summary>
/// Applies the track setup the party leader sent through chat: enables this client's tracks and equips its
/// instrument. It changes only the loaded song's setup in memory; this computer's saved config stays as it is.
/// </summary>
[AutoConstruct]
internal sealed partial class TrackSetupReceiver
{
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(10);
    private const int PollMs = 100;

    private readonly IPartyService _party;
    private readonly PlaybackSession _session;
    private readonly LoadedSongNumber _loadedSong;
    private readonly MidiFileConfigManager _midiFileConfigs;
    private readonly InstrumentSwitcher _instrumentSwitcher;

    private readonly TrackSetupAssembler _assembler = new();
    private int _version;

    /// <param name="songLoad">The song load the party asked for last: its own setup must not overwrite this one.</param>
    public void Receive(string[] args, Task songLoad)
    {
        if (TrackSetup.Parse(args) is not { } message)
        {
            DalamudApi.PluginLog.Warning($"[PartySync] Invalid track setup: {string.Join(' ', args)}");
            return;
        }

        if (_assembler.Add(message) is { } setup)
            _ = ApplyWhenLoadedAsync(setup, songLoad, ++_version);
    }

    private async Task ApplyWhenLoadedAsync(TrackSetupMessage setup, Task songLoad, int version)
    {
        try
        {
            var deadline = DateTime.UtcNow + LoadTimeout;
            await Task.WhenAny(songLoad, Task.Delay(LoadTimeout));
            while (!IsLoaded(setup.SongNumber) && DateTime.UtcNow < deadline)
                await Task.Delay(PollMs);

            await DalamudApi.Framework.RunOnFrameworkThread(() =>
            {
                // a newer setup replaced this one
                if (version == _version)
                    Apply(setup);
            });
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[PartySync] Error applying the leader's track setup");
        }
    }

    private bool IsLoaded(int songNumber) =>
        _session.IsLoaded && (songNumber == 0 || _loadedSong.Get() == songNumber);

    private void Apply(TrackSetupMessage setup)
    {
        var party = _party.Current;
        var playback = _session.Current;
        if (!IsLoaded(setup.SongNumber) || playback == null)
        {
            NotifyIgnored(setup);
            return;
        }

        // null when the song was loaded before joining the party
        var byTrackName = _midiFileConfigs.GetMidiConfigFromTrack(playback.TrackInfos);
        var config = playback.MidiFileConfig ?? _midiFileConfigs.GetMidiConfigFromTrack(playback.TrackInfos);
        if (!TrackSetup.TryApply(config, byTrackName, setup.Parts, party))
        {
            NotifyIgnored(setup);
            return;
        }

        playback.MidiFileConfig = config;
        playback.SyncTrackStatusWithMidiFileConfig();

        if (party.Local is not { } self)
            return;

        // no part in this song: the instrument stays as it is
        var code = TrackSetup.PerformerCode(self);
        var own = setup.Parts.Where(p => p.Performer == code).ToList();
        if (own.Count > 0 && own[0].Instrument < InstrumentHelper.Instruments.Length)
            _instrumentSwitcher.SwitchToContinue(own[0].Instrument);
    }

    private static void NotifyIgnored(TrackSetupMessage setup)
    {
        DalamudApi.PluginLog.Warning($"[PartySync] Track setup for song {setup.SongNumber} ignored: another song is loaded");
        DalamudApi.ShowNotification(
            string.Format(Language.pmd_tracks_other_song, setup.SongNumber), NotificationType.Warning, 8000);
    }
}
