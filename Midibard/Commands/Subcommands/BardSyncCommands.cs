using MidiBard.BardSync;

namespace MidiBard;

/// <summary>/midibard bardsync subcommands: the Bard Sync session hosted here.</summary>
[AutoConstruct]
internal sealed partial class BardSyncCommands : ISubcommandGroup
{
    private const string Root = PluginCommandManager.Root;

    private readonly BardSyncService _sync;
    private readonly WindowManager _windows;

    public void Register(SubcommandRegistry r)
    {
        r.Add("bardsync", ctx => Run(ctx))
            // The name testers know
            .Alias("solosync")
            .WithUsage($"{Root} bardsync [play|pause|stop|leave]")
            .Describe("Bard Sync: no argument toggles its window; play / pause / stop control the session hosted here")
            // Only testers know about Bard Sync for now: remove this line, and bring its More options item back, to announce it
            .Hide();
    }

    private void Run(CommandContext ctx)
    {
        if (!ctx.Has(1))
        {
            _windows.Toggle<BardSyncWindow>();
            return;
        }

        var action = ctx[1].ToLowerInvariant();
        if (action is "play" or "pause" or "stop" && !_sync.IsHost)
        {
            ctx.Error("No Bard Sync session hosted here: open a song in its window first.");
            return;
        }

        switch (action)
        {
            case "play":
                _sync.Play();
                break;
            case "pause":
                _sync.Pause();
                break;
            case "stop":
                _sync.Stop();
                break;
            case "leave":
                _sync.Leave();
                break;
            default:
                ctx.Fail($"unknown option \"{ctx[1]}\"");
                break;
        }
    }
}
