using System.Collections.Concurrent;

namespace ControlR.Web.Server.Services.Assist;

/// <summary>
/// Counts invalid assist code joins per technician so that reconnecting does not restore the
/// budget. Keyed by user id rather than connection id, which is what made the old per-connection
/// counter trivia. Only authenticated technicians holding the Flash Assist permission reach it, so
/// the key space is bounded by the technician population.
/// </summary>
public interface IAssistJoinAttemptTracker
{
  int GetAttempts(Guid userId);

  void RecordInvalidAttempt(Guid userId);

  void Reset(Guid userId);
}

public sealed class AssistJoinAttemptTracker(TimeProvider timeProvider) : IAssistJoinAttemptTracker
{
  // Bounds how long a stray typo is held against a technician who later joins correctly, so a
  // shared workstation does not leave someone permanently one mistake from the cap.
  private static readonly TimeSpan _attemptWindow = TimeSpan.FromMinutes(15);

  private readonly ConcurrentDictionary<Guid, Entry> _entries = new();
  private readonly TimeProvider _timeProvider = timeProvider;

  public int GetAttempts(Guid userId) =>
    _entries.TryGetValue(userId, out var entry) && !IsExpired(entry) ? entry.Attempts : 0;

  public void RecordInvalidAttempt(Guid userId) =>
    _entries.AddOrUpdate(
      userId,
      _ => new Entry(1, _timeProvider.GetUtcNow()),
      (_, existing) => IsExpired(existing)
        ? new Entry(1, _timeProvider.GetUtcNow())
        : existing with { Attempts = existing.Attempts + 1, LastAttemptAt = _timeProvider.GetUtcNow() });

  public void Reset(Guid userId) => _entries.Remove(userId, out _);

  private bool IsExpired(Entry entry) => _timeProvider.GetUtcNow() - entry.LastAttemptAt >= _attemptWindow;

  private sealed record Entry(int Attempts, DateTimeOffset LastAttemptAt);
}
