namespace ControlR.Libraries.Api.Contracts.Enums;

// Persisted as a raw integer and sent over the agent API as a bare number, so the device and the server
// must be built from the same values. Renumbering after a release strands rows and misreads reports.
/// <summary>
/// The state of one device's run of a schedule. Zero is Succeeded. The server records its own actions
/// (waiting, dispatched, gave up at the deadline, denied, cancelled). Only the device reports an
/// execution outcome.
/// </summary>
public enum ScriptRunResultStatus
{
  Succeeded = 0,
  Failed = 1,
  TimedOut = 2,
  Unauthorized = 5,

  /// <summary>
  /// Written when the row is created. The device pulls it while it waits and reports the outcome, or the
  /// deadline ends it.
  /// </summary>
  Created = 6,

  /// <summary>
  /// The server sent the dispatch to the device's connection. The agent has not reported back yet.
  /// </summary>
  Dispatched = 7,

  /// <summary>
  /// The agent reached the job after its cutoff had passed, so the script never ran.
  /// </summary>
  Expired = 9,

  // Scripting was not in the last release, so no shipped build wrote any value here. Cancelled uses 13 to
  // sit above every value a pre-release build wrote, 11 at the most.
  /// <summary>
  /// The server stopped the row before the device reported, because the script was deleted. A device that
  /// already had the text can still report what it observed.
  /// </summary>
  Cancelled = 13
}
