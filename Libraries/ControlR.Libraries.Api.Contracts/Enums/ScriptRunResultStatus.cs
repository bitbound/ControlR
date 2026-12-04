namespace ControlR.Libraries.Api.Contracts.Enums;

// Persisted as a raw integer and sent over the agent API as a bare number, so the device and the server
// must be built from the same values. Renumbering after a release strands rows and misreads reports.
/// <summary>
/// How one device's run of a schedule ended. Zero is Succeeded.
/// </summary>
public enum ScriptRunResultStatus
{
  Succeeded = 0,
  Failed = 1,
  TimedOut = 2,
  DeviceOffline = 3,
  DeviceNotFound = 4,
  Unauthorized = 5,

  /// <summary>
  /// Written when the row is created, before the dispatch is sent. The row's deadline ends this state
  /// if no result arrives.
  /// </summary>
  Pending = 6,

  /// <summary>
  /// The dispatch was sent to the device's connection. The agent has not reported back yet.
  /// </summary>
  Dispatched = 7,

  /// <summary>
  /// The device is still working on this schedule's previous window, so this one passed it by. The rest
  /// of the schedule's devices ran.
  /// </summary>
  StillRunning = 8,

  /// <summary>
  /// The agent reached the job in its queue after the cutoff had passed, so the script never ran.
  /// </summary>
  Expired = 9,

  /// <summary>
  /// The push to the device failed, so the script did not run and catch-up owes its window again. A row
  /// left Pending when its deadline passes is not this; that case cannot tell a lost send from a lost
  /// status update, so it ends as a timeout, which is never replayed.
  /// </summary>
  NotDelivered = 10
}
