using MidiBard.Control.CharacterControl;
using MidiBard.Control.MidiControl;
using MidiBard.Ipc;
using MidiBard.Managers;
using MidiBard.Util;

namespace MidiBard;

/// <summary>/midibard subcommands: instruments and ensemble.</summary>
[AutoConstruct]
internal sealed partial class PerformanceCommands : ISubcommandGroup
{
    private const string Root = PluginCommandManager.Root;

    private readonly Configuration _config;
    private readonly EnsembleController _ensemble;
    private readonly IpcProvider _ipc;
    private readonly PlaybackSession _session;
    private readonly InstrumentSwitcher _instrumentSwitcher;

    public void Register(SubcommandRegistry r)
    {
        r.Add("cancel", _ => PerformActions.DoPerformActionOnTick(0)).Describe("Leave performance mode");
        r.Add("perform", ctx => Perform(ctx)).Requires(1).WithUsage($"{Root} perform <instrument name|id|cancel>")
            .Describe("Equip an instrument");
        r.Add("startensemble", _ => _ensemble.BeginReadyCheck()).Describe("Start the ensemble ready check");
        r.Add("stopensemble", _ => _ensemble.BroadcastUnequipInstruments()).Describe("Stop the ensemble on every client");
        r.Add("updateinstrument", ctx =>
        {
            if (_session.Current?.MidiFileConfig is { } midiFileConfig)
            {
                _ipc.UpdateMidiFileConfig(midiFileConfig);
                // the clients on other computers get it through party chat
                if (_config.playOnMultipleDevices)
                    _ensemble.BroadcastEquipInstruments();
            }
            else
                ctx.Error("No song is loaded.");
        }).Describe("Send the current song's track setup to every client");
    }

    private void Perform(CommandContext ctx)
    {
        var instrumentInput = ctx[1];
        if (instrumentInput == "cancel")
            PerformActions.DoPerformActionOnTick(0);
        else if (uint.TryParse(instrumentInput, out var id) && id < InstrumentHelper.InstrumentStrings.Length)
            _instrumentSwitcher.SwitchToContinue(id);
        else if (_instrumentSwitcher.TryParseInstrumentName(instrumentInput, out var byName))
            _instrumentSwitcher.SwitchToContinue(byName);
        else
            ctx.Fail($"unknown instrument \"{instrumentInput}\"");
    }
}
