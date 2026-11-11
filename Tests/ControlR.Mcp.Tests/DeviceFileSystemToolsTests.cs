using System.Net;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Libraries.Shared.Services.FileSystem;
using ControlR.Libraries.TestingUtilities.FileSystem;

namespace ControlR.Mcp.Tests;

public class DeviceFileSystemToolsTests
{
  private const string DeviceId = "8e20ad7a-1800-48f8-9057-b3b3c609adbe";
  private const string TenantId = HubTestHost.TenantId;
  private const string FileSystemEntryJson = """
    { "name": "notes.txt", "fullPath": "/tmp/notes.txt", "isDirectory": false, "size": 12,
      "lastModified": "2026-11-03T20:00:00+00:00", "isHidden": false, "canRead": true,
      "canWrite": true, "hasSubfolders": false }
    """;

  private static DeviceFileSystemTools CreateTools(ServiceProvider provider, IFileSystem? fileSystem = null)
  {
    return new DeviceFileSystemTools(HubTestHost.V1(provider), HubTestHost.Config(), fileSystem ?? new FakeFileSystem());
  }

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
            "groupName": "DesktopClient-testuser", "kind": 2, "username": "testuser",
            "logFiles": []
          }
        ]
      }
      """));

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider);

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

    Assert.Equal("testuser", result.Value[1].Username);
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
    var tools = CreateTools(provider);

    var result = await tools.ListDeviceLogs(
      Guid.Parse(DeviceId),
      TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Null(result.Value);
    Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);

    // The API client reads this endpoint with GetFromJsonAsync, so EnsureSuccessStatusCode drops the
    // problem+json body and Reason degrades to the bare status line. Issue #444 tracks fixing the
    // client to read the body like its siblings do. Until then, statusCode is the only
    // machine-readable signal a tool caller gets, and the tool documents it as such.
    Assert.Contains("409", result.Reason);
  }

  [Fact]
  public async Task GetDirectoryContents_SendsTenantIdAsQueryAndDeviceInBody()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json(
      $$"""{ "items": [ {{FileSystemEntryJson}} ], "directoryExists": true }"""));

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider);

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
  public async Task GetSubdirectories_SendsTenantIdAsQueryAndDeviceAndPathInBody()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json(
      $$"""{ "subdirectories": [ {{FileSystemEntryJson}} ] }"""));

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider);

    var result = await tools.GetSubdirectories(
      Guid.Parse(DeviceId),
      "/var/log",
      TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal("POST", request.Method);
    Assert.Equal("/api/v1/device-file-system/subdirectories", request.Uri.AbsolutePath);
    Assert.Contains($"tenantId={TenantId}", request.Uri.Query);
    Assert.Contains($"\"deviceId\":\"{DeviceId}\"", request.Body);
    Assert.Contains("\"directoryPath\":\"/var/log\"", request.Body);

    Assert.True(result.IsSuccess);
    Assert.Equal("notes.txt", Assert.Single(result.Value!.Subdirectories).Name);
  }

  [Fact]
  public async Task GetRootDrives_SendsTenantIdAsQueryAndDeviceInBody()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json(
      $$"""{ "drives": [ {{FileSystemEntryJson}} ] }"""));

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider);

    var result = await tools.GetRootDrives(
      Guid.Parse(DeviceId),
      TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal("POST", request.Method);
    Assert.Equal("/api/v1/device-file-system/root-drives", request.Uri.AbsolutePath);
    Assert.Contains($"tenantId={TenantId}", request.Uri.Query);
    Assert.Contains($"\"deviceId\":\"{DeviceId}\"", request.Body);
    Assert.DoesNotContain("directoryPath", request.Body);

    Assert.True(result.IsSuccess);
    Assert.Single(result.Value!.Drives);
  }

  [Fact]
  public async Task GetPathSegments_SendsTenantIdAsQueryAndDeviceAndPathInBody()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json("""
      { "errorMessage": null, "pathExists": true, "pathSegments": ["C:", "Users", "testuser"],
        "pathSeparator": "\\", "success": true }
      """));

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider);

    var result = await tools.GetPathSegments(
      Guid.Parse(DeviceId),
      "C:/Users/testuser",
      TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal("POST", request.Method);
    Assert.Equal("/api/v1/device-file-system/path-segments", request.Uri.AbsolutePath);
    Assert.Contains($"tenantId={TenantId}", request.Uri.Query);
    Assert.Contains($"\"deviceId\":\"{DeviceId}\"", request.Body);
    Assert.Contains("\"targetPath\":\"C:/Users/testuser\"", request.Body);

    Assert.True(result.IsSuccess);
    Assert.True(result.Value!.Success);
    Assert.Equal("\\", result.Value.PathSeparator);
    Assert.Equal(["C:", "Users", "testuser"], result.Value.PathSegments);
  }

  [Fact]
  public async Task ValidatePath_KeepsANegativeAnswerAsASuccessfulResult()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json(
      """{ "isValid": false, "errorMessage": "The file name contains invalid characters." }"""));

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider);

    var result = await tools.ValidatePath(
      Guid.Parse(DeviceId),
      "/tmp",
      "bad|name.txt",
      TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal("POST", request.Method);
    Assert.Equal($"/api/v1/device-file-system/validate-path/{DeviceId}", request.Uri.AbsolutePath);
    Assert.Contains($"tenantId={TenantId}", request.Uri.Query);
    Assert.Contains("\"directoryPath\":\"/tmp\"", request.Body);
    Assert.Contains("\"fileName\":\"bad|name.txt\"", request.Body);

    Assert.True(result.IsSuccess);
    Assert.False(result.Value!.IsValid);
    Assert.Contains("invalid characters", result.Value.ErrorMessage);
  }

  [Fact]
  public async Task DeletePath_SendsDeleteWithTenantQueryAndFilePathBody()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json(
      """{ "message": "Path deleted successfully.", "filePath": "/tmp/gone" }"""));

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider);

    var result = await tools.DeletePath(
      Guid.Parse(DeviceId),
      "/tmp/gone",
      TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal("DELETE", request.Method);
    Assert.Equal($"/api/v1/device-file-system/delete-path/{DeviceId}", request.Uri.AbsolutePath);
    Assert.Contains($"tenantId={TenantId}", request.Uri.Query);
    Assert.Contains("\"filePath\":\"/tmp/gone\"", request.Body);

    Assert.True(result.IsSuccess);
    Assert.Equal("/tmp/gone", result.Value!.FilePath);
  }

  [Fact]
  public async Task GetDeviceLogContents_SendsKindFileNameAndUsernameAndOmitsAnAbsentUsername()
  {
    var handler = new FakeHubHandler(
      _ => FakeHubHandler.Json("\"2026-11-03 started\\n\""),
      _ => FakeHubHandler.Json("\"2026-11-03 started\\n\""));

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider);

    var withUser = await tools.GetDeviceLogContents(
      Guid.Parse(DeviceId),
      LogKind.DesktopClient,
      "client.log",
      "testuser",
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
    Assert.Contains("username=testuser", handler.Captured[0].Uri.Query);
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
    var tools = CreateTools(provider);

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
  public async Task DownloadFile_CreatesParentDirectoriesAndWritesTheStreamedBodyToTheCallerPath()
  {
    var payload = "report contents"u8.ToArray();
    var handler = new FakeHubHandler(_ => FakeHubHandler.Bytes(payload, "application/octet-stream"));
    var fileSystem = new FakeFileSystem();

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider, fileSystem);

    var target = "/tmp/controlr-mcp-tests/report.txt";

    var message = await tools.DownloadFile(
      Guid.Parse(DeviceId),
      "/tmp/report.txt",
      target,
      TestContext.Current.CancellationToken);

    Assert.Equal(payload, await fileSystem.ReadAllBytesAsync(target));
    Assert.True(fileSystem.DirectoryExists("/tmp/controlr-mcp-tests"));
    Assert.Contains($"{payload.Length} bytes", message);
    Assert.Contains(target, message);

    var request = Assert.Single(handler.Captured);
    Assert.Equal("GET", request.Method);
    Assert.Equal($"/api/v1/device-file-system/download/{DeviceId}", request.Uri.AbsolutePath);
    Assert.Contains($"tenantId={TenantId}", request.Uri.Query);
    Assert.Contains("filePath=%2Ftmp%2Freport.txt", request.Uri.Query);
  }

  [Fact]
  public async Task DownloadFile_WhenTheHubFails_ReportsTheFailureAndLeavesNoTargetFile()
  {
    var handler = new FakeHubHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
    {
      Content = new StringContent(
        """{ "title": "Conflict", "detail": "Device is currently offline." }""",
        Encoding.UTF8,
        "application/problem+json"),
    });
    var fileSystem = new FakeFileSystem();

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider, fileSystem);

    var message = await tools.DownloadFile(
      Guid.Parse(DeviceId),
      "/tmp/report.txt",
      "/tmp/controlr-mcp-tests/report.txt",
      TestContext.Current.CancellationToken);

    // The published contract for these two tools is the sentence, with the hub's own words for the
    // reason, so pin both halves plus the absence of a half-written file.
    Assert.StartsWith("Download failed:", message);
    Assert.Contains("Device is currently offline.", message);
    Assert.False(fileSystem.FileExists("/tmp/controlr-mcp-tests/report.txt"));
  }

  [Fact]
  public async Task DownloadArchive_WhenTheHubFails_ReportsTheFailureAndLeavesNoTargetFile()
  {
    var handler = new FakeHubHandler(_ => new HttpResponseMessage(HttpStatusCode.Conflict)
    {
      Content = new StringContent(
        """{ "title": "Conflict", "detail": "Device is currently offline." }""",
        Encoding.UTF8,
        "application/problem+json"),
    });
    var fileSystem = new FakeFileSystem();

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider, fileSystem);

    var message = await tools.DownloadArchive(
      Guid.Parse(DeviceId),
      ["/var/log/syslog"],
      "bundle.zip",
      "/tmp/controlr-mcp-tests/bundle.zip",
      TestContext.Current.CancellationToken);

    Assert.StartsWith("Download failed:", message);
    Assert.Contains("Device is currently offline.", message);
    Assert.False(fileSystem.FileExists("/tmp/controlr-mcp-tests/bundle.zip"));
  }

  [Fact]
  public async Task DownloadFile_WhenTheBodyFailsMidStream_KeepsTheExistingFileAtTheTargetPath()
  {
    var handler = new FakeHubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
    {
      Content = new StreamContent(new BodyThatFailsMidStream("partial"u8.ToArray())),
    });
    var fileSystem = new FakeFileSystem();
    var target = "/tmp/controlr-mcp-tests/report.txt";
    fileSystem.AddFile(target, "ORIGINAL CONTENT");

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider, fileSystem);

    await Assert.ThrowsAsync<IOException>(() => tools.DownloadFile(
      Guid.Parse(DeviceId),
      "/tmp/report.txt",
      target,
      TestContext.Current.CancellationToken));

    // The body is copied to a sibling temp file and moved over the target only once complete, so a
    // dropped transfer must leave both the original bytes and no temp behind.
    Assert.Equal("ORIGINAL CONTENT"u8.ToArray(), await fileSystem.ReadAllBytesAsync(target));
    Assert.False(fileSystem.FileExists("/tmp/controlr-mcp-tests/.report.txt.tmp"));
  }

  private sealed class BodyThatFailsMidStream(byte[] prefix) : MemoryStream(prefix)
  {
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
      if (Position >= Length)
      {
        return ValueTask.FromException<int>(
          new IOException("The device dropped the connection mid-transfer."));
      }

      return base.ReadAsync(buffer, cancellationToken);
    }
  }

  [Fact]
  public async Task DownloadArchive_SendsPathsAndNameAndWritesTheBodyToTheCallerPath()
  {
    var payload = "PK\x03\x04zipbytes"u8.ToArray();
    var handler = new FakeHubHandler(_ => FakeHubHandler.Bytes(payload, "application/octet-stream"));
    var fileSystem = new FakeFileSystem();

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider, fileSystem);

    var target = "/tmp/controlr-mcp-tests/bundle.zip";

    var message = await tools.DownloadArchive(
      Guid.Parse(DeviceId),
      ["/var/log/syslog", "/etc/hosts"],
      "bundle.zip",
      target,
      TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal("POST", request.Method);
    Assert.Equal($"/api/v1/device-file-system/download-archive/{DeviceId}", request.Uri.AbsolutePath);
    Assert.Contains($"tenantId={TenantId}", request.Uri.Query);
    Assert.Contains("\"archiveFileName\":\"bundle.zip\"", request.Body);
    Assert.Contains("\"/var/log/syslog\"", request.Body);
    Assert.Contains("\"/etc/hosts\"", request.Body);

    Assert.Equal(payload, await fileSystem.ReadAllBytesAsync(target));
    Assert.Contains(target, message);
  }

  [Fact]
  public async Task UploadFile_SendsMultipartFieldsTheHubReads()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json(
      """{ "message": "File uploaded successfully", "fileName": "payload.bin" }"""));

    var fileSystem = new FakeFileSystem();
    fileSystem.AddFile("/incoming/payload.bin", "hello");

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider, fileSystem);

    var result = await tools.UploadFile(
      Guid.Parse(DeviceId),
      "/incoming/payload.bin",
      "/tmp/incoming",
      overwrite: true,
      TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Equal($"/api/v1/device-file-system/upload/{DeviceId}", request.Uri.AbsolutePath);
    Assert.Contains($"tenantId={TenantId}", request.Uri.Query);
    Assert.Contains("multipart/form-data", request.Headers["Content-Type"]);

    // The names and the unquoted form are what ControlR.ApiClient emits and what the hub's IFormFile
    // binder reads, so pin them here rather than trusting the generated client silently.
    Assert.Contains("name=file;", request.Body);
    Assert.Contains("filename=payload.bin", request.Body);
    Assert.Contains("hello", request.Body);
    Assert.Contains("name=targetSaveDirectory", request.Body);
    Assert.Contains("/tmp/incoming", request.Body);
    Assert.Contains("name=overwrite", request.Body);

    // The overwrite value decides whether a file on a live device is replaced, so pin the value in
    // the segment that carries it, not just the field name.
    Assert.Contains("True", request.Body!.Split("name=overwrite").Last());
    Assert.True(result.IsSuccess);
    Assert.Equal("payload.bin", result.Value!.FileName);
  }

  [Fact]
  public async Task UploadFile_WhenOverwriteIsFalse_SendsThatValueNotATrue()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.Json(
      """{ "message": "File uploaded successfully", "fileName": "payload.bin" }"""));

    var fileSystem = new FakeFileSystem();
    fileSystem.AddFile("/incoming/payload.bin", "hello");

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider, fileSystem);

    var result = await tools.UploadFile(
      Guid.Parse(DeviceId),
      "/incoming/payload.bin",
      "/tmp/incoming",
      overwrite: false,
      TestContext.Current.CancellationToken);

    var request = Assert.Single(handler.Captured);
    Assert.Contains("False", request.Body!.Split("name=overwrite").Last());
    Assert.True(result.IsSuccess);
  }

  [Fact]
  public async Task UploadFile_WhenTheLocalFileIsMissing_FailsWithoutARequest()
  {
    var handler = new FakeHubHandler(_ => FakeHubHandler.NoContent());
    var fileSystem = new FakeFileSystem();

    using var provider = HubTestHost.Create(handler);
    var tools = CreateTools(provider, fileSystem);

    var result = await tools.UploadFile(
      Guid.Parse(DeviceId),
      "/incoming/absent.bin",
      "/tmp/incoming",
      overwrite: false,
      TestContext.Current.CancellationToken);

    Assert.False(result.IsSuccess);
    Assert.Contains("absent.bin", result.Reason);
    Assert.Empty(handler.Captured);
  }
}
