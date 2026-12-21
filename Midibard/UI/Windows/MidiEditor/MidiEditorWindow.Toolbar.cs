using System;
using System.IO;
using System.Numerics;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;

using Melanchall.DryWetMidi.Interaction;

using MidiBard.Control.MidiControl.Editing.Commands;
using MidiBard.Control.MidiControl.Editing.Commands.File;

namespace MidiBard;

internal partial class MidiEditorWindow
{
    private static readonly (BeatSubdivision Division, string Label)[] GridOptions =
    [
        (BeatSubdivision.Bars, "Bar"),
        (BeatSubdivision.Beat, "Beat"),
        (BeatSubdivision.Half, "1/2 note"),
        (BeatSubdivision.Quarter, "1/4 note"),
        (BeatSubdivision.Eighth, "1/8 note"),
        (BeatSubdivision.Sixteenth, "1/16 note"),
        (BeatSubdivision.ThirtySecond, "1/32 note"),
        (BeatSubdivision.SixtyFourth, "1/64 note"),
        (BeatSubdivision.OneTwentyEighth, "1/128 note"),
    ];

    /// <summary>
    /// One bar for the whole editor: open/close/save, undo/redo, transport, position, tempo and meter at the
    /// playhead, grid and snap, and the mouse tools. The other file actions live in the File menu.
    /// </summary>
    private void DrawTopBar()
    {
        var scale = ImGuiHelpers.GlobalScale;
        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(4f * scale, 4f * scale));

        if (ImUi.IconButton(FontAwesomeIcon.FolderOpen, "##midiEdOpen", MidiEditorOperationHelp.OpenMidiFile))
            OpenMidiFileDialog();
        ImGui.SameLine();
        using (ImRaii.Disabled(_file == null))
        {
            if (ImUi.IconButton(FontAwesomeIcon.FolderClosed, "##midiEdClose", Resources.Language.common_action_close))
                CloseFile();
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(_file is not { IsDirty: true } || string.IsNullOrWhiteSpace(_file.FilePath)))
        {
            if (ImUi.IconButton(FontAwesomeIcon.Save, "##midiEdSave", MidiEditorOperationHelp.SaveMidiFile))
                SaveMidiFile();
        }

        DrawTopBarSeparator();

        using (ImRaii.Disabled(_file == null || !_history.CanUndo))
        {
            if (ImUi.IconButton(FontAwesomeIcon.Undo, "##midiEdUndo", MidiEditorOperationHelp.Undo))
                UndoMidiEdit();
        }
        ImGui.SameLine();
        using (ImRaii.Disabled(_file == null || !_history.CanRedo))
        {
            if (ImUi.IconButton(FontAwesomeIcon.Redo, "##midiEdRedo", MidiEditorOperationHelp.Redo))
                RedoMidiEdit();
        }

        DrawTopBarSeparator();
        DrawPlaybackPreviewControls();

        DrawTopBarSeparator();
        DrawPlayheadMusicalPosition();

        DrawTopBarSeparator();
        DrawGridButtons();

        DrawTopBarSeparator();
        DrawToolSelectors();

        ImGui.SameLine();
        if (ImUi.IconButton(FontAwesomeIcon.Keyboard, "##midiEdShortcuts", MidiEditorOperationHelp.KeyboardShortcutsButton))
            OpenShortcutsWindow();
    }

    private static void DrawTopBarSeparator()
    {
        ImGui.SameLine(0f, 8f * ImGuiHelpers.GlobalScale);
        var pos = ImGui.GetCursorScreenPos();
        var h = ImGui.GetFrameHeight();
        ImGui.GetWindowDrawList().AddLine(
            pos + new Vector2(0f, 3f),
            pos + new Vector2(0f, h - 3f),
            ImGui.GetColorU32(ImGuiCol.Separator));
        ImGui.Dummy(new Vector2(1f, h));
        ImGui.SameLine(0f, 8f * ImGuiHelpers.GlobalScale);
    }

    /// <summary>Bar:beat, tempo and time signature at the playhead; tempo and meter open their Set popups.</summary>
    private void DrawPlayheadMusicalPosition()
    {
        if (_file == null) return;

        var tmap = _file.TempoMap;
        var seconds = Math.Max(0, _playbackPreview.PositionSeconds);
        var metric = new MetricTimeSpan((long)(seconds * 1_000_000.0));
        var tick = TimeConverter.ConvertFrom(metric, tmap);
        var bbt = TimeConverter.ConvertTo<BarBeatTicksTimeSpan>(tick, tmap);
        var bpm = tmap.GetTempoAtTime(metric).BeatsPerMinute;
        var timeSig = tmap.GetTimeSignatureAtTime(metric);

        ImGui.AlignTextToFramePadding();
        using (ImRaii.PushColor(ImGuiCol.Text, Style.Colors.Yellow))
            ImGui.TextUnformatted($"{bbt.Bars + 1} : {bbt.Beats + 1}");
        ImUi.ToolTip(MidiEditorOperationHelp.PlayheadPosition);

        ImGui.SameLine();
        if (ImGui.SmallButton($"{bpm:0} BPM##topTempo"))
            OpenSetTempoPopup(tick);
        ImUi.ToolTip(MidiEditorOperationHelp.TopBarTempo);

        ImGui.SameLine();
        if (ImGui.SmallButton($"{timeSig.Numerator}/{timeSig.Denominator}##topTimeSig"))
            OpenSetTimeSignaturePopup(tick);
        ImUi.ToolTip(MidiEditorOperationHelp.TopBarTimeSignature);
    }

    /// <summary>One "Grid" combo (the division of the time grid, used by snap and the pencil) and the snap toggle.</summary>
    private void DrawGridButtons()
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Grid");
        ImGui.SameLine();

        var current = Array.FindIndex(GridOptions, o => o.Division == _previewState.BeatDivision);
        var preview = current >= 0 ? GridOptions[current].Label : "?";
        ImGui.SetNextItemWidth(ImGui.CalcTextSize("1/128 note").X + ImGui.GetFrameHeight() + ImGui.GetStyle().FramePadding.X * 2f);
        using (var combo = ImRaii.Combo("##gridDivision", preview))
        {
            if (combo)
            {
                foreach (var (division, label) in GridOptions)
                {
                    if (ImGui.Selectable(label, _previewState.BeatDivision == division))
                        _previewState.BeatDivision = division;
                }
            }
        }
        ImUi.ToolTip(MidiEditorOperationHelp.GridDivision);

        ImGui.SameLine();
        bool snapActive = _previewState.SnapToGrid;
        using (ImRaii.PushColor(ImGuiCol.Button, Style.Components.ButtonBlueNormal, snapActive)
            .Push(ImGuiCol.ButtonHovered, Style.Components.ButtonBlueHovered, snapActive))
        {
            if (ImUi.IconButton(FontAwesomeIcon.Magnet, "##topSnapGrid",
                snapActive ? MidiEditorOperationHelp.SnapToGridOn : MidiEditorOperationHelp.SnapToGridOff))
                _previewState.SnapToGrid = !_previewState.SnapToGrid;
        }

        DrawPencilLengthCombo();
    }

    /// <summary>"Note": the length of a new pencil note (last length, the grid, or a note value, dotted or triplet).</summary>
    private void DrawPencilLengthCombo()
    {
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Note");
        ImGui.SameLine();

        ImGui.SetNextItemWidth(ImGui.CalcTextSize("1/64 T.").X + ImGui.GetFrameHeight() + ImGui.GetStyle().FramePadding.X * 2f);
        using (var combo = ImRaii.Combo("##pencilLength", PencilLengthLabel()))
        {
            if (combo)
            {
                if (ImGui.Selectable("Last", _pencilUseLastLength))
                    SetPencilLength(useLast: true, _pencilNoteValue);
                ImUi.ToolTip(MidiEditorOperationHelp.PencilLengthLast);
                foreach (var value in PencilNoteValues)
                {
                    var label = value == 0 ? "Grid" : $"1/{value} note";
                    if (ImGui.Selectable(label, !_pencilUseLastLength && _pencilNoteValue == value))
                        SetPencilLength(useLast: false, value);
                }

                ImGui.Separator();
                using (ImRaii.Disabled(_pencilUseLastLength || _pencilNoteValue == 0))
                {
                    if (ImGui.Checkbox("Dotted##pencilDotted", ref _pencilDotted))
                        PersistToolSettings();
                    if (ImGui.Checkbox("Triplet##pencilTriplet", ref _pencilTriplet))
                        PersistToolSettings();
                }
            }
        }
        ImUi.ToolTip(MidiEditorOperationHelp.PencilLengthCombo);
    }

    private void SetPencilLength(bool useLast, int noteValue)
    {
        _pencilUseLastLength = useLast;
        _pencilNoteValue = noteValue;
        PersistToolSettings();
    }

    private string PencilLengthLabel()
    {
        if (_pencilUseLastLength) return "Last";
        if (_pencilNoteValue == 0) return "Grid";
        return $"1/{_pencilNoteValue}{(_pencilTriplet ? " T" : "")}{(_pencilDotted ? "." : "")}";
    }

    private void OpenMidiFileDialog()
    {
        var initDir = Config.lastOpenedFolderPath;

        FileDialogService.FileDialogManager.OpenFileDialog(
            "Open MIDI File", MidiOpenDialogExtensions,
            (result, paths) =>
            {
                if (result && paths.Count > 0)
                    OpenFile(paths[0]);
            },
            1, initDir);
    }

    private void SaveAsDialog()
    {
        if (_file == null) return;

        var defaultName = Path.GetFileName(_file.FilePath ?? _file.DisplayName);
        var initDir = Path.GetDirectoryName(_file.FilePath) ?? Config.lastOpenedFolderPath;

        FileDialogService.FileDialogManager.SaveFileDialog(
            "Save MIDI File As", "Midi files{.mid,.midi}",
            defaultName, ".mid",
            (result, path) =>
            {
                if (result && !string.IsNullOrEmpty(path))
                    SaveMidiFileAs(path);
            },
            initDir);
    }

    private void ExportLrcFromMidiMetadataDialog()
    {
        if (_file == null) return;

        var defaultName = Path.ChangeExtension(Path.GetFileName(_file.FilePath ?? "untitled"), ".lrc");
        var initDir = Path.GetDirectoryName(_file.FilePath) ?? Config.lastOpenedFolderPath;

        FileDialogService.FileDialogManager.SaveFileDialog(
            "Export LRC File", "LRC files{.lrc}",
            defaultName, ".lrc",
            (result, path) =>
            {
                if (result && !string.IsNullOrEmpty(path))
                    ExportLrcFromMidiMetadata(path);
            },
            initDir);
    }

    private void ExportLrcFromMidiMetadata(string path)
    {
        if (_file == null) return;

        try
        {
            var title = Path.GetFileNameWithoutExtension(_file.FilePath ?? _file.DisplayName);
            if (string.IsNullOrWhiteSpace(title))
                title = Path.GetFileNameWithoutExtension(path);

            var result = _editorCommandExecutor.Execute(
                new ExportLrcMetadataCommand(),
                CreateEditorCommandContext(),
                new ExportLrcMetadataOptions(path, title));
            if (!result.Succeeded)
            {
                Chat.PrintError(result.Message);
                return;
            }

            var export = result.Result!.Value;
            if (export.HasLyrics)
                Chat.Print($"Exported {export.LineCount} LRC line(s): {path}");
            else
                Chat.Print("No MIDI lyric/text metadata found; exported a blank LRC template.");
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[MidiEditor] Failed to export MIDI metadata as LRC");
            Chat.PrintError("Failed to export MIDI metadata as LRC. See plugin log for details.");
        }
    }

    private void OpenMergeSongDialog()
    {
        if (_file == null) return;
        var initDir = Path.GetDirectoryName(_file.FilePath) ?? Config.lastOpenedFolderPath;

        FileDialogService.FileDialogManager.OpenFileDialog(
            "Merge MIDI File", MidiOpenDialogExtensions,
            (result, paths) =>
            {
                if (result && paths.Count > 0)
                    MergeSongFromFile(paths[0]);
            },
            1, initDir);
    }

    private void MergeSongFromFile(string path)
    {
        if (_file == null || !File.Exists(path)) return;
        try
        {
            var imported = _database.MidiFileService.LoadMidiFile(path);
            if (imported == null) return;

            var mergeSongState = GetMergeSongPopupState();
            var result = _editorCommandExecutor.Execute(
                new MergeSongCommand(),
                CreateEditorCommandContext(),
                new MergeSongOptions(
                    imported,
                    mergeSongState.Sequential,
                    mergeSongState.DelayMilliseconds,
                    mergeSongState.IgnoreDifferentTempoMaps));

            if (result.Succeeded)
            {
                ApplyDocumentCommandResult(resetTransientState: true);
                DalamudApi.PluginLog.Info($"[MidiEditor] Merged '{Path.GetFileName(path)}' ({(mergeSongState.Sequential ? "sequential" : "simultaneous")})");
            }
            else
            {
                DalamudApi.PluginLog.Warning($"[MidiEditor] Merge MIDI file command rejected: {result.Message}");
            }
        }
        catch (Exception e)
        {
            DalamudApi.PluginLog.Error(e, "[MidiEditor] Failed to merge MIDI file");
        }
    }

    private void SaveMidiFile()
    {
        if (_file == null) return;

        var result = _editorCommandExecutor.Execute(
            new SaveFileCommand(),
            CreateEditorCommandContext(),
            new EditorOperationEmptyOptions());
        if (result.Succeeded)
            ApplyDocumentCommandResult(resetTransientState: false);
    }

    private void SaveMidiFileAs(string path)
    {
        if (_file == null) return;

        var result = _editorCommandExecutor.Execute(
            new SaveFileAsCommand(),
            CreateEditorCommandContext(),
            new SaveFileAsOptions(path));
        if (result.Succeeded)
            ApplyDocumentCommandResult(resetTransientState: false);
    }
}
