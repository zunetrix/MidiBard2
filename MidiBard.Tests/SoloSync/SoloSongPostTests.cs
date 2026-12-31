using MidiBard.SoloSync;

using Shouldly;

namespace MidiBard.Tests.SoloSync;

public class SoloSongPostTests
{
    private static readonly SoloSession Playing = new() { State = SoloPlayState.Playing, TimeZeroMs = 10_000 };

    private readonly SoloSongPost _post = new();

    [Fact]
    public void Posts_once_when_the_song_starts()
    {
        _post.IsDue(Playing, 9_999, 0).ShouldBeFalse();
        _post.IsDue(Playing, 10_000, 0).ShouldBeTrue();
        _post.IsDue(Playing, 10_001, 0).ShouldBeFalse();
    }

    [Fact]
    public void The_delay_counts_from_where_the_song_starts()
    {
        var fromTheMiddle = Playing with { PositionMs = 5_000 };
        _post.IsDue(fromTheMiddle, 16_999, 2_000).ShouldBeFalse();
        _post.IsDue(fromTheMiddle, 17_000, 2_000).ShouldBeTrue();
    }

    [Fact]
    public void A_resume_does_not_post_again_but_a_new_start_does()
    {
        _post.IsDue(Playing, 10_000, 0).ShouldBeTrue();
        _post.IsDue(Playing with { State = SoloPlayState.Paused, PositionMs = 3_000 }, 13_000, 0).ShouldBeFalse();
        _post.IsDue(Playing with { TimeZeroMs = 20_000, PositionMs = 3_000 }, 23_000, 0).ShouldBeFalse();

        _post.Reset();
        _post.IsDue(Playing with { TimeZeroMs = 30_000 }, 30_000, 0).ShouldBeTrue();
    }

    [Fact]
    public void Paused_before_the_post_it_posts_after_the_resume()
    {
        _post.IsDue(Playing, 11_000, 5_000).ShouldBeFalse();
        _post.IsDue(Playing with { State = SoloPlayState.Paused, PositionMs = 1_000 }, 60_000, 5_000).ShouldBeFalse();
        _post.IsDue(Playing with { TimeZeroMs = 70_000, PositionMs = 1_000 }, 76_000, 5_000).ShouldBeTrue();
    }
}
