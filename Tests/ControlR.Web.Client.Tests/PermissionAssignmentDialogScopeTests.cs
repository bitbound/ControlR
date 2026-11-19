using Bunit;
using ControlR.ApiClient;
using ControlR.Libraries.Api.Contracts.Authz;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.PermissionAssignments;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Web.Client.Components.Dialogs;
using ControlR.Web.Client.Components.Shared;
using ControlR.Web.Client.StateManagement.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MudBlazor;
using MudBlazor.Services;

namespace ControlR.Web.Client.Tests;

/// <summary>
/// Pins that editing an assignment whose permission is absent from the (filtered) catalog keeps the
/// grant's original scope. Hiding an experimental permission must not widen a device-scoped grant to
/// tenant-wide when the dialog is saved.
/// </summary>
public class PermissionAssignmentDialogScopeTests
{
  [Fact]
  public async Task Save_PreservesExistingScope_WhenPermissionMissingFromCatalog()
  {
    await using var ctx = new BunitContext();
    ctx.JSInterop.Mode = JSRuntimeMode.Loose;
    ctx.Services.AddMudServices();
    ctx.Services.AddSingleton(Mock.Of<ISnackbar>());
    ctx.Services.AddSingleton<ILogger<PermissionAssignmentDialog>>(NullLogger<PermissionAssignmentDialog>.Instance);

    var assignmentId = Guid.NewGuid();
    var tenantId = Guid.NewGuid();
    var principalId = Guid.NewGuid();
    var deviceId = Guid.NewGuid();

    var existing = new PermissionAssignmentDto(
      assignmentId,
      PermissionPrincipalKind.User,
      principalId,
      PermissionNames.DeviceScriptExecute,
      PermissionEffect.Allow,
      PermissionScopeKind.Device,
      deviceId,
      Notes: null,
      IsEnabled: true,
      CreatedAt: DateTimeOffset.UtcNow);

    // The catalog the dialog reads omits DeviceScriptExecute, the flags-off state produced by the
    // experimental-feature filter. Another entry keeps Items non-empty so no refresh is attempted.
    var catalog = new List<PermissionCatalogEntryDto>
    {
      new(PermissionNames.DeviceRead, "Read Device", "Devices", string.Empty,
        [PermissionScopeKind.Device, PermissionScopeKind.Tenant], SelfRemovable: true),
    };
    var catalogStore = new Mock<IPermissionCatalogStore>();
    catalogStore.Setup(x => x.Items).Returns(catalog);
    catalogStore.Setup(x => x.Refresh()).Returns(Task.CompletedTask);
    ctx.Services.AddSingleton(catalogStore.Object);

    UpdatePermissionAssignmentRequestDto? captured = null;
    var api = new Mock<IControlrApi> { DefaultValue = DefaultValue.Mock };
    api.Setup(x => x.V1.PermissionAssignments.Update(
        assignmentId, tenantId, It.IsAny<UpdatePermissionAssignmentRequestDto>(), It.IsAny<CancellationToken>()))
      .Callback<Guid, Guid, UpdatePermissionAssignmentRequestDto, CancellationToken>(
        (_, _, request, _) => captured = request)
      .ReturnsAsync(ApiResult.Ok(existing));
    ctx.Services.AddSingleton(api.Object);

    // The scope-target picker carries device/auth dependencies of its own; the dialog's saved scope
    // is what this test pins, so the picker is stubbed out.
    ctx.ComponentFactories.AddStub<ScopeAutocomplete>();

    // MudDialog only renders inside a dialog provider, so show the dialog the way the app does.
    var provider = ctx.Render<MudDialogProvider>();
    var dialogService = ctx.Services.GetRequiredService<IDialogService>();
    var parameters = new DialogParameters
    {
      { nameof(PermissionAssignmentDialog.ExistingAssignment), existing },
      { nameof(PermissionAssignmentDialog.PrincipalId), principalId },
      { nameof(PermissionAssignmentDialog.PrincipalKind), PermissionPrincipalKind.User },
      { nameof(PermissionAssignmentDialog.TenantId), tenantId },
    };
    _ = await dialogService.ShowAsync<PermissionAssignmentDialog>(
      "Edit assignment", parameters, PermissionAssignmentDialog.DefaultOptions);

    provider.WaitForAssertion(
      () => Assert.Contains(provider.FindAll("button"), b => b.TextContent.Contains("Save")),
      TimeSpan.FromSeconds(3));
    var save = provider.FindAll("button").First(b => b.TextContent.Contains("Save"));
    await provider.InvokeAsync(() => save.Click());
    provider.WaitForAssertion(() => Assert.NotNull(captured), TimeSpan.FromSeconds(3));

    Assert.Equal(PermissionNames.DeviceScriptExecute, captured!.PermissionName);
    Assert.Equal(PermissionScopeKind.Device, captured.ScopeKind);
    Assert.Equal(deviceId, captured.ScopeId);
  }
}