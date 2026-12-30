using System;
using System.Linq;

using MidiBard.LiveInput;

namespace MidiBard;

/// <summary>/midibard live subcommands: the live input session.</summary>
[AutoConstruct]
internal sealed partial class LiveCommands : ISubcommandGroup
{
    private const string Root = PluginCommandManager.Root;

    private readonly Configuration _config;
    private readonly LiveInputService _live;
    private readonly WindowManager _windows;

    public void Register(SubcommandRegistry r)
    {
        r.Add("live", ctx => Live(ctx))
            .WithUsage($"{Root} live [on|off|solo|ensemble|start|stop|equip|unequip|panic|preset <name>]")
            .Describe("Live Perform: no argument toggles its window; on starts the selected preset in its mode (equips); start / stop begin or stop the ensemble");
    }

    private void Live(CommandContext ctx)
    {
        if (!ctx.Has(1))
        {
            _windows.Toggle<LiveInputWindow>();
            return;
        }

        switch (ctx[1].ToLowerInvariant())
        {
            case "on":
                Start(ctx, null);
                break;
            case "solo":
                Start(ctx, LiveMode.Solo);
                break;
            case "ensemble":
                Start(ctx, LiveMode.Ensemble);
                break;
            case "start":
                if (!_live.State.IsHost || !_live.State.IsEnsemble)
                    ctx.Error("No live ensemble session hosted here: use live ensemble first.");
                else
                    _live.BeginEnsemble();
                break;
            case "stop":
                if (_live.State.IsHost)
                    _live.StopEnsemble();
                break;
            case "equip":
                if (_live.SelectedPreset() is { } preset)
                    _live.EquipAll(preset);
                else
                    ctx.Error("No live preset: create one in the Live Perform window.");
                break;
            case "unequip":
                _live.UnequipAll();
                break;
            case "off":
                _live.Stop();
                break;
            case "panic":
                _live.Panic();
                break;
            case "preset":
                SelectPreset(ctx);
                break;
            default:
                ctx.Fail($"unknown option \"{ctx[1]}\"");
                break;
        }
    }

    private void Start(CommandContext ctx, LiveMode? mode)
    {
        if (_live.SelectedPreset() is not { } preset)
        {
            ctx.Error("No live preset: create one in the Live Perform window.");
            return;
        }
        _live.Start(preset, mode ?? preset.DefaultMode);
    }

    private void SelectPreset(CommandContext ctx)
    {
        var name = ctx.Rest(2).Trim();
        var preset = _config.LiveRoutingPresets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (preset == null)
        {
            ctx.Error($"No live preset named \"{name}\".");
            return;
        }
        _config.LiveSelectedPreset = preset.Name;
        _live.SavePresets();
        if (_live.State.IsHost)
            _live.UpdatePreset(preset);
    }
}
