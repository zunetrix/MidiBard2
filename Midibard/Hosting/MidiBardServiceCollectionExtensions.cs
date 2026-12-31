using Dalamud.Plugin.Services;

using Microsoft.Extensions.DependencyInjection;

using MidiBard.BardSync;
using MidiBard.BardSync.Diagnostics;
using MidiBard.BardSync.Link;
using MidiBard.Control;
using MidiBard.Control.CharacterControl;
using MidiBard.Control.MidiControl;
using MidiBard.Control.MidiControl.PlaybackInstance;
using MidiBard.Control.MidiControl.Preview;
using MidiBard.Control.SoloInstruments;
using MidiBard.Control.SongFlow;
using MidiBard.Ipc;
using MidiBard.LiveInput;
using MidiBard.Managers;
using MidiBard.OnlineLibrary;
using MidiBard.PartySync;
using MidiBard.RemoteControl;
using MidiBard.Util.Lyrics;

using ZuneCommon.Peers;
using ZuneCommon.Ui.Anim;

namespace MidiBard.Hosting;

internal static class MidiBardServiceCollectionExtensions
{
    /// <summary>
    /// Registers the plugin's services.
    /// <para>
    /// Two services that call each other take one side as <see cref="System.Lazy{T}"/>
    /// (see <see cref="ZuneCommon.Hosting.ServiceCollectionExtensions.AddLazyResolution"/>); neither may use it
    /// from its constructor.
    /// </para>
    /// <para>
    /// <see cref="Plugin.LoadAsync"/> still resolves the services in a fixed order after the database opens:
    /// some subscribe to game events or start hooks in their constructors.
    /// The container disposes them in reverse order of creation.
    /// </para>
    /// </summary>
    public static IServiceCollection AddMidiBard(this IServiceCollection services, Configuration config)
    {
        services.AddLazyResolution();
        services.AddSingleton(config);
        services.AddSingleton<DatabaseAccessor>();
        services.AddSingleton<EnsembleTiming>();
        services.AddSingleton<BardPlaybackFactory>();
        services.AddSingleton<PlaybackSession>();
        services.AddSingleton<TransitionWaits>();
        services.AddSingleton<PlaylistNavigator>();

        // UI infrastructure
        services.AddSingleton<OnlineLibraryService>();
        services.AddSingleton(sp => new FileDialogService(sp.GetRequiredService<Configuration>().PinnedImportFolders));
        services.AddSingleton(sp => new WindowManager(Plugin.Name, sp.GetRequiredService<Configuration>()));
        // Also the backdrop ZuneCommon's sidebars and detached page windows draw.
        services.AddSingleton(sp =>
        {
            var config = sp.GetRequiredService<Configuration>();
            var seasonal = new SeasonalAnimator(() => config.SeasonalAnimations);
            WindowBackdrop.Current = seasonal;
            return seasonal;
        });
        services.AddSingleton<IUiNavigator, UiNavigator>();
        // Shared by the main window and TrackListWindow (only one of them draws it at a time)
        services.AddSingleton<TrackListPanel>();
        services.AddSingleton<PluginCommandManager>();
        // One per window that imports songs (holds that window's import progress)
        services.AddTransient<SongImportHelper>();
        // "/midibard help" lists the groups in this order
        services.AddSubcommandGroup<WindowCommands>();
        services.AddSubcommandGroup<PerformanceCommands>();
        services.AddSubcommandGroup<PlaylistCommands>();
        services.AddSubcommandGroup<PlaybackCommands>();
        services.AddSubcommandGroup<RemoteControlCommands>();
        services.AddSubcommandGroup<LiveCommands>();
        services.AddSubcommandGroup<BardSyncCommands>();

        // IPC and listeners
        services.AddSingleton(sp => new IpcProvider(
            sp.GetRequiredService<Configuration>(),
            IpcTransportFactory.CreateForHost("MidiBard.IPC", sp.GetRequiredService<IPluginLog>())));
        services.AddIpcHandler<PlaybackIpcHandler>();
        services.AddIpcHandler<PlaylistIpcHandler>();
        services.AddIpcHandler<SettingsIpcHandler>();
        services.AddIpcHandler<DatabaseIpcHandler>();
        services.AddIpcHandler<LyricsIpcHandler>();
        services.AddIpcHandler<LiveInputIpcHandler>();
        services.AddIpcHandler<BardSyncIpcHandler>();
        services.AddPartyService();
        // the local clients (live input character list)
        services.AddPeerNetwork(sp => new PeerNetworkOptions
        {
            Channel = "MidiBard.Peers",
            IsEnabled = () => sp.GetRequiredService<Configuration>().SyncClients,
        });
        services.AddSingleton<PartyChatSender>();
        services.AddSingleton<PlaylistSongLocator>();
        services.AddSingleton<PendingTrackEdits>();
        services.AddSingleton<TrackSetupReceiver>();
        services.AddSingleton<IpcPartySync>();
        services.AddSingleton<ChatPartySync>();
        services.AddSingleton<IPartySync, PartySyncSelector>();
        services.AddSingleton<ChatWatcher>();
        services.AddSingleton<InputDeviceManager>();
        services.AddSingleton<PerformanceEvents>();

        // Playlist, playback and ensemble
        services.AddSingleton<PlaylistManager>();
        services.AddSingleton<RemotePlaybackLifecycle>();
        services.AddSingleton(sp => new RemoteControlStatusMonitor(sp.GetRequiredService<RemotePlaybackLifecycle>().Events));
        services.AddSingleton<RemoteControlStatusTicker>();
        services.AddSingleton<SongRequestService>();
        services.AddSingleton<TunnelHost>();
        services.AddSingleton<RemoteControlService>();
        services.AddHostedSingleton<RemoteControlHost>();
        services.AddSingleton<SoloInstrumentPlans>();
        services.AddSingleton<InstrumentSwitcher>();
        services.AddSingleton<EnsembleManager>();
        services.AddSingleton<EnsembleController>();
        services.AddSingleton<BardPlayDevice>();
        services.AddSingleton<LiveSessionState>();
        services.AddSingleton<LiveInputService>();
        services.AddSingleton<SoloInstrumentService>();
        services.AddSingleton<BardSyncMonitor>();
        services.AddSingleton<SyncTestRunner>();
        services.AddSingleton<BardSyncState>();
        services.AddSingleton(_ => new SyncLinkHost(() => SyncClock.NowMs, SyncMachine.Id));
        services.AddSingleton<SyncNetwork>();
        services.AddSingleton<BardSyncService>();
        services.AddSingleton<SongPlayer>();
        services.AddSingleton<ISongFlowHost, PluginSongFlowHost>();
        services.AddSingleton<SongFlowCoordinator>();
        services.AddSingleton<SongLoader>();
        services.AddSingleton<LyricsPlayer>();
        services.AddSingleton<MidiFileConfigManager>();
        services.AddSingleton<PerformanceSampleProbe>();
        services.AddSingleton<ServerBarProvider>();

        // Framework tick, in the order the old Plugin.OnFrameworkUpdate ran them
        // Event subscriptions between services, while the host runs
        services.AddSingleton<IHostedService, PluginEventWiring>();

        services.AddSingleton<IFrameworkTickable>(sp => sp.GetRequiredService<PerformanceEvents>());
        services.AddSingleton<IFrameworkTickable>(sp => sp.GetRequiredService<RemoteControlStatusTicker>());
        services.AddSingleton<IFrameworkTickable>(sp => sp.GetRequiredService<EnsembleManager>());
        // delivers DatabaseAccessor.Changed (library changes) on the framework thread
        services.AddSingleton<IFrameworkTickable>(sp => sp.GetRequiredService<DatabaseAccessor>());
        services.AddSingleton<IFrameworkTickable>(sp => sp.GetRequiredService<SoloInstrumentService>());
        services.AddSingleton<IFrameworkTickable>(sp => sp.GetRequiredService<BardSyncMonitor>());
        services.AddSingleton<IFrameworkTickable>(sp => sp.GetRequiredService<SyncTestRunner>());
        services.AddSingleton<IFrameworkTickable>(sp => sp.GetRequiredService<SyncNetwork>());
        services.AddSingleton<IFrameworkTickable>(sp => sp.GetRequiredService<BardSyncService>());

        return services;
    }
}
