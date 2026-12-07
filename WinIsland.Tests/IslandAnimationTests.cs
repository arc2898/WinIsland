using WinIsland.App.Views;

namespace WinIsland.Tests;

/// <summary>
/// The island is shown by animating its opacity from 0 to 1. WPF accepts an animation whose BeginTime is null, never
/// plays it, and leaves the property where it was, so the island stayed invisible with no error anywhere. These
/// tests keep that from coming back.
/// </summary>
public class IslandAnimationTests
{
    [Fact]
    public void Without_a_delay_the_animation_starts_now_not_never()
    {
        var animation = IslandAnimation.EaseTo(1, TimeSpan.FromMilliseconds(120));

        Assert.NotNull(animation.BeginTime);     // null would mean "never start"
        Assert.Equal(TimeSpan.Zero, animation.BeginTime!.Value);
    }

    [Fact]
    public void A_delay_is_kept()
    {
        var animation = IslandAnimation.EaseTo(1, TimeSpan.FromMilliseconds(120), TimeSpan.FromMilliseconds(70));

        Assert.Equal(TimeSpan.FromMilliseconds(70), animation.BeginTime!.Value);
    }

    [Fact]
    public void The_animation_ends_exactly_on_the_target()
    {
        var animation = IslandAnimation.EaseTo(360, TimeSpan.FromMilliseconds(240));

        var last = animation.KeyFrames[animation.KeyFrames.Count - 1];
        Assert.Equal(360.0, last.Value);
        Assert.Equal(TimeSpan.FromMilliseconds(240), last.KeyTime.TimeSpan);
    }
}
