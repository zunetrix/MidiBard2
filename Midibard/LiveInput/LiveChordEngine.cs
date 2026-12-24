using System;
using System.Collections.Generic;
using System.Linq;

namespace MidiBard.LiveInput;

/// <summary>A note the chord engine plays: a key press or release for one slot of the preset.</summary>
public readonly record struct LiveChordOutput(int Slot, bool IsOn, int Note, int Channel, int Velocity);

/// <summary>How a group of key presses was read, for the debug section: to calibrate the detection times.</summary>
/// <param name="Pressed">Keys pressed within the group; 1 = a single note (melody).</param>
/// <param name="Played">Notes kept after the limit.</param>
/// <param name="SpreadMs">Time from the first to the last key of the group.</param>
/// <param name="SincePreviousMs">Time from the key pressed before the group to its first key; null for the first one.</param>
public readonly record struct LiveChordDecision(int Pressed, int Played, double SpreadMs, double? SincePreviousMs);

/// <summary>
/// Reads chords out of the live notes and gives them to the slots with a <see cref="LiveChordMode"/>. A bard plays one
/// note at a time and nobody presses the keys of a chord at the same instant, so keys pressed close together
/// (<see cref="LiveChordSettings.GapMs"/>) are one chord. Keys that are only held together are not: in a legato the
/// previous key is often still down when the next one is pressed.
/// Runs on the Host only. No clock and no side effects: the caller gives the time and plays the outputs. Not thread safe.
/// </summary>
public sealed class LiveChordEngine
{
    /// <summary>The slots one group mask can hold; slots past it have no chord handling.</summary>
    public const int MaxSlots = 64;

    // a key tapped while its group was still open is held at least this long once played
    private const double MinNoteMs = 20;
    private const int DecisionsKept = 8;

    private sealed class PressedKey
    {
        public int Note;
        public int Channel;
        public int Velocity;
        public double PressedAt;
        public double? ReleasedAt;
    }

    // Notes that the same slots accept, pressed close together
    private sealed class Group
    {
        public double? SincePrevious;
        public readonly List<PressedKey> Keys = new();
    }

    private readonly LiveRoutingPreset _preset;
    private readonly Func<int, int> _toGameKey;
    private readonly Func<ulong, bool> _isOnline;

    private readonly Dictionary<ulong, Group> _groups = new(); // by the mask of the slots that accept the notes
    private readonly PressedKey?[] _voices;                    // the key each slot is sounding
    private readonly List<(double DueAt, int Slot, PressedKey Key)> _releases = new();
    private readonly Queue<LiveChordDecision> _decisions = new();
    private double? _lastPressAt;

    /// <param name="preset">The routing; its <see cref="LiveRoutingPreset.Chords"/> may change while running.</param>
    /// <param name="toGameKey">The game key (0-36) of a note already transposed by its slot; any other value = not playable.</param>
    /// <param name="isOnline">Whether the character runs here: an absent one takes no note of a split chord.</param>
    public LiveChordEngine(LiveRoutingPreset preset, Func<int, int> toGameKey, Func<ulong, bool> isOnline)
    {
        _preset = preset;
        _toGameKey = toGameKey;
        _isOnline = isOnline;
        _voices = new PressedKey?[Math.Min(preset.Slots.Count, MaxSlots)];
    }

    /// <summary>The last groups, oldest first.</summary>
    public IReadOnlyList<LiveChordDecision> Decisions => _decisions.ToArray();

    /// <summary>A slot with a chord mode takes this note (it is not played by the plain routing).</summary>
    public bool Accepts(int note, int channel)
    {
        for (var i = 0; i < _voices.Length; i++)
            if (_preset.Slots[i].Chords != LiveChordMode.Off && Matches(_preset.Slots[i], note, channel))
                return true;
        return false;
    }

    public void Press(int note, int channel, int velocity, double now, List<LiveChordOutput> output)
    {
        // a group that should have closed before this key must not take it
        Advance(now, output);

        double? sincePrevious = _lastPressAt is { } last ? now - last : null;
        ulong split = 0;
        var accepted = false;
        for (var i = 0; i < _voices.Length; i++)
        {
            var slot = _preset.Slots[i];
            if (slot.Chords == LiveChordMode.Off || !Matches(slot, note, channel) || GameKey(i, note) < 0) continue;

            if (slot.Chords == LiveChordMode.Split)
            {
                if (!_isOnline(slot.Cid)) continue;
                split |= 1UL << i;
            }
            else
            {
                Add(1UL << i, note, channel, velocity, now, sincePrevious);
            }
            accepted = true;
        }

        if (split != 0)
            Add(split, note, channel, velocity, now, sincePrevious);
        if (accepted)
            _lastPressAt = now;
    }

    public void Release(int note, int channel, double now, List<LiveChordOutput> output)
    {
        Advance(now, output);

        foreach (var group in _groups.Values)
            foreach (var key in group.Keys)
                if (key.Note == note && key.Channel == channel)
                    key.ReleasedAt ??= now;

        // only the note a slot is sounding: a key released late, after the next note cut it, changes nothing
        for (var i = 0; i < _voices.Length; i++)
            if (_voices[i] is { } key && key.Note == note && key.Channel == channel && key.ReleasedAt == null)
                StopVoice(i, output);
    }

    /// <summary>Plays the groups that closed and the releases that are due. Call about every millisecond.</summary>
    public void Advance(double now, List<LiveChordOutput> output)
    {
        if (_groups.Count > 0)
        {
            foreach (var (mask, group) in _groups.Where(g => ClosesAt(g.Value) <= now).OrderBy(g => g.Value.Keys[0].PressedAt).ToList())
            {
                _groups.Remove(mask);
                Play(mask, group, now, output);
            }
        }

        for (var i = 0; i < _releases.Count; i++)
        {
            var (dueAt, slot, key) = _releases[i];
            if (dueAt > now) continue;
            _releases.RemoveAt(i--);
            if (ReferenceEquals(_voices[slot], key))
                StopVoice(slot, output);
        }
    }

    /// <summary>Releases every sounding note and forgets the waiting ones.</summary>
    public void Reset(List<LiveChordOutput> output)
    {
        _groups.Clear();
        _releases.Clear();
        for (var i = 0; i < _voices.Length; i++)
            if (_voices[i] != null)
                StopVoice(i, output);
    }

    // ==================== Groups ====================

    private double ClosesAt(Group group)
    {
        var gap = Math.Max(0, _preset.Chords.GapMs);
        var max = Math.Max(gap, _preset.Chords.MaxMs);
        return Math.Min(group.Keys[^1].PressedAt + gap, group.Keys[0].PressedAt + max);
    }

    private void Add(ulong mask, int note, int channel, int velocity, double now, double? sincePrevious)
    {
        if (!_groups.TryGetValue(mask, out var group))
            _groups[mask] = group = new Group { SincePrevious = sincePrevious };
        group.Keys.Add(new PressedKey { Note = note, Channel = channel, Velocity = velocity, PressedAt = now });
    }

    private void Play(ulong mask, Group group, double now, List<LiveChordOutput> output)
    {
        var slots = Enumerable.Range(0, _voices.Length).Where(i => (mask & (1UL << i)) != 0).ToList();

        // low to high; notes that end on the same game key (octave wrap) count once, as the highest of them
        var keys = group.Keys
            .GroupBy(k => GameKey(slots[0], k.Note))
            .Select(same => same.MaxBy(k => k.Note)!)
            .OrderBy(k => k.Note)
            .ToList();

        var played = _preset.Slots[slots[0]].Chords == LiveChordMode.Split
            ? PlaySplit(slots, keys, now, output)
            : PlayArpeggio(slots[0], keys, now, output);

        _decisions.Enqueue(new LiveChordDecision(group.Keys.Count, played, group.Keys[^1].PressedAt - group.Keys[0].PressedAt, group.SincePrevious));
        while (_decisions.Count > DecisionsKept)
            _decisions.Dequeue();
    }

    // Same as MIDI playback: the whole chord at once, low to high. The game spaces the notes; the highest stays held.
    private int PlayArpeggio(int slot, List<PressedKey> keys, double now, List<LiveChordOutput> output)
    {
        var kept = Limit(keys, Math.Max(1, _preset.Chords.ArpeggioMaxNotes));
        foreach (var key in kept)
            StartVoice(slot, key, now, output);
        return kept.Count;
    }

    private int PlaySplit(List<int> slots, List<PressedKey> keys, double now, List<LiveChordOutput> output)
    {
        if (keys.Count == 1)
        {
            StartVoice(SlotForSingleNote(slots, keys[0].Note), keys[0], now, output);
            return 1;
        }

        var kept = Limit(keys, slots.Count);
        // free slots first, so a bass held under the chord goes on; then in table order: the first part has the highest note
        var chosen = slots.OrderBy(i => _voices[i] != null).Take(kept.Count).Order().ToList();
        for (var i = 0; i < kept.Count; i++)
            StartVoice(chosen[i], kept[kept.Count - 1 - i], now, output);
        return kept.Count;
    }

    // A single note close to a sounding one is a legato: the same part goes on with it. Otherwise a second voice (melody
    // over a held bass) for the first free part, and with no part free, the closest note gives way.
    private int SlotForSingleNote(List<int> slots, int note)
    {
        var sounding = slots.Where(i => _voices[i] != null).OrderBy(i => Math.Abs(_voices[i]!.Note - note)).ToList();
        if (sounding.Count == 0) return slots[0];
        if (sounding.Count == slots.Count || Math.Abs(_voices[sounding[0]]!.Note - note) <= _preset.Chords.LegatoSemitones)
            return sounding[0];
        return slots.First(i => _voices[i] == null);
    }

    /// <summary>At most <paramref name="max"/> of the sorted notes: always the highest, then the lowest, the others spread between them.</summary>
    private static List<PressedKey> Limit(List<PressedKey> keys, int max)
    {
        if (keys.Count <= max) return keys;
        if (max == 1) return [keys[^1]];
        return Enumerable.Range(0, max).Select(i => keys[i * (keys.Count - 1) / (max - 1)]).ToList();
    }

    // ==================== Voices ====================

    private void StartVoice(int slot, PressedKey key, double now, List<LiveChordOutput> output)
    {
        _voices[slot] = key;
        output.Add(new LiveChordOutput(slot, true, key.Note, key.Channel, key.Velocity));
        // released while the group was open: keep the length it was played with
        if (key.ReleasedAt is { } releasedAt)
            _releases.Add((now + Math.Max(MinNoteMs, releasedAt - key.PressedAt), slot, key));
    }

    private void StopVoice(int slot, List<LiveChordOutput> output)
    {
        var key = _voices[slot]!;
        _voices[slot] = null;
        output.Add(new LiveChordOutput(slot, false, key.Note, key.Channel, 0));
    }

    private static bool Matches(LiveSlot slot, int note, int channel) =>
        slot.Enabled && LiveRouter.AcceptsChannel(slot.ChannelMask, channel) && LiveRouter.AcceptsNote(slot, note);

    private int GameKey(int slot, int note)
    {
        var key = _toGameKey(note + _preset.Slots[slot].Transpose);
        return key is < 0 or > 36 ? -1 : key;
    }
}
