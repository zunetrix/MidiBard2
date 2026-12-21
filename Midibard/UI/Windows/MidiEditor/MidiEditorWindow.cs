using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

using MidiBard.Control.MidiControl.Editing;
using MidiBard.Control.MidiControl.Editing.Commands;
using MidiBard.Control.MidiControl.Editing.Commands.Event;
using MidiBard.Control.MidiControl.Editing.Commands.File;
using MidiBard.Control.MidiControl.Editing.Commands.Note;
using MidiBard.Control.MidiControl.Editing.Commands.Track;
using MidiBard.Control.MidiControl.Editing.State;
using MidiBard.Control.MidiControl.Preview;
using MidiBard.Extensions.DryWetMidi;
using MidiBard.Managers;
using MidiBard.Util;
using ZuneCommon.Ui;

namespace MidiBard;

internal partial class MidiEditorWindow : ThemedWindow, IDisposable
{
    private Configuration Config { get; }
    private WindowManager Windows { get; }
    private FileDialogService FileDialogService { get; }
    private MidiFileConfigManager MidiFileConfigManager { get; }

    // State
    private EditableMidiFile? _file;
    private int _selectedTrackIndex = -1;
    private string _eventSearch = string.Empty;
    private MidiEventFilter _eventFilter = MidiEventFilter.Notes | MidiEventFilter.ProgramChange | MidiEventFilter.PitchBend | MidiEventFilter.Tempo | MidiEventFilter.TimeSignature;
    private PendingPopup? _pendingPopup;
    private readonly MidiForgeHistory _history = new();
    private readonly MidiEditorSessionState _editorCommandSession;
    private readonly EditorCommandExecutor _editorCommandExecutor = new();
    private readonly EditorQueryExecutor _editorQueryExecutor = new();
    private readonly PreviewCommandExecutor _previewCommandExecutor = new();
    private readonly PreviewQueryExecutor _previewQueryExecutor = new();

    private readonly record struct PendingPopup(string PopupId, Vector2? Anchor);

    // Batch selection - tracks
    private readonly HashSet<int> _checkedTrackIndices = new();
    private readonly HashSet<int> _focusedTargetSet = new();
    private int _lastFocusedTrackIndex;
    private bool _globalTracksChecked = false;

    // Batch selection - events (indices into the selected track's Events list)
    private readonly HashSet<int> _selectedEventIndices = new();
    private bool _globalEventsChecked = false;

    private EditableEvent? _editingEvent;
    private EditableTrack? _editingTrack;
    private string _editTrackName = string.Empty;

    // Event list visible indices cache (invalidated when track, filter, search, or file version changes)
    private readonly List<int> _visibleEventIndices = new();
    private int _visibleEventsTrackIndex = -1;
    private MidiEventFilter _visibleEventsFilter;
    private string _visibleEventsSearch = string.Empty;
    private int _visibleEventsVersion = -1;

    // show / hide elements
    private bool _showTrackPanel = true;
    private bool _showEventPanel = false;
    private float _trackPanelWidth;
    private float _eventPanelWidth;

    // Piano roll preview (panel 3)
    private readonly MidiEditorPlaybackPreview _playbackPreview;
    private EditableMidiFile? _previewFile = null;
    private int _previewFileVersion = -1;
    private TrackDisplayState[]? _previewTracks = null;
    private TempoMap? _previewTempoMap = null;
    private EditableMidiFile? _trackDiagnosticsFile = null;
    private int _trackDiagnosticsVersion = -1;
    private int _trackDiagnosticsTrackCount = -1;
    private IReadOnlyDictionary<int, MidiForgeTrackAnalysis> _trackDiagnosticsByIndex =
        new Dictionary<int, MidiForgeTrackAnalysis>();
    private IReadOnlyDictionary<int, (IReadOnlyList<string> Warnings, IReadOnlyList<string> TooltipLines)> _trackDiagnosticsStringsByIndex =
        new Dictionary<int, (IReadOnlyList<string>, IReadOnlyList<string>)>();
    private string[]? _trackDisplayNumbers;
    private float _previewLeftPanelWidth = 200f;

    // Program change marker cache (invalidated by _file.Version change)
    private EditableMidiFile? _pcMarkerCacheFile;
    private int _pcMarkerCacheVersion = -1;
    private IReadOnlyDictionary<int, IReadOnlyList<PreviewProgramChangeMarker>> _pcMarkersByTrack =
        new Dictionary<int, IReadOnlyList<PreviewProgramChangeMarker>>();

    private readonly record struct PreviewProgramChangeMarker(double TimeSeconds, int ProgramNumber, uint? IconId);

    // Reusable list for deferred icon draws in DrawProgramChangeMarkers (avoids per-frame allocation)
    private readonly List<(Vector2 pos, uint iconId)> _pcIconsToRender = new();

    // Tempo marker cache (invalidated by _file.Version change)
    private EditableMidiFile? _tempoMarkerCacheFile;
    private int _tempoMarkerCacheVersion = -1;
    private IReadOnlyList<PreviewTempoMarker> _tempoMarkers = Array.Empty<PreviewTempoMarker>();

    private readonly record struct PreviewTempoMarker(double TimeSeconds, int Bpm, long Tick);

    // Time signature marker cache (invalidated by _file.Version change)
    private EditableMidiFile? _timeSigMarkerCacheFile;
    private int _timeSigMarkerCacheVersion = -1;
    private IReadOnlyList<PreviewTimeSignatureMarker> _timeSigMarkers = Array.Empty<PreviewTimeSignatureMarker>();

    private readonly record struct PreviewTimeSignatureMarker(double TimeSeconds, int Numerator, int Denominator, long Tick);

    // Per-frame UI caches (invalidated at the start of each Draw)
    private IEditorMidiMapProvider? _frameMidiMapProvider;
    private IReadOnlyList<MidiEditorTrackNameOption>? _frameTrackNameOptions;
    private IReadOnlyDictionary<string, uint>? _frameTrackNameIconMap;
    private IReadOnlyList<MidiEditorTrackNameOption>? _frameQuickPickerOptions;
    private IReadOnlyList<IconPickerItem>? _framePickerItems;
    private readonly PianoRollState _previewState = new()
    {
        AutoFollowPlayback = false,
        TimePixelsPerSecond = 350f,
        NoteMinHeight = 20f,
        CameraTopNote = 127f,
        ShowC3C6Range = true,
        ShowNoteBorder = true,
        ShowNoteLabel = true,
        ShowLeftPanel = false,
        ShowSeconds = true,
        PanMode = false, // the editor uses mouse tools (MidiEditorWindow.Tools.cs)
        NoteValueGrid = true, // "1/16" is a sixteenth note in any time signature
        BeatDivision = BeatSubdivision.Sixteenth,
    };

    // Piano roll interaction state
    private enum EditorDragMode { None, Pan, Move, Resize, BoxSelect, PencilDraw, Seeking, Erase }
    private enum NoteHitZone { None, Body, StartResize, EndResize }
    private readonly record struct NoteHitEntry(Vector2 RectMin, Vector2 RectMax, int EventIndex, int DisplayNote);
    private EditorDragMode _editorDragMode = EditorDragMode.None;
    private double _dragOriginSeconds;
    private float _dragOriginNoteOffset;
    /// <summary>Virtual-key codes of the editor's shortcuts.</summary>
    private static class EditorKeys
    {
        public const int Escape = 0x1B, Space = 0x20, Home = 0x24, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28,
            Delete = 0x2E, Digit1 = 0x31, F1 = 0x70, A = 0x41, C = 0x43, O = 0x4F, S = 0x53, T = 0x54, V = 0x56, Y = 0x59, Z = 0x5A;

        public static readonly int[] All =
            [Escape, Space, Home, Left, Up, Right, Down, Delete, Digit1, Digit1 + 1, Digit1 + 2, Digit1 + 3, A, C, O, S, T, V, Y, Z, F1];
    }

    // Shortcut keys, read before the game and kept from it while the editor has the focus (see HandleGlobalEditorShortcuts)
    private readonly GameKeyCapture _keys = CreateKeyCapture();

    private static GameKeyCapture CreateKeyCapture()
    {
        var keys = new GameKeyCapture(DalamudApi.Framework, DalamudApi.KeyState);
        keys.SetKeys(EditorKeys.All);
        return keys;
    }

    // the note grabbed by a move/resize: the selection follows its (snapped) delta
    private int _dragAnchorIdx = -1;
    private bool _resizeFromStart;
    private readonly Dictionary<int, (int tick, int val1, int val2, int dur)> _preDragSnapshot = new();
    private Vector2 _boxSelectA;
    private Vector2 _boxSelectB;
    private HashSet<int> _boxSelectInitialSelection = new();
    private readonly List<NoteHitEntry> _noteHitList = new();
    private bool _pianoRollScrollToSelected;
    private int _pianoRollScrollTarget = -1;
    private float _pianoRollWidthCache;
    // Snapshot of _file.Tracks order at the time _previewTracks was last built,
    // used to match display state by EditableTrack reference after DnD reorders.
    private EditableTrack[]? _previewTrackOrder = null;

    // Pencil tool state
    private bool _pencilAutoTrim = true;    // true = trim to fit; false = block if would overlap
    private bool _pencilUseLastLength = true; // false = _pencilNoteValue
    private int _pencilNoteValue;             // 0 = the grid step, N = a 1/N note
    private bool _pencilDotted;
    private bool _pencilTriplet;
    private long _lastNoteLengthTicks;        // length of the last note drawn or resized
    private EditableEvent? _pencilDragEvent;
    private double _pencilDragOriginSec;
    private long _pencilNoteStartTick;
    private long _pencilNoteMaxDur = long.MaxValue; // max allowed duration; set at insert to prevent drag from re-introducing overlap

    // GM program names for the combo in the Program Change edit popup
    private static readonly string[] GmProgramComboItems = Enumerable.Range(0, 128)
        .Select(i =>
        {
            var name = DryWetMidiExtensions.GetGMProgramName((byte)i);
            return string.IsNullOrEmpty(name) ? $"{i + 1}" : $"{i + 1} - {name}";
        })
        .ToArray();

    private IReadOnlyList<MidiEditorTrackNameOption> GetTrackNameOptions()
    {
        _frameTrackNameOptions ??= MidiEditorTrackNameOptions.Build(
            CreateEditorMidiMapProvider(),
            BuildTrackNameIconMap(),
            GetProgramElectricGuitarIconId());
        return _frameTrackNameOptions;
    }

    private IReadOnlyDictionary<string, uint> BuildTrackNameIconMap()
    {
        if (_frameTrackNameIconMap != null)
            return _frameTrackNameIconMap;

        var icons = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        if (InstrumentHelper.Instruments != null)
        {
            foreach (var instrument in InstrumentHelper.Instruments)
            {
                if (string.IsNullOrWhiteSpace(instrument.FFXIVDisplayName))
                    continue;

                icons.TryAdd(instrument.FFXIVDisplayName, instrument.IconId);
                // default track names (MidiForgeTrackNaming) use this form
                icons.TryAdd(instrument.TrackName, instrument.IconId);
            }
        }

        _frameTrackNameIconMap = icons;
        return icons;
    }

    private static uint GetProgramElectricGuitarIconId()
        => InstrumentHelper.Instruments?
            .FirstOrDefault(instrument => instrument.Row.RowId == 24)?.IconId
           ?? InstrumentHelper.Instruments?
            .FirstOrDefault(instrument => instrument.IsGuitar)?.IconId
           ?? MidiEditorTrackNameOptions.DefaultIconId;

    private readonly DatabaseAccessor _database;

    public MidiEditorWindow(Configuration config, WindowManager windows, FileDialogService fileDialogService, MidiFileConfigManager midiFileConfigManager, DatabaseAccessor database, EnsembleTiming timing) : base("MIDI Editor###MidiEditorWindow")
    {
        _database = database;
        Config = config;
        Windows = windows;
        FileDialogService = fileDialogService;
        MidiFileConfigManager = midiFileConfigManager;
        _editorCommandSession = new MidiEditorSessionState(_history);
        _playbackPreview = new MidiEditorPlaybackPreview(Config, timing, IsPreviewTrackAudible);
        Size = ImGuiHelpers.ScaledVector2(960, 600);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = ImGuiHelpers.ScaledVector2(600, 400)
        };
        Flags = ImGuiWindowFlags.MenuBar;

        var settings = Config.MidiEditor;
        _showTrackPanel = settings.ShowTrackPanel;
        _showEventPanel = settings.ShowEventPanel;
        _previewState.ShowLeftPanel = settings.ShowLeftPanel;
        _previewState.ShowNoteLabel = settings.ShowNoteLabel;
        _previewState.ShowNoteBorder = settings.ShowNoteBorder;
        _previewState.ShowSeconds = settings.ShowSeconds;
        _previewState.ShowC3C6Range = settings.ShowC3C6Range;
        _previewState.ShowProgramChangeMarkers = settings.ShowProgramChangeMarkers;
        _previewState.ShowTempoMarkers = settings.ShowTempoMarkers;
        _previewState.ShowTimeSignatureMarkers = settings.ShowTimeSignatureMarkers;
        _previewState.ShowNotePreview = settings.ShowNotePreview;
        _previewState.InvertVerticalDrag = settings.InvertVerticalDrag;
        _showInspector = settings.ShowInspector;
        _compactTrackRows = !settings.ExpandedTrackRows;
        _trackLaneHeight = Math.Max(0f, settings.TrackLaneHeight);
        _arrangeHeight = settings.ArrangeHeight;
        _leftTool = Array.IndexOf(MidiEditorToolMapping.LeftTools, settings.LeftTool) >= 0 ? settings.LeftTool : EditorMouseTool.Pointer;
        _rightTool = Array.IndexOf(MidiEditorToolMapping.RightTools, settings.RightTool) >= 0 ? settings.RightTool : EditorMouseTool.ContextMenu;
        _pencilUseLastLength = settings.PencilUseLastLength;
        _pencilNoteValue = Array.IndexOf(PencilNoteValues, settings.PencilNoteValue) >= 0 ? settings.PencilNoteValue : 0;
        _pencilDotted = settings.PencilDotted;
        _pencilTriplet = settings.PencilTriplet;
        _pencilAutoTrim = settings.PencilAutoTrim;
    }

    public void Dispose()
    {
        _keys.Dispose();
        if (_editorCommandSession.PopupStates.TryGet<ImportPopupState>(ImportPopupStateKey, out var importState))
        {
            importState.Cancellation?.Cancel();
            importState.Cancellation?.Dispose();
        }

        _playbackPreview.Dispose();
        _file?.Tracks.ForEach(t => t.Dispose());
        _file = null;
    }

    public override void OnClose()
    {
        CancelEditorCommandGesture();
        StopPlaybackPreview();
        base.OnClose();
    }

    public override void Draw()
    {
        // Reset per-frame UI caches
        _frameMidiMapProvider = null;
        _frameTrackNameOptions = null;
        _frameTrackNameIconMap = null;
        _frameQuickPickerOptions = null;
        _framePickerItems = null;

        if (_pendingPopup != null)
        {
            var pending = _pendingPopup.Value;
            if (pending.Anchor.HasValue)
                ImGui.SetNextWindowPos(pending.Anchor.Value, ImGuiCond.Appearing);
            ImGui.OpenPopup(pending.PopupId);
            _pendingPopup = null;
        }

        // Popups rendered at window level - must match same context as OpenPopup
        DrawEventEditPopup();
        DrawEventFilterPopup();
        DrawTransposePopup();
        DrawTransposeNotesPopup();
        DrawMergePopup();
        DrawQuantizePopup();
        DrawChangeNoteLengthPopup();
        DrawSetTrackProgramPopup();
        DrawMapInstrumentsPopup();
        DrawOpenWithOptionsPopup();
        DrawImportFromUrlPopup();
        DrawMergeSongPopup();
        DrawSanitizePopup();
        DrawPrepareForPlaybackPopup();
        DrawAutoArrangeSelectedPopup();
        DrawAdaptToRangePopup();
        DrawApplyTrackNameTransposesPopup();
        DrawMergeGuitarToneTracksPopup();
        DrawAutoEditPopup();
        DrawSplitChordsPopup();
        DrawLimitSimultaneousNotesPopup();
        DrawStrumNotesPopup();
        DrawSplitNotesByToneRangePopup();
        DrawSplitNotesByLengthRangePopup();
        DrawExtendNotesDurationPopup();
        DrawSplitEqualNotesPopup();
        DrawDifferenceTracksPopup();
        DrawSplitNotesIntoTracksPopup();
        DrawGeneratePitchBendNotesPopup();
        DrawSplitDrumkitPopup();
        DrawDisassembleDrumkitPopup();
        DrawTransposeSingleNoteTracksToDrumNotePopup();
        DrawGlueNotesPopup();
        DrawRepeatLoopPopup();
        DrawInsertMeasuresPopup();
        DrawDeleteMeasuresPopup();
        DrawSetTempoPopup();
        DrawSetTimeSignaturePopup();
        DrawShortcutsPopup();

        DrawMenuBar();

        if (_file == null)
        {
            ImGui.Spacing();
            ImGui.TextDisabled("No MIDI file loaded. Use File > Open (Ctrl+O) to load a file.");
            if (ImGui.Button("Open MIDI File..."))
                OpenMidiFileDialog();
            return;
        }

        SyncPreviewTracks();
        EnsureFocusedTrack();

        using (_frameTimings.Measure(EditorFrameSection.TopBar))
            DrawTopBar();
        ImGui.Separator();

        var available = ImGui.GetContentRegionAvail();
        DrawEditorPanels(available);
        HandleGlobalEditorShortcuts();
    }

    private void CloseFile()
    {
        if (_editorCommandSession.File != null)
        {
            foreach (var track in _editorCommandSession.File.Tracks)
                track.Dispose();
        }

        _editorCommandSession.File = null;
        _editorCommandSession.IsDirty = false;
        _history.Clear();

        ApplyDocumentCommandResult(resetTransientState: true);
    }

    private void OpenFile(string path)
    {
        if (!File.Exists(path))
        {
            DalamudApi.PluginLog.Warning($"[MidiEditorWindow] File not found: {path}");
            return;
        }

        try
        {
            var midi = _database.MidiFileService.LoadMidiFile(path);
            if (midi == null)
            {
                DalamudApi.PluginLog.Error($"[MidiEditorWindow] Failed to load MIDI file: {path}");
                return;
            }

            OpenLoadedMidiFile(midi, path, isDirty: false);
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[MidiEditorWindow] Failed to open MIDI file");
        }
    }

    private void OpenLoadedMidiFile(MidiFile midi, string? path, bool isDirty, string? displayName = null)
    {
        CancelEditorCommandGesture();
        _playbackPreview.Prepare(null, 0.0);
        var result = _editorCommandExecutor.Execute(
            new OpenLoadedMidiFileCommand(),
            CreateEditorCommandContext(requireFile: false),
            new OpenLoadedMidiFileOptions(midi, path, isDirty, displayName));

        if (!result.Succeeded)
        {
            DalamudApi.PluginLog.Warning($"[MidiEditorWindow] Failed to open loaded MIDI: {result.Message}");
            return;
        }

        ApplyDocumentCommandResult(resetTransientState: true);
    }

    private void ApplyDocumentCommandResult(bool resetTransientState)
    {
        _file = _editorCommandSession.File;

        if (resetTransientState)
        {
            CancelEditorCommandGesture();
            _playbackPreview.Prepare(null, 0.0);
            _selectedTrackIndex = -1;
            _eventSearch = string.Empty;
            _editingEvent = null;
            _editingTrack = null;
            _editorDragMode = EditorDragMode.None;
            _preDragSnapshot.Clear();
            _noteHitList.Clear();
        }

        ApplyEditorCommandRefreshHints();

        WindowName = _file == null
            ? "MIDI Editor###MidiEditorWindow"
            : $"MIDI Editor - {_file.DisplayName}###MidiEditorWindow";
    }

    /// <summary>Opens a MIDI file directly and brings the window to front.</summary>
    public void OpenFromFile(string filePath)
    {
        OpenFile(filePath);
        IsOpen = true;
    }

    /// <summary>
    /// Focuses a track: the piano roll and the event list show it. There is always a focused track while the file
    /// has tracks (<see cref="EnsureFocusedTrack"/>); focusing the focused track again keeps it.
    /// </summary>
    private void SelectTrack(int index)
    {
        if (_file == null) return;
        if ((uint)index >= (uint)_file.Tracks.Count)
            index = -1;

        if (index == _selectedTrackIndex)
        {
            if (index >= 0 && _file.Tracks[index].Events == null)
                LoadFocusedTrackEvents();
            return;
        }

        // Flush previous track back to its chunk
        if (_selectedTrackIndex >= 0 && _selectedTrackIndex < _file.Tracks.Count)
            _file.Tracks[_selectedTrackIndex].UnloadEvents();

        _selectedTrackIndex = index;
        _eventSearch = string.Empty;
        _selectedEventIndices.Clear();
        _globalEventsChecked = false;
        _noteHitList.Clear();

        if (index >= 0)
        {
            _lastFocusedTrackIndex = index;
            LoadFocusedTrackEvents();
            if (_pitchViewMode == EditorPitchViewMode.FitPlayableRange)
                _pitchFitRequested = true;
        }
    }

    private void LoadFocusedTrackEvents()
        => _file!.Tracks[_selectedTrackIndex].LoadEvents(_file.TempoMap);

    /// <summary>Keeps a focused track: the last one, or the nearest playable track when it was removed.</summary>
    private void EnsureFocusedTrack()
    {
        if (_file == null || _file.Tracks.Count == 0) return;

        var tracks = _file.Tracks;
        if ((uint)_selectedTrackIndex < (uint)tracks.Count)
        {
            if (tracks[_selectedTrackIndex].Events == null)
                SelectTrack(_selectedTrackIndex);
            return;
        }

        _selectedTrackIndex = -1;
        var start = Math.Clamp(_lastFocusedTrackIndex, 0, tracks.Count - 1);
        for (var d = 0; d < tracks.Count; d++)
        {
            foreach (var candidate in new[] { start + d, start - d })
            {
                if ((uint)candidate < (uint)tracks.Count && !tracks[candidate].IsConductorTrack)
                {
                    SelectTrack(candidate);
                    return;
                }
            }
        }

        SelectTrack(start);
    }

    /// <summary>
    /// The tracks the Track, Notes and Bard operations act on: the checked tracks, or the focused track when none
    /// is checked.
    /// </summary>
    private IReadOnlySet<int> TargetTrackIndices
    {
        get
        {
            if (_checkedTrackIndices.Count > 0)
                return _checkedTrackIndices;

            _focusedTargetSet.Clear();
            if (_file != null && (uint)_selectedTrackIndex < (uint)_file.Tracks.Count)
                _focusedTargetSet.Add(_selectedTrackIndex);
            return _focusedTargetSet;
        }
    }

    /// <summary>"(3)" with checked tracks, ": Trumpet" for the focused track, for menu labels.</summary>
    private string TargetTracksSuffix
    {
        get
        {
            if (_checkedTrackIndices.Count > 0)
                return $" ({_checkedTrackIndices.Count})";
            if (_file != null && (uint)_selectedTrackIndex < (uint)_file.Tracks.Count)
                return $": {_file.Tracks[_selectedTrackIndex].DisplayName}";
            return string.Empty;
        }
    }

    // Track selection helpers
    private void SelectAllTracks()
    {
        if (_file == null) return;
        for (int i = 0; i < _file.Tracks.Count; i++)
        {
            if (!_file.Tracks[i].IsConductorTrack)
                _checkedTrackIndices.Add(i);
        }
    }

    private void ClearTrackSelection()
    {
        _checkedTrackIndices.Clear();
        _globalTracksChecked = false;
    }

    private void DeleteSelectedTracks()
    {
        if (_file == null) return;

        var tracksToDelete = TargetTrackIndices
            .Where(i => i < _file.Tracks.Count && !_file.Tracks[i].IsConductorTrack)
            .OrderByDescending(i => i)
            .ToList();
        if (tracksToDelete.Count == 0) return;

        var result = _editorCommandExecutor.Execute(
            new DeleteTracksCommand(),
            CreateEditorCommandContext(),
            new DeleteTracksOptions(tracksToDelete));
        if (result.Succeeded)
            ApplyEditorCommandRefreshHints();
    }

    // Event selection helpers
    private List<EditableEvent>? CurrentEvents => _selectedTrackIndex >= 0
        && _file != null && _selectedTrackIndex < _file.Tracks.Count
        ? _file.Tracks[_selectedTrackIndex].Events
        : null;

    private void SelectAllEvents()
    {
        var events = CurrentEvents;
        if (events == null) return;
        for (int i = 0; i < events.Count; i++)
            _selectedEventIndices.Add(i);
    }

    private void ClearEventSelection()
    {
        _selectedEventIndices.Clear();
        _globalEventsChecked = false;
    }

    private void DeleteSelectedEvents()
    {
        var track = _selectedTrackIndex >= 0 && _file != null
            ? _file.Tracks[_selectedTrackIndex] : null;
        if (track?.Events == null) return;

        var toDelete = _selectedEventIndices
            .Where(i => i < track.Events.Count)
            .Select(i => EventSelectionKey.FromEvent(i, track.Events[i]))
            .ToList();
        if (toDelete.Count == 0) return;

        var result = _editorCommandExecutor.Execute(
            new DeleteEventsCommand(),
            CreateEditorCommandContext(),
            new DeleteEventsOptions(_selectedTrackIndex, toDelete));
        if (result.Succeeded)
        {
            _selectedEventIndices.Clear();
            ApplyEditorCommandRefreshHints();
        }
    }

    private void DeleteSelectedNotes()
    {
        var selectedNoteKeys = GetSelectedNoteKeys();
        if (selectedNoteKeys.Count == 0) return;

        var deletedNoteIndices = selectedNoteKeys.Select(k => k.Event.Index).ToHashSet();
        var result = _editorCommandExecutor.Execute(
            new DeleteSelectedNotesCommand(),
            CreateEditorCommandContext(),
            new DeleteSelectedNotesOptions(_selectedTrackIndex, selectedNoteKeys));
        if (result.Succeeded)
        {
            AdjustEventSelectionAfterDeletion(deletedNoteIndices);
            ApplyEditorCommandRefreshHints();
        }
    }

    private void AdjustEventSelectionAfterDeletion(HashSet<int> deletedIndices)
    {
        if (deletedIndices.Count == 0)
            return;

        var adjusted = new HashSet<int>();
        foreach (var selIdx in _selectedEventIndices)
        {
            if (deletedIndices.Contains(selIdx))
                continue;
            var shift = deletedIndices.Count(d => d < selIdx);
            var newIdx = selIdx - shift;
            if (newIdx >= 0)
                adjusted.Add(newIdx);
        }
        _selectedEventIndices.Clear();
        _selectedEventIndices.UnionWith(adjusted);
    }

    private void NudgeSelectedNotesByGrid(int direction)
    {
        var selectedNoteKeys = GetSelectedNoteKeys();
        if (selectedNoteKeys.Count == 0 || direction == 0) return;

        var stepTicks = GetSelectedNoteGridStepTicks();
        if (stepTicks <= 0) return;

        var result = _editorCommandExecutor.Execute(
            new NudgeSelectedNotesCommand(),
            CreateEditorCommandContext(),
            new NudgeSelectedNotesOptions(
                _selectedTrackIndex,
                selectedNoteKeys,
                direction < 0 ? -stepTicks : stepTicks));
        if (result.Succeeded)
        {
            if (_file != null && _selectedTrackIndex >= 0 && _selectedTrackIndex < _file.Tracks.Count)
                _file.Tracks[_selectedTrackIndex].RefreshEventMetricTimes(_file.TempoMap);
            ApplyEditorCommandRefreshHints();
        }
    }

    private long GetSelectedNoteGridStepTicks()
    {
        var events = CurrentEvents;
        if (events == null || _file == null)
            return 0;

        var referenceTick = _selectedEventIndices
            .Where(i => (uint)i < (uint)events.Count && events[i].NoteOffSource != null)
            .Select(i => events[i].Tick)
            .DefaultIfEmpty(0)
            .Min();

        return GetGridStepTicks(referenceTick, _file.TempoMap);
    }

    private long GetGridStepTicks(long tick, TempoMap tmap)
    {
        var pos = TimeConverter.ConvertTo<BarBeatTicksTimeSpan>(Math.Max(0, tick), tmap);
        var bar = pos.Bars;
        var beat = pos.Beats;
        var barTick = TimeConverter.ConvertFrom(new BarBeatTicksTimeSpan(bar, 0), tmap);

        if (_previewState.BeatDivision == BeatSubdivision.Bars)
        {
            var nextBarTick = TimeConverter.ConvertFrom(new BarBeatTicksTimeSpan(bar + 1, 0), tmap);
            return Math.Max(1, nextBarTick - barTick);
        }

        if (_previewState.NoteValueStepTicks(tmap) is { } noteStep)
            return noteStep;

        var beatTick = TimeConverter.ConvertFrom(new BarBeatTicksTimeSpan(bar, beat), tmap);
        var beatMetric = TimeConverter.ConvertTo<MetricTimeSpan>(beatTick, tmap);
        var timeSig = tmap.GetTimeSignatureAtTime(beatMetric);
        var beatsPerBar = timeSig.Numerator;
        var nextBeat = beat < beatsPerBar - 1 ? beat + 1 : 0;
        var nextBarForBeat = beat < beatsPerBar - 1 ? bar : bar + 1;
        var nextBeatTick = TimeConverter.ConvertFrom(new BarBeatTicksTimeSpan(nextBarForBeat, nextBeat), tmap);
        var beatDuration = nextBeatTick - beatTick;
        if (beatDuration <= 0)
            return 1;

        var subdivision = Math.Max(1, (int)_previewState.BeatDivision);
        return Math.Max(1, beatDuration / subdivision);
    }

    private void CopySelectedNotes()
    {
        var selectedNoteKeys = GetSelectedNoteKeys();
        if (selectedNoteKeys.Count == 0) return;

        var result = _editorCommandExecutor.Execute(
            new CopySelectedNotesCommand(),
            CreateEditorCommandContext(),
            new CopySelectedNotesOptions(_selectedTrackIndex, selectedNoteKeys));
        if (result.Succeeded)
            ApplyEditorCommandRefreshHints();
    }

    private void PasteCopiedNotes()
    {
        if (_file == null || !_editorCommandSession.NoteClipboard.HasNotes)
            return;

        if (_selectedTrackIndex < 0 || _selectedTrackIndex >= _file.Tracks.Count)
            return;

        var track = _file.Tracks[_selectedTrackIndex];
        if (track.IsConductorTrack)
            return;

        var result = _editorCommandExecutor.Execute(
            new PasteCopiedNotesCommand(),
            CreateEditorCommandContext(),
            new PasteCopiedNotesOptions(
                _selectedTrackIndex,
                GetPasteAnchorTick(),
                _editorCommandSession.NoteClipboard.Notes));
        if (result.Succeeded)
            ApplyEditorCommandRefreshHints();
    }

    private long GetPasteAnchorTick()
    {
        if (_file == null)
            return 0;

        var seconds = Math.Max(0, _playbackPreview.PositionSeconds);
        return TimeConverter.ConvertFrom(
            new MetricTimeSpan((long)(seconds * 1_000_000.0)),
            _file.TempoMap);
    }
}
