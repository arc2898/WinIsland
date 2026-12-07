using System.Globalization;
using WinIsland.Core.Models;
using WinIsland.Modules.Clock;
using WinIsland.Modules.Music;
using WinIsland.Modules.Todo;

namespace WinIsland.Tests;

public class ClockFormatterTests
{
    private static CultureInfo Culture(string shortTime, string am = "AM", string pm = "PM")
    {
        var c = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        c.DateTimeFormat.ShortTimePattern = shortTime;
        c.DateTimeFormat.AMDesignator = am;
        c.DateTimeFormat.PMDesignator = pm;
        return c;
    }

    private static readonly TimeZoneInfo Plus2 = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(2), "Test", "Test Standard Time");
    private static DateTimeOffset At(int h, int m, int s, double offsetHours = 2) =>
        new(2026, 9, 30, h, m, s, TimeSpan.FromHours(offsetHours));

    [Fact]
    public void Twelve_hour_clock_with_seconds()
    {
        var t = ClockFormatter.Format(At(22, 42, 37), Plus2, ClockHourFormat.Hour12, true, Culture("HH:mm"));
        Assert.Equal("10:42:37", t.Time);
        Assert.Equal("PM", t.Suffix);
        Assert.Equal("10:42 PM", t.Collapsed);
        Assert.Equal("Wednesday, September 30", t.Date);
        Assert.Equal("UTC+02:00 \u00B7 Test Standard Time", t.Zone);
    }

    [Fact]
    public void Twenty_four_hour_clock_has_no_suffix()
    {
        var t = ClockFormatter.Format(At(7, 5, 9), Plus2, ClockHourFormat.Hour24, true, Culture("h:mm tt"));
        Assert.Equal("07:05:09", t.Time);
        Assert.Equal("", t.Suffix);
        Assert.Equal("07:05", t.Collapsed);
    }

    [Fact]
    public void Seconds_can_be_hidden()
    {
        Assert.Equal("22:42", ClockFormatter.Format(At(22, 42, 37), Plus2, ClockHourFormat.Hour24, false, Culture("HH:mm")).Time);
        Assert.Equal("10:42", ClockFormatter.Format(At(22, 42, 37), Plus2, ClockHourFormat.Hour12, false, Culture("HH:mm")).Time);
    }

    [Fact]
    public void Midnight_and_noon_read_as_twelve()
    {
        var midnight = ClockFormatter.Format(At(0, 5, 9), Plus2, ClockHourFormat.Hour12, true, Culture("HH:mm"));
        Assert.Equal("12:05:09", midnight.Time);
        Assert.Equal("AM", midnight.Suffix);

        var noon = ClockFormatter.Format(At(12, 0, 0), Plus2, ClockHourFormat.Hour12, true, Culture("HH:mm"));
        Assert.Equal("12:00:00", noon.Time);
        Assert.Equal("PM", noon.Suffix);
    }

    [Fact]
    public void System_format_follows_the_cultures_short_time_pattern()
    {
        Assert.Equal("", ClockFormatter.Format(At(22, 0, 0), Plus2, ClockHourFormat.System, true, Culture("HH:mm")).Suffix);
        Assert.Equal("PM", ClockFormatter.Format(At(22, 0, 0), Plus2, ClockHourFormat.System, true, Culture("h:mm tt")).Suffix);
    }

    [Fact]
    public void A_culture_without_am_pm_designators_still_gets_a_suffix_in_12_hour_mode()
    {
        var t = ClockFormatter.Format(At(22, 0, 0), Plus2, ClockHourFormat.Hour12, true, Culture("HH:mm", "", ""));
        Assert.Equal("PM", t.Suffix);
        Assert.Equal("10:00 PM", t.Collapsed);
    }

    [Fact]
    public void Negative_and_half_hour_offsets()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromMinutes(-210), "Newfoundland", "Newfoundland Standard Time");
        Assert.Equal("UTC-03:30 \u00B7 Newfoundland Standard Time",
            ClockFormatter.Format(At(9, 0, 0, -3.5), zone, ClockHourFormat.Hour24, true, Culture("HH:mm")).Zone);
    }

    [Fact]
    public void A_zone_without_a_name_shows_just_the_offset()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.Zero, "x", "");
        Assert.Equal("UTC+00:00", ClockFormatter.Format(At(1, 2, 3, 0), zone, ClockHourFormat.Hour24, true, Culture("HH:mm")).Zone);
    }
}

public class TrackChangeTests
{
    private static MediaInfo Track(string title, string artist, bool playing = true) =>
        new(title, artist, "", playing, TimeSpan.Zero, TimeSpan.FromMinutes(3), default, true, true, true, null, null);

    [Fact]
    public void A_different_title_or_artist_while_playing_is_a_new_track()
    {
        Assert.True(TrackChange.IsNewTrack(Track("A", "X"), Track("B", "X")));
        Assert.True(TrackChange.IsNewTrack(Track("A", "X"), Track("A", "Y")));
    }

    [Fact]
    public void Pausing_resuming_and_the_first_sighting_are_not_new_tracks()
    {
        Assert.False(TrackChange.IsNewTrack(Track("A", "X"), Track("A", "X")));
        Assert.False(TrackChange.IsNewTrack(Track("A", "X"), Track("B", "X", playing: false)));   // changed but paused
        Assert.False(TrackChange.IsNewTrack(null, Track("A", "X")));                              // app start
        Assert.False(TrackChange.IsNewTrack(Track("A", "X"), null));
        Assert.False(TrackChange.IsNewTrack(Track("A", "X"), Track("", "")));
    }

    [Fact]
    public void Pill_text_shows_state_and_title()
    {
        Assert.Equal("No media", TrackChange.PillText(null));
        Assert.Equal("No media", TrackChange.PillText(Track("", "")));
        Assert.Equal("\u266A Song", TrackChange.PillText(Track("Song", "Band")));
        Assert.Equal("\u2016 Song", TrackChange.PillText(Track("Song", "Band", playing: false)));
        Assert.Equal("\u266A Band", TrackChange.PillText(Track("", "Band")));
    }
}

public class TodoSummaryTests
{
    [Theory]
    [InlineData(0, 0, "No tasks")]
    [InlineData(0, 4, "All done")]
    [InlineData(1, 4, "1 task")]
    [InlineData(3, 4, "3 tasks")]
    public void Pill_text(int open, int total, string expected) => Assert.Equal(expected, TodoSummary.PillText(open, total));

    [Theory]
    [InlineData(0, 0, "Nothing to do")]
    [InlineData(0, 4, "All 4 done")]
    [InlineData(3, 5, "3 open \u00B7 2 done")]
    public void Header_text(int open, int total, string expected) => Assert.Equal(expected, TodoSummary.HeaderText(open, total));
}
