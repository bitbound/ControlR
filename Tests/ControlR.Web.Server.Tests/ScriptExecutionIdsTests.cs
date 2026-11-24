using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;

namespace ControlR.Web.Server.Tests;

/// <summary>
///   Pins the execution id derivation that lets a batched push carry one uniform payload. Both the server
///   and the agent compute it independently, so it must be stable for a run and device and distinct across
///   them, or a result would key the wrong row.
/// </summary>
public class ScriptExecutionIdsTests
{
  [Fact]
  public void For_DiffersByDeviceAndByRun()
  {
    var runId = Guid.NewGuid();
    var deviceA = Guid.NewGuid();
    var deviceB = Guid.NewGuid();

    Assert.NotEqual(ScriptExecutionIds.For(runId, deviceA), ScriptExecutionIds.For(runId, deviceB));
    Assert.NotEqual(ScriptExecutionIds.For(runId, deviceA), ScriptExecutionIds.For(Guid.NewGuid(), deviceA));
  }

  [Fact]
  public void For_IsDeterministicForTheSameRunAndDevice()
  {
    var runId = Guid.NewGuid();
    var deviceId = Guid.NewGuid();

    Assert.Equal(ScriptExecutionIds.For(runId, deviceId), ScriptExecutionIds.For(runId, deviceId));
  }
}