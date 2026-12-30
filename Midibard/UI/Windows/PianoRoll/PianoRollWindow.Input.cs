using Dalamud.Bindings.ImGui;

using MidiBard.Util;

namespace MidiBard;

/// <summary>
/// Moving around the roll: drag with the left or the middle button, and the wheel as in the MIDI editor.
/// </summary>
internal partial class PianoRollWindow
{
    private void HandlePianoInput(PianoRenderContext ctx)
    {
        var io = ImGui.GetIO();

        if (ImGui.IsItemActive()
            && (ImGui.IsMouseDragging(ImGuiMouseButton.Left, 0f) || ImGui.IsMouseDragging(ImGuiMouseButton.Middle, 0f)))
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            // one preference for every piano roll
            State.InvertVerticalDrag = Config.MidiEditor.InvertVerticalDrag;
            PianoRollCanvas.Pan(ctx, State, io.MouseDelta, _maxTime);
            if (io.MouseDelta.X != 0) StopFollowing();
        }

        if (ImGui.IsItemHovered() && io.MouseWheel != 0)
        {
            var time = State.CameraTime;
            PianoRollCanvas.HandleWheel(ctx, State, io, _maxTime);
            // a zoom keeps following; a scroll in time does not
            if (!io.KeyCtrl && State.CameraTime != time) StopFollowing();
        }
    }

    /// <summary>The user moved the view while the song plays: leave it there until follow is turned on again or another song loads.</summary>
    private void StopFollowing()
    {
        if (_session.IsRunning)
            State.AutoFollowPlayback = false;
    }

    /// <summary>Follows the playback while it runs, and once after a seek; otherwise the view is free to move.</summary>
    private void FollowPlaybackCursor()
    {
        var moved = State.TimelinePos != _followedTime;
        _followedTime = State.TimelinePos;
        if (State.AutoFollowPlayback && (moved || _session.IsRunning))
            CenterViewOnTime(State.TimelinePos);
    }

    private void CenterViewOnTime(double time)
        => PianoRollCanvas.SetCameraTime(State, time - _rollWidth / State.TimePixelsPerSecond * 0.3, _maxTime);

    private void ZoomTime(float factor) => PianoRollCanvas.ZoomTime(State, factor, _rollWidth, _maxTime);
}
