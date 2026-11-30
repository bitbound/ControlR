namespace ControlR.Web.Server.Services.Scripts;

/// <summary>
/// Turns a schedule's anchor into the instants it runs at. A window is the anchor plus a whole number of
/// calendar units in the schedule's own zone, so the hour holds across a DST change and an outage skips
/// the windows it missed rather than sliding the cadence forward.
/// </summary>
public static class ScriptScheduleCadence
{
  public static bool IsKnownTimeZone(string timeZoneId)
  {
    return TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out _);
  }

  /// <summary>
  /// The first window strictly after <paramref name="after"/>. Windows are counted from the anchor, so
  /// this lands on the same lattice no matter how late the caller is.
  /// </summary>
  public static DateTimeOffset NextWindowAfter(ScriptSchedule schedule, DateTimeOffset after)
  {
    var zone = TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZoneId);
    var anchor = DateTime.SpecifyKind(schedule.StartAt, DateTimeKind.Unspecified);
    var afterLocal = TimeZoneInfo.ConvertTime(after, zone).DateTime;
    var days = DaysFor(schedule);
    var byDay = days != ScriptWeekDays.None;
    var index = FirstCandidateIndex(anchor, afterLocal, schedule.RepeatInterval, byDay);

    while (true)
    {
      var local = Advance(anchor, index, schedule.RepeatInterval, byDay);

      if (byDay is false || (days & (ScriptWeekDays)(1 << (int)local.DayOfWeek)) != 0)
      {
        var window = ToUtc(local, zone);

        if (window > after)
        {
          return window;
        }
      }

      index++;
    }
  }

  private static DateTime Advance(DateTime anchor, int index, ScriptRepeatInterval interval, bool byDay)
  {
    return interval switch
    {
      ScriptRepeatInterval.Hourly => anchor.AddHours(index),
      ScriptRepeatInterval.Daily => anchor.AddDays(index),
      ScriptRepeatInterval.Weekly => anchor.AddDays(byDay ? index : index * 7),
      _ => anchor.AddMonths(index),
    };
  }

  /// <summary>
  /// The days a weekly schedule steps through, or None when it steps whole weeks from the anchor.
  /// </summary>
  private static ScriptWeekDays DaysFor(ScriptSchedule schedule)
  {
    return schedule.RepeatInterval == ScriptRepeatInterval.Weekly
      ? schedule.WeekDays ?? ScriptWeekDays.None
      : ScriptWeekDays.None;
  }

  /// <summary>
  /// A starting count that is never ahead of the answer, so the search only steps forward. A DST shift
  /// makes the wall clock difference off by one, which the caller's loop absorbs.
  /// </summary>
  private static int FirstCandidateIndex(DateTime anchor, DateTime afterLocal, ScriptRepeatInterval interval, bool byDay)
  {
    var elapsedDays = (afterLocal.Date - anchor.Date).Days;

    var wholeUnits = interval switch
    {
      ScriptRepeatInterval.Hourly => (int)Math.Floor((afterLocal - anchor).TotalHours),
      ScriptRepeatInterval.Daily => elapsedDays,
      ScriptRepeatInterval.Weekly => byDay ? elapsedDays : elapsedDays / 7,
      _ => ((afterLocal.Year - anchor.Year) * 12) + afterLocal.Month - anchor.Month,
    };

    return Math.Max(0, wholeUnits);
  }

  private static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo zone)
  {
    if (zone.IsInvalidTime(local))
    {
      // The zone skips this wall clock time on the spring-forward day. The prior offset lands past the gap.
      return new DateTimeOffset(local, zone.GetUtcOffset(local.AddDays(-1)));
    }

    if (zone.IsAmbiguousTime(local))
    {
      // The hour repeats on the fall-back day. The larger offset is the earlier instant, so it runs once.
      return new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max());
    }

    return new DateTimeOffset(local, zone.GetUtcOffset(local));
  }
}
