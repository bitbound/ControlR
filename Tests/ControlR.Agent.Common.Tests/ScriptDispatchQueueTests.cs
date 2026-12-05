using System.Net;
using ControlR.Agent.Common.Services.Pwsh;
using ControlR.Agent.Common.Services.Scripts;
using ControlR.Agent.Shared.Services;
using ControlR.ApiClient;
using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.AgentApi;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Libraries.Shared.Primitives;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlR.Agent.Common.Tests;

/// <summary>
///   A redelivered dispatch does not run the same script twice, in this process lifetime or across a
///   restart, and one run per schedule is in flight at a time. The run is recorded in the ledger before
///   execution, a marker write that throws refuses the run, and a job past its cutoff reports Expired
///   without running.
/// </summary>
public class ScriptDispatchQueueTests
{
  [Fact]
  public async Task Handle_MarksTheRunStartedBeforeExecuting()
  {
    var order = new List<string>();
    var runner = new Mock<IPwshCommandRunner>();
    runner
      .Setup(x => x.Execute(
        It.IsAny<string>(),
        It.IsAny<TimeSpan>(),
        It.IsAny<Guid>(),
        It.IsAny<CancellationToken>(),
        It.IsAny<int>()))
      .Returns(() =>
      {
        order.Add("execute");
        return Task.FromResult(new Result<PwshExecuteResponseDto>(
          new PwshExecuteResponseDto(0, "ok", false, string.Empty, false, false)));
      });

    var ledger = new Mock<IScriptRunLedger>();
    ledger
      .Setup(x => x.MarkStarted(It.IsAny<Guid>()))
      .Returns((Guid _) =>
      {
        order.Add("mark");
        return Task.CompletedTask;
      });

    var api = new Mock<IControlrApi> { DefaultValue = DefaultValue.Mock };
    ScriptResultRequestDto? executedUpload = null;
    api
      .Setup(x => x.Agent.ScriptResults.UploadScriptResult(It.IsAny<ScriptResultRequestDto>(), It.IsAny<CancellationToken>()))
      .Returns((ScriptResultRequestDto dto, CancellationToken _) =>
      {
        executedUpload = dto;
        order.Add("upload");
        return Task.FromResult(new ApiResult(true, HttpStatusCode.OK));
      });

    var options = new Mock<IOptionsAccessor>();
    options.SetupGet(x => x.DeviceId).Returns(Guid.NewGuid());

    var handler = new ScriptDispatchHandler(
      runner.Object,
      api.Object,
      Mock.Of<IScriptResultSpool>(),
      ledger.Object,
      options.Object,
      TimeProvider.System,
      NullLogger<ScriptDispatchHandler>.Instance);

    var request = CreateRequest();
    var job = new ScriptJob(request, DateTimeOffset.UtcNow.AddMinutes(5));

    Assert.True(await handler.Handle(job, TestContext.Current.CancellationToken));

    Assert.Equal(["mark", "execute", "upload"], order);
    Assert.Equal("Write-Host 'hi'", executedUpload!.Command);
    Assert.Equal(300, executedUpload.TimeoutSeconds);
  }

  [Fact]
  public async Task Handle_WhenTheCutoffHasPassed_ReportsExpiredWithoutRunning()
  {
    var runner = new Mock<IPwshCommandRunner>();
    var api = new Mock<IControlrApi> { DefaultValue = DefaultValue.Mock };
    var options = new Mock<IOptionsAccessor>();
    options.SetupGet(x => x.DeviceId).Returns(Guid.NewGuid());
    var ledger = new Mock<IScriptRunLedger>();

    ScriptResultRequestDto? uploaded = null;
    api.Setup(x => x.Agent.ScriptResults.UploadScriptResult(It.IsAny<ScriptResultRequestDto>(), It.IsAny<CancellationToken>()))
      .Callback<ScriptResultRequestDto, CancellationToken>((dto, _) => uploaded = dto);

    var handler = new ScriptDispatchHandler(
      runner.Object,
      api.Object,
      Mock.Of<IScriptResultSpool>(),
      ledger.Object,
      options.Object,
      TimeProvider.System,
      NullLogger<ScriptDispatchHandler>.Instance);

    var request = CreateRequest();
    var job = new ScriptJob(request, DateTimeOffset.UtcNow.AddSeconds(-1));

    Assert.True(await handler.Handle(job, TestContext.Current.CancellationToken));

    Assert.NotNull(uploaded);
    Assert.Equal(ScriptRunResultStatus.Expired, uploaded!.Status);
    Assert.Null(uploaded.ExitCode);
    Assert.Equal("Write-Host 'hi'", uploaded.Command);
    Assert.Equal(300, uploaded.TimeoutSeconds);
    runner.Verify(
      x => x.Execute(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
      Times.Never);
    ledger.Verify(x => x.MarkStarted(It.IsAny<Guid>()), Times.Once);
  }

  [Fact]
  public async Task Handle_WhenTheMarkerWriteFails_DeclinesSilentlyWithoutExecuting()
  {
    var runner = new Mock<IPwshCommandRunner>();
    var ledger = new Mock<IScriptRunLedger>();
    ledger
      .Setup(x => x.MarkStarted(It.IsAny<Guid>()))
      .ThrowsAsync(new IOException("The ledger directory is unavailable."));

    var api = new Mock<IControlrApi> { DefaultValue = DefaultValue.Mock };
    ScriptResultRequestDto? uploaded = null;
    api
      .Setup(x => x.Agent.ScriptResults.UploadScriptResult(It.IsAny<ScriptResultRequestDto>(), It.IsAny<CancellationToken>()))
      .Callback<ScriptResultRequestDto, CancellationToken>((dto, _) => uploaded = dto)
      .ReturnsAsync(new ApiResult(true, HttpStatusCode.OK));

    var options = new Mock<IOptionsAccessor>();
    options.SetupGet(x => x.DeviceId).Returns(Guid.NewGuid());
    var spool = new Mock<IScriptResultSpool>();

    var handler = new ScriptDispatchHandler(
      runner.Object,
      api.Object,
      spool.Object,
      ledger.Object,
      options.Object,
      TimeProvider.System,
      NullLogger<ScriptDispatchHandler>.Instance);

    var request = CreateRequest();
    var job = new ScriptJob(request, DateTimeOffset.UtcNow.AddMinutes(5));

    Assert.False(await handler.Handle(job, TestContext.Current.CancellationToken));

    // The decline is silent: nothing is spooled or uploaded and the script never runs, so a real result
    // already spooled for this run is not clobbered.
    Assert.Null(uploaded);
    spool.Verify(x => x.Save(It.IsAny<ScriptResultRequestDto>()), Times.Never);
    runner.Verify(
      x => x.Execute(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>(), It.IsAny<int>()),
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
      Mock.Of<IScriptRunLedger>(),
      options.Object,
      TimeProvider.System,
      NullLogger<ScriptDispatchHandler>.Instance);

    var request = CreateRequest();
    var job = new ScriptJob(request, DateTimeOffset.UtcNow.AddMinutes(5));

    Assert.True(await handler.Handle(job, TestContext.Current.CancellationToken));

    Assert.Equal(["save", "upload"], order);
    runner.Verify(
      x => x.Execute(
        It.IsAny<string>(),
        It.IsAny<TimeSpan>(),
        It.IsAny<Guid>(),
        It.IsAny<CancellationToken>(),
        DtoLimits.ScriptResultOutputMaxLength),
      Times.Once);
  }

  [Fact]
  public void TryAdd_WhenAnotherRunOfTheSameScheduleIsInFlight_ReturnsFalse()
  {
    var queue = new ScriptDispatchQueue(TimeProvider.System, Mock.Of<IScriptRunLedger>());
    var scheduleId = Guid.NewGuid();
    var first = CreateRequest() with { ScheduleId = scheduleId };
    var second = CreateRequest() with { ScheduleId = scheduleId };

    Assert.True(queue.TryAdd(first));
    Assert.False(queue.TryAdd(second));

    queue.Complete(first.RunId);
    Assert.True(queue.TryAdd(second));
  }

  [Fact]
  public void TryAdd_WhenTheLedgerRemembersTheRunFromBeforeARestart_ReturnsFalse()
  {
    var request = CreateRequest();
    var ledger = new Mock<IScriptRunLedger>();
    ledger.Setup(x => x.HasStarted(request.RunId)).Returns(true);
    var queue = new ScriptDispatchQueue(TimeProvider.System, ledger.Object);

    Assert.False(queue.TryAdd(request));
  }

  [Fact]
  public void TryAdd_WhenTheRunIsAlreadyQueued_ReturnsFalse()
  {
    var queue = new ScriptDispatchQueue(TimeProvider.System, Mock.Of<IScriptRunLedger>());
    var request = CreateRequest();

    Assert.True(queue.TryAdd(request));
    Assert.False(queue.TryAdd(request));

    // Complete frees the in-flight set, so a later run of the same schedule is not blocked.
    queue.Complete(request.RunId);
    Assert.True(queue.TryAdd(request));
  }

  private static ScriptDispatchRequestDto CreateRequest()
  {
    return new ScriptDispatchRequestDto(
      Guid.NewGuid(),
      Guid.NewGuid(),
      "Write-Host 'hi'",
      TimeSpan.FromMinutes(5),
      TimeSpan.FromMinutes(5));
  }
}
