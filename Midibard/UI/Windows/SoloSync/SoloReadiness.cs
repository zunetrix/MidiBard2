using System.Collections.Generic;
using System.Linq;

using MidiBard.SoloSync;

namespace MidiBard;

/// <summary>
/// What the Solo Sync window tells about the bards, steady enough to read. Opening a song makes every bard load it and
/// take its instrument, and for an instant each one "does not answer", "loads" or "has no instrument": those pass by
/// without a word. A problem shows once it lasts, and then stays long enough to be read, even if it is solved meanwhile.
/// </summary>
internal sealed class SoloReadiness
{
    /// <summary>How long a bard has to be not ready before it counts.</summary>
    public const long SettleMs = 1000;

    /// <summary>How long a problem stays in sight, at least.</summary>
    public const long HoldMs = 4000;

    private const string Fine = "";
    private const string Loading = "loading";
    private const string Silent = "silent";

    internal sealed record Problem(ulong Cid, string Text, bool MissingSong, bool Solved);

    private sealed class Bard
    {
        public string Current = Loading;
        public long Since;
        public string Settled = Loading;
        public Problem? Shown;
        public long ShownAt;
    }

    private readonly Dictionary<ulong, Bard> _bards = [];

    public int Total { get; private set; }
    public int Ready { get; private set; }
    public int LoadingCount { get; private set; }
    public int SilentCount { get; private set; }
    public bool AllReady => Ready == Total;

    /// <summary>The ones to solve first, then the ones already solved that are still in sight.</summary>
    public IReadOnlyList<Problem> Problems { get; private set; } = [];

    public void Clear() => _bards.Clear();

    public bool HasProblem(ulong cid) => Problems.Any(p => p.Cid == cid && !p.Solved);

    public void Update(long nowMs, IReadOnlyList<(ulong Cid, SoloBardStatus? Status)> bards)
    {
        foreach (var gone in _bards.Keys.Except(bards.Select(b => b.Cid)).ToList())
            _bards.Remove(gone);

        foreach (var (cid, status) in bards)
        {
            if (!_bards.TryGetValue(cid, out var bard))
                _bards[cid] = bard = new Bard { Since = nowMs };
            Update(bard, cid, status, nowMs);
        }

        Total = bards.Count;
        Ready = _bards.Values.Count(b => b.Settled == Fine);
        LoadingCount = _bards.Values.Count(b => b.Settled == Loading);
        SilentCount = _bards.Values.Count(b => b.Settled == Silent);
        Problems = bards.Select(b => _bards[b.Cid].Shown).OfType<Problem>().OrderBy(p => p.Solved).ToList();
    }

    private static void Update(Bard bard, ulong cid, SoloBardStatus? status, long nowMs)
    {
        var current = status switch
        {
            null => Silent,
            { State: SoloBardState.Loading } => Loading,
            { State: SoloBardState.Problem } => status.Problem,
            _ => Fine,
        };
        if (current != bard.Current)
        {
            bard.Current = current;
            bard.Since = nowMs;
        }

        // Good news at once, the rest only when it lasts
        if (current == Fine || nowMs - bard.Since >= SettleMs)
            bard.Settled = current;

        if (status is { State: SoloBardState.Problem } && bard.Settled == current)
        {
            var problem = new Problem(cid, status.Problem, status.MissingSong, Solved: false);
            if (bard.Shown != problem)
            {
                bard.Shown = problem;
                bard.ShownAt = nowMs;
            }
        }
        else if (bard.Shown != null)
        {
            bard.Shown = nowMs - bard.ShownAt < HoldMs ? bard.Shown with { Solved = true } : null;
        }
    }
}
