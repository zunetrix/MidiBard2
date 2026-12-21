using Melanchall.DryWetMidi.Common;
using Melanchall.DryWetMidi.Core;

using MidiBard.LiveInput;

namespace MidiBard.Tests.LiveInput;

public class LiveRouterTests
{
    private const ulong Piano = 1;
    private const ulong Lute = 2;

    // the plan's example: right hand (>= C4) on the piano, left hand (< C4) on the lute, an octave up
    private static LiveRoutingPreset SplitPreset() => new()
    {
        Name = "Split",
        Slots =
        {
            new LiveSlot { Name = "Right hand", Cid = Piano, NoteMin = 60, NoteMax = 127, Instrument = 1 },
            new LiveSlot { Name = "Left hand", Cid = Lute, NoteMin = 0, NoteMax = 59, Transpose = 12, Instrument = 3 },
        },
    };

    private static NoteOnEvent On(int note, int channel = 0) => new((SevenBitNumber)note, (SevenBitNumber)100) { Channel = (FourBitNumber)channel };

    [Theory]
    [InlineData(60, Piano, 1)]
    [InlineData(60, Lute, 0)]
    [InlineData(59, Lute, 1)]
    [InlineData(59, Piano, 0)]
    public void KeyRangeSplitsTheKeyboardBetweenCharacters(int note, ulong cid, int expectedSlots)
    {
        LiveRouter.Route(SplitPreset(), cid, On(note)).Count.ShouldBe(expectedSlots);
    }

    [Fact]
    public void ChannelMaskFiltersNotes()
    {
        var preset = new LiveRoutingPreset { Slots = { new LiveSlot { Cid = Piano, ChannelMask = 1 << 2 } } };

        LiveRouter.Route(preset, Piano, On(60, channel: 2)).Count.ShouldBe(1);
        LiveRouter.Route(preset, Piano, On(60, channel: 0)).ShouldBeEmpty();
    }

    [Fact]
    public void ChannelAndRangeCombine()
    {
        var preset = new LiveRoutingPreset { Slots = { new LiveSlot { Cid = Piano, ChannelMask = 1, NoteMin = 60, NoteMax = 72 } } };

        LiveRouter.Route(preset, Piano, On(64, channel: 0)).Count.ShouldBe(1);
        LiveRouter.Route(preset, Piano, On(64, channel: 1)).ShouldBeEmpty();
        LiveRouter.Route(preset, Piano, On(73, channel: 0)).ShouldBeEmpty();
    }

    [Fact]
    public void DisabledSlotsAndOtherCharactersAreIgnored()
    {
        var preset = SplitPreset();
        preset.Slots[0].Enabled = false;

        LiveRouter.Route(preset, Piano, On(70)).ShouldBeEmpty();
        LiveRouter.Route(preset, 99, On(70)).ShouldBeEmpty();
        LiveRouter.Route(preset, 0, On(70)).ShouldBeEmpty();
    }

    [Fact]
    public void ACharacterWithSeveralSlotsPlaysEachMatchingSlot()
    {
        var preset = new LiveRoutingPreset
        {
            Slots =
            {
                new LiveSlot { Cid = Piano, ChannelMask = 1 },
                new LiveSlot { Cid = Piano, ChannelMask = 1, Transpose = 12 },
            },
        };

        LiveRouter.Route(preset, Piano, On(60)).Count.ShouldBe(2);
    }

    [Fact]
    public void NoteOffFollowsTheSameSlotsAsItsNoteOn()
    {
        var off = new NoteOffEvent((SevenBitNumber)50, SevenBitNumber.MinValue);
        LiveRouter.Route(SplitPreset(), Lute, off).Count.ShouldBe(1);
        LiveRouter.Route(SplitPreset(), Piano, off).ShouldBeEmpty();
    }

    [Fact]
    public void ProgramChangeGoesToEveryOwnSlotOfItsChannelWhateverTheRange()
    {
        var programChange = new ProgramChangeEvent((SevenBitNumber)27) { Channel = (FourBitNumber)0 };
        LiveRouter.Route(SplitPreset(), Piano, programChange).Count.ShouldBe(1);
        LiveRouter.Route(SplitPreset(), Lute, programChange).Count.ShouldBe(1);
    }

    [Fact]
    public void OnlyNotesAndProgramChangesAreRouted()
    {
        LiveRouter.IsRoutable(new ControlChangeEvent((SevenBitNumber)64, (SevenBitNumber)127)).ShouldBeFalse();
        LiveRouter.IsRoutable(new PitchBendEvent(8192)).ShouldBeFalse();
        LiveRouter.IsRoutable(new ChannelAftertouchEvent((SevenBitNumber)10)).ShouldBeFalse();
        LiveRouter.Route(SplitPreset(), Piano, new ControlChangeEvent((SevenBitNumber)64, (SevenBitNumber)127)).ShouldBeEmpty();
    }

    [Fact]
    public void InstrumentIsTheFirstEnabledOwnSlotWithOne()
    {
        var preset = SplitPreset();
        LiveRouter.InstrumentFor(preset, Piano).ShouldBe(1u);
        LiveRouter.InstrumentFor(preset, Lute).ShouldBe(3u);
        LiveRouter.InstrumentFor(preset, 99).ShouldBeNull();

        preset.Slots[0].Instrument = 0;
        LiveRouter.InstrumentFor(preset, Piano).ShouldBeNull();
    }

    [Fact]
    public void PacketsRoundTripNotesAndProgramChanges()
    {
        LiveRouter.TryEncode(On(61, channel: 9), 1234.5, 7, out var packet).ShouldBeTrue();
        packet.TimestampMs.ShouldBe(1234.5);
        packet.Sequence.ShouldBe(7u);
        var on = LiveRouter.Decode(packet).ShouldBeOfType<NoteOnEvent>();
        ((int)on.NoteNumber).ShouldBe(61);
        ((int)on.Velocity).ShouldBe(100);
        ((int)on.Channel).ShouldBe(9);

        LiveRouter.TryEncode(new NoteOffEvent((SevenBitNumber)61, SevenBitNumber.MinValue) { Channel = (FourBitNumber)3 }, 0, 1, out packet).ShouldBeTrue();
        var off = LiveRouter.Decode(packet).ShouldBeOfType<NoteOffEvent>();
        ((int)off.Channel).ShouldBe(3);

        LiveRouter.TryEncode(new ProgramChangeEvent((SevenBitNumber)29) { Channel = (FourBitNumber)1 }, 0, 1, out packet).ShouldBeTrue();
        ((int)LiveRouter.Decode(packet).ShouldBeOfType<ProgramChangeEvent>().ProgramNumber).ShouldBe(29);

        LiveRouter.TryEncode(new ControlChangeEvent(), 0, 1, out _).ShouldBeFalse();
    }

    [Fact]
    public void NoteOnWithVelocityZeroDecodesAsNoteOff()
    {
        var packet = new LiveMidiPacket { Status = 0x90, Data1 = 60, Data2 = 0 };
        LiveRouter.Decode(packet).ShouldBeOfType<NoteOffEvent>();
    }

    [Theory]
    // host received at t=1000, buffer 20 ms: play at 1020
    [InlineData(1000, 1000, 20, 20, false)]
    [InlineData(1000, 1005, 20, 15, false)]
    [InlineData(1000, 1020, 20, 0, false)]
    // arrived after its play time: at once, counted late
    [InlineData(1000, 1030, 20, 0, true)]
    // no buffer
    [InlineData(1000, 1000, 0, 0, false)]
    // clamped to the buffer length
    [InlineData(1000, 1000, 5000, 498, false)]
    public void DelayAlignsEveryClientOnTheHostTime(double timestamp, double now, int bufferMs, int expectedDelay, bool expectedLate)
    {
        LiveRouter.ComputeDelayMs(timestamp, now, bufferMs, 498, out var late).ShouldBe(expectedDelay);
        late.ShouldBe(expectedLate);
    }

    [Theory]
    [InlineData(60, "C4")]
    [InlineData(61, "C#4")]
    [InlineData(21, "A0")]
    [InlineData(0, "C-1")]
    [InlineData(127, "G9")]
    public void NoteNamesUseMiddleCAsC4(int note, string expected) => LiveRouter.NoteName(note).ShouldBe(expected);

    [Theory]
    [InlineData(0xFFFF, "All")]
    [InlineData(0, "None")]
    [InlineData(0b1, "1")]
    [InlineData(0b11101, "1, 3-5")]
    public void ChannelsLabel(int mask, string expected) => LiveRouter.ChannelsLabel((ushort)mask).ShouldBe(expected);

    [Fact]
    public void PresetCloneCopiesTheSlots()
    {
        var preset = SplitPreset();
        var clone = preset.Clone();
        clone.Slots[0].NoteMin = 10;
        preset.Slots[0].NoteMin.ShouldBe(60);
    }

    [Fact]
    public void SessionSurvivesTheJsonUsedOverIpc()
    {
        var session = new LiveSessionInfo { Active = true, HostCid = 5, Mode = LiveMode.Ensemble, Preset = SplitPreset(), BufferMs = 20, Equip = true };
        var back = ZuneCommon.Extensions.JsonExtensions.JsonDeserialize<LiveSessionInfo>(ZuneCommon.Extensions.JsonExtensions.JsonSerialize(session))!;

        back.Mode.ShouldBe(LiveMode.Ensemble);
        back.Preset.Slots.Count.ShouldBe(2);
        back.Preset.Slots[1].Transpose.ShouldBe(12);
        back.Preset.Slots[1].ChannelMask.ShouldBe(LiveRouter.AllChannels);
    }
}
