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

  private readonly Dictionary<Guid, Entry> _entries = [];

  // One lock over all three operations so a record in flight cannot re-create an entry that a
  // consent-approval Reset just removed.
  private readonly Lock _lock = new();
  private readonly TimeProvider _timeProvider = timeProvider;

  public int GetAttempts(Guid userId)
  {
    lock (_lock)
    {
      if (!_entries.TryGetValue(userId, out var entry))
      {
        return 0;
      }

      if (IsExpired(entry))
      {
        // Evict on read. There is no background sweep, so an expired entry would otherwise sit
        // in the dictionary until this user retries or gets a consent approval.
        _entries.Remove(userId);
        return 0;
      }

      return entry.Attempts;
    }
  }

  public void RecordInvalidAttempt(Guid userId)
  {
    lock (_lock)
    {
      var now = _timeProvider.GetUtcNow();
      _entries[userId] = _entries.TryGetValue(userId, out var existing) && !IsExpired(existing)
        ? existing with { Attempts = existing.Attempts + 1, LastAttemptAt = now }
        : new Entry(1, now);
    }
  }

  public void Reset(Guid userId)
  {
    lock (_lock)
    {
      _entries.Remove(userId);
    }
  }

  private bool IsExpired(Entry entry) => _timeProvider.GetUtcNow() - entry.LastAttemptAt >= _attemptWindow;

  private sealed record Entry(int Attempts, DateTimeOffset LastAttemptAt);
}
