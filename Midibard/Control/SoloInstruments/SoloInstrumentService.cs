using System;
using System.Threading.Tasks;

using Dalamud.Plugin.Services;

using FFXIVClientStructs.FFXIV.Client.UI.Agent;

using Melanchall.DryWetMidi.Interaction;

using MidiBard.BardSync;
using MidiBard.Control.CharacterControl;
using MidiBard.Control.MidiControl;
using MidiBard.LiveInput;
using MidiBard.Managers;
using MidiBard.Structs;

namespace MidiBard.Control.SoloInstruments;

/// <summary>
/// The optional instrument switch of a solo player: holds the instrument the song needs at each moment, without stopping
/// it. Does nothing in an ensemble, a live session or Bard Sync, which choose the instrument themselves.
/// </summary>
internal sealed class SoloInstrumentService(
    Configuration config,
    PlaybackSession session,
    EnsembleTiming timing,
    LiveSessionState live,
    BardSyncState bardSync,
    InstrumentSwitcher switcher,
    BardPlayDevice device,
    SoloInstrumentPlans plans) : IFrameworkTickable
{
    /// <summary>After a change that did not work (the game refuses it in some states), wait this long to try again.</summary>
    private const double RetryMs = 3000;

    private bool _ensemble;
    private uint _target;
    private double _nextTryMs;
    private double _lastRunningMs;
    private volatile bool _equipRequested;

    /// <summary>The song needs another instrument, but it can't be taken while the character moves.</summary>
    public bool WaitsForStop { get; private set; }

    /// <summary>Takes the instrument the stopped song needs, also when none is held: the user chose other tracks.</summary>
    public void Equip() => _equipRequested = true;

    public void Tick(IFramework framework)
    {
        var requested = _equipRequested;
        _equipRequested = false;
        var now = SyncClock.NowMs;
        var running = session.IsRunning;
        // An ensemble that ended can leave its song running for a moment: that is not solo
        _ensemble = timing.IsRunning || (_ensemble && running);
        var plan = _ensemble || live.IsActive || bardSync.IsActive ? null : plans.GetPlan();
        plans.Active = running ? plan : null;
        WaitsForStop = false;
        if (running)
            _lastRunningMs = now;
        if (plan == null)
        {
            _target = 0;
            return;
        }

        if (GetPosition(running, now) is not { } position)
            return;
        var instrument = plan.InstrumentAt(position);
        var changed = instrument != _target;

        if (IsEquipped(instrument))
        {
            _target = instrument;
            return;
        }

        // While stopped, only once and for someone who is performing: the user may put the instrument away or take another
        // one. In a party the stopped song may be waiting for an ensemble.
        if (!running && !requested && (!changed || !AgentPerformanceMode.IsInPerformanceMode || Plugin.Party.Current.IsInParty))
            return;
        if (switcher.SwitchingInstrument)
        {
            _equipRequested = requested;
            return;
        }

        if (running && !changed && now < _nextTryMs)
            return;
        // Holding an instrument the character can't walk
        if (!AgentPerformanceMode.IsInPerformanceMode && IsMoving())
        {
            WaitsForStop = running;
            return;
        }

        _target = instrument;
        _nextTryMs = now + RetryMs;
        device.ReleaseHeldKey();
        _ = SwitchAsync(instrument);
    }

    // Played time, as in the plan. Null at the end of a song that will not play again.
    private double? GetPosition(bool running, double now)
    {
        var playback = session.Current;
        var time = playback.GetCurrentTime<MidiTimeSpan>();
        if (!running && time.TimeSpan >= (playback.GetDuration<MidiTimeSpan>()?.TimeSpan ?? 0))
        {
            // The others still hear the last notes: putting the instrument away now would cut them
            var again = (PlayMode)config.PlayMode == PlayMode.SingleRepeat && now - _lastRunningMs > InstrumentSwitchPlanner.HeardMs;
            return again ? 0 : null;
        }

        return playback.GetCurrentTimeSpan().TotalMilliseconds / playback.Speed;
    }

    private async Task SwitchAsync(uint instrument)
    {
        try
        {
            await switcher.SwitchToAsync(instrument);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[SoloInstruments] could not change the instrument");
        }
    }

    private static bool IsEquipped(uint instrument)
        => AgentPerformanceMode.IsInPerformanceMode && InstrumentSwitchPlanner.CanShareInstrument(PerformanceState.CurrentInstrument, instrument);

    private static unsafe bool IsMoving()
    {
        var map = AgentMap.Instance();
        return map != null && map->IsPlayerMoving;
    }
}
