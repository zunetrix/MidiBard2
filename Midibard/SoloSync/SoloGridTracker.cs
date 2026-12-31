namespace MidiBard.SoloSync;

/// <summary>
/// Tracks the 50 ms slot grid of this client's solo performance packets.
///
/// Observed game behaviour (validated with the solo send hook):
/// - a send session opens on the first key after silence and closes after
///   ~5 empty packets; each session picks a new, unpredictable grid phase;
/// - inside a session packets go out every 500 ms on the first frame past the
///   window boundary, so send times are the boundary or ~1 frame (16 ms) later;
///   when they alternate between two values, the real boundary sits at the later one;
/// - when the game freezes for a moment the packet leaves late and the next one is on time again: the same session and
///   grid (0.70-0.79 s gaps, 2026-12-30). After a longer freeze it opens a new session.
///
/// The boundary estimate is therefore the upper envelope of the session's send
/// phases. All times are <see cref="SyncClock"/> milliseconds of this client.
/// </summary>
internal sealed class SoloGridTracker
{
    public const int PacketPeriodMs = 500;
    public const int SlotMs = 50;

    /// <summary>A gap longer than this between sends means the previous session closed.</summary>
    public const int SessionGapMs = 750;

    /// <summary>One late packet leaves less than two periods. Anything that ends a session (instrument change, long freeze) took 1.4 s or more.</summary>
    private const int LatePacketGapMs = 950;

    /// <summary>A send this far from the grid is a frozen game, not a frame: it says nothing about the grid.</summary>
    private const int OffGridMs = 100;

    // A session closes after this many empty packets. One opened right after it leaves less than SessionGapMs, but not at
    // the pace of the old one; if it does keep the pace, both share the grid and nothing has to change.
    private const int ClosingPackets = 5;
    private const int PaceToleranceMs = 40;

    private readonly object _gate = new();
    private long _sessionFirstSendMs = long.MinValue;
    private long _lastSendMs = long.MinValue;
    private long _dueMs;
    private long _maxPhaseOffsetMs;
    private long _phaseOffsetSumMs;
    private int _sendsInSession;
    private int _emptySends;

    /// <summary>Incremented every time a new send session is detected.</summary>
    public int SessionId { get; private set; }

    /// <param name="isEmpty">The packet has no key press or release.</param>
    public void ObserveSend(long sendMs, bool isEmpty = false)
    {
        lock (_gate)
        {
            if (_lastSendMs == long.MinValue || sendMs - _lastSendMs > (_emptySends >= ClosingPackets ? SessionGapMs : LatePacketGapMs)
                || (_emptySends >= ClosingPackets && sendMs - _lastSendMs > PacketPeriodMs + PaceToleranceMs))
            {
                SessionId++;
                StartGrid(sendMs);
                _dueMs = sendMs;
            }
            // Packets are never early: the first one was late, so the session started before what was said
            else if (sendMs - _dueMs < -OffGridMs)
            {
                SessionId++;
                StartGrid(_sessionFirstSendMs + sendMs - _dueMs);
                _dueMs = sendMs;
            }

            // Offset of this send from its place on the grid of the first one
            var offset = sendMs - _dueMs;
            _dueMs += PacketPeriodMs;
            if (offset <= OffGridMs)
            {
                if (_sendsInSession == 0 || offset > _maxPhaseOffsetMs)
                    _maxPhaseOffsetMs = offset;

                _phaseOffsetSumMs += offset;
                _sendsInSession++;
            }

            _emptySends = isEmpty ? _emptySends + 1 : 0;
            _lastSendMs = sendMs;
        }
    }

    private void StartGrid(long firstSendMs)
    {
        _sessionFirstSendMs = firstSendMs;
        _maxPhaseOffsetMs = 0;
        _phaseOffsetSumMs = 0;
        _sendsInSession = 0;
    }

    /// <summary>
    /// Absolute time of one window boundary of the current session (any boundary;
    /// only its value modulo <see cref="SlotMs"/> / <see cref="PacketPeriodMs"/> matters),
    /// or null when no session is active at <paramref name="nowMs"/>.
    /// </summary>
    public long? GetBoundaryMs(long nowMs)
    {
        lock (_gate)
        {
            if (_lastSendMs == long.MinValue || nowMs - _lastSendMs > SessionGapMs)
                return null;

            return _sessionFirstSendMs + _maxPhaseOffsetMs;
        }
    }

    /// <summary>
    /// Start of slot 0 of the current session: the first packet covers the 500 ms before it is sent. Averages the
    /// sends, which are up to a frame late. Null when no session is active at <paramref name="nowMs"/>.
    /// </summary>
    public double? GetSessionStartMs(double nowMs)
    {
        lock (_gate)
        {
            if (_lastSendMs == long.MinValue || nowMs - _lastSendMs > SessionGapMs)
                return null;

            return _sessionFirstSendMs + (double)_phaseOffsetSumMs / _sendsInSession - PacketPeriodMs;
        }
    }

    /// <summary>Sends on the grid of the current session (estimate gets tighter as this grows).</summary>
    public int SendsInSession
    {
        get
        {
            lock (_gate)
                return _sendsInSession;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _sessionFirstSendMs = long.MinValue;
            _lastSendMs = long.MinValue;
            _dueMs = 0;
            _maxPhaseOffsetMs = 0;
            _phaseOffsetSumMs = 0;
            _sendsInSession = 0;
            _emptySends = 0;
        }
    }

    /// <summary>
    /// Slot-grid phase in [0, 50) on another clock: <paramref name="boundaryMs"/> is local,
    /// <paramref name="offsetMs"/> converts local to that clock (conductor − local).
    /// </summary>
    public static int SlotPhase(long boundaryMs, long offsetMs)
        => (int)PositiveMod(boundaryMs + offsetMs, SlotMs);

    /// <summary>Signed difference between two slot phases folded into (-25, 25].</summary>
    public static int SlotPhaseDelta(int phase, int referencePhase)
    {
        var delta = PositiveMod(phase - referencePhase, SlotMs);
        return (int)(delta > SlotMs / 2 ? delta - SlotMs : delta);
    }

    private static long PositiveMod(long value, long modulus)
    {
        var result = value % modulus;
        return result < 0 ? result + modulus : result;
    }
}
