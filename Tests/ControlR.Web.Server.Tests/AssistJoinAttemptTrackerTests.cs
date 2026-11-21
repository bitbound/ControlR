using ControlR.Web.Server.Services.Assist;
using Microsoft.Extensions.Time.Testing;

namespace ControlR.Web.Server.Tests;

public sealed class AssistJoinAttemptTrackerTests
{
  // The agreed lockout window, written as the contract value rather than read from the class.
  private static readonly TimeSpan _window = TimeSpan.FromMinutes(15);
  private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
  private readonly Guid _userId = Guid.NewGuid();

  [Fact]
  public void GetAttempts_AfterWindowElapsesSinceLastAttempt_RestartsCounting()
  {
    var tracker = new AssistJoinAttemptTracker(_timeProvider);
    tracker.RecordInvalidAttempt(_userId);
    tracker.RecordInvalidAttempt(_userId);
    Assert.Equal(2, tracker.GetAttempts(_userId));

    _timeProvider.Advance(_window);

    Assert.Equal(0, tracker.GetAttempts(_userId));
    tracker.RecordInvalidAttempt(_userId);
    Assert.Equal(1, tracker.GetAttempts(_userId));
  }

  [Fact]
  public void GetAttempts_WhileEachAttemptLandsInsideTheWindow_KeepsCounting()
  {
    var tracker = new AssistJoinAttemptTracker(_timeProvider);
    tracker.RecordInvalidAttempt(_userId);

    // Each attempt steps forward inside the window, so this fails if the window is measured from
    // the first attempt instead of the most recent one.
    for (var i = 0; i < 10; i++)
    {
      _timeProvider.Advance(TimeSpan.FromMinutes(1));
      tracker.RecordInvalidAttempt(_userId);
    }

    Assert.Equal(11, tracker.GetAttempts(_userId));
  }

  [Fact]
  public void RecordInvalidAttempt_AfterReset_StartsCountingAgain()
  {
    var tracker = new AssistJoinAttemptTracker(_timeProvider);
    tracker.RecordInvalidAttempt(_userId);
    tracker.RecordInvalidAttempt(_userId);

    tracker.Reset(_userId);
    tracker.RecordInvalidAttempt(_userId);

    Assert.Equal(1, tracker.GetAttempts(_userId));
  }

  [Fact]
  public async Task RecordInvalidAttempt_WhenCalledConcurrently_CountsEveryAttempt()
  {
    var tracker = new AssistJoinAttemptTracker(_timeProvider);
    const int attempts = 200;

    await Task.WhenAll(Enumerable.Range(0, attempts)
      .Select(_ => Task.Run(() => tracker.RecordInvalidAttempt(_userId))));

    Assert.Equal(attempts, tracker.GetAttempts(_userId));
  }

  [Fact]
  public void Reset_ClearsOnlyTheGivenUser()
  {
    var tracker = new AssistJoinAttemptTracker(_timeProvider);
    var otherUserId = Guid.NewGuid();
    tracker.RecordInvalidAttempt(_userId);
    tracker.RecordInvalidAttempt(otherUserId);

    tracker.Reset(_userId);

    Assert.Equal(0, tracker.GetAttempts(_userId));
    Assert.Equal(1, tracker.GetAttempts(otherUserId));
  }
}
