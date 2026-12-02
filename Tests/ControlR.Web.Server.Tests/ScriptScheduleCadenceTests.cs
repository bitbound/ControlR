using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.Scripts;
using Microsoft.Extensions.Time.Testing;

namespace ControlR.Web.Server.Tests;

/// <summary>
/// Where a schedule's windows land. The anchor is what holds the hour, so these pin the minute, the
/// weekday, the day of the month, and the two days a year the wall clock repeats or skips an hour.
/// </summary>
public class ScriptScheduleCadenceTests
{
  [Fact]
  public void NextWindowAfter_WhenTheAnchorIsInTheFuture_ReturnsTheAnchorItself()
  {
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2027, 5, 1, 9, 0, 0), "UTC");

    var window = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 11, 28, 12, 0));

    Assert.Equal(Utc(2027, 5, 1, 9, 0), window);
  }

  [Fact]
  public void NextWindowAfter_WhenTheAnchorIsTheFirstRepeatedInstant_RunsOnceAndSkipsTheSecondPass()
  {
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 10, 30, 1, 0, 0), "America/New_York");

    var repeated = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 10, 31, 5, 0));
    var following = ScriptScheduleCadence.NextWindowAfter(schedule, repeated);

    Assert.Equal(Wall(2026, 11, 1, 1, 0, TimeSpan.FromHours(-4)), repeated);
    Assert.NotEqual(Utc(2026, 11, 1, 6, 0), following);
    Assert.Equal(Wall(2026, 11, 2, 1, 0, TimeSpan.FromHours(-5)), following);
    Assert.Equal(TimeSpan.FromHours(25), following - repeated);
  }

  [Fact]
  public void NextWindowAfter_WhenTheAnchorIsTheSpringForwardInstant_RunsExactlyOnTheJump()
  {
    // New York springs forward at 02:00 EST on 2026-03-08, so the anchor minute is the transition minute.
    var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 3, 6, 2, 0, 0), "America/New_York");

    var jumped = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 3, 7, 7, 0));
    var following = ScriptScheduleCadence.NextWindowAfter(schedule, jumped);

    Assert.Equal(Wall(2026, 3, 8, 2, 0, TimeSpan.FromHours(-5)), jumped);
    Assert.Equal(TimeSpan.FromHours(-4), zone.GetUtcOffset(jumped));
    Assert.Equal(Wall(2026, 3, 9, 2, 0, TimeSpan.FromHours(-4)), following);
    Assert.Equal(TimeSpan.FromHours(23), following - jumped);
  }

  [Fact]
  public void NextWindowAfter_WhenTheCallerIsExactlyOnAWindow_ReturnsTheFollowingOne()
  {
    var schedule = Make(ScriptRepeatInterval.Hourly, new DateTime(2026, 1, 1, 0, 17, 0), "UTC");

    var window = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 1, 1, 0, 17));

    Assert.Equal(Utc(2026, 1, 1, 1, 17), window);
  }

  [Fact]
  public void NextWindowAfter_WhenTheClaimIsLate_KeepsTheAnchorsMinute()
  {
    var schedule = Make(ScriptRepeatInterval.Hourly, new DateTime(2026, 1, 1, 0, 17, 0), "UTC");

    var window = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 6, 15, 14, 52));

    Assert.Equal(Utc(2026, 6, 15, 15, 17), window);
  }

  [Theory]
  [InlineData("America/New_York")]
  [InlineData("Australia/Sydney")]
  public void NextWindowAfter_WhenTheClockQuartersThroughBothTransitions_EmitsOneWindowPerDayAtTheAnchorTime(string timeZoneId)
  {
    // 2026-03-01 to 2026-11-10 holds New York's spring-forward on 03-08 and fall-back on 11-01, and
    // Sydney's fall-back on 04-05 and spring-forward on 10-04.
    var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 3, 1, 9, 20, 0), timeZoneId);
    var clock = new FakeTimeProvider(Utc(2026, 3, 1, 0, 0));
    var stop = Utc(2026, 11, 10, 0, 0);
    var windows = new List<DateTimeOffset>();

    while (clock.GetUtcNow() < stop)
    {
      var now = clock.GetUtcNow();
      var next = ScriptScheduleCadence.NextWindowAfter(schedule, now);

      if (next <= now)
      {
        Assert.Fail($"Window {next:O} is not after the clock at {now:O}.");
      }

      if (windows.Count == 0 || next > windows[^1])
      {
        if (next <= stop)
        {
          windows.Add(next);
        }
      }
      else
      {
        Assert.Equal(windows[^1], next);
      }

      clock.Advance(TimeSpan.FromMinutes(15));
    }

    var local = windows.Select(x => TimeZoneInfo.ConvertTime(x, zone).DateTime).ToList();

    Assert.Equal(254, local.Count);
    Assert.Equal(new DateTime(2026, 3, 1, 9, 20, 0).TimeOfDay, local[0].TimeOfDay);

    for (var i = 1; i < local.Count; i++)
    {
      Assert.Equal(local[0].AddDays(i), local[i]);
    }

    var steps = windows.Zip(windows.Skip(1), (earlier, later) => later - earlier).ToList();

    Assert.Equal(1, steps.Count(x => x == TimeSpan.FromHours(23)));
    Assert.Equal(1, steps.Count(x => x == TimeSpan.FromHours(25)));
    Assert.Equal(steps.Count - 2, steps.Count(x => x == TimeSpan.FromHours(24)));
  }

  [Fact]
  public void NextWindowAfter_WhenTheIntervalIsWeekly_KeepsTheAnchorsWeekday()
  {
    var schedule = Make(ScriptRepeatInterval.Weekly, new DateTime(2026, 1, 5, 4, 0, 0), "UTC");

    var window = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 1, 7, 12, 0));

    Assert.Equal(Utc(2026, 1, 12, 4, 0), window);
    Assert.Equal(DayOfWeek.Monday, window.DayOfWeek);
  }

  [Fact]
  public void NextWindowAfter_WhenTheMaskExcludesTheAnchorsWeekday_StartsOnTheFirstChosenDay()
  {
    var schedule = Make(
      ScriptRepeatInterval.Weekly,
      new DateTime(2026, 1, 5, 4, 0, 0),
      "UTC",
      ScriptWeekDays.Tuesday | ScriptWeekDays.Thursday);

    var window = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 1, 1, 0, 0));

    Assert.Equal(Utc(2026, 1, 6, 4, 0), window);
    Assert.Equal(DayOfWeek.Tuesday, window.DayOfWeek);
  }

  [Fact]
  public void NextWindowAfter_WhenTheMaskIsCleared_KeepsTheAnchorsWeekday()
  {
    var schedule = Make(ScriptRepeatInterval.Weekly, new DateTime(2026, 1, 5, 4, 0, 0), "UTC", ScriptWeekDays.None);

    var window = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 1, 7, 12, 0));

    Assert.Equal(Utc(2026, 1, 12, 4, 0), window);
  }

  [Fact]
  public void NextWindowAfter_WhenTheMaskIsSetOnADailySchedule_IgnoresIt()
  {
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 1, 5, 4, 0, 0), "UTC", ScriptWeekDays.Monday);

    var window = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 1, 5, 4, 0));

    Assert.Equal(Utc(2026, 1, 6, 4, 0), window);
  }

  [Fact]
  public void NextWindowAfter_WhenTheMonthIsShorterThanTheAnchorDay_ClampsAndReturnsToTheAnchorDay()
  {
    var schedule = Make(ScriptRepeatInterval.Monthly, new DateTime(2026, 1, 31, 3, 0, 0), "UTC");

    var february = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 1, 31, 3, 0));
    var march = ScriptScheduleCadence.NextWindowAfter(schedule, february);

    Assert.Equal(Utc(2026, 2, 28, 3, 0), february);
    Assert.Equal(Utc(2026, 3, 31, 3, 0), march);
  }

  [Fact]
  public void NextWindowAfter_WhenTheServerMissedSeveralWindows_RunsOnceAndKeepsTheHour()
  {
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 1, 1, 2, 0, 0), "UTC");

    var window = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 1, 4, 9, 0));

    Assert.Equal(Utc(2026, 1, 5, 2, 0), window);
  }

  [Fact]
  public void NextWindowAfter_WhenTheSouthernZoneFallsBack_RunsOnTheFirstPassOfTheRepeatedHour()
  {
    // Sydney's clock goes back in April, so its autumn lengthens the day the northern zones shorten.
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 4, 3, 2, 30, 0), "Australia/Sydney");

    var repeated = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 4, 4, 15, 0));
    var following = ScriptScheduleCadence.NextWindowAfter(schedule, repeated);

    Assert.Equal(Wall(2026, 4, 5, 2, 30, TimeSpan.FromHours(11)), repeated);
    Assert.Equal(Wall(2026, 4, 6, 2, 30, TimeSpan.FromHours(10)), following);
    Assert.Equal(TimeSpan.FromHours(25), following - repeated);
  }

  [Fact]
  public void NextWindowAfter_WhenTheSouthernZoneSkipsTheAnchoredHour_RunsJustPastTheGap()
  {
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 10, 2, 2, 30, 0), "Australia/Sydney");

    var skipped = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 10, 3, 16, 0));
    var following = ScriptScheduleCadence.NextWindowAfter(schedule, skipped);

    Assert.Equal(Wall(2026, 10, 4, 2, 30, TimeSpan.FromHours(10)), skipped);
    Assert.Equal(Wall(2026, 10, 5, 2, 30, TimeSpan.FromHours(11)), following);
    Assert.Equal(TimeSpan.FromHours(23), following - skipped);
  }

  [Fact]
  public void NextWindowAfter_WhenTheTransitionStartsOnAFortyFiveMinuteBoundary_RunsExactlyOnTheJump()
  {
    // Chatham is +12:45 and springs forward at 02:45, so neither the gap nor the anchor sits on an hour.
    var zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific/Chatham");
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 9, 25, 2, 45, 0), "Pacific/Chatham");

    var jumped = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 9, 26, 13, 0));
    var following = ScriptScheduleCadence.NextWindowAfter(schedule, jumped);

    Assert.Equal(Wall(2026, 9, 27, 2, 45, TimeSpan.FromHours(12.75)), jumped);
    Assert.Equal(TimeSpan.FromHours(13.75), zone.GetUtcOffset(jumped));
    Assert.Equal(Wall(2026, 9, 28, 2, 45, TimeSpan.FromHours(13.75)), following);
    Assert.Equal(TimeSpan.FromHours(23), following - jumped);
  }

  [Fact]
  public void NextWindowAfter_WhenTheZoneFallsBack_RunsOnTheFirstPassOfTheRepeatedHour()
  {
    // 01:30 in New York happens twice on 2026-11-01. The earlier instant is the daylight one.
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 10, 30, 1, 30, 0), "America/New_York");

    var repeated = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 10, 31, 5, 30));
    var following = ScriptScheduleCadence.NextWindowAfter(schedule, repeated);

    Assert.Equal(Utc(2026, 11, 1, 5, 30), repeated);
    Assert.Equal(Utc(2026, 11, 2, 6, 30), following);
  }

  [Fact]
  public void NextWindowAfter_WhenTheZoneIgnoresTheNationalTransition_KeepsOneUtcHourAllYear()
  {
    // Phoenix holds -07 while the rest of the United States moves, so a US-wide assumption shifts these.
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 3, 6, 9, 0, 0), "America/Phoenix");

    var before = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 3, 7, 15, 0));
    var across = ScriptScheduleCadence.NextWindowAfter(schedule, before);
    var after = ScriptScheduleCadence.NextWindowAfter(schedule, across);

    Assert.Equal(Utc(2026, 3, 7, 16, 0), before);
    Assert.Equal(Utc(2026, 3, 8, 16, 0), across);
    Assert.Equal(Utc(2026, 3, 9, 16, 0), after);
    Assert.Equal(TimeSpan.FromHours(24), across - before);
    Assert.Equal(TimeSpan.FromHours(24), after - across);
  }

  [Fact]
  public void NextWindowAfter_WhenTheZoneIsFortyFiveMinutesFromUtc_KeepsTheAnchorMinuteInTheZone()
  {
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 1, 1, 6, 5, 0), "Asia/Kathmandu");

    var window = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 5, 20, 0, 30));

    Assert.Equal(Utc(2026, 5, 21, 0, 20), window);
    Assert.Equal(new DateTime(2026, 5, 21, 6, 5, 0), WallClock(window, "Asia/Kathmandu"));
    Assert.Equal(TimeSpan.FromHours(5.75), window.Offset);
  }

  [Fact]
  public void NextWindowAfter_WhenTheZoneIsHalfAnHourFromUtc_KeepsTheAnchorMinuteInTheZone()
  {
    var schedule = Make(ScriptRepeatInterval.Hourly, new DateTime(2026, 1, 1, 9, 17, 0), "Asia/Kolkata");

    var window = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 7, 4, 3, 40));

    Assert.Equal(Utc(2026, 7, 4, 3, 47), window);
    Assert.Equal(new DateTime(2026, 7, 4, 9, 17, 0), WallClock(window, "Asia/Kolkata"));
    Assert.Equal(TimeSpan.FromHours(5.5), window.Offset);
  }

  [Fact]
  public void NextWindowAfter_WhenTheZoneIsReassignedAfterCreation_AnchorsInTheNewZone()
  {
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 6, 1, 8, 0, 0), "America/New_York");
    var inNewYork = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 6, 1, 11, 0));

    schedule.TimeZoneId = "Asia/Tokyo";
    var inTokyo = ScriptScheduleCadence.NextWindowAfter(schedule, inNewYork);

    Assert.Equal(Utc(2026, 6, 1, 12, 0), inNewYork);
    Assert.Equal(Utc(2026, 6, 1, 23, 0), inTokyo);
    Assert.Equal(new DateTime(2026, 6, 2, 8, 0, 0), WallClock(inTokyo, "Asia/Tokyo"));
    Assert.Equal(TimeSpan.FromHours(9), inTokyo.Offset);
  }

  [Fact]
  public void NextWindowAfter_WhenTheZoneNeverTransitions_KeepsSevenExactDays()
  {
    var schedule = Make(ScriptRepeatInterval.Weekly, new DateTime(2026, 1, 5, 3, 30, 0), "Asia/Tokyo");

    var first = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 1, 1, 0, 0));
    var second = ScriptScheduleCadence.NextWindowAfter(schedule, first);

    Assert.Equal(Utc(2026, 1, 4, 18, 30), first);
    Assert.Equal(Utc(2026, 1, 11, 18, 30), second);
    Assert.Equal(TimeSpan.FromDays(7), second - first);
    Assert.Equal(DayOfWeek.Monday, WallClock(first, "Asia/Tokyo").DayOfWeek);
  }

  [Fact]
  public void NextWindowAfter_WhenTheZoneShiftsByHalfAnHour_LosesThirtyMinutesNotAnHour()
  {
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 10, 1, 9, 20, 0), "Australia/Lord_Howe");

    var before = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 10, 1, 23, 0));
    var shifted = ScriptScheduleCadence.NextWindowAfter(schedule, before);

    Assert.Equal(new DateTime(2026, 10, 3, 9, 20, 0), WallClock(before, "Australia/Lord_Howe"));
    Assert.Equal(new DateTime(2026, 10, 4, 9, 20, 0), WallClock(shifted, "Australia/Lord_Howe"));
    Assert.Equal(TimeSpan.FromHours(10.5), before.Offset);
    Assert.Equal(TimeSpan.FromHours(11), shifted.Offset);
    Assert.Equal(TimeSpan.FromHours(23.5), shifted - before);
  }

  [Fact]
  public void NextWindowAfter_WhenTheZoneSkipsTheAnchoredHour_KeepsTheChosenDays()
  {
    var schedule = Make(
      ScriptRepeatInterval.Weekly,
      new DateTime(2026, 3, 6, 2, 30, 0),
      "America/New_York",
      ScriptWeekDays.Sunday | ScriptWeekDays.Monday);

    var skipped = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 3, 7, 7, 30));
    var following = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 3, 8, 8, 0));

    Assert.Equal(Utc(2026, 3, 8, 7, 30), skipped);
    Assert.Equal(Utc(2026, 3, 9, 6, 30), following);
  }

  [Fact]
  public void NextWindowAfter_WhenTheZoneSkipsTheAnchoredHour_RunsJustPastTheGap()
  {
    // 02:30 in New York never happens on 2026-03-08, so the run lands after the clock jumps.
    var schedule = Make(ScriptRepeatInterval.Daily, new DateTime(2026, 3, 6, 2, 30, 0), "America/New_York");

    var skipped = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 3, 7, 7, 30));
    var following = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 3, 8, 8, 0));

    Assert.Equal(Utc(2026, 3, 8, 7, 30), skipped);
    Assert.Equal(Utc(2026, 3, 9, 6, 30), following);
  }

  [Fact]
  public void NextWindowAfter_WhenWeekDaysAreChosen_RunsOnEachOneAtTheAnchorTime()
  {
    var schedule = Make(
      ScriptRepeatInterval.Weekly,
      new DateTime(2026, 1, 5, 4, 0, 0),
      "UTC",
      ScriptWeekDays.Monday | ScriptWeekDays.Wednesday | ScriptWeekDays.Friday);

    var wednesday = ScriptScheduleCadence.NextWindowAfter(schedule, Utc(2026, 1, 5, 4, 0));
    var friday = ScriptScheduleCadence.NextWindowAfter(schedule, wednesday);
    var monday = ScriptScheduleCadence.NextWindowAfter(schedule, friday);

    Assert.Equal(Utc(2026, 1, 7, 4, 0), wednesday);
    Assert.Equal(Utc(2026, 1, 9, 4, 0), friday);
    Assert.Equal(Utc(2026, 1, 12, 4, 0), monday);
  }

  private static ScriptSchedule Make(
    ScriptRepeatInterval interval,
    DateTime startAt,
    string timeZoneId,
    ScriptWeekDays? weekDays = null)
  {
    return new ScriptSchedule
    {
      Name = "Cadence",
      RepeatInterval = interval,
      StartAt = startAt,
      TimeZoneId = timeZoneId,
      WeekDays = weekDays,
    };
  }

  private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute)
  {
    return new DateTimeOffset(year, month, day, hour, minute, 0, TimeSpan.Zero);
  }

  /// <summary>A wall clock time named with the offset that produced it, which a repeated or skipped hour needs.</summary>
  private static DateTimeOffset Wall(int year, int month, int day, int hour, int minute, TimeSpan utcOffset)
  {
    return new DateTimeOffset(year, month, day, hour, minute, 0, utcOffset);
  }

  /// <summary>Reads the instant back in the schedule's own zone, which <c>LocalDateTime</c> cannot do on a host set to another one.</summary>
  private static DateTime WallClock(DateTimeOffset instant, string timeZoneId)
  {
    return TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId)).DateTime;
  }
}
