using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.Scripts;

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
}
