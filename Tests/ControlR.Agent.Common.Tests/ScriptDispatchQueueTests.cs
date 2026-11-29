using System.Net;
using ControlR.Agent.Common.Services.Pwsh;
using ControlR.Agent.Common.Services.Scripts;
using ControlR.Agent.Shared.Services;
using ControlR.ApiClient;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Libraries.Shared.Constants;
using ControlR.Libraries.Shared.Primitives;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlR.Agent.Common.Tests;

/// <summary>
///   A redelivered dispatch does not run the same script twice, and a job past its cutoff reports that it
///   never ran. A result is written to the spool before its first upload, and a spool write that throws
///   does not cancel the upload.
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
  public async Task Handle_WhenTheSpoolWriteThrows_SavesBeforeUploadingAndStillUploads()
  {
    var runner = new Mock<IPwshCommandRunner>();
    runner
      .Setup(x => x.Execute(
        It.IsAny<string>(),
        It.IsAny<TimeSpan>(),
        It.IsAny<Guid>(),
        It.IsAny<CancellationToken>(),
        It.IsAny<int>()))
      .ReturnsAsync(new Result<PwshExecuteResponseDto>(
        new PwshExecuteResponseDto(0, "ok", false, string.Empty, false, false)));

    var api = new Mock<IControlrApi> { DefaultValue = DefaultValue.Mock };
    var options = new Mock<IOptionsAccessor>();
    options.SetupGet(x => x.DeviceId).Returns(Guid.NewGuid());
    var spool = new Mock<IScriptResultSpool>();
    var order = new List<string>();

    spool
      .Setup(x => x.Save(It.IsAny<ScriptResultRequestDto>()))
      .Returns((ScriptResultRequestDto _) =>
      {
        order.Add("save");
        return Task.FromException(new IOException("The spool directory is unavailable."));
      });

    api
      .Setup(x => x.Agent.ScriptResults.UploadScriptResult(It.IsAny<ScriptResultRequestDto>(), It.IsAny<CancellationToken>()))
      .Returns((ScriptResultRequestDto _, CancellationToken _) =>
      {
        order.Add("upload");
        return Task.FromResult(new ApiResult(true, HttpStatusCode.OK));
      });

    var handler = new ScriptDispatchHandler(
      runner.Object,
      api.Object,
      spool.Object,
      options.Object,
      TimeProvider.System,
      NullLogger<ScriptDispatchHandler>.Instance);

    var request = new ScriptDispatchRequestDto(Guid.NewGuid(), "Write-Host 'hi'", TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
    var job = new ScriptJob(request, DateTimeOffset.UtcNow.AddMinutes(5));

    await handler.Handle(job, TestContext.Current.CancellationToken);

    Assert.Equal(["save", "upload"], order);
    runner.Verify(
      x => x.Execute(
        It.IsAny<string>(),
        It.IsAny<TimeSpan>(),
        It.IsAny<Guid>(),
        It.IsAny<CancellationToken>(),
        AppConstants.PwshMaxBackgroundOutputBytesPerStream),
      Times.Once);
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