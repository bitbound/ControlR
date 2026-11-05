using System.Net;
using ControlR.Libraries.Api.Contracts.FilterSort;
using ModelContextProtocol.Protocol;

namespace ControlR.Mcp.Tests;

public class DeviceToolsTests
{
  private const string DeviceId = "8e20ad7a-1800-48f8-9057-b3b3c609adbe";
  private const string TenantId = HubTestHost.TenantId;

  [Fact]
  public async Task SearchDevices_PostsCamelCaseBodyToSearchRouteAndMapsResponse()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json("""
      {
        "anyDevicesForUser": true,
        "filterCounts": { "onlineDevices": 1, "offlineDevices": 2, "taggedDevices": 0, "untaggedDevices": 3 },
        "totalItems": 3,
        "items": [
          {
            "name": "Sample", "alias": "workstation", "agentVersion": "0.31.2.0",
            "cpuUtilization": 0.5, "id": "8e20ad7a-1800-48f8-9057-b3b3c609adbe",
            "is64Bit": true, "isOnline": true, "lastSeen": "2026-11-03T21:35:49.280793+00:00",
            "osArchitecture": 1, "platform": 1, "processorCount": 16, "connectionId": "abc",
            "osDescription": "Microsoft Windows 10.0.26300",
            "tenantId": "e0b9b1d0-731f-4835-a571-bca20a3b6ea7",
            "totalMemory": 28.9, "totalStorage": 410.16, "usedMemory": 16.5, "usedStorage": 159.08,
            "currentUsers": ["testuser"], "macAddresses": ["0123456789AB"],
            "publicIpV4": "192.168.0.5", "publicIpV6": "", "localIpV4": "192.168.0.5", "localIpV6": "",
            "drives": [], "isOutdated": false, "dnsHostName": "sample",
            "tagIds": ["11111111-1111-1111-1111-111111111111"],
            "customerId": "22222222-2222-2222-2222-222222222222", "customerName": "Acme"
          }
        ]
      }
      """));

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.SearchDevices(searchText: "sample", pageSize: 7, cancellationToken: TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal("POST", request.Method);
    Assert.Equal("/api/v1/devices/search", request.Uri.AbsolutePath);
    Assert.Contains("\"searchText\":\"sample\"", request.Body);
    Assert.Contains("\"pageSize\":7", request.Body);
    Assert.Contains("\"page\":0", request.Body);
    Assert.Equal("test-token-never-logged", request.Headers["x-personal-token"]);

    Assert.True(result.IsSuccess);
    Assert.Equal(3, result.Value!.TotalItems);
    Assert.Equal(1, result.Value.FilterCounts.OnlineDevices);

    var device = Assert.Single(result.Value.Items!);
    Assert.Equal("Sample", device.Name);
    Assert.Equal("workstation", device.Alias);
    Assert.Equal("Acme", device.CustomerName);
    Assert.Equal(Guid.Parse(TenantId), device.TenantId);
    Assert.Equal(
      [Guid.Parse("11111111-1111-1111-1111-111111111111")],
      device.TagIds!.Value.ToArray());
  }

  [Fact]
  public async Task SearchDevices_ForwardsEveryFilterSortAndPagingParameter()
  {
    // Every parameter carries a distinct value so a swapped mapping in the request build reads as a
    // failed assertion rather than a passing default.
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json("""
      {
        "anyDevicesForUser": false,
        "filterCounts": { "onlineDevices": 0, "offlineDevices": 0, "taggedDevices": 0, "untaggedDevices": 0 },
        "totalItems": 0,
        "items": []
      }
      """));

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceTools(HubTestHost.V1(provider), HubTestHost.Config());

    await tools.SearchDevices(
      searchText: "craft",
      page: 2,
      pageSize: 3,
      hideOfflineDevices: true,
      customerIds: [Guid.Parse("33333333-3333-3333-3333-333333333333")],
      tagIds: [Guid.Parse("11111111-1111-1111-1111-111111111111")],
      tagFilterMatchMode: FilterMatchMode.All,
      deviceGroupIds: [Guid.Parse("22222222-2222-2222-2222-222222222222")],
      deviceGroupFilterMatchMode: FilterMatchMode.Any,
      showOnlyUntaggedDevices: true,
      showOnlyUngroupedDevices: true,
      filterDefinitions:
      [
        new DeviceColumnFilter { PropertyName = "osDescription", Operator = "contains", Value = "Windows" },
      ],
      sortDefinitions:
      [
        new DeviceColumnSort { PropertyName = "name", Descending = true, SortOrder = 1 },
      ],
      cancellationToken: TestContext.Current.CancellationToken);

    var body = Assert.Single(handler.Captured).Body;
    Assert.Contains("\"searchText\":\"craft\"", body);
    Assert.Contains("\"page\":2", body);
    Assert.Contains("\"pageSize\":3", body);
    Assert.Contains("\"hideOfflineDevices\":true", body);
    Assert.Contains("\"showOnlyUntaggedDevices\":true", body);
    Assert.Contains("\"showOnlyUngroupedDevices\":true", body);
    Assert.Contains(
      "\"customerIds\":[\"33333333-3333-3333-3333-333333333333\"]",
      body,
      StringComparison.OrdinalIgnoreCase);
    Assert.Contains(
      "\"tagIds\":[\"11111111-1111-1111-1111-111111111111\"]",
      body,
      StringComparison.OrdinalIgnoreCase);
    Assert.Contains(
      "\"deviceGroupIds\":[\"22222222-2222-2222-2222-222222222222\"]",
      body,
      StringComparison.OrdinalIgnoreCase);
    Assert.Contains("\"tagFilterMatchMode\":\"All\"", body);
    Assert.Contains("\"deviceGroupFilterMatchMode\":\"Any\"", body);
    Assert.Contains("\"propertyName\":\"osDescription\"", body);
    Assert.Contains("\"operator\":\"contains\"", body);
    Assert.Contains("\"value\":\"Windows\"", body);
    Assert.Contains("\"propertyName\":\"name\"", body);
    Assert.Contains("\"descending\":true", body);
    Assert.Contains("\"sortOrder\":1", body);
  }

  [Fact]
  public async Task GetDevice_RequestsTheDeviceRouteAndMapsTheResponse()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json("""
      {
        "name": "Sample", "agentVersion": "0.31.2.0", "cpuUtilization": 0, "id": "8e20ad7a-1800-48f8-9057-b3b3c609adbe",
        "is64Bit": true, "isOnline": false, "lastSeen": "2026-11-03T21:35:49+00:00", "osArchitecture": 1,
        "platform": 1, "processorCount": 8, "connectionId": "", "osDescription": "Windows",
        "tenantId": "e0b9b1d0-731f-4835-a571-bca20a3b6ea7", "totalMemory": 16, "totalStorage": 512,
        "usedMemory": 4, "usedStorage": 100, "currentUsers": [], "macAddresses": [], "publicIpV4": "",
        "publicIpV6": "", "localIpV4": "", "localIpV6": "", "drives": [], "isOutdated": false
      }
      """));

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.GetDevice(Guid.Parse(DeviceId), TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal("GET", request.Method);
    Assert.Equal($"/api/v1/devices/{DeviceId}", request.Uri.AbsolutePath);

    Assert.True(result.IsSuccess);
    Assert.False(result.Value!.IsOnline);
  }

  [Fact]
  public async Task GetDesktopSessions_RequestsTheDesktopSessionsRoute()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json("""
      { "items": [ { "areRemoteControlPermissionsGranted": true, "desktopName": "WinSta0\\Default",
        "name": "Console", "processId": 4321, "systemSessionId": 1, "type": "Console", "username": "testuser" } ] }
      """));

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.GetDesktopSessions(Guid.Parse(DeviceId), TestContext.Current.CancellationToken);

    Assert.Equal($"/api/v1/devices/{DeviceId}/desktop-sessions", Assert.Single(handler.Captured).Uri.AbsolutePath);
    var session = Assert.Single(result.Value!.Items);
    Assert.Equal(4321, session.ProcessId);
    Assert.Equal("testuser", session.Username);
  }

  [Fact]
  public async Task GetDesktopSessions_WhenTheDeviceIsOffline_KeepsTheHubMessage()
  {
    // Verified against a live hub. An offline device answers 409, and this endpoint's generated
    // client copies the problem+json detail into Reason, which is the only explanation a tool
    // caller gets. Pin it so a client upgrade that drops the message is caught here.
    var handler = new FakeHubHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
    {
      Content = new StringContent(
        """{ "title": "Conflict", "detail": "Device is currently offline." }""",
        Encoding.UTF8,
        "application/problem+json"),
    });

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.GetDesktopSessions(Guid.Parse(DeviceId), TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
    Assert.Contains("Device is currently offline.", result.Reason);
  }

  [Fact]
  public async Task GetDesktopPreview_ReturnsAnImageContentBlockAndSendsTenantId()
  {
    byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x01, 0x02];
    var handler = new FakeHubHandler(_ => FakeHubHandler.Bytes(jpeg, "image/jpeg"));

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.GetDesktopPreview(
      Guid.Parse(DeviceId),
      4321,
      TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal($"/api/v1/desktop-preview/{DeviceId}/4321", request.Uri.AbsolutePath);
    Assert.Contains($"tenantId={TenantId}", request.Uri.Query);

    var block = Assert.IsType<ImageContentBlock>(Assert.Single(result.Content));
    Assert.Equal("image/jpeg", block.MimeType);
    Assert.Equal(jpeg, block.DecodedData.ToArray());
  }

  [Fact]
  public async Task GetDesktopPreview_WhenHubFails_ReportsTheFailureWithoutThrowing()
  {
    var handler = new FakeHubHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
    {
      Content = new StringContent(
        """{ "title": "Conflict", "detail": "Device is currently offline." }""",
        Encoding.UTF8,
        "application/problem+json"),
    });

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.GetDesktopPreview(
      Guid.Parse(DeviceId),
      4321,
      TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
    Assert.Contains("offline", text.Text, StringComparison.OrdinalIgnoreCase);
  }

  [Fact]
  public async Task GetDesktopPreview_WhenTheFrameIsEmpty_ReportsNoImageWithoutClaimingSuccess()
  {
    // A 200 with a zero-length body is an error to the caller, but the text must not read
    // "IsSuccess: True" under the error flag, which invites retry loops.
    var handler = new FakeHubHandler(_ => FakeHubHandler.Bytes([], "image/jpeg"));

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.GetDesktopPreview(
      Guid.Parse(DeviceId),
      4321,
      TestContext.Current.CancellationToken);

    Assert.True(result.IsError);
    var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
    Assert.Contains("no image data", text.Text, StringComparison.OrdinalIgnoreCase);
    Assert.DoesNotContain("IsSuccess: True", text.Text);
  }

  [Fact]
  public async Task ExecutePwsh_PostsCommandAndTimeoutWithTheConfiguredTenantAndMapsTheResponse()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json(
      """{ "exitCode": 0, "stdout": "desktop\\testuser\r\n", "stdoutTruncated": false, "stderr": "", "stderrTruncated": false, "timedOut": false }"""));

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.ExecutePwsh(
      Guid.Parse(DeviceId),
      "whoami",
      30,
      TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal("POST", request.Method);
    Assert.Equal($"/api/v1/devices/{DeviceId}/pwsh", request.Uri.AbsolutePath);
    Assert.Contains($"tenantId={TenantId}", request.Uri.Query);
    Assert.Contains("\"command\":\"whoami\"", request.Body);
    Assert.Contains("\"timeoutSeconds\":30", request.Body);
    Assert.Equal("test-token-never-logged", request.Headers["x-personal-token"]);

    Assert.True(result.IsSuccess);
    Assert.Equal(0, result.Value!.ExitCode);
    Assert.Equal("desktop\\testuser\r\n", result.Value.Stdout);
    Assert.Equal(string.Empty, result.Value.Stderr);
    Assert.False(result.Value.StdoutTruncated);
    Assert.False(result.Value.StderrTruncated);
    Assert.False(result.Value.TimedOut);
  }

  [Fact]
  public async Task ExecutePwsh_ReportsATimedOutRunAsSuccessCarryingTheTruncationFlags()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json(
      """{ "exitCode": -1, "stdout": "first lines", "stdoutTruncated": true, "stderr": "still running", "stderrTruncated": false, "timedOut": true }"""));

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.ExecutePwsh(
      Guid.Parse(DeviceId),
      "Get-Process",
      1,
      TestContext.Current.CancellationToken);

    Assert.True(result.IsSuccess);
    Assert.True(result.Value!.TimedOut);
    Assert.Equal(-1, result.Value.ExitCode);
    Assert.True(result.Value.StdoutTruncated);
    Assert.False(result.Value.StderrTruncated);
  }

  [Fact]
  public async Task ExecutePwsh_KeepsTheServersFailureTextForAFailedRun()
  {
    // The pwsh client reads the problem+json body, so the server's own words are what a tool caller
    // gets to act on. Pin that a client upgrade keeps handing them through.
    var handler = new FakeHubHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
    {
      Content = new StringContent(
        """{ "title": "Conflict", "detail": "Device is currently offline." }""",
        Encoding.UTF8,
        "application/problem+json"),
    });

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.ExecutePwsh(
      Guid.Parse(DeviceId),
      "whoami",
      30,
      TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
    Assert.Contains("Device is currently offline.", result.Reason);
  }
}
