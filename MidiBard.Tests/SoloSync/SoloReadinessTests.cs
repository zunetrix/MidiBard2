using MidiBard.SoloSync;

using Shouldly;

using Xunit;

namespace MidiBard.Tests.SoloSync;

public class SoloReadinessTests
{
    private const ulong Bard = 1;

    private static readonly SoloBardStatus Fine = new() { Cid = Bard, State = SoloBardState.Ready };
    private static readonly SoloBardStatus Loading = new() { Cid = Bard, State = SoloBardState.Loading };
    private static readonly SoloBardStatus NotEquipped = new() { Cid = Bard, State = SoloBardState.Problem, Problem = "Lute not equipped" };

    private readonly SoloReadiness _readiness = new();

    private void Update(long now, SoloBardStatus? status) => _readiness.Update(now, [(Bard, status)]);

    [Fact]
    public void LoadingASongPassesByWithoutAWord()
    {
        Update(0, Fine);
        Update(10, null);
        Update(200, Loading);
        Update(600, NotEquipped);
        Update(1100, NotEquipped);

        _readiness.AllReady.ShouldBeTrue();
        _readiness.Problems.ShouldBeEmpty();
        _readiness.HasProblem(Bard).ShouldBeFalse();
    }

    [Fact]
    public void AProblemThatLastsShows()
    {
        Update(0, Fine);
        Update(100, NotEquipped);
        Update(100 + SoloReadiness.SettleMs, NotEquipped);

        _readiness.Ready.ShouldBe(0);
        _readiness.Problems.ShouldHaveSingleItem().Text.ShouldBe("Lute not equipped");
        _readiness.HasProblem(Bard).ShouldBeTrue();
    }

    [Fact]
    public void ASolvedProblemStaysLongEnoughToBeRead()
    {
        Update(0, NotEquipped);
        Update(1000, NotEquipped);
        Update(1100, Fine);

        _readiness.AllReady.ShouldBeTrue();
        _readiness.HasProblem(Bard).ShouldBeFalse();
        _readiness.Problems.ShouldHaveSingleItem().Solved.ShouldBeTrue();

        Update(1000 + SoloReadiness.HoldMs, Fine);
        _readiness.Problems.ShouldBeEmpty();
    }

    [Fact]
    public void ABardThatStopsAnsweringCountsOnceItLasts()
    {
        Update(0, Fine);
        Update(100, null);
        _readiness.SilentCount.ShouldBe(0);

        Update(1100, null);
        _readiness.SilentCount.ShouldBe(1);
        _readiness.AllReady.ShouldBeFalse();
    }

    [Fact]
    public void ABardWithoutTracksIsForgotten()
    {
        Update(0, NotEquipped);
        Update(1000, NotEquipped);
        _readiness.Update(1100, []);

        _readiness.Total.ShouldBe(0);
        _readiness.Problems.ShouldBeEmpty();
    }
}
