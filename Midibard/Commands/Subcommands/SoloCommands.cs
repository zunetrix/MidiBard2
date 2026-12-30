using MidiBard.SoloSync;

namespace MidiBard;

/// <summary>/midibard solosync subcommands: the Solo Sync session hosted here.</summary>
[AutoConstruct]
internal sealed partial class SoloCommands : ISubcommandGroup
{
    private const string Root = PluginCommandManager.Root;

    private readonly SoloSyncService _solo;
    private readonly WindowManager _windows;

    public void Register(SubcommandRegistry r)
    {
        r.Add("solosync", ctx => Solo(ctx))
            .WithUsage($"{Root} solosync [play|pause|stop|leave]")
            .Describe("Solo Sync: no argument toggles its window; play / pause / stop control the session hosted here")
            // Only testers know about Solo Sync for now: remove this line, and bring its More options item back, to announce it
            .Hide();
    }

    private void Solo(CommandContext ctx)
    {
        if (!ctx.Has(1))
        {
            _windows.Toggle<SoloSyncWindow>();
            return;
        }

        var action = ctx[1].ToLowerInvariant();
        if (action is "play" or "pause" or "stop" && !_solo.IsHost)
        {
            ctx.Error("No Solo Sync session hosted here: open a song in its window first.");
            return;
        }

        switch (action)
        {
            case "play":
                _solo.Play();
                break;
            case "pause":
                _solo.Pause();
                break;
            case "stop":
                _solo.Stop();
                break;
            case "leave":
                _solo.Leave();
                break;
            default:
                ctx.Fail($"unknown option \"{ctx[1]}\"");
                break;
        }
    }
}
