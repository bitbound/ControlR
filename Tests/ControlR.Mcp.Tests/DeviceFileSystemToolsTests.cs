using System.Net;
using ControlR.Libraries.Api.Contracts.Enums;

namespace ControlR.Mcp.Tests;

public class DeviceFileSystemToolsTests
{
  private const string DeviceId = "8e20ad7a-1800-48f8-9057-b3b3c609adbe";
  private const string TenantId = HubTestHost.TenantId;

  [Fact]
  public async Task ListDeviceLogs_UnwrapsTheLogFileGroupsEnvelope()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json("""
      {
        "logFileGroups": [
          {
            "groupName": "Agent", "kind": 0, "username": null,
            "logFiles": [
              { "fileName": "agent.log", "fullPath": "/var/log/controlr/agent.log",
                "size": 2048, "lastModified": "2026-11-03T21:00:00+00:00" }
            ]
          },
          {
            "groupName": "DesktopClient-Jared", "kind": 2, "username": "Jared",
            "logFiles": []
          }
        ]
      }
      """));

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceFileSystemTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.ListDeviceLogs(
      Guid.Parse(DeviceId),
      TestContext.Current.CancellationToken);

    Assert.Equal($"/api/v1/device-file-system/logs/{DeviceId}", Assert.Single(handler.Captured).Uri.AbsolutePath);

    Assert.True(result.IsSuccess);
    Assert.Equal(2, result.Value!.Count);

    var agent = result.Value[0];
    Assert.Equal("Agent", agent.GroupName);
    Assert.Equal(LogKind.Agent, agent.Kind);
    var file = Assert.Single(agent.LogFiles);
    Assert.Equal("agent.log", file.FileName);
    Assert.Equal(2048, file.Size);

    Assert.Equal("Jared", result.Value[1].Username);
    Assert.Empty(result.Value[1].LogFiles);
  }

  [Fact]
  public async Task ListDeviceLogs_WhenTheHubFails_KeepsTheStatusCodeForTheCaller()
  {
    var handler = new FakeHubHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
    {
      Content = new StringContent(
        """{ "title": "Conflict", "detail": "Device is currently offline." }""",
        Encoding.UTF8,
        "application/problem+json"),
    });

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceFileSystemTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.ListDeviceLogs(
      Guid.Parse(DeviceId),
      TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Null(result.Value);
    Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);

    // Unlike the file-system endpoints, this one's generated client does not read the problem+json
    // body, so Reason falls back to the status-code message and the status code is the only
    // machine-readable signal a tool caller gets.
    Assert.Contains("409", result.Reason);
  }

  [Fact]
  public async Task GetDirectoryContents_SendsTenantIdAsQueryAndDeviceInBody()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json("""
      { "items": [ { "name": "notes.txt", "fullPath": "/tmp/notes.txt", "isDirectory": false,
        "size": 12, "lastModified": "2026-11-03T20:00:00+00:00", "isHidden": false, "canRead": true,
        "canWrite": true, "hasSubfolders": false } ], "directoryExists": true }
      """));

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceFileSystemTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.GetDirectoryContents(
      Guid.Parse(DeviceId),
      "/tmp",
      TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal("POST", request.Method);
    Assert.Equal("/api/v1/device-file-system/contents", request.Uri.AbsolutePath);
    Assert.Contains($"tenantId={TenantId}", request.Uri.Query);
    Assert.Contains($"\"deviceId\":\"{DeviceId}\"", request.Body);
    Assert.Contains("\"directoryPath\":\"/tmp\"", request.Body);

    Assert.True(result.IsSuccess);
    Assert.True(result.Value!.DirectoryExists);
    Assert.Equal("notes.txt", Assert.Single(result.Value.Items).Name);
  }

  [Fact]
  public async Task GetDeviceLogContents_SendsKindFileNameAndUsernameAndOmitsAnAbsentUsername()
  {
    var handler = new FakeHubHandler(
      _ => FakeHubHandler.Json("\"2026-11-03 started\\n\""),
      _ => FakeHubHandler.Json("\"2026-11-03 started\\n\""));

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceFileSystemTools(HubTestHost.V1(provider), HubTestHost.Config());

    var withUser = await tools.GetDeviceLogContents(
      Guid.Parse(DeviceId),
      LogKind.DesktopClient,
      "client.log",
      "Jared",
      TestContext.Current.CancellationToken);

    var withoutUser = await tools.GetDeviceLogContents(
      Guid.Parse(DeviceId),
      LogKind.Agent,
      "agent.log",
      username: null,
      cancellationToken: TestContext.Current.CancellationToken);

    Assert.Equal($"/api/v1/device-file-system/logs/{DeviceId}/contents", handler.Captured[0].Uri.AbsolutePath);
    Assert.Contains("kind=DesktopClient", handler.Captured[0].Uri.Query);
    Assert.Contains("fileName=client.log", handler.Captured[0].Uri.Query);
    Assert.Contains("username=Jared", handler.Captured[0].Uri.Query);
    Assert.Contains($"tenantId={TenantId}", handler.Captured[0].Uri.Query);

    Assert.DoesNotContain("username=", handler.Captured[1].Uri.Query);
    Assert.Contains("kind=Agent", handler.Captured[1].Uri.Query);

    Assert.True(withUser.IsSuccess);
    Assert.True(withoutUser.IsSuccess);
  }

  [Fact]
  public async Task CreateDirectory_PostsToTheDeviceRouteAndReportsNoContent()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.NoContent());

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceFileSystemTools(HubTestHost.V1(provider), HubTestHost.Config());

    var result = await tools.CreateDirectory(
      Guid.Parse(DeviceId),
      "/tmp",
      "reports",
      TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal("POST", request.Method);
    Assert.Equal($"/api/v1/device-file-system/create-directory/{DeviceId}", request.Uri.AbsolutePath);
    Assert.Contains($"tenantId={TenantId}", request.Uri.Query);
    Assert.Contains("\"parentPath\":\"/tmp\"", request.Body);
    Assert.Contains("\"directoryName\":\"reports\"", request.Body);
    Assert.True(result.IsSuccess);
  }

  [Fact]
  public async Task DownloadFile_WritesTheStreamedBodyToTheCallerProvidedPath()
  {
    var payload = "report contents"u8.ToArray();
    var handler = new FakeHubHandler(_ => FakeHubHandler.Bytes(payload, "application/octet-stream"));

    using var provider = HubTestHost.Create(handler);
    var tools = new DeviceFileSystemTools(HubTestHost.V1(provider), HubTestHost.Config());

    var target = Path.Combine(Path.GetTempPath(), "controlr-mcp-tests", Guid.NewGuid().ToString("N"), "report.txt");

    try
    {
      var message = await tools.DownloadFile(
        Guid.Parse(DeviceId),
        "/tmp/report.txt",
        target,
        TestContext.Current.CancellationToken);

      Assert.Equal(payload, await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken));
      Assert.Contains($"{payload.Length} bytes", message);
      Assert.Contains(target, message);

      Assert.Contains("filePath=%2Ftmp%2Freport.txt", Assert.Single(handler.Captured).Uri.Query);
    }
    finally
    {
      Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(target)!)!, recursive: true);
    }
  }

  [Fact]
  public async Task UploadFile_SendsMultipartFieldsTheHubReads()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json(
      """{ "message": "File uploaded successfully", "fileName": "payload.bin" }"""));

    var source = Path.GetTempFileName();
    await File.WriteAllTextAsync(source, "hello", TestContext.Current.CancellationToken);

    try
    {
      using var provider = HubTestHost.Create(handler);
      var tools = new DeviceFileSystemTools(HubTestHost.V1(provider), HubTestHost.Config());

      var result = await tools.UploadFile(
        Guid.Parse(DeviceId),
        source,
        "/tmp/incoming",
        overwrite: true,
        TestContext.Current.CancellationToken);

      var request = Assert.Single(handler.Captured);
      Assert.Equal($"/api/v1/device-file-system/upload/{DeviceId}", request.Uri.AbsolutePath);
      Assert.Contains("multipart/form-data", request.Headers["Content-Type"]);

      // The names and the unquoted form are what ControlR.ApiClient emits and what the hub's IFormFile
      // binder reads, so pin them here rather than trusting the generated client silently.
      Assert.Contains("name=file;", request.Body);
      Assert.Contains($"filename={Path.GetFileName(source)}", request.Body);
      Assert.Contains("name=targetSaveDirectory", request.Body);
      Assert.Contains("/tmp/incoming", request.Body);
      Assert.Contains("name=overwrite", request.Body);
      Assert.True(result.IsSuccess);
      Assert.Equal("payload.bin", result.Value!.FileName);
    }
    finally
    {
      File.Delete(source);
    }
  }
}
