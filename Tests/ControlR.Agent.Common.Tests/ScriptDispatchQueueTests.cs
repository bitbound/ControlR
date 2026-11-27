using ControlR.Agent.Common.Services.Pwsh;
using ControlR.Agent.Common.Services.Scripts;
using ControlR.Agent.Shared.Services;
using ControlR.ApiClient;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using ControlR.Libraries.Api.Contracts.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlR.Agent.Common.Tests;

/// <summary>
///   Pins the two decisions the queue makes before a script runs. A redelivered dispatch must not run the
///   same script twice, and a job that waited past its cutoff must report that it never ran rather than
///   run late.
/// </summary>
public class ScriptDispatchQueueTests
{
  [Fact]
  public async Task Handle_WhenTheCutoffHasPassed_ReportsExpiredWithoutRunning()
  {
    var runner = new Mock<IPwshCommandRunner>();
    var api = new Mock<IControlrApi> { DefaultValue = DefaultValue.Mock };
    var options = new Mock<IOptionsAccessor>();
    options.SetupGet(x => x.DeviceId).Returns(Guid.NewGuid());

    ScriptResultRequestDto? uploaded = null;
    api.Setup(x => x.Agent.ScriptResults.UploadScriptResult(It.IsAny<ScriptResultRequestDto>(), It.IsAny<CancellationToken>()))
      .Callback<ScriptResultRequestDto, CancellationToken>((dto, _) => uploaded = dto);

    var handler = new ScriptDispatchHandler(
      runner.Object,
      api.Object,
      Mock.Of<IScriptResultSpool>(),
      options.Object,
      TimeProvider.System,
      NullLogger<ScriptDispatchHandler>.Instance);

    var request = new ScriptDispatchRequestDto(Guid.NewGuid(), "Write-Host 'hi'", TimeSpan.FromMinutes(5), TimeSpan.Zero);
    var job = new ScriptJob(request, DateTimeOffset.UtcNow.AddSeconds(-1));

    await handler.Handle(job, TestContext.Current.CancellationToken);

    Assert.NotNull(uploaded);
    Assert.Equal(ScriptRunResultStatus.Expired, uploaded!.Status);
    Assert.Null(uploaded.ExitCode);
    runner.Verify(
      x => x.Execute(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
      Times.Never);
  }

  [Fact]
  public void TryAdd_WhenTheRunIsAlreadyQueued_ReturnsFalse()
  {
    var queue = new ScriptDispatchQueue(TimeProvider.System);
    var request = new ScriptDispatchRequestDto(Guid.NewGuid(), "Write-Host 'hi'", TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));

    Assert.True(queue.TryAdd(request));
    Assert.False(queue.TryAdd(request));

    // Once the job finishes the id is free again, so a later run of the same schedule is not blocked.
    queue.Complete(request.RunId);
    Assert.True(queue.TryAdd(request));
  }
}