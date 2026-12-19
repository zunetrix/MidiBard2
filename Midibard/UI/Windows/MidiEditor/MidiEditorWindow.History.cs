using System.Linq;

using MidiBard.Control.MidiControl.Editing;
using MidiBard.Control.MidiControl.Editing.Commands;

namespace MidiBard;

internal partial class MidiEditorWindow
{
    private EditorCommandContext CreateEditorCommandContext(bool requireFile = true)
    {
        SyncEditorCommandSessionState();
        return EditorCommandContext.Create(
            _editorCommandSession,
            CreateEditorCommandServices(),
            requireFile: requireFile);
    }

    private EditorQueryContext CreateEditorQueryContext()
    {
        SyncEditorCommandSessionState();
        return EditorQueryContext.Create(_editorCommandSession);
    }

    private PreviewQueryContext CreatePreviewQueryContext()
    {
        SyncEditorCommandSessionState();
        return new PreviewQueryContext(
            _editorCommandSession.Preview,
            _editorCommandSession.File,
            _editorCommandSession.Selection.CreateSnapshot(),
            EmptyEditorPreviewSettings.Instance,
            EmptyEditorPreviewInstrumentCatalog.Instance,
            default);
    }

    private PreviewCommandContext CreatePreviewCommandContext()
    {
        SyncEditorCommandSessionState();
        return new PreviewCommandContext(
            _editorCommandSession.Preview,
            _editorCommandSession.File,
            _editorCommandSession.Selection.CreateSnapshot(),
            EmptyEditorPreviewSettings.Instance,
            EmptyEditorPreviewInstrumentCatalog.Instance,
            EmptyEditorPreviewSoundPlayer.Instance,
            EmptyEditorPreviewScheduler.Instance,
            _playbackPreview,
            default);
    }

    private EditorCommandServices CreateEditorCommandServices()
        => new()
        {
            MidiMapProvider = CreateEditorMidiMapProvider(),
        };

    private IEditorMidiMapProvider CreateEditorMidiMapProvider()
    {
        _frameMidiMapProvider ??= new ConfigurationEditorMidiMapProvider(Config.MidiForgeMaps);
        return _frameMidiMapProvider;
    }

    private void SyncEditorCommandSessionState()
    {
        _editorCommandSession.File = _file;
        _editorCommandSession.Selection.SelectedTrackIndex = _selectedTrackIndex;
        _editorCommandSession.Selection.SelectedTrackIndices.Clear();
        _editorCommandSession.Selection.SelectedTrackIndices.AddRange(TargetTrackIndices.OrderBy(index => index));
        _editorCommandSession.Selection.SelectedEventIndices.Clear();
        _editorCommandSession.Selection.SelectedEventIndices.AddRange(_selectedEventIndices.OrderBy(index => index));
    }

    private void ApplyEditorCommandRefreshHints()
    {
        var hints = _editorCommandSession.PendingRefreshHints;

        if (hints.ClearSelectedTrack)
            _selectedTrackIndex = -1;

        if (hints.ClearTrackSelection)
        {
            _checkedTrackIndices.Clear();
            _globalTracksChecked = false;
        }

        if (hints.ClearEventSelection)
        {
            _selectedEventIndices.Clear();
            _globalEventsChecked = false;
        }

        if (hints.ReloadTrackList && _file != null)
        {
            RebuildTrackDisplayNumbers();
            RefreshTrackDiagnosticsCache();
        }

        if (hints.ReloadSelectedTrack
            && _file != null
            && _selectedTrackIndex >= 0
            && _selectedTrackIndex < _file.Tracks.Count)
        {
            LoadFocusedTrackEvents();
        }

        if (hints.ReloadEventList
            && _file != null
            && _selectedTrackIndex >= 0
            && _selectedTrackIndex < _file.Tracks.Count)
        {
            LoadFocusedTrackEvents();
        }

        if (hints.RebuildPreview && _file != null)
        {
            if (_selectedTrackIndex >= 0 && _selectedTrackIndex < _file.Tracks.Count)
                LoadFocusedTrackEvents();
            foreach (var track in _file.Tracks)
            {
                if (track.Events != null)
                    track.RefreshEventMetricTimes(_file.TempoMap);
            }
        }

        if (hints.RecalculateMetrics && _file != null)
        {
            foreach (var track in _file.Tracks)
            {
                if (track.Events != null)
                    track.RefreshEventMetricTimes(_file.TempoMap);
            }
        }

        _editorCommandSession.ClearRefreshHints();
    }

    private bool BeginEditorCommandGesture()
    {
        if (_file == null || _editorCommandExecutor.IsGestureActive)
            return false;

        _editorCommandExecutor.BeginGesture(CreateEditorCommandContext());
        return true;
    }

    private void CommitEditorCommandGesture()
    {
        if (_file != null && _editorCommandExecutor.IsGestureActive)
            _editorCommandExecutor.CommitGesture(CreateEditorCommandContext());

        ApplyEditorCommandRefreshHints();
    }

    private void CancelEditorCommandGesture()
        => _editorCommandExecutor.CancelGesture();

    private void UndoMidiEdit()
    {
        if (_file == null || !_history.Undo(_file)) return;
        ResetEditorAfterHistoryRestore();
    }

    private void RedoMidiEdit()
    {
        if (_file == null || !_history.Redo(_file)) return;
        ResetEditorAfterHistoryRestore();
    }

    /// <summary>
    /// Undo/redo restores the file content only: the focused and checked tracks, mute/solo, ghost notes, zoom and
    /// scroll stay as they are. The note selection is cleared, because the restored notes are new objects.
    /// </summary>
    private void ResetEditorAfterHistoryRestore()
    {
        var trackCount = _file?.Tracks.Count ?? 0;
        _checkedTrackIndices.RemoveWhere(index => index >= trackCount);
        if (_checkedTrackIndices.Count == 0)
            _globalTracksChecked = false;

        _selectedEventIndices.Clear();
        _globalEventsChecked = false;
        _editingEvent = null;
        _editingTrack = null;
        _editorDragMode = EditorDragMode.None;
        CancelEditorCommandGesture();
        _preDragSnapshot.Clear();
        _noteHitList.Clear();

        if ((uint)_selectedTrackIndex < (uint)trackCount)
            LoadFocusedTrackEvents();
        else
            _selectedTrackIndex = -1; // EnsureFocusedTrack focuses the nearest track next frame

        if (_file != null)
        {
            RebuildTrackDisplayNumbers();
            RefreshTrackDiagnosticsCache();
        }
    }
}
