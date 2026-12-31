using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;

using Dalamud.Configuration;
using Dalamud.Game.Text;
using Dalamud.Plugin;

using MidiBard.Control.MidiControl.Editing;

using ZuneCommon.Ui.Anim;

namespace MidiBard;

public class Configuration : IPluginConfiguration, IDetachedPageStore, IEditableThemeStore
{
    public int Version { get; set; } = 1;
    public event Action? OnConfigurationChanged;

    // MIDI Editor view menu toggles
    public MidiEditorViewSettings MidiEditor { get; set; } = new();

    public TrackVisualizationSettings TrackVisualization { get; set; } = new();

    private IDalamudPluginInterface PluginInterface { get; set; }

    // Per-bard track assignments - must NOT be synced from the leader because each client
    // has different tracks assigned to their character. SyncTrackStatusWithMidiFileConfig
    // is the correct path to update these at song load time.
    [NoSync]
    public TrackStatus[] TrackStatus = Enumerable.Range(0, 100).Select(_ => new TrackStatus()).ToArray();

    public List<EnsembleMemberConfig> EnsembleMemberConfigs = new();
    // Rules-based track assignment for ensemble mode
    public TrackAssignmentConfig TrackAssignment = new();

    // folder / file dialogs
    public List<string> PinnedImportFolders { get; set; } = new();

    /// <summary>Window pages the user moved to their own window (<see cref="IDetachedPageStore"/>).</summary>
    public List<string> DetachedPages { get; set; } = new();
    ICollection<string> IDetachedPageStore.DetachedPages => DetachedPages;
    public string lastOpenedFolderPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    public string defaultPerformerFolder = DalamudApi.PluginInterface.ConfigDirectory.FullName;
    public string defaultPlaylistFolder = DalamudApi.PluginInterface.ConfigDirectory.FullName;
    // backup
    public string DefaultBackupFolder = DalamudApi.PluginInterface.ConfigDirectory.FullName;
    public int MaxBackupCount = 5;
    /// <summary>Besides the newest MaxBackupCount, keep the newest backup of each of the last N days (0 = off).</summary>
    public int BackupDailyRetentionDays = 7;
    public bool BackupOnInit = true;

    // individual account Config file
    // individual windows accounts clients need sync config file
    public bool SaveConfigAfterSync = false;
    public bool SyncClients = true;

    // playback config
    public float PlaySpeed = 1f;
    public float SecondsBetweenTracks = 3;
    public int PlayMode = 0;
    public int TransposeGlobal = 0;
    public bool AdaptNotesOOR = true;
    public bool AlignMidi = false;
    public double AlignMidiStartOffset = 0;
    public AntiStackType AntiStackType = AntiStackType.Off;
    public bool lazyNoteRelease = true;
    public uint DefaultInstrumentId = 0;
    public bool ForceDefaultInstrument = false;
    public bool bmpTrackNames = true;

    // ensemble
    public bool MonitorOnEnsemble = true;
    public bool ShowAllConfiguredMembersInTrackAssign = false;
    // When true the first performance-broadcast heartbeat packet (sent to all nearby players every ~3s)
    // triggers playback start instead of the game-party NetworkEnsembleStart.
    // Allows syncing groups that span multiple parties or have players outside any party.
    public bool UseHeartbeatSync = false;
    public string HeartbeatSyncListenToCharacterName = string.Empty;
    public bool EnableEnsemblePlayMode = false;
    public bool UnequipInstrumentsOnEnsembleEnd = true;
    public int PreReadyCheckDelayMs = 500;
    public bool UpdateInstrumentBeforeReadyCheck;
    public bool StopPlayingWhenEnsembleEnds = true;
    // time to wait before start non ensemble clients usually equals metronome delay
    public float HeartbeatStartDelay = 4;
    // metronome start delay
    public float EnsembleIndicatorDelay = 4;
    // when song ends metronome keeps running
    public float EnsembleStopDelay = 3;

    public bool AutoOpenPlayerWhenPerforming = true;
    public bool AutoClosePlayerWhenPerforming = false;
    // When false the MIDI input device scanning thread skips all work and no device is connected
    public bool UseMidiInputDevice = true;
    public string LastUsedMidiDeviceName = "";

    // Live input (LiveInputWindow): routing presets, the selected one, and the session options.
    // The presets are kept in step by their own message (IpcMessageType.LivePresets) on every edit: the settings sync
    // of the leader would put back its own copy, older than the one just edited on another client.
    public List<LiveInput.LiveRoutingPreset> LiveRoutingPresets = new();
    public string LiveSelectedPreset = string.Empty;
    /// <summary>Every client plays a live note this many ms after the Host received it (absorbs the IPC delay).</summary>
    public int LiveBufferMs = 20;
    /// <summary>Live ensemble: the leader begins a new ready check when the game ends the ensemble (silence).</summary>
    public bool LiveAutoRestart = true;
    public int LiveRestartDelayMs = 1000;
    public bool LiveSourceCardOpen = true;
    public bool LiveRoutingCardOpen = true;
    public bool LiveOptionsCardOpen = false;
    public bool LiveShowPartBars = true;
    public bool LiveShowComputerKeyLabels = true;
    // Live computer keyboard keys (virtual-key codes); null = LiveComputerKeyboard.DefaultKeys. A list and not a
    // dictionary with defaults: the deserializer would add the saved entries to the defaults instead of replacing them.
    public List<LiveInput.LiveComputerKey> LiveComputerKeys = null;
    public int LiveOctaveDownKey = LiveInput.LiveComputerKeyboard.DefaultOctaveDownKey;
    public int LiveOctaveUpKey = LiveInput.LiveComputerKeyboard.DefaultOctaveUpKey;

    // game settings
    public bool AutoSetOffAFKSwitchingTime = true;
    public bool AutoSetFps = true;
    public bool AutoSetLimitFpsWhenInactive = true;
    public bool AutoSetDisplayObjectLimit = true;
    /// <summary>Per-character exceptions to the four settings above (synced like them; each client applies its own character's).</summary>
    public List<CharacterGameSettings> CharacterGameSettings = new();

    // stream support
    public bool EnableNowPlayingFileOutput = false;

    public string NowPlayingFilePath = Path.Combine(DalamudApi.PluginInterface.ConfigDirectory.FullName, "midibard-now-playing.txt");

    // online midi library
    public static string DefaultOnlineLibraryDownloadFolder = Path.Combine(DalamudApi.PluginInterface.ConfigDirectory.FullName, "OnlineLibrary");
    public string OnlineLibraryDownloadFolder = DefaultOnlineLibraryDownloadFolder;

    // Bard Sync with other computers: songs the host sends are saved here
    public static string DefaultBardSyncSongFolder = Path.Combine(DalamudApi.PluginInterface.ConfigDirectory.FullName, "BardSyncSongs");
    public string BardSyncSongFolder = string.Empty;
    public bool BardSyncReceiveSongs = true;

    // Bard Sync was called Solo Sync: only read, to migrate configs saved before the new name
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)] internal string? SoloSyncSongFolder;
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)] internal bool? SoloSyncReceiveSongs;

    // Local automation endpoint. Enablement is process-local so a newly launched client
    // never starts another listener automatically. Port/token persist to disk but are not IPC-synced.
    [NoSync]
    [Newtonsoft.Json.JsonIgnore]
    public bool RemoteControlEnabled = false;
    public int RemoteControlPort = 3333;
    public string RemoteControlToken = string.Empty;

    // Tunnel - exposes the local server via a public URL
    [NoSync]
    [Newtonsoft.Json.JsonIgnore]
    public bool TunnelEnabled = false;
    public string TunnelCommand = string.Empty;

    // Public song-request page (/request). Local to this client; never IPC-synced.
    public RemoteControl.SongRequestOptions SongRequests = new();

    // Origins allowed to embed /request in an iframe (CSP frame-ancestors), e.g.
    // "https://example.com". Empty = nobody. Kept outside SongRequestOptions
    // because the admin page posts that object whole.
    public string SongRequestEmbedOrigins = string.Empty;

    // People who may not send song requests. Local to this client, and outside
    // SongRequestOptions so a settings post from the admin page can't clear it.
    [NoSync]
    public List<RemoteControl.SongRequestBan> SongRequestBans = new();

    public GuitarToneMode GuitarToneMode = GuitarToneMode.Off;
    public SoloInstrumentSwitch SoloInstrumentSwitch = SoloInstrumentSwitch.Off;
    public CompensationModes CompensationMode = CompensationModes.ByInstrumentNote;
    /// <summary>Per-instrument delay compensation overrides (ms). Key = instrument rowId. Empty = use computed averages for all instruments.</summary>
    public Dictionary<string, int> InstrumentCompensationOverrides = new();

    // MIDI editor map settings used by forge commands. Commands receive these through
    // EditorCommandServices so command logic stays independent from plugin config.
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public MidiForgeMapSettings MidiForgeMaps = MidiForgeMapDefaults.CreateDefaultSettings();

    /// <summary>
    /// The user's own track names for instruments, by instrument (game ids): "Kick" plays the bass drum. Used by
    /// playback and by the MIDI editor when the track name has none of the built-in names (see TrackNameParser).
    /// Null until filled once by <see cref="ApplyTrackNameAliases"/>.
    /// </summary>
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public Dictionary<uint, List<string>>? TrackNameAliases;

    /// <summary>
    /// The <see cref="TrackNameParser.DefaultAliasesVersion"/> whose default aliases <see cref="TrackNameAliases"/>
    /// already got: newer defaults are added once (see <see cref="ApplyTrackNameAliases"/>), removed ones stay removed.
    /// </summary>
    public int TrackNameAliasesVersion;


    // Play on multiple devices
    public bool playOnMultipleDevices = false;
    public bool IgnoreDefaultPerformer = false;
    public bool IgnoreJsonConfigFile = false;
    public bool IgnoreJsonConfigFileCheck = false;

    // Lyrics
    public bool playLyrics = true;
    public XivChatType LyricsChatTarget = XivChatType.None;
    /// <summary>Lyrics are posted this many ms early (covers the chat delay to the other clients).</summary>
    public int LyricsSyncMs = 100;

    // Metadata extraction rules (regex-based)
    public List<ExtractionRule> ExtractionRules = new();
    /// <summary>Maps values extracted by Tags import rules to existing tags.</summary>
    public List<TagMapping> TagMappings = new();

    // Post Song
    public PostSongConfig PostSong = new();

    // Legacy Post Song fields - kept for JSON migration only; do not use directly
    [Newtonsoft.Json.JsonProperty] internal bool AutoSendSongNameToChat = false;
    [Newtonsoft.Json.JsonProperty] internal XivChatType SongNameChatTarget = XivChatType.None;
    [Newtonsoft.Json.JsonProperty] internal string postSongNameCaptureRegex = "";
    [Newtonsoft.Json.JsonProperty] internal string postSongNameCaptureOutputFormat = "";
    [Newtonsoft.Json.JsonProperty] internal string postSongNameFindRegex = "";
    [Newtonsoft.Json.JsonProperty] internal string postSongNameReplacement = "";

    // Theme
    public Vector4 themeColor = new Vector4(0.65882355f, 0.65882355f, 1f, 1f);
    public Vector4 themeColorDark => themeColor * new Vector4(0.25f, 0.25f, 0.25f, 1);
    public Vector4 themeColorTransparent => themeColor * new Vector4(1, 1, 1, 0.33f);
    public Vector4 playedSongColor = new Vector4(0.0f, 0.9804f, 1.0f, 1.0f);
    /// <summary>Selected <see cref="UiTheme"/> id (built-in or custom). Empty until the legacy theme fields are migrated.</summary>
    public string SelectedThemeId { get; set; } = string.Empty;
    /// <summary>User-created custom themes.</summary>
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public List<UiTheme> Themes { get; set; } = new();
    IReadOnlyList<UiTheme> IThemeStore.CustomThemes => Themes;
    IList<UiTheme> IEditableThemeStore.CustomThemes => Themes;

    // Legacy theme fields: read once by MigrateThemes. Kept for one version so a downgrade keeps the old choice.
    public ThemeVariant CurrentTheme = ThemeVariant.Default;
    public string? SelectedCustomThemeId = null;
    [Newtonsoft.Json.JsonProperty("CustomThemes", ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public List<CustomThemeData> LegacyCustomThemes = new();

    // search
    public bool enableSearching = false;
    public bool SearchUseRegex;
    public FilterPlayedSongOptions SearchFilterPlayedOption = FilterPlayedSongOptions.ShowAll;

    public bool TempPlaylistMode = false;

    // window behavior
    public bool OpenOnStartup = false;
    // What's new window: changelog version the user chose not to see again
    public string LastSeenChangelogVersion = string.Empty;
    public bool OpenOnLogin { get; set; } = false;
    public bool AllowMovement { get; set; } = true;
    public bool AllowResize { get; set; } = true;
    public bool ShowSettingsButton { get; set; } = true;
    public bool AllowCloseWithEscape { get; set; } = false;

    // UI
    public bool UseStandalonePlaylistWindow = false;
    public bool hidePlayerInformationFromUi = false;
    public int playlistSizeY = 10;
    public bool miniPlayer = false;
    public bool LockPlot = false;
    public string UiLanguage = DalamudApi.PluginInterface.UiLanguage ?? "en";
    // show / hide items
    public int PlaylistMaxVisibleRows = 15;
    /// <summary>
    /// Template for the song names in the main window playlist, with the database fields of
    /// SongExtensions.FormatFromTemplate ({SongName}, {Artist}...). Empty shows the file name.
    /// </summary>
    public string PlaylistDisplayTemplate = string.Empty;
    public bool showNowPlayingInfo = true;
    public bool ShowServerBarIcon = false;
    // Seasonal animations behind the main and settings windows (synced with the other settings)
    public SeasonalAnimationSettings SeasonalAnimations = new();

    // Column visibility - persisted per window
    public SongsWindowColumnSettings SongsWindowColumns = new();
    public PlaylistWindowColumnSettings PlaylistWindowColumns = new();

    // Song file ID sync
    /// <summary>
    /// When enabled, songs participate in file-ID sync: a SyncId is embedded in the
    /// file name as "[N]" so renamed files can be re-identified during sync.
    /// </summary>
    public bool UseSyncByFileId = false;

    public void Migrate()
    {
        MigratePostSong();
        MigrateChatTypes();
        MigrateEnsembleIndicatorDelay();
        MigrateInstrumentCompensation();
        MigrateTunnelCommandLoopback();
        MigrateThemes();
        MigrateBardSync();
    }

    /// <summary>
    /// Settings saved as "Solo Sync". The songs already received stay where they are (the library may point to them), so
    /// the old default folder is kept when it exists.
    /// </summary>
    private void MigrateBardSync()
    {
        if (SoloSyncReceiveSongs is { } receive)
            BardSyncReceiveSongs = receive;
        if (SoloSyncSongFolder is { } folder)
        {
            var oldDefault = Path.Combine(DalamudApi.PluginInterface.ConfigDirectory.FullName, "SoloSyncSongs");
            BardSyncSongFolder = folder.Length > 0 ? folder : Directory.Exists(oldDefault) ? oldDefault : string.Empty;
        }

        SoloSyncReceiveSongs = null;
        SoloSyncSongFolder = null;
    }

    /// <summary>
    /// <see cref="ThemeVariant"/> + <see cref="CustomThemeData"/> → <see cref="UiTheme"/> ids and themes.
    /// Runs while <see cref="SelectedThemeId"/> is empty (configs saved before the move to ZuneCommon themes).
    /// </summary>
    public void MigrateThemes()
    {
        if (!string.IsNullOrEmpty(SelectedThemeId))
            return;

        foreach (var legacy in LegacyCustomThemes)
        {
            if (!Themes.Exists(t => t.Id == legacy.Id))
                Themes.Add(legacy.ToUiTheme());
        }

        SelectedThemeId = !string.IsNullOrEmpty(SelectedCustomThemeId) && Themes.Exists(t => t.Id == SelectedCustomThemeId)
            ? SelectedCustomThemeId
            : MidiBardTheme.FromLegacyVariant(CurrentTheme);
    }

    /// <summary>
    /// The remote-control server listens on IPv4 loopback only; "localhost" may resolve to ::1
    /// in the tunnel client and fail to connect. Rewrite saved commands to use 127.0.0.1.
    /// </summary>
    private void MigrateTunnelCommandLoopback()
    {
        if (string.IsNullOrEmpty(TunnelCommand))
            return;

        TunnelCommand = TunnelCommand
            .Replace("://localhost:", "://127.0.0.1:", StringComparison.OrdinalIgnoreCase)
            .Replace(" localhost:{port}", " 127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase);
    }

    public void MigrateInstrumentCompensation()
    {
        if (InstrumentCompensationOverrides == null || InstrumentCompensationOverrides.Count == 0)
            return;

        var migrated = new Dictionary<string, int>();
        bool changed = false;

        foreach (var (key, ms) in InstrumentCompensationOverrides)
        {
            if (int.TryParse(key, out _))
            {
                migrated[key] = ms;
            }
            else if (Util.InstrumentHelper.TryGetRowIdByTrackName(key, out var rowId))
            {
                migrated[rowId.ToString()] = ms;
                changed = true;
            }
            else
            {
                DalamudApi.PluginLog.Warning($"[Config] Unknown legacy instrument compensation key '{key}' - skipped.");
                changed = true;
            }
        }

        if (changed)
        {
            InstrumentCompensationOverrides = migrated;
            Save();
        }
    }

    private void MigrateEnsembleIndicatorDelay()
    {
        if (EnsembleIndicatorDelay < 0)
        {
            EnsembleIndicatorDelay = Math.Abs(EnsembleIndicatorDelay);
        }
    }

    /// <summary>
    /// Converts legacy <c>ChatType</c> integer values (0-4) stored in older config files
    /// to the correct <see cref="XivChatType"/> equivalents.  Safe to call multiple times.
    /// </summary>
    private void MigrateChatTypes()
    {
        LyricsChatTarget = ConvertLegacyChatType(LyricsChatTarget);
        PostSong.ChatTarget = ConvertLegacyChatType(PostSong.ChatTarget);
    }

    private static XivChatType ConvertLegacyChatType(XivChatType value) => (int)value switch
    {
        1 => XivChatType.Say,
        2 => XivChatType.Party,
        3 => XivChatType.Echo,
        4 => XivChatType.Yell,
        _ => value,
    };

    /// <summary>
    /// Migrate PostSong settings from legacy flat fields to the new <see cref="PostSong"/> object.
    /// </summary>
    public void MigratePostSong()
    {
        // Only migrate when the PostSong object still has defaults (fresh or not yet migrated)
        // and at least one legacy field has a non-default value.
        bool hasLegacyData = AutoSendSongNameToChat
            || SongNameChatTarget != XivChatType.None
            || !string.IsNullOrEmpty(postSongNameCaptureRegex)
            || !string.IsNullOrEmpty(postSongNameCaptureOutputFormat)
            || !string.IsNullOrEmpty(postSongNameFindRegex)
            || !string.IsNullOrEmpty(postSongNameReplacement);

        if (!hasLegacyData)
            return;

        PostSong.Enabled = AutoSendSongNameToChat;
        PostSong.ChatTarget = SongNameChatTarget;
        PostSong.Mode = PostSongMode.FilepathRegex;
        PostSong.CaptureRegex = postSongNameCaptureRegex;
        PostSong.OutputFormat = postSongNameCaptureOutputFormat;
        PostSong.FindRegex = postSongNameFindRegex;
        PostSong.Replacement = postSongNameReplacement;

        // Clear legacy fields so migration doesn't run again after save/load.
        AutoSendSongNameToChat = false;
        SongNameChatTarget = XivChatType.None;
        postSongNameCaptureRegex = "";
        postSongNameCaptureOutputFormat = "";
        postSongNameFindRegex = "";
        postSongNameReplacement = "";
    }

    public void Initialize(IDalamudPluginInterface pluginInterface)
    {
        PluginInterface = pluginInterface;
        InitExtractionRules();
        InitCaptureRules();
        MidiForgeMaps ??= MidiForgeMapDefaults.CreateDefaultSettings();
        MidiForgeMapDefaults.Normalize(MidiForgeMaps);
        ApplyTrackNameAliases();

        // reset track status
        ResetTrackStatus();
        // enable first track by default
        TrackStatus[0].Enabled = true;
    }

    [Newtonsoft.Json.JsonIgnore]
    private static readonly Dictionary<ExtractionField, ExtractionRule> DefaultExtractionRules = new()
    {
        [ExtractionField.Artist] = new ExtractionRule
        {
            Field = ExtractionField.Artist,
            Enabled = true,
            Label = "Artist before dash. e.g: Artist - Song Name",
            RegexPattern = @"^(.+?)\s*-\s*",
            OutputFormat = "$1",
            IgnoreCase = true,
        },
        [ExtractionField.SongName] = new ExtractionRule
        {
            Field = ExtractionField.SongName,
            Enabled = true,
            Label = "Song name after dash. e.g: Artist - Song Name",
            RegexPattern = @"^.+?\s*-\s*(.+)$",
            OutputFormat = "$1",
            IgnoreCase = true,
        },
    };

    private void InitExtractionRules()
    {
        ExtractionRules ??= new List<ExtractionRule>();

        foreach (ExtractionField field in Enum.GetValues(typeof(ExtractionField)))
        {
            if (!ExtractionRules.Any(r => r.Field == field))
            {
                var seed = DefaultExtractionRules.TryGetValue(field, out var def)
                    ? def
                    : new ExtractionRule { Field = field };
                ExtractionRules.Add(seed);
            }
        }
    }

    private void InitCaptureRules()
    {
        TrackAssignment.CaptureRules ??= new();

        if (TrackAssignment.CaptureRules.Count == 0)
            TrackAssignment.CaptureRules.AddRange(TrackAssignmentConfig.DefaultCaptureRules());
    }

    public void Save()
    {
        PluginInterface.SavePluginConfig(this);
        OnConfigurationChanged?.Invoke();
    }

    /// <summary>Saves on the thread pool, so a UI or network handler does not wait for the disk; failures are logged.</summary>
    public void SaveInBackground()
    {
        var stopwatch = Stopwatch.StartNew();
        Task.Run(() =>
        {
            try
            {
                Save();
                DalamudApi.PluginLog.Verbose($"config saved in {stopwatch.Elapsed.TotalMilliseconds}ms");
            }
            catch (Exception e)
            {
                DalamudApi.PluginLog.Warning($"error when saving config {e.Message}");
            }
        });
    }

    public void PersistViewSettings()
    {
        PluginInterface.SavePluginConfig(this);
        OnConfigurationChanged?.Invoke();
    }

    private void UpdateFrom(Configuration other)
    {
        var type = typeof(Configuration);

        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanRead || !prop.CanWrite)
                continue;

            if (Attribute.IsDefined(prop, typeof(NoSyncAttribute)))
                continue;

            if (Attribute.IsDefined(prop, typeof(Newtonsoft.Json.JsonIgnoreAttribute)))
                continue;

            var oldValue = prop.GetValue(this);
            var newValue = prop.GetValue(other);

#if DEBUG
            if (!AreEqual(oldValue, newValue))
            {
                LogChange(prop.Name, oldValue, newValue);

            }
#endif
            prop.SetValue(this, newValue);
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (Attribute.IsDefined(field, typeof(NoSyncAttribute)))
                continue;

            if (Attribute.IsDefined(field, typeof(Newtonsoft.Json.JsonIgnoreAttribute)))
                continue;

            var oldValue = field.GetValue(this);
            var newValue = field.GetValue(other);

#if DEBUG
            if (!AreEqual(oldValue, newValue))
            {
                LogChange(field.Name, oldValue, newValue);

            }
#endif

            field.SetValue(this, newValue);
        }
    }

    static bool AreEqual(object? a, object? b)
    {
        if (ReferenceEquals(a, b))
            return true;

        if (a == null || b == null)
            return false;

        if (a is IList listA && b is IList listB)
            return listA.Count == listB.Count;

        return a.Equals(b);
    }

    static void LogChange(string name, object? oldVal, object? newVal)
    {
        static string Format(object? v)
        {
            if (v == null) return "null";
            if (v is IList list) return $"List(count={list.Count})";
            return v.ToString() ?? "?";
        }

        DalamudApi.PluginLog.Debug($"[ConfigSync] {name}: {Format(oldVal)} → {Format(newVal)}");
    }

    /// <summary>
    /// Hands <see cref="TrackNameAliases"/> to the track name parser. The first time, fills it with the defaults and
    /// the aliases earlier versions kept in the MIDI maps; after an update, adds the default aliases it lacks.
    /// Call it after loading, editing or syncing them.
    /// </summary>
    public void ApplyTrackNameAliases()
    {
        if (TrackNameAliases == null)
        {
            TrackNameAliases = TrackNameParser.CreateDefaultAliases();
            var legacy = MidiForgeMapDefaults.TakeLegacyTrackNameAliases(MidiForgeMaps);
            AddTrackNameAliases(legacy);
            // earlier versions always read the Chinese names: keep them for those who already used MidiBard
            if (legacy != null || !string.IsNullOrEmpty(LastSeenChangelogVersion))
                AddTrackNameAliases(TrackNameParser.CreateChineseAliases());
            TrackNameAliasesVersion = TrackNameParser.DefaultAliasesVersion;
        }
        else if (TrackNameAliasesVersion < TrackNameParser.DefaultAliasesVersion)
        {
            AddTrackNameAliases(TrackNameParser.CreateDefaultAliases());
            TrackNameAliasesVersion = TrackNameParser.DefaultAliasesVersion;
        }

        TrackNameParser.SetAliases(TrackNameAliases);
    }

    /// <summary>
    /// Adds to <see cref="TrackNameAliases"/> the names it lacks (skipping fixed names and names another instrument
    /// has), after the ones it has. Returns how many were added; call <see cref="ApplyTrackNameAliases"/> after.
    /// </summary>
    public int AddTrackNameAliases(Dictionary<uint, List<string>>? added)
    {
        var count = 0;
        var aliases = TrackNameAliases ??= new Dictionary<uint, List<string>>();
        foreach (var (instrumentId, names) in added ?? new Dictionary<uint, List<string>>())
        {
            foreach (var name in names)
            {
                if (TrackNameParser.CheckAlias(name, instrumentId, aliases, out _) != TrackNameAliasProblem.None)
                    continue;
                if (!aliases.TryGetValue(instrumentId, out var list))
                    aliases[instrumentId] = list = new List<string>();
                list.Add(name);
                count++;
            }
        }
        return count;
    }

    public void UpdateFromJson(string configurationJson)
    {
        if (string.IsNullOrWhiteSpace(configurationJson))
            return;

        var incoming = configurationJson.JsonDeserialize<Configuration>();
        if (incoming == null)
            return;

        UpdateFrom(incoming);
        MigrateThemes(); // the sender may run a version that only has the legacy theme fields
        MidiForgeMaps ??= MidiForgeMapDefaults.CreateDefaultSettings();
        MidiForgeMapDefaults.Normalize(MidiForgeMaps);
        ApplyTrackNameAliases();
    }

    public void ToggleSearchFilterPlayedOption()
    {
        var totalOptions = Enum.GetValues(typeof(FilterPlayedSongOptions)).Length;
        SearchFilterPlayedOption = (FilterPlayedSongOptions)(((int)SearchFilterPlayedOption + 1) % totalOptions);
    }

    public void AddEnsembleMemberConfig(EnsembleMemberConfig newConfig)
    {
        var existing = EnsembleMemberConfigs.FirstOrDefault(p => p.Cid == newConfig.Cid);
        if (existing == null)
        {
            EnsembleMemberConfigs.Add(newConfig);
        }
    }

    public void LinkEnsembleMember(ulong sourceCid, ulong targetCid)
    {
        var source = EnsembleMemberConfigs.FirstOrDefault(x => x.Cid == sourceCid);
        var target = EnsembleMemberConfigs.FirstOrDefault(x => x.Cid == targetCid);

        if (source == null || target == null || source == target)
            return;

        // Move member
        target.LinkedEnsembleMembers.Add(new EnsembleMember
        {
            Cid = source.Cid,
            Name = source.Name
        });

        EnsembleMemberConfigs.Remove(source);
    }

    public void UnlinkEnsembleMember(ulong parentCid, ulong linkedCid)
    {
        var parent = EnsembleMemberConfigs.FirstOrDefault(x => x.Cid == parentCid);

        if (parent == null)
            return;

        if (parent.LinkedEnsembleMembers == null || parent.LinkedEnsembleMembers.Count == 0)
            return;

        var linked = parent.LinkedEnsembleMembers
            .FirstOrDefault(x => x.Cid == linkedCid);

        if (linked == null)
            return;

        parent.LinkedEnsembleMembers.Remove(linked);

        // Add back to main list only if not already there
        if (!EnsembleMemberConfigs.Any(x => x.Cid == linked.Cid))
        {
            EnsembleMemberConfigs.Add(new EnsembleMemberConfig
            {
                Cid = linked.Cid,
                Name = linked.Name,
                TrackAssignmentRegex = "",
                LinkedEnsembleMembers = new List<EnsembleMember>()
            });
        }
    }

    public void ResetTrackStatus()
    {
        TrackStatus = TrackStatus = Enumerable.Range(0, 100).Select(_ => new TrackStatus()).ToArray();
    }
}

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class NoSyncAttribute : Attribute { }
