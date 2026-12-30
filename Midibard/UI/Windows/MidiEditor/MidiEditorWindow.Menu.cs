using System.Linq;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

using MidiBard.Control.MidiControl.Editing;
using MidiBard.Control.MidiControl.Editing.Commands.Track;
using MidiBard.Resources;

namespace MidiBard;

/// <summary>
/// Menu bar: File, Edit, Track, Notes, Bard, View. Track, Notes and Bard act on the checked tracks, or on the
/// focused track when none is checked; each of those menus names its target on top.
/// </summary>
internal partial class MidiEditorWindow
{
    private void DrawMenuBar()
    {
        using var popupBorder = ImUi.PushPopupBorder();
        using var menuBar = ImRaii.MenuBar();
        if (!menuBar) return;
        DrawMenuFile();
        DrawMenuEdit();
        DrawMenuTrack();
        DrawMenuNotes();
        DrawMenuBard();
        DrawMenuView();
        DrawMenuHelp();

        if (_file?.IsDirty == true)
        {
            var unsavedText = "(unsaved changes)";
            var textSize = ImGui.CalcTextSize(unsavedText);
            var padding = ImGui.GetStyle().FramePadding.X + 5;
            var regionMaxX = ImGui.GetWindowContentRegionMax().X;
            ImGui.SameLine(regionMaxX - textSize.X - (padding * 2));
            using (ImRaii.PushColor(ImGuiCol.Text, Style.Colors.Orange))
                ImGui.Text(unsavedText);
        }
    }

    /// <summary>"Acts on: 3 checked tracks" / "Acts on: Trumpet", the first line of Track, Notes and Bard.</summary>
    private void DrawMenuTargetHeader()
    {
        var target = _checkedTrackIndices.Count > 0
            ? $"Acts on: {_checkedTrackIndices.Count} checked track(s)"
            : _file != null && (uint)_selectedTrackIndex < (uint)_file.Tracks.Count
                ? $"Acts on: {_file.Tracks[_selectedTrackIndex].DisplayName}"
                : "Acts on: no track";
        ImGui.TextDisabled(target);
        ImUi.ToolTip(MidiEditorOperationHelp.MenuTarget);
        ImGui.Separator();
    }

    private void DrawMenuFile()
    {
        if (!ImGui.BeginMenu("File")) return;

        if (ImGui.MenuItem("Open...", "Ctrl+O"))
            OpenMidiFileDialog();

        if (ImGui.MenuItem("Open With Options..."))
            OpenImportOptionsPopup();

        if (ImGui.MenuItem("Import From URL..."))
            OpenImportFromUrlPopup();

        if (ImGui.MenuItem("Import Guitar Tab..."))
            OpenGuitarTabDialog();

        using (ImRaii.Disabled(_file == null))
            if (ImGui.MenuItem("Merge Song..."))
                OpenMergeSongPopup();

        ImGui.Separator();

        using (ImRaii.Disabled(_file is not { IsDirty: true } || string.IsNullOrWhiteSpace(_file.FilePath)))
            if (ImGui.MenuItem("Save", "Ctrl+S"))
                SaveMidiFile();

        using (ImRaii.Disabled(_file == null))
            if (ImGui.MenuItem("Save As..."))
                SaveAsDialog();

        using (ImRaii.Disabled(_file == null))
            if (ImGui.MenuItem("Export LRC From MIDI Metadata..."))
                ExportLrcFromMidiMetadataDialog();

        ImGui.Separator();

        using (ImRaii.Disabled(_file == null))
            if (ImGui.MenuItem(Language.common_action_close))
                CloseFile();

        ImGui.EndMenu();
    }

    private void DrawMenuEdit()
    {
        if (!ImGui.BeginMenu("Edit")) return;

        if (ImGui.MenuItem("Undo", "Ctrl+Z", false, _file != null && _history.CanUndo))
            UndoMidiEdit();

        if (ImGui.MenuItem("Redo", "Ctrl+Y", false, _file != null && _history.CanRedo))
            RedoMidiEdit();

        ImGui.Separator();

        var selectedNoteCount = GetSelectedNoteKeys().Count;
        var hasSelectedEvents = _selectedEventIndices.Count > 0;
        var hasSelNotes = selectedNoteCount > 0;
        var canPasteNotes = _file != null
            && _editorCommandSession.NoteClipboard.HasNotes
            && _selectedTrackIndex >= 0
            && _selectedTrackIndex < _file.Tracks.Count
            && !_file.Tracks[_selectedTrackIndex].IsConductorTrack;

        if (ImGui.MenuItem("Select All Notes", "Ctrl+A", false, CurrentEvents != null))
            SelectAllNotesInTrack();

        if (ImGui.MenuItem("Deselect Notes", "Esc", false, hasSelectedEvents))
            ClearEventSelection();

        ImGui.Separator();

        if (ImGui.MenuItem($"Copy Notes ({selectedNoteCount})", "Ctrl+C", false, hasSelNotes))
            CopySelectedNotes();

        if (ImGui.MenuItem("Paste Notes at Playhead", "Ctrl+V", false, canPasteNotes))
            PasteCopiedNotes();

        if (ImGui.MenuItem($"Delete Notes ({selectedNoteCount})", "Del", false, hasSelNotes))
            DeleteSelectedNotes();

        ImGui.Separator();

        var snap = _previewState.SnapToGrid;
        if (ImGui.MenuItem("Snap to Grid", string.Empty, snap))
            _previewState.SnapToGrid = !snap;

        ImGui.EndMenu();
    }

    private void DrawMenuTrack()
    {
        using var disabled = ImRaii.Disabled(_file == null);
        if (!ImGui.BeginMenu("Track")) return;

        DrawMenuTargetHeader();

        var targets = GetSelectedPerformanceTrackIndices();
        var hasTargets = targets.Length > 0;

        if (ImGui.MenuItem("Add Blank Track"))
            AddBlankTrackAfterSelection();

        if (ImGui.MenuItem("Clone", default, false, hasTargets))
        {
            var result = _editorCommandExecutor.Execute(
                new CloneTracksCommand(),
                CreateEditorCommandContext(),
                new CloneTracksOptions(targets.ToList()));
            if (result.Succeeded)
                ApplyEditorCommandRefreshHints();
        }

        if (ImGui.MenuItem("Delete", default, false, hasTargets))
            DeleteSelectedTracks();

        ImGui.Separator();

        if (ImGui.MenuItem("Merge Into One Track...", default, false, targets.Length >= 2))
            OpenMergePopup();
        ImUi.ToolTip(MidiEditorOperationHelp.MenuMergeNeedsChecked);

        var canSplit = _selectedTrackIndex >= 0
            && _selectedTrackIndex < _file!.Tracks.Count
            && _file.Tracks[_selectedTrackIndex].HasMultipleChannels;

        if (ImGui.MenuItem("Split Focused Track by Channel", default, false, canSplit))
        {
            var result = _editorCommandExecutor.Execute(
                new SplitTrackByChannelCommand(),
                CreateEditorCommandContext(),
                new SplitTrackByChannelOptions(_selectedTrackIndex));
            if (result.Succeeded)
                ApplyEditorCommandRefreshHints();
        }

        ImGui.Separator();

        if (ImGui.MenuItem("Transpose...", default, false, hasTargets))
            OpenTransposePopup();

        if (ImGui.MenuItem("Quantize...", default, false, hasTargets))
            OpenQuantizePopup();

        if (ImGui.MenuItem("Change Note Length...", default, false, hasTargets))
            OpenChangeNoteLengthPopup();

        if (ImGui.MenuItem("Set MIDI Program...", default, false, hasTargets))
            OpenSetTrackProgramPopup();

        ImGui.Separator();

        if (ImGui.MenuItem("Map Instruments...", default, false, hasTargets))
            OpenMapInstrumentsPopup();

        if (ImGui.MenuItem("Standardize Names", default, false, hasTargets))
            StandardizeSelectedTrackNames();
        ImUi.ToolTip(MidiEditorOperationHelp.StandardizeTrackNames);

        if (ImGui.MenuItem("Clear Names", default, false, hasTargets))
            ClearSelectedTrackNames();

        ImGui.Separator();

        if (ImGui.MenuItem("Sanitize File..."))
            OpenSanitizePopup();

        ImGui.EndMenu();
    }

    private void DrawMenuNotes()
    {
        using var disabled = ImRaii.Disabled(_file == null);
        if (!ImGui.BeginMenu("Notes")) return;

        var selectedNotes = GetSelectedNoteKeys().Count;
        var hasSelNotes = selectedNotes > 0;

        ImGui.TextDisabled(hasSelNotes ? $"Selected notes ({selectedNotes})" : "Selected notes (none)");

        if (ImGui.MenuItem("Transpose...", default, false, hasSelNotes))
            OpenTransposeNotesPopup();

        if (ImGui.MenuItem("Quantize...", default, false, hasSelNotes))
            OpenQuantizeNotesPopup();

        if (ImGui.MenuItem("Move Left by Grid", default, false, hasSelNotes))
            NudgeSelectedNotesByGrid(-1);

        if (ImGui.MenuItem("Move Right by Grid", default, false, hasSelNotes))
            NudgeSelectedNotesByGrid(1);

        if (ImGui.MenuItem("Glue...", default, false, hasSelNotes))
            OpenGlueNotesPopup();
        ImUi.ToolTip(MidiEditorOperationHelp.GlueNotes);

        if (ImGui.MenuItem("Split in Half", default, false, hasSelNotes))
            SplitSelectedNotesInHalf();
        ImUi.ToolTip(MidiEditorOperationHelp.SplitSelectedNotesInHalf);

        if (ImGui.MenuItem("Repeat...", default, false, hasSelNotes))
            OpenRepeatLoopPopup();
        ImUi.ToolTip(MidiEditorOperationHelp.RepeatLoop);

        ImGui.Separator();
        DrawMenuTargetHeader();

        var targets = GetSelectedPerformanceTrackIndices().Length;
        var hasTargets = targets > 0;

        if (ImGui.BeginMenu("Chords"))
        {
            if (ImGui.MenuItem("Split Chords...", default, false, hasTargets))
                OpenSplitChordsPopup();

            if (ImGui.MenuItem("Limit Simultaneous Notes...", default, false, hasTargets))
                OpenLimitSimultaneousNotesPopup();

            if (ImGui.MenuItem(hasSelNotes ? $"Strum Notes ({selectedNotes} notes)..." : "Strum Notes...", default, false, hasSelNotes || hasTargets))
                OpenStrumNotesPopup();

            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Split Notes"))
        {
            if (ImGui.MenuItem("By Tone Range...", default, false, hasTargets))
                OpenSplitNotesByToneRangePopup();

            if (ImGui.MenuItem("By Length Range...", default, false, hasTargets))
                OpenSplitNotesByLengthRangePopup();

            if (ImGui.MenuItem("Overlapped Notes", default, false, hasTargets))
                SplitSelectedOverlappedNotes();
            ImUi.ToolTip(MidiEditorOperationHelp.SplitOverlappedNotes);

            if (ImGui.MenuItem("Equal Notes...", default, false, targets >= 2))
                OpenSplitEqualNotesPopup();

            if (ImGui.MenuItem("Difference Tracks...", default, false, targets >= 2))
                OpenDifferenceTracksPopup();

            if (ImGui.MenuItem("Into Tracks...", default, false, hasTargets))
                OpenSplitNotesIntoTracksPopup();

            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Note Duration"))
        {
            if (ImGui.MenuItem("Trim Overlapped Sustained", default, false, hasTargets))
                TrimSelectedOverlappedSustainedNotes();
            ImUi.ToolTip(MidiEditorOperationHelp.TrimOverlappedSustainedNotes);

            if (ImGui.MenuItem("Extend Duration...", default, false, hasTargets))
                OpenExtendNotesDurationPopup();

            ImGui.EndMenu();
        }

        ImGui.Separator();
        ImGui.TextDisabled("Song");

        if (ImGui.BeginMenu("Measures"))
        {
            if (ImGui.MenuItem("Insert Measures..."))
                OpenInsertMeasuresPopup();
            ImUi.ToolTip(MidiEditorOperationHelp.InsertMeasures);

            if (ImGui.MenuItem("Delete Measures..."))
                OpenDeleteMeasuresPopup();
            ImUi.ToolTip(MidiEditorOperationHelp.DeleteMeasures);

            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Conductor"))
        {
            if (ImGui.MenuItem("Set Tempo at Playhead..."))
                OpenSetTempoPopup(GetPlaybackCursorTick());
            ImUi.ToolTip(MidiEditorOperationHelp.ConductorSetTempo);

            if (ImGui.MenuItem("Set Time Signature at Playhead..."))
                OpenSetTimeSignaturePopup(GetPlaybackCursorTick());
            ImUi.ToolTip(MidiEditorOperationHelp.ConductorSetTimeSignature);

            ImGui.EndMenu();
        }

        ImGui.EndMenu();
    }

    /// <summary>FFXIV performance tools: arranging for bards, the C3-C6 range, guitar tones, pitch bends and drums.</summary>
    private void DrawMenuBard()
    {
        using var disabled = ImRaii.Disabled(_file == null);
        if (!ImGui.BeginMenu("Bard")) return;

        if (ImGui.MenuItem("Auto Arrange All Tracks..."))
            OpenPrepareForPlaybackPopup();

        ImGui.Separator();
        DrawMenuTargetHeader();

        var targets = GetSelectedPerformanceTrackIndices();
        var hasTargets = targets.Length > 0;
        var pitchBendTracks = targets.Count(i => MidiForgeAnalysis.AnalyzeTrack(_file!.Tracks[i]).PitchBendCount > 0);
        var nameTransposeTracks = targets.Count(i => TrackNameParser.GetTranspose(_file!.Tracks[i].Name) != 0);

        if (ImGui.MenuItem("Auto Arrange...", default, false, hasTargets))
            OpenAutoArrangeSelectedPopup();

        if (ImGui.MenuItem("Fit Only...", default, false, hasTargets))
            OpenAutoEditPopup();

        ImGui.Separator();

        if (ImGui.MenuItem("Adapt to C3-C6...", default, false, hasTargets))
            OpenAdaptToRangePopup();

        if (ImGui.MenuItem($"Apply Track-Name Transposes ({nameTransposeTracks})...", default, false, nameTransposeTracks > 0))
            OpenApplyTrackNameTransposesPopup();

        if (ImGui.MenuItem("Merge Guitar Tone Tracks...", default, false, hasTargets))
            OpenMergeGuitarToneTracksPopup();

        if (ImGui.MenuItem($"Generate Pitch-Bend Notes ({pitchBendTracks})...", default, false, pitchBendTracks > 0))
            OpenGeneratePitchBendNotesPopup();

        ImGui.Separator();

        if (ImGui.BeginMenu("Drums"))
        {
            var drumkitTracks = GetSelectedDrumkitTrackIndices().Length;
            var singleNoteTracks = GetSelectedSingleNoteTrackIndices().Length;

            if (ImGui.MenuItem($"Split Drumkit Tracks ({drumkitTracks})...", default, false, drumkitTracks > 0))
                OpenSplitDrumkitPopup();

            if (ImGui.MenuItem($"Disassemble Drumkit Tracks ({drumkitTracks})...", default, false, drumkitTracks > 0))
                OpenDisassembleDrumkitPopup();

            if (ImGui.MenuItem($"Retarget Single-Note Drum Tracks ({singleNoteTracks})...", default, false, singleNoteTracks > 0))
                OpenTransposeSingleNoteTracksToDrumNotePopup();

            ImGui.EndMenu();
        }

        ImGui.EndMenu();
    }

    private void DrawMenuView()
    {
        using var menu = ImRaii.Menu("View");
        if (!menu) return;

        var settings = Config.MidiEditor;

        ImGui.TextDisabled("Panels");

        if (ImGui.MenuItem("Tracks and Lanes", string.Empty, _showTrackPanel))
        {
            _showTrackPanel = !_showTrackPanel;
            settings.ShowTrackPanel = _showTrackPanel;
            Config.PersistViewSettings();
        }

        if (ImGui.MenuItem("Inspector", string.Empty, _showInspector))
        {
            _showInspector = !_showInspector;
            settings.ShowInspector = _showInspector;
            Config.PersistViewSettings();
        }

        if (ImGui.MenuItem("Event List", string.Empty, _showEventPanel))
        {
            _showEventPanel = !_showEventPanel;
            settings.ShowEventPanel = _showEventPanel;
            Config.PersistViewSettings();
        }

        if (ImGui.MenuItem("Compact Track Rows", string.Empty, _compactTrackRows))
        {
            _compactTrackRows = !_compactTrackRows;
            settings.ExpandedTrackRows = !_compactTrackRows;
            Config.PersistViewSettings();
        }

        if (ImGui.BeginMenu("Lane Height"))
        {
            foreach (var (label, height) in TrackLaneHeights)
            {
                if (ImGui.MenuItem(label, string.Empty, _trackLaneHeight == height))
                    SetTrackLaneHeight(height);
            }

            ImGui.EndMenu();
        }

        if (ImGui.MenuItem("Voice Limit Panel", string.Empty, _previewState.ShowLeftPanel))
        {
            _previewState.ShowLeftPanel = !_previewState.ShowLeftPanel;
            settings.ShowLeftPanel = _previewState.ShowLeftPanel;
            Config.PersistViewSettings();
        }

        ImGui.Separator();
        ImGui.TextDisabled("Piano Roll");

        if (ImGui.MenuItem("Fit C3-C6", "Home"))
            _pitchFit.Request(PianoRollPitchMode.FitPlayableRange);

        if (ImGui.MenuItem("Fit Track Notes"))
            _pitchFit.Request(PianoRollPitchMode.FitTrackNotes);

        var allMuted = AllTracksMuted();
        if (ImGui.MenuItem(allMuted ? "Unmute All Tracks" : "Mute All Tracks"))
            SetAllTracksMuted(!allMuted);

        var anyGhosts = AnyGhostNotesShown();
        if (ImGui.MenuItem(anyGhosts ? "Hide All Ghost Notes" : "Show All Ghost Notes"))
            SetAllGhostNotes(!anyGhosts);
        ImUi.ToolTip(MidiEditorOperationHelp.TrackGhost);

        if (ImGui.BeginMenu("Show"))
        {
            DrawViewToggle("Note Labels", _previewState.ShowNoteLabel, v => { _previewState.ShowNoteLabel = v; settings.ShowNoteLabel = v; });
            DrawViewToggle("Note Borders", _previewState.ShowNoteBorder, v => { _previewState.ShowNoteBorder = v; settings.ShowNoteBorder = v; });
            DrawViewToggle("Time in Seconds", _previewState.ShowSeconds, v => { _previewState.ShowSeconds = v; settings.ShowSeconds = v; });
            DrawViewToggle("C3-C6 Markers", _previewState.ShowC3C6Range, v => { _previewState.ShowC3C6Range = v; settings.ShowC3C6Range = v; });
            DrawViewToggle("Program Change Markers", _previewState.ShowProgramChangeMarkers, v => { _previewState.ShowProgramChangeMarkers = v; settings.ShowProgramChangeMarkers = v; });
            DrawViewToggle("Tempo Markers", _previewState.ShowTempoMarkers, v => { _previewState.ShowTempoMarkers = v; settings.ShowTempoMarkers = v; });
            DrawViewToggle("Time Signature Markers", _previewState.ShowTimeSignatureMarkers, v => { _previewState.ShowTimeSignatureMarkers = v; settings.ShowTimeSignatureMarkers = v; });
            DrawViewToggle("Play Notes on Click", _previewState.ShowNotePreview, v => { _previewState.ShowNotePreview = v; settings.ShowNotePreview = v; });
            ImGui.EndMenu();
        }

        DrawViewToggle("Invert Vertical Drag", _previewState.InvertVerticalDrag, v => { _previewState.InvertVerticalDrag = v; settings.InvertVerticalDrag = v; });

#if DEBUG
        ImGui.Separator();
        ImGui.MenuItem("Show Frame Timings", string.Empty, ref _showFrameTimings);
#endif
    }

    private void DrawMenuHelp()
    {
        if (!ImGui.BeginMenu("Help")) return;
        if (ImGui.MenuItem("Keyboard Shortcuts", "F1"))
            OpenShortcutsWindow();
        ImGui.EndMenu();
    }

    private void DrawViewToggle(string label, bool value, System.Action<bool> apply)
    {
        if (!ImGui.MenuItem(label, string.Empty, value)) return;
        apply(!value);
        Config.PersistViewSettings();
    }

    private int[] GetSelectedPerformanceTrackIndices()
        => _file == null
            ? []
            : TargetTrackIndices
                .Where(i => i >= 0 && i < _file.Tracks.Count && !_file.Tracks[i].IsConductorTrack)
                .OrderBy(i => i)
                .ToArray();

    private int[] GetAllPerformanceTrackIndices()
        => _file == null
            ? []
            : _file.Tracks
                .Select((track, index) => (track, index))
                .Where(item => !item.track.IsConductorTrack)
                .Select(item => item.index)
                .ToArray();

    private void AddBlankTrackAfterSelection()
    {
        if (_file == null) return;

        var insertAfter = _selectedTrackIndex >= 0 ? _selectedTrackIndex : (int?)null;
        AddBlankTrackAfter(insertAfter);
    }

    private void AddBlankTrackAfter(int? insertAfter)
    {
        if (_file == null) return;

        var result = _editorCommandExecutor.Execute(
            new CreateBlankTrackCommand(),
            CreateEditorCommandContext(),
            new CreateBlankTrackOptions(insertAfter));
        if (result.Succeeded)
        {
            var createdIndex = result.Result?.Value.CreatedTrackIndices.FirstOrDefault() ?? -1;
            ApplyEditorCommandRefreshHints();
            if (createdIndex >= 0 && createdIndex < _file.Tracks.Count)
                SelectTrack(createdIndex);
        }
    }

    private void StandardizeSelectedTrackNames()
    {
        if (_file == null) return;

        var result = _editorCommandExecutor.Execute(
            new StandardizeTrackNamesCommand(),
            CreateEditorCommandContext(),
            new StandardizeTrackNamesOptions(GetSelectedPerformanceTrackIndices()));
        if (result.Succeeded)
            ApplyEditorCommandRefreshHints();
    }

    private void ClearSelectedTrackNames()
    {
        if (_file == null) return;

        var selectedIndices = GetSelectedPerformanceTrackIndices();
        var result = _editorCommandExecutor.Execute(
            new ClearTrackNamesCommand(),
            CreateEditorCommandContext(),
            new ClearTrackNamesOptions(selectedIndices));
        if (result.Succeeded)
            ApplyEditorCommandRefreshHints();
    }


    // Popup open helpers
    private void QueuePopup(string popupId, Vector2? anchor = null)
        => _pendingPopup = new PendingPopup(popupId, anchor);

    private void OpenImportOptionsPopup()
    {
        GetImportPopupState().ResetNormalizationDefaults();
        QueuePopup("##OpenWithOptionsPopup");
    }

    private void OpenImportFromUrlPopup()
    {
        GetImportPopupState().ResetSourceImportForOpen();
        QueuePopup("##ImportFromUrlPopup");
    }

    private void OpenTransposePopup()
    {
        GetTransposePopupState().Reset();
        QueuePopup("##TransposeTracksPopup");
    }

    private void OpenTransposeNotesPopup(Vector2? anchor = null)
    {
        GetTransposeNotesPopupState().Reset();
        QueuePopup("##TransposeNotesPopup", anchor);
    }

    private void OpenMergePopup()
    {
        GetMergePopupState().ResetTarget();
        QueuePopup("##MergeTracksPopup");
    }

    private void OpenQuantizePopup()
    {
        GetQuantizePopupState().NotesOnly = false;
        QueuePopup("##QuantizeTracksPopup");
    }

    private void OpenQuantizeNotesPopup(Vector2? anchor = null)
    {
        GetQuantizePopupState().NotesOnly = true;
        QueuePopup("##QuantizeTracksPopup", anchor);
    }

    private void OpenChangeNoteLengthPopup()
    {
        GetChangeNoteLengthPopupState().Reset();
        QueuePopup("##ChangeNoteLengthPopup");
    }

    private void OpenSetTrackProgramPopup()
    {
        GetSetTrackProgramPopupState().Reset();
        QueuePopup("##SetTrackProgramPopup");
    }

    private void OpenMapInstrumentsPopup()
    {
        GetMapInstrumentsPopupState().Reset();
        QueuePopup("##MapInstrumentsPopup");
    }

    private void OpenMergeSongPopup()
    {
        GetMergeSongPopupState().ResetForOpen();
        QueuePopup("##MergeSongPopup");
    }

    private void OpenSanitizePopup()
    {
        QueuePopup("##SanitizePopup");
    }

    private void OpenAdaptToRangePopup()
    {
        GetAdaptToRangePopupState().Reset();
        QueuePopup("##AdaptToRangePopup");
    }

    private void OpenPrepareForPlaybackPopup()
    {
        GetPrepareForPlaybackPopupState();
        QueuePopup("##PrepareForPlaybackPopup");
    }

    private void OpenAutoArrangeSelectedPopup()
    {
        GetPrepareForPlaybackPopupState();
        QueuePopup("##AutoArrangeSelectedPopup");
    }

    private void OpenApplyTrackNameTransposesPopup()
    {
        GetApplyTrackNameTransposesPopupState().Reset();
        QueuePopup("##ApplyTrackNameTransposesPopup");
    }

    private void OpenMergeGuitarToneTracksPopup()
    {
        GetMergeGuitarToneTracksPopupState().Reset();
        QueuePopup("##MergeGuitarToneTracksPopup");
    }

    private void OpenAutoEditPopup()
    {
        GetAutoEditPopupState();
        QueuePopup("##AutoEditPopup");
    }

    private void OpenSplitChordsPopup()
    {
        GetSplitChordsPopupState().Reset();
        QueuePopup("##SplitChordsPopup");
    }

    private void OpenLimitSimultaneousNotesPopup()
    {
        GetLimitSimultaneousNotesPopupState().Reset();
        QueuePopup("##LimitSimultaneousNotesPopup");
    }

    private void OpenStrumNotesPopup(Vector2? anchor = null)
    {
        GetStrumNotesPopupState().Reset();
        QueuePopup("##StrumNotesPopup", anchor);
    }

    private void OpenSplitNotesByToneRangePopup()
    {
        GetSplitToneRangePopupState().Reset();
        QueuePopup("##SplitNotesByToneRangePopup");
    }

    private void OpenSplitNotesByLengthRangePopup()
    {
        GetSplitLengthRangePopupState().Reset();
        QueuePopup("##SplitNotesByLengthRangePopup");
    }

    private void OpenExtendNotesDurationPopup()
    {
        GetExtendNotesDurationPopupState().Reset();
        QueuePopup("##ExtendNotesDurationPopup");
    }

    private void OpenSplitEqualNotesPopup()
    {
        GetSplitEqualNotesPopupState().Reset();
        QueuePopup("##SplitEqualNotesPopup");
    }

    private void OpenDifferenceTracksPopup()
    {
        GetDifferenceTracksPopupState().Reset();
        QueuePopup("##DifferenceTracksPopup");
    }

    private void OpenSplitNotesIntoTracksPopup()
    {
        GetSplitNotesIntoTracksPopupState().Reset();
        QueuePopup("##SplitNotesIntoTracksPopup");
    }

    private void OpenGeneratePitchBendNotesPopup()
    {
        GetGeneratePitchBendNotesPopupState().Reset();
        QueuePopup("##GeneratePitchBendNotesPopup");
    }

    private void OpenSplitDrumkitPopup()
    {
        GetSplitDrumkitPopupState().Reset();
        QueuePopup("##SplitDrumkitPopup");
    }

    private void OpenDisassembleDrumkitPopup()
    {
        GetDisassembleDrumkitPopupState().Reset();
        QueuePopup("##DisassembleDrumkitPopup");
    }

    private void OpenTransposeSingleNoteTracksToDrumNotePopup()
    {
        GetTransposeSingleNoteTracksToDrumNotePopupState().Reset();
        QueuePopup("##TransposeSingleNoteTracksToDrumNotePopup");
    }

    private void OpenGlueNotesPopup(Vector2? anchor = null)
    {
        GetGlueNotesPopupState();
        QueuePopup("##GlueNotesPopup", anchor);
    }

    private void OpenRepeatLoopPopup(Vector2? anchor = null)
    {
        GetRepeatLoopPopupState();
        QueuePopup("##RepeatLoopPopup", anchor);
    }

    private void OpenInsertMeasuresPopup()
    {
        GetInsertMeasuresPopupState();
        QueuePopup("##InsertMeasuresPopup");
    }

    private void OpenDeleteMeasuresPopup()
    {
        GetDeleteMeasuresPopupState();
        QueuePopup("##DeleteMeasuresPopup");
    }
}
