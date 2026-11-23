using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DevicePwsh;
using ControlR.Web.Server.Api.V1;
using ControlR.Web.Server.Data.Entities;
using ControlR.Web.Server.Services.DeviceManagement;
using ControlR.Web.Server.Services.Pwsh;
using ControlR.Web.Server.Tests.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Reflection;
using System.Security.Claims;

namespace ControlR.Web.Server.Tests.V1;

/// <summary>
/// The controller's own logic for the device PowerShell endpoint, with the dispatcher mocked. What is
/// pinned here lives in the controller and nowhere else: the input bounds, the tenant resolution guard,
/// and the outcome-to-status table the MCP reads (offline 409, no answer 502, canceled wait 408, agent
/// refusal carrying the agent's own code and text). The dispatcher's hub behavior is not exercised.
/// <para>
/// Test names are prefixed with the action method name, which is also the grouping, since member
/// ordering keeps them alphabetical.
/// </para>
/// </summary>
public class DevicePwshV1ControllerTests(ITestOutputHelper testOutput)
{
  private readonly ITestOutputHelper _testOutput = testOutput;

  /// <summary>
  /// A succeeded outcome whose value is null answers 500 rather than dereferencing the payload.
  /// </summary>
  [Fact]
  public async Task RunPwsh_OutcomeWithoutPayload_ReturnsInternalServerError()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var (controller, tenant, dispatcher) = await CreateHarnessAsync(scope, "pwsh-no-payload@test.local");

    dispatcher
      .Setup(x => x.Execute(
        It.IsAny<ClaimsPrincipal>(),
        It.IsAny<Guid>(),
        It.IsAny<string>(),
        It.IsAny<int>(),
        It.IsAny<CancellationToken>(),
        It.IsAny<Guid?>()))
      .ReturnsAsync(new DeviceOperationOutcome<PwshExecuteResponseDto>(
        DeviceOperationFailure.None,
        null,
        null));

    var result = await controller.RunPwsh(
      Guid.NewGuid(),
      tenant.Id,
      new PwshExecutionRequestDto("Get-Process", 30),
      TestContext.Current.CancellationToken);

    ProblemDetailsAsserts.AssertProblem(
      result,
      StatusCodes.Status500InternalServerError,
      "Internal server error.",
      "The remote device returned an unexpected response.");
  }

  /// <summary>
  /// <see cref="RequireTenantIdActionConvention"/> matches the tenantId parameter by name and type, so a
  /// rename would silently drop the empty-id 400. This pins the action still takes it, required.
  /// </summary>
  [Fact]
  public void RunPwsh_TakesARequiredTenantIdParameter()
  {
    var actions = typeof(DevicePwshController)
      .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
      .Where(x => x.IsDefined(typeof(HttpMethodAttribute), inherit: false))
      .ToArray();

    var action = Assert.Single(actions);

    var tenantId = Assert.Single(
      action.GetParameters(),
      x => x.Name == "tenantId" && x.ParameterType == typeof(Guid));

    Assert.False(tenantId.HasDefaultValue);
  }

  [Theory]
  [InlineData(OperationFailureCode.NotFound, StatusCodes.Status404NotFound)]
  [InlineData(OperationFailureCode.PermissionDenied, StatusCodes.Status403Forbidden)]
  [InlineData(OperationFailureCode.InvalidInput, StatusCodes.Status400BadRequest)]
  [InlineData(OperationFailureCode.DeviceFailure, StatusCodes.Status502BadGateway)]
  [InlineData(OperationFailureCode.AlreadyExists, StatusCodes.Status409Conflict)]
  [InlineData(OperationFailureCode.DeviceBusy, StatusCodes.Status409Conflict)]
  [InlineData(OperationFailureCode.Unknown, StatusCodes.Status409Conflict)]
  public async Task RunPwsh_WhenAgentReportsAFailureCode_ReturnsThatCodesStatus(
    OperationFailureCode code,
    int expectedStatus)
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var (controller, tenant, dispatcher) = await CreateHarnessAsync(scope, "pwsh-coded-failure@test.local");
    SetupDispatch(dispatcher, new DeviceOperationOutcome<PwshExecuteResponseDto>(
      DeviceOperationFailure.RemoteFailure,
      "the agent's own reason",
      null)
    {
      Code = code,
    });

    var result = await controller.RunPwsh(
      Guid.NewGuid(),
      tenant.Id,
      new PwshExecutionRequestDto("Get-Process", 30),
      TestContext.Current.CancellationToken);

    var problem = ProblemDetailsAsserts.AssertProblem(
      result,
      expectedStatus,
      ExpectedTitle(expectedStatus),
      "the agent's own reason");
    Assert.Equal(code, problem.Extensions["failureCode"]);
  }

  /// <summary>
  /// A code from a newer agent than this server knows must not throw; it lands in the default arm.
  /// </summary>
  [Fact]
  public async Task RunPwsh_WhenAgentReportsAnUnknownFailureCode_ReturnsConflictWithTheAgentsReason()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var (controller, tenant, dispatcher) = await CreateHarnessAsync(scope, "pwsh-future-code@test.local");
    SetupDispatch(dispatcher, new DeviceOperationOutcome<PwshExecuteResponseDto>(
      DeviceOperationFailure.RemoteFailure,
      "a reason from a newer agent",
      null)
    {
      Code = (OperationFailureCode)999_999,
    });

    var result = await controller.RunPwsh(
      Guid.NewGuid(),
      tenant.Id,
      new PwshExecutionRequestDto("Get-Process", 30),
      TestContext.Current.CancellationToken);

    ProblemDetailsAsserts.AssertProblem(
      result,
      StatusCodes.Status409Conflict,
      "Conflict.",
      "a reason from a newer agent");
  }

  [Fact]
  public async Task RunPwsh_WhenCallerLacksDeviceAccess_Forbids()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var (controller, tenant, dispatcher) = await CreateHarnessAsync(scope, "pwsh-forbidden@test.local");
    SetupDispatch(dispatcher, new DeviceOperationOutcome<PwshExecuteResponseDto>(
      DeviceOperationFailure.Forbidden,
      null,
      null));

    var result = await controller.RunPwsh(
      Guid.NewGuid(),
      tenant.Id,
      new PwshExecutionRequestDto("Get-Process", 30),
      TestContext.Current.CancellationToken);

    Assert.IsType<ForbidResult>(result);
  }

  /// <summary>
  /// The dispatcher already scopes its device load by tenant, so a caller naming a foreign tenant must
  /// be refused before the dispatcher sees the request at all.
  /// </summary>
  [Fact]
  public async Task RunPwsh_WhenCallerNamesAnotherTenant_ForbidsWithoutDispatching()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var (controller, _, dispatcher) = await CreateHarnessAsync(scope, "pwsh-wrong-tenant@test.local");

    var result = await controller.RunPwsh(
      Guid.NewGuid(),
      Guid.NewGuid(),
      new PwshExecutionRequestDto("Get-Process", 30),
      TestContext.Current.CancellationToken);

    Assert.IsType<ForbidResult>(result);
    VerifyNeverDispatched(dispatcher);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   ")]
  public async Task RunPwsh_WhenCommandIsBlank_ReturnsBadRequestWithoutDispatching(string? command)
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var (controller, tenant, dispatcher) = await CreateHarnessAsync(scope, "pwsh-blank-command@test.local");

    var result = await controller.RunPwsh(
      Guid.NewGuid(),
      tenant.Id,
      new PwshExecutionRequestDto(command!, 30),
      TestContext.Current.CancellationToken);

    ProblemDetailsAsserts.AssertProblem(
      result,
      StatusCodes.Status400BadRequest,
      "Invalid request.",
      "A command is required.");
    VerifyNeverDispatched(dispatcher);
  }

  [Theory]
  [InlineData(DeviceOperationFailure.DeviceNotFound, StatusCodes.Status404NotFound)]
  [InlineData(DeviceOperationFailure.DeviceOffline, StatusCodes.Status409Conflict)]
  [InlineData(DeviceOperationFailure.NoResponse, StatusCodes.Status502BadGateway)]
  [InlineData(DeviceOperationFailure.Cancelled, StatusCodes.Status408RequestTimeout)]
  [InlineData(DeviceOperationFailure.Unexpected, StatusCodes.Status500InternalServerError)]
  public async Task RunPwsh_WhenDispatchReportsAFailure_ReturnsThatStatus(
    DeviceOperationFailure failure,
    int expectedStatus)
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var (controller, tenant, dispatcher) = await CreateHarnessAsync(scope, "pwsh-dispatch-failure@test.local");
    SetupDispatch(dispatcher, new DeviceOperationOutcome<PwshExecuteResponseDto>(failure, null, null));

    var result = await controller.RunPwsh(
      Guid.NewGuid(),
      tenant.Id,
      new PwshExecutionRequestDto("Get-Process", 30),
      TestContext.Current.CancellationToken);

    var problem = ProblemDetailsAsserts.AssertProblem(
      result,
      expectedStatus,
      ExpectedTitle(expectedStatus),
      ExpectedDispatchFailureDetail(failure));

    // The offline problem is the one failure that ships a machine-readable code without a remote code.
    if (failure == DeviceOperationFailure.DeviceOffline)
    {
      Assert.Equal(OperationFailureCode.DeviceOffline, problem.Extensions["failureCode"]);
    }
  }

  /// <summary>
  /// The positional mapping into the V1 DTO is where a swapped pair of fields would hide, so the
  /// success case asserts every field by value rather than only the status.
  /// </summary>
  [Fact]
  public async Task RunPwsh_WhenTheRequestIsUsable_ReturnsOkWithMappedOutput()
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var (controller, tenant, dispatcher) = await CreateHarnessAsync(scope, "pwsh-success@test.local");
    var deviceId = Guid.NewGuid();
    SetupDispatch(dispatcher, new DeviceOperationOutcome<PwshExecuteResponseDto>(
      DeviceOperationFailure.None,
      null,
      new PwshExecuteResponseDto(
        ExitCode: 3,
        Stdout: "the output",
        StdoutTruncated: true,
        Stderr: "the errors",
        StderrTruncated: false,
        TimedOut: true)));

    var result = await controller.RunPwsh(
      deviceId,
      tenant.Id,
      new PwshExecutionRequestDto("Get-Process", 30),
      TestContext.Current.CancellationToken);

    var ok = Assert.IsType<OkObjectResult>(result);
    var dto = Assert.IsType<PwshExecutionResponseDto>(ok.Value);
    Assert.Equal(3, dto.ExitCode);
    Assert.Equal("the output", dto.Stdout);
    Assert.True(dto.StdoutTruncated);
    Assert.Equal("the errors", dto.Stderr);
    Assert.False(dto.StderrTruncated);
    Assert.True(dto.TimedOut);

    dispatcher.Verify(
      x => x.Execute(
        It.IsAny<ClaimsPrincipal>(),
        deviceId,
        "Get-Process",
        30,
        It.IsAny<CancellationToken>(),
        tenant.Id),
      Times.Once());
  }

  [Theory]
  [InlineData(0)]
  [InlineData(-5)]
  [InlineData(301)]
  public async Task RunPwsh_WhenTimeoutIsOutOfRange_ReturnsBadRequestWithoutDispatching(int timeoutSeconds)
  {
    await using var testApp = await TestAppBuilder.CreateTestApp(_testOutput);
    using var scope = testApp.CreateScope();
    var (controller, tenant, dispatcher) = await CreateHarnessAsync(scope, "pwsh-bad-timeout@test.local");

    var result = await controller.RunPwsh(
      Guid.NewGuid(),
      tenant.Id,
      new PwshExecutionRequestDto("Get-Process", timeoutSeconds),
      TestContext.Current.CancellationToken);

    ProblemDetailsAsserts.AssertProblem(
      result,
      StatusCodes.Status400BadRequest,
      "Invalid request.",
      "Timeout seconds must be between 1 and 300.");
    VerifyNeverDispatched(dispatcher);
  }

  /// <summary>
  /// A controller wired to an authenticated tenant caller and a mocked dispatcher. No device row is
  /// needed because the dispatcher, which owns the device load, is replaced.
  /// </summary>
  private static async Task<(DevicePwshController Controller, Tenant Tenant, Mock<IDevicePwshDispatcher> Dispatcher)>
    CreateHarnessAsync(IServiceScope scope, string userEmail)
  {
    var (callerController, tenant, _) = await scope.CreateControllerWithTestData<DevicePwshController>(
      userEmail: userEmail);

    // The caller context is reused rather than rebuilt, because it already carries the tenant claims.
    var dispatcher = new Mock<IDevicePwshDispatcher>();
    var controller = new DevicePwshController(dispatcher.Object, NullLogger<DevicePwshController>.Instance)
    {
      ControllerContext = callerController.ControllerContext,
    };

    return (controller, tenant, dispatcher);
  }

  private static string? ExpectedDispatchFailureDetail(DeviceOperationFailure failure)
  {
    return failure switch
    {
      DeviceOperationFailure.DeviceOffline => "Device is currently offline.",
      DeviceOperationFailure.NoResponse => "The device did not return a result.",
      DeviceOperationFailure.Cancelled => "The wait for the remote device was canceled.",
      DeviceOperationFailure.Unexpected => "An error occurred while executing the PowerShell command.",
      _ => null,
    };
  }

  /// <summary>
  /// The title each of these statuses carries, taken from the shared table.
  /// </summary>
  private static string ExpectedTitle(int statusCode)
  {
    return statusCode switch
    {
      StatusCodes.Status400BadRequest => "Invalid request.",
      StatusCodes.Status403Forbidden => "Forbidden.",
      StatusCodes.Status404NotFound => "Not found.",
      StatusCodes.Status408RequestTimeout => "Request timed out.",
      StatusCodes.Status409Conflict => "Conflict.",
      StatusCodes.Status500InternalServerError => "Internal server error.",
      StatusCodes.Status502BadGateway => "Bad gateway.",
      _ => throw new ArgumentOutOfRangeException(nameof(statusCode), statusCode, null),
    };
  }

  private static void SetupDispatch(
    Mock<IDevicePwshDispatcher> dispatcher,
    DeviceOperationOutcome<PwshExecuteResponseDto> outcome)
  {
    dispatcher
      .Setup(x => x.Execute(
        It.IsAny<ClaimsPrincipal>(),
        It.IsAny<Guid>(),
        It.IsAny<string>(),
        It.IsAny<int>(),
        It.IsAny<CancellationToken>(),
        It.IsAny<Guid?>()))
      .ReturnsAsync(outcome);
  }

  private static void VerifyNeverDispatched(Mock<IDevicePwshDispatcher> dispatcher)
  {
    dispatcher.Verify(
      x => x.Execute(
        It.IsAny<ClaimsPrincipal>(),
        It.IsAny<Guid>(),
        It.IsAny<string>(),
        It.IsAny<int>(),
        It.IsAny<CancellationToken>(),
        It.IsAny<Guid?>()),
      Times.Never());
  }
}
