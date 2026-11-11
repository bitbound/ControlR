using System.ComponentModel;
using ControlR.ApiClient;
using ControlR.ApiClient.Interfaces.V1;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DeviceFileSystem;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Libraries.Shared.Services.FileSystem;
using ModelContextProtocol.Server;

namespace ControlR.Mcp.Tools;

/// <summary>
/// The device file system operations the hub relays to a connected agent, one tool per endpoint.
/// </summary>
[McpServerToolType]
public sealed class DeviceFileSystemTools(IControlrV1Api api, ControlRHubConfig config, IFileSystem fileSystem)
{
  private readonly IDeviceFileSystemApi _deviceFileSystem = api.DeviceFileSystem;
  private readonly IFileSystem _fileSystem = fileSystem;
  private readonly Guid _tenantId = config.TenantId;

  [McpServerTool(Name = "get_directory_contents", ReadOnly = true)]
  [Description(
    "Lists the entries of one directory on a device: name, full path, whether it is a directory, size, " +
    "last modified, hidden flag, read and write access, and whether it has subfolders. The response " +
    "also says whether the directory exists, which separates an empty directory from a missing one.")]
  public Task<ApiResult<DeviceDirectoryContentsResponseDto>> GetDirectoryContents(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    [Description("The directory to list, in the device's own path syntax.")]
    string directoryPath,
    CancellationToken cancellationToken = default)
  {
    return _deviceFileSystem.GetDeviceDirectoryContents(
      _tenantId,
      new DeviceDirectoryContentsRequestDto(deviceId, directoryPath),
      cancellationToken);
  }

  [McpServerTool(Name = "get_subdirectories", ReadOnly = true)]
  [Description(
    "Lists the immediate subdirectories of one directory on a device, without the files alongside them.")]
  public Task<ApiResult<DeviceSubdirectoriesResponseDto>> GetSubdirectories(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    [Description("The directory whose children to list, in the device's own path syntax.")]
    string directoryPath,
    CancellationToken cancellationToken = default)
  {
    return _deviceFileSystem.GetDeviceSubdirectories(
      _tenantId,
      new DeviceSubdirectoriesRequestDto(deviceId, directoryPath),
      cancellationToken);
  }

  [McpServerTool(Name = "get_root_drives", ReadOnly = true)]
  [Description(
    "Lists the entries at the roots of a device's file system: drive letters on Windows, a single root " +
    "on Unix-like platforms. A good starting point before browsing deeper.")]
  public Task<ApiResult<DeviceRootDrivesResponseDto>> GetRootDrives(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    CancellationToken cancellationToken = default)
  {
    return _deviceFileSystem.GetDeviceRootDrives(_tenantId, new DeviceRootDrivesRequestDto(deviceId), cancellationToken);
  }

  [McpServerTool(Name = "get_path_segments", ReadOnly = true)]
  [Description(
    "Asks a device how it would split a path on its own platform. Returns the segments, whether the " +
    "path exists, whether the parse succeeded, and the device's own separator, which need not match " +
    "the one sent. Use it to build paths in the target platform's syntax.")]
  public Task<ApiResult<DevicePathSegmentsResponseDto>> GetPathSegments(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    [Description("The path to split, in any syntax the device can interpret.")]
    string targetPath,
    CancellationToken cancellationToken = default)
  {
    return _deviceFileSystem.GetDevicePathSegments(
      _tenantId,
      new DevicePathSegmentsRequestDto(deviceId, targetPath),
      cancellationToken);
  }

  [McpServerTool(Name = "validate_path", ReadOnly = true)]
  [Description(
    "Asks a device whether a directory and a file name combine into a usable path. An answer that the " +
    "path is not valid is still a successful result, so read isValid rather than treating the call as " +
    "a failure.")]
  public Task<ApiResult<DeviceFilePathValidationResponseDto>> ValidatePath(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    [Description("The directory part of the path to check.")]
    string directoryPath,
    [Description("The file name to combine with directoryPath.")]
    string fileName,
    CancellationToken cancellationToken = default)
  {
    return _deviceFileSystem.ValidateDeviceFilePath(
      deviceId,
      _tenantId,
      new ValidateDeviceFilePathRequestDto(directoryPath, fileName),
      cancellationToken);
  }

  [McpServerTool(Name = "create_directory", ReadOnly = false)]
  [Description(
    "Creates one directory inside parentPath on a device. Succeeds once the agent has accepted the " +
    "creation.")]
  public Task<ApiResult> CreateDirectory(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    [Description("The existing directory that will hold the new one.")]
    string parentPath,
    [Description("The name of the directory to create, without a path.")]
    string directoryName,
    CancellationToken cancellationToken = default)
  {
    return _deviceFileSystem.CreateDeviceDirectory(
      deviceId,
      _tenantId,
      new CreateDeviceDirectoryRequestDto(parentPath, directoryName),
      cancellationToken);
  }

  [McpServerTool(Name = "delete_path", ReadOnly = false, Destructive = true)]
  [Description(
    "Deletes one path on a device. The agent stats the path and removes a directory tree or a file " +
    "accordingly, so a directory here takes its contents with it. This is not reversible.")]
  public Task<ApiResult<DevicePathDeletionResponseDto>> DeletePath(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    [Description("The file or directory to delete, in the device's own path syntax.")]
    string filePath,
    CancellationToken cancellationToken = default)
  {
    return _deviceFileSystem.DeleteDevicePath(
      deviceId,
      _tenantId,
      new DeleteDevicePathRequestDto(filePath),
      cancellationToken);
  }

  [McpServerTool(Name = "download_file")]
  [Description(
    "Downloads one file from a device and writes it to a path on this machine, creating parent " +
    "directories as needed and replacing any file already at that path. Returns where it landed.")]
  public async Task<string> DownloadFile(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    [Description("The file to read on the device, in the device's own path syntax.")]
    string filePath,
    [Description("The local path to write the downloaded file to.")]
    string localFilePath,
    CancellationToken cancellationToken = default)
  {
    var result = await _deviceFileSystem.DownloadDeviceFile(deviceId, _tenantId, filePath, cancellationToken);
    return await SaveStreamAsync(result, localFilePath, cancellationToken);
  }

  [McpServerTool(Name = "upload_file", ReadOnly = false)]
  [Description(
    "Uploads a file from this machine into a directory on a device. The hub closes the file once the " +
    "upload is sent, so sending the same file twice means calling this twice.")]
  public async Task<ApiResult<DeviceFileUploadResponseDto>> UploadFile(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    [Description("The path of the file on this machine to send.")]
    string localFilePath,
    [Description("The directory on the device to write into.")]
    string targetSaveDirectory,
    [Description("Whether an existing file of the same name may be replaced.")]
    bool overwrite,
    CancellationToken cancellationToken = default)
  {
    if (!_fileSystem.FileExists(localFilePath))
    {
      return ApiResult.Fail<DeviceFileUploadResponseDto>(
        $"The file to upload was not found on this machine: {localFilePath}");
    }

    // The multipart body takes over and closes the stream on the normal path, but an early return
    // inside the API call never constructs the body, so the opener disposes it here. Disposing an
    // already-closed FileStream is a no-op.
    var fileStream = _fileSystem.CreateFileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);

    try
    {
      return await _deviceFileSystem.UploadDeviceFile(
        deviceId,
        _tenantId,
        fileStream,
        Path.GetFileName(localFilePath),
        targetSaveDirectory,
        overwrite,
        cancellationToken);
    }
    finally
    {
      await fileStream.DisposeAsync();
    }
  }

  [McpServerTool(Name = "download_archive")]
  [Description(
    "Packs several paths on a device into one archive and writes it to a path on this machine, " +
    "creating parent directories as needed and replacing any file already at that path. Returns " +
    "where it landed.")]
  public async Task<string> DownloadArchive(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    [Description("The file or directory paths to include, in the device's own path syntax.")]
    IReadOnlyList<string> targetPaths,
    [Description("The archive file name the device should give the result.")]
    string archiveFileName,
    [Description("The local path to write the archive to.")]
    string localFilePath,
    CancellationToken cancellationToken = default)
  {
    var result = await _deviceFileSystem.DownloadDeviceArchive(
      deviceId,
      _tenantId,
      new DownloadDeviceArchiveRequestDto(archiveFileName, targetPaths),
      cancellationToken);

    return await SaveStreamAsync(result, localFilePath, cancellationToken);
  }

  [McpServerTool(Name = "list_device_logs", ReadOnly = true)]
  [Description(
    "Lists the log files the agent on a device has on disk, grouped by the source that wrote them. " +
    "Each group carries a group name, its kind (Agent, Installer, or DesktopClient), an optional " +
    "username, and the files under it. Pass a group's kind and file name to get_device_log_contents.")]
  public async Task<ApiResult<IReadOnlyList<DeviceLogFileGroupDto>>> ListDeviceLogs(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    CancellationToken cancellationToken = default)
  {
    var result = await _deviceFileSystem.GetDeviceLogFiles(deviceId, _tenantId, cancellationToken);

    // The hub wraps the groups in a single-property envelope, which carries nothing the caller needs.
    return result.IsSuccess && result.Value is { } response
      ? new ApiResult<IReadOnlyList<DeviceLogFileGroupDto>>(
        response.LogFileGroups,
        true,
        result.StatusCode)
      : ApiResult.Fail<IReadOnlyList<DeviceLogFileGroupDto>>(
        result.Reason ?? "The hub returned no log file groups.",
        result.StatusCode);
  }

  [McpServerTool(Name = "get_device_log_contents", ReadOnly = true)]
  [Description(
    "Reads one enumerated log file from a device as text. Enumerate first with list_device_logs to get " +
    "the matching kind, file name, and username, which the hub uses to locate the file on disk.")]
  public Task<ApiResult<string>> GetDeviceLogContents(
    [Description("The device id, as returned by search_devices.")]
    Guid deviceId,
    [Description("The log source that wrote the file: Agent, Installer, or DesktopClient.")]
    LogKind kind,
    [Description("The file name to read, exactly as list_device_logs reported it.")]
    string fileName,
    [Description(
      "The username from the log group, which the hub needs for DesktopClient logs and omits " +
      "otherwise.")]
    string? username = null,
    CancellationToken cancellationToken = default)
  {
    return _deviceFileSystem.GetDeviceLogFileContents(
      deviceId,
      _tenantId,
      kind,
      fileName,
      username,
      cancellationToken);
  }

  private async Task<string> SaveStreamAsync(
    ApiResult<ResponseStream> result,
    string localFilePath,
    CancellationToken cancellationToken)
  {
    if (!result.IsSuccess || result.Value is not { } responseStream)
    {
      return $"Download failed: {result.Reason ?? "the hub returned no body."}";
    }

    await using (responseStream)
    {
      var fullPath = Path.GetFullPath(localFilePath);
      var directory = Path.GetDirectoryName(fullPath);
      var tempPath = Path.Combine(directory ?? ".", $".{Path.GetFileName(fullPath)}.tmp");
      if (!string.IsNullOrEmpty(directory))
      {
        _fileSystem.CreateDirectory(directory);
      }

      // Written beside the target and moved over it only after a complete copy, so a body that
      // drops mid-transfer leaves the file that was already at the target untouched.
      try
      {
        await using (var temp = _fileSystem.CreateFileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
          await responseStream.Stream.CopyToAsync(temp, cancellationToken);
        }

        _fileSystem.MoveFile(tempPath, localFilePath, overwrite: true);
      }
      finally
      {
        if (_fileSystem.FileExists(tempPath))
        {
          _fileSystem.DeleteFile(tempPath);
        }
      }
    }

    var size = _fileSystem.GetFileInfo(localFilePath).Length;
    return $"Saved {size} bytes to {localFilePath}";
  }
}
