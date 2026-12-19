using System;
using System.Diagnostics;

namespace MidiBard;

internal enum EditorFrameSection
{
    TopBar,
    Tracks,
    Inspector,
    EventList,
    PianoRoll,
    Count,
}

/// <summary>
/// Time spent per editor section, smoothed over frames. Measuring costs two timestamp reads per section; the
/// overlay that shows the numbers is only in Debug builds (View > Show Frame Timings).
/// </summary>
internal sealed class MidiEditorFrameTimings
{
    private readonly double[] _smoothedMs = new double[(int)EditorFrameSection.Count];

    public Scope Measure(EditorFrameSection section) => new(this, section, Stopwatch.GetTimestamp());

    public double GetMilliseconds(EditorFrameSection section) => _smoothedMs[(int)section];

    public double TotalMilliseconds
    {
        get
        {
            double total = 0;
            foreach (var ms in _smoothedMs)
                total += ms;
            return total;
        }
    }

    private void Record(EditorFrameSection section, long startTimestamp)
    {
        var ms = (Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency;
        ref var slot = ref _smoothedMs[(int)section];
        slot = slot <= 0 ? ms : slot * 0.9 + ms * 0.1;
    }

    public readonly struct Scope : IDisposable
    {
        private readonly MidiEditorFrameTimings _owner;
        private readonly EditorFrameSection _section;
        private readonly long _start;

        public Scope(MidiEditorFrameTimings owner, EditorFrameSection section, long start)
        {
            _owner = owner;
            _section = section;
            _start = start;
        }

        public void Dispose() => _owner?.Record(_section, _start);
    }
}
