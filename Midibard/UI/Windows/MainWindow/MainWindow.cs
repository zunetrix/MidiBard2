using System;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

using MidiBard.BardSync;
using MidiBard.Control.CharacterControl;
using MidiBard.Control.MidiControl;
using MidiBard.Control.SoloInstruments;
using MidiBard.Control.SongFlow;
using MidiBard.Extensions.DryWetMidi;
using MidiBard.Ipc;
using MidiBard.Managers;
using MidiBard.Resources;
using MidiBard.Structs;
using MidiBard.Util.Lyrics;

using ZuneCommon.Ui.Anim;

namespace MidiBard;

internal partial class MainWindow : ThemedWindow
{
    private Configuration Config { get; }
    private IpcProvider IpcProvider { get; }
    private WindowManager Windows { get; }
    private PlaylistManager PlaylistManager { get; }
    private InputDeviceManager InputDeviceManager { get; }
    private InstrumentSwitcher InstrumentSwitcher { get; }
    private LyricsPlayer LyricsPlayer { get; }
    private readonly SongImportHelper _importHelper;

    private static readonly Version Version = typeof(MainWindow).Assembly.GetName().Version;

    private readonly DatabaseAccessor _database;
    private readonly TransitionWaits _waits;

    private readonly PlaybackSession _session;
    private readonly EnsembleTiming _timing;

    private readonly PlaylistNavigator _navigator;

    private readonly SongFlowCoordinator _songFlow;

    private readonly TrackListPanel _trackList;

    private readonly RemoteControl.SongRequestService _songRequests;


    private readonly SeasonalAnimator _seasonal;

    private readonly SoloInstrumentPlans _soloPlans;
    private readonly SoloInstrumentService _soloInstruments;
    private readonly BardSyncState _bardSync;

    public MainWindow(Configuration config, SeasonalAnimator seasonal, IpcProvider ipcProvider, WindowManager windows, PlaylistManager playlistManager, InputDeviceManager inputDeviceManager, InstrumentSwitcher instrumentSwitcher, LyricsPlayer lyricsPlayer, DatabaseAccessor database, SongImportHelper importHelper, TransitionWaits waits, PlaybackSession session, EnsembleTiming timing, PlaylistNavigator navigator, SongFlowCoordinator songFlow, TrackListPanel trackList, RemoteControl.SongRequestService songRequests, SoloInstrumentPlans soloPlans, SoloInstrumentService soloInstruments, BardSyncState bardSync) : base($"{Plugin.Name} {Version}###MainWindow")
    {
        _database = database;
        _soloPlans = soloPlans;
        _soloInstruments = soloInstruments;
        _bardSync = bardSync;
        _waits = waits;
        Config = config;
        _seasonal = seasonal;
        IpcProvider = ipcProvider;
        Windows = windows;
        PlaylistManager = playlistManager;
        InputDeviceManager = inputDeviceManager;
        InstrumentSwitcher = instrumentSwitcher;
        LyricsPlayer = lyricsPlayer;
        _songFlow = songFlow;
        _trackList = trackList;
        _songRequests = songRequests;
        _navigator = navigator;
        _session = session;
        _timing = timing;
        _importHelper = importHelper;
        // Wide enough for the play and view buttons in one line
        Size = ImGuiHelpers.ScaledVector2(520, 630);
        SizeCondition = ImGuiCond.FirstUseEver;
        UpdateWindowConfig();
    }

    public override void PreDraw()
    {
        Flags = ImGuiWindowFlags.None;
        if (!Config.AllowMovement)
        {
            Flags |= ImGuiWindowFlags.NoMove;
        }

        if (!Config.AllowResize)
        {
            Flags |= ImGuiWindowFlags.NoResize;
        }

        // Flags |= ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.AlwaysAutoResize;
        var WindowSizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = ImGuiHelpers.ScaledVector2(350, 100),
            // MaximumSize = ImGuiHelpers.ScaledVector2(350, float.MaxValue)
        };

        SizeConstraints = WindowSizeConstraints;

        var playerName = DalamudApi.PlayerState.CharacterName;
        var playerWorld = DalamudApi.PlayerState.HomeWorld.ValueNullable?.Name.ToString() ?? "";
        var playerInfo = Config.hidePlayerInformationFromUi ? "" : $"{playerName}@{playerWorld}";
        var windowName = $"♪ MidiBard 2 v{Plugin.Version} ♪ {playerInfo}###MainWindow";
        this.WindowName = windowName;

        base.PreDraw();
    }

    public override void Draw()
    {
        // The seasonal scene goes first, under the player.
        _seasonal.BeginWindow("MainWindow");
        try
        {
            DrawPlayer();
        }
        finally
        {
            _seasonal.EndWindow();
        }
    }

    private void DrawPlayer()
    {
        var ensembleRunning = AgentPerformanceMetronome.IsEnsembleModeRunning;
        if (InputDeviceManager.IsListeningForEvents)
        {
            ImUi.DrawColoredBanner(Language.main_status_listening_midi_device + InputDeviceManager.CurrentInputDevice.DeviceName(), Style.Colors.Violet);
        }

        if (_bardSync.IsActive)
        {
            ImUi.DrawColoredBanner(Language.main_status_bard_sync, Style.Colors.Orange);
            if (ImGui.IsItemClicked())
                Windows.Open<BardSyncWindow>();
            ImUi.ToolTip(Language.main_status_bard_sync_tooltip);
        }

        DrawCurrentPlaylist();
        DrawCurrentPlaying();

        ImGui.Spacing();

        if (!Config.miniPlayer)
        {
            SliderProgressBar();
        }
        else
        {
            ProgressBar();
        }

        ImGui.Spacing();

        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, ImGuiHelpers.ScaledVector2(4, 4)))
        {
            DrawButtonPlayPause(ensembleRunning);
            DrawButtonStop();
            DrawButtonFastForward(disabled: ensembleRunning);
            DrawButtonPlayMode();
            DrawButtonLyrics();
            // the Settings window opens from the cog in the title bar
            // DrawButtonShowSettingsWindow();
            DrawButtonPianoRollVisualization();
            if (!Config.miniPlayer)
                DrawPanelViewButtons();
        }

        if (!Config.miniPlayer)
        {
            DrawPanel();
        }
    }

    internal void UpdateWindowConfig()
    {
        RespectCloseHotkey = Config.AllowCloseWithEscape;
        TitleBarButtons.Clear();

        TitleBarButtons.Add(new TitleBarButton()
        {
            AvailableClickthrough = false,
            Icon = Config.miniPlayer ? FontAwesomeIcon.ExpandAlt : FontAwesomeIcon.CompressAlt,
            ShowTooltip = () => ImUi.ToolTip(Language.main_btn_mini_player),
            Click = _ =>
            {
                Config.miniPlayer = !Config.miniPlayer;
                this.UpdateWindowConfig();
            }
        });

        if (Config.ShowSettingsButton)
        {
            TitleBarButtons.Add(new TitleBarButton()
            {
                AvailableClickthrough = false,
                Icon = FontAwesomeIcon.Cog,
                ShowTooltip = () => ImUi.ToolTip(Language.window_settings),
                Click = _ => Windows.Toggle<SettingsWindow>()
            });
        }

        TitleBarButtons.Add(new TitleBarButton()
        {
            AvailableClickthrough = false,
            Icon = FontAwesomeIcon.Heart,
            IconColor = Style.Colors.Red,
            ShowTooltip = () => ImUi.ToolTip("Discord"),
            Click = _ => WindowsApi.OpenUrl("https://discord.gg/ejGt2mXHJM")
        });

#if DEBUG
        TitleBarButtons.Add(new TitleBarButton()
        {
            AvailableClickthrough = false,
            Icon = FontAwesomeIcon.Bug,
            IconColor = Style.Colors.Green,
            // Priority = int.MinValue,
            ShowTooltip = () => ImUi.ToolTip("Debug"),
            Click = _ => Windows.Toggle<DebugWindow>()
        });
#endif
    }
}
