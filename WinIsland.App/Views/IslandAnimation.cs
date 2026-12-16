using System.Windows.Media.Animation;

namespace WinIsland.App.Views;

/// <summary>
/// Builds the animations the island window plays. Kept in one small place because of a rule that is easy to get
/// wrong and cannot be seen at compile time (see <see cref="EaseTo"/>), so it can be covered by a test.
/// </summary>
public static class IslandAnimation
{
    // Fluent-style ease-out. Frozen so it can be shared and used from any thread.
    private static readonly KeySpline Fluent = CreateSpline();

    private static KeySpline CreateSpline()
    {
        var spline = new KeySpline(0.1, 0.9, 0.2, 1.0);
        spline.Freeze();
        return spline;
    }

    /// <summary>
    /// A single eased segment that ends exactly on <paramref name="to"/>, starting from wherever the property is now.
    /// </summary>
    /// <remarks>
    /// <c>Timeline.BeginTime = null</c> does NOT mean "no delay": it means "never start". An animation built with a
    /// null BeginTime is accepted without complaint, never runs, and leaves the property untouched. A missing delay
    /// therefore has to become <see cref="TimeSpan.Zero"/>.
    /// </remarks>
    public static DoubleAnimationUsingKeyFrames EaseTo(double to, TimeSpan duration, TimeSpan? delay = null)
    {
        var animation = new DoubleAnimationUsingKeyFrames { BeginTime = delay ?? TimeSpan.Zero };
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(duration), Fluent));
        return animation;
    }
}
