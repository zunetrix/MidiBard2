using System;
using System.Collections.Generic;
using System.Linq;

using Melanchall.DryWetMidi.Core;
using Melanchall.DryWetMidi.Interaction;

namespace MidiBard.Control.MidiControl.Editing;

/// <summary>How many semitones the notes of a channel are bent from <paramref name="Time"/> on.</summary>
internal readonly record struct PitchBendStep(long Time, int Semitones);

internal static class MidiForgePitchBendPrimitives
{
    private const int NoPitchBend = 8192;
    private const double DefaultRangeSemitones = 2;

    private const int DataEntry = 6;
    private const int DataEntryFine = 38;
    private const int NonRegisteredParameterFine = 98;
    private const int NonRegisteredParameter = 99;
    private const int RegisteredParameterFine = 100;
    private const int RegisteredParameter = 101;
    private const int ResetControllers = 121;

    /// <summary>
    /// The bends of each channel of a track, as the closest semitone. A bend is a part of the range the file sets
    /// (parameter 0,0; 2 semitones when it sets none) and a reset of the controllers ends it. Channels without
    /// Pitch Bend events are not included.
    /// </summary>
    public static IReadOnlyDictionary<byte, IReadOnlyList<PitchBendStep>> GetPitchBendSteps(TrackChunk chunk)
        => chunk.GetTimedEvents()
            .Where(timedEvent => timedEvent.Event is PitchBendEvent or ControlChangeEvent)
            .GroupBy(timedEvent => (byte)((ChannelEvent)timedEvent.Event).Channel)
            .Where(channel => channel.Any(timedEvent => timedEvent.Event is PitchBendEvent))
            .ToDictionary(channel => channel.Key, GetChannelSteps);

    private static IReadOnlyList<PitchBendStep> GetChannelSteps(IEnumerable<TimedEvent> channelEvents)
    {
        var steps = new List<PitchBendStep>();
        var range = new BendRange();
        int? value = null;

        foreach (var moment in channelEvents.GroupBy(timedEvent => timedEvent.Time).OrderBy(group => group.Key))
        {
            foreach (var timedEvent in moment)
            {
                if (timedEvent.Event is PitchBendEvent bend)
                    value = bend.PitchValue;
                else if (timedEvent.Event is ControlChangeEvent control)
                {
                    if ((byte)control.ControlNumber == ResetControllers)
                        value = NoPitchBend;
                    else
                        range.Read((byte)control.ControlNumber, (byte)control.ControlValue);
                }
            }

            range.EndMoment();
            if (value.HasValue)
                steps.Add(new PitchBendStep(moment.Key, GetSemitones(value.Value, range.Semitones)));
        }

        return steps;
    }

    private static int GetSemitones(int value, double range)
        => (int)Math.Floor((value - NoPitchBend) / (double)NoPitchBend * range + 0.5);

    private sealed class BendRange
    {
        private int _parameter = -1;
        private int _parameterFine = -1;
        private int _coarse = (int)DefaultRangeSemitones;
        private int _cents;
        private int? _earlyCoarse;

        public double Semitones => _coarse + _cents / 100d;

        private bool IsSelected => _parameter == 0 && _parameterFine == 0;

        public void Read(int control, int value)
        {
            switch (control)
            {
                case RegisteredParameter:
                    _parameter = value;
                    break;
                case RegisteredParameterFine:
                    _parameterFine = value;
                    break;
                case NonRegisteredParameter or NonRegisteredParameterFine:
                    _parameter = _parameterFine = -1;
                    _earlyCoarse = null;
                    break;
                case DataEntry when IsSelected:
                    _coarse = value;
                    _earlyCoarse = null;
                    break;
                case DataEntry when _parameter < 0 && _parameterFine < 0:
                    _earlyCoarse = value;
                    break;
                case DataEntryFine when IsSelected:
                    _cents = value;
                    break;
            }
        }

        /// <summary>
        /// Files saved by older BardForge versions have the value before the parameter it is for, at the same time.
        /// </summary>
        public void EndMoment()
        {
            if (_earlyCoarse.HasValue && IsSelected)
                _coarse = _earlyCoarse.Value;
            _earlyCoarse = null;
        }
    }
}
