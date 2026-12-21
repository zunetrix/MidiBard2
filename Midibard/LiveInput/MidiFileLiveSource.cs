using System;

using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Multimedia;

using MidiBard.Playlist.Services;

namespace MidiBard.LiveInput;

/// <summary>
/// Debug source: plays a MIDI file as if a DAW sent it to the input device (original channels and timing),
/// so the live path can be tested without any device.
/// </summary>
internal sealed class MidiFileLiveSource : IDisposable
{
    private readonly Configuration _config;
    private readonly Action<MidiEvent> _sink;
    private readonly object _gate = new();
    private Playback? _playback;

    public MidiFileLiveSource(Configuration config, Action<MidiEvent> sink)
    {
        _config = config;
        _sink = sink;
    }

    public string? FilePath { get; private set; }

    public bool IsPlaying
    {
        get
        {
            lock (_gate)
            {
                try
                {
                    return _playback?.IsRunning == true;
                }
                catch (ObjectDisposedException)
                {
                    return false;
                }
            }
        }
    }

    /// <summary>Loads <paramref name="path"/> and plays it from the start; false when the file can't be read.</summary>
    public bool Start(string path)
    {
        Stop();

        var midiFile = new MidiFileService(_config).LoadMidiFile(path);
        if (midiFile == null) return false;

        lock (_gate)
        {
            var playback = midiFile.GetPlayback(new ForwardingOutputDevice(_sink));
            playback.InterruptNotesOnStop = true;
            playback.TrackNotes = true;
            playback.Start();
            _playback = playback;
            FilePath = path;
        }

        return true;
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_playback == null) return;
            try
            {
                _playback.Stop();
                _playback.Dispose();
            }
            catch (Exception e)
            {
                DalamudApi.PluginLog.Warning(e, "[Live] error stopping the MIDI file source");
            }
            _playback = null;
        }
    }

    public void Dispose() => Stop();

    // Sends every event the playback plays to the live input, like the device's EventReceived.
    private sealed class ForwardingOutputDevice(Action<MidiEvent> sink) : IOutputDevice
    {
        public event EventHandler<MidiEventSentEventArgs>? EventSent;

        public void PrepareForEventsSending() { }

        public void SendEvent(MidiEvent midiEvent)
        {
            try
            {
                sink(midiEvent);
            }
            catch (Exception e)
            {
                DalamudApi.PluginLog.Error(e, "[Live] error forwarding a MIDI file event");
            }
            EventSent?.Invoke(this, new MidiEventSentEventArgs(midiEvent));
        }

        public void Dispose() { }
    }
}
