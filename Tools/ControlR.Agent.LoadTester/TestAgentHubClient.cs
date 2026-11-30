using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Pwsh;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.PwshCommandCompletions;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos.Scripts;
using ControlR.Libraries.Api.Contracts.Dtos.RemoteControlDtos;
using ControlR.Libraries.Api.Contracts.Enums;
using ControlR.Libraries.Shared.Extensions;

namespace ControlR.Agent.LoadTester;

public class TestAgentHubClient : IAgentHubClient
{
  public Task<HubResult> CancelPwsh(PwshCancelRequestDto request)
  {
    Console.WriteLine($"Canceling PowerShell execution {request.ExecutionId}");
    return Task.FromResult(HubResult.Ok());
  }

  public Task<HubResult> CloseChatSession(Guid sessionId, int targetProcessId)
  {
    Console.WriteLine($"Closing chat session {sessionId} for process {targetProcessId}");
    return Task.FromResult(HubResult.Ok());
  }

  public Task CloseTerminalSession(Guid terminalSessionId)
  {
    Console.WriteLine($"Closing terminal session {terminalSessionId}");
    return Task.CompletedTask;
  }

  public Task<HubResult> CreateDirectory(CreateDirectoryHubDto dto)
  {
    Console.WriteLine($"Received create directory request for {dto.DirectoryName} in {dto.ParentPath}");
    return HubResult.Ok().AsTaskResult();
  }

  public Task<HubResult> CreateRemoteControlSession(RemoteControlSessionRequestDto dto)
  {
    Console.WriteLine($"Creating streaming session with ID: {dto.SessionId}, Viewer: {dto.ViewerName}");
    return Task.FromResult(HubResult.Ok());
  }

  public Task<HubResult> CreateTerminalSession(Guid terminalSessionId, string viewerConnectionId)
  {
    Console.WriteLine("Received terminal session request.");
    return HubResult.Ok().AsTaskResult();
  }

  public Task<HubResult> CreateVncSession(VncSessionRequestDto sessionRequestDto)
  {
    return HubResult.Ok().AsTaskResult();
  }

  public Task<HubResult> DeleteFile(FileDeleteHubDto dto)
  {
    Console.WriteLine($"Received file delete request for {dto.TargetPath}");
    return HubResult.Ok().AsTaskResult();
  }

  public Task DispatchScript(ScriptDispatchRequestDto request)
  {
    Console.WriteLine($"Received background script dispatch for run: {request.RunId}");
    return Task.CompletedTask;
  }

  public Task<HubResult> DownloadFileFromViewer(FileUploadHubDto dto)
  {
    Console.WriteLine($"Received file upload request for {dto.FileName} to {dto.TargetDirectoryPath}");
    return HubResult.Ok().AsTaskResult();
  }

  public Task<HubResult<PwshExecuteResponseDto>> ExecutePwsh(PwshExecuteRequestDto request)
  {
    Console.WriteLine($"Received PowerShell execution request: {request.Command}");
    return HubResult.Ok(new PwshExecuteResponseDto(0, string.Empty, false, string.Empty, false, false)).AsTaskResult();
  }

  public Task<DesktopSession[]> GetActiveDesktopSessions()
  {
    var session = new DesktopSession
    {
      SystemSessionId = 1,
      Name = "Console",
      Type = DesktopSessionType.Console,
      Username = "TestUser"
    };
    return Task.FromResult(new[] { session });
  }

  public Task<HubResult<GetLogFilesResponseDto>> GetLogFiles()
  {
    Console.WriteLine("Getting log files");
    var responseDto = new GetLogFilesResponseDto(LogFileGroups: []);
    return HubResult.Ok(responseDto).AsTaskResult();
  }

  public Task<PathSegmentsResponseDto> GetPathSegments(GetPathSegmentsHubDto dto)
  {
    Console.WriteLine($"Received get path segments request for {dto.TargetPath}");
    return Task.FromResult(new PathSegmentsResponseDto
    {
      Success = true,
      PathExists = true,
      PathSegments = ["C:", "Users", "TestUser", "Documents"]
    });
  }

  public Task<HubResult<PwshCompletionsResponseDto>> GetPwshCompletions(PwshCompletionsRequestDto request)
  {
    return Task.FromResult(HubResult.Ok(new PwshCompletionsResponseDto(
      ReplacementIndex: 0,
      ReplacementLength: 0,
      CompletionMatches: [],
      HasMorePages: false,
      TotalCount: 0,
      CurrentPage: 0
    )));
  }

  public Task<HubResult<GetRootDrivesResponseDto>> GetRootDrives(GetRootDrivesRequestDto requestDto)
  {
    Console.WriteLine($"Getting root drives for device {requestDto.DeviceId}");
    var drives = new FileSystemEntryDto[]
    {
      new("C:", "C:\\", true, 0, DateTimeOffset.Now, false, true, true, true)
    };
    return Task.FromResult(HubResult.Ok(new GetRootDrivesResponseDto(drives)));
  }

  public Task<HubResult> InvokeCtrlAltDel(InvokeCtrlAltDelRequestDto requestDto)
  {
    Console.WriteLine("Received Ctrl+Alt+Del request.");
    return Task.FromResult(HubResult.Ok());
  }

  public Task InvokeWakeDevice(WakeDeviceDto dto)
  {
    Console.WriteLine("Received wake device request.");
    return Task.CompletedTask;
  }

  public Task ReceiveAgentUpdateTrigger()
  {
    Console.WriteLine("Received agent update trigger.");
    return Task.CompletedTask;
  }

  public Task ReceivePowerStateChange(PowerStateChangeType changeType)
  {
    Console.WriteLine($"Received power state change: {changeType}");
    return Task.CompletedTask;
  }

  public Task<HubResult> ReceiveTerminalInput(TerminalInputDto dto)
  {
    Console.WriteLine($"Received terminal input: {dto.Input}");
    return Task.FromResult(HubResult.Ok());
  }

  public Task RefreshDeviceInfo()
  {
    Console.WriteLine("Refreshing device info.");
    return Task.CompletedTask;
  }

  public Task<HubResult> RequestDesktopPreview(DesktopPreviewRequestDto dto)
  {
    Console.WriteLine($"Desktop preview requested. Requester: {dto.RequesterId}, Stream: {dto.StreamId}, Process: {dto.TargetProcessId}");
    return Task.FromResult(HubResult.Ok());
  }

  public Task<HubResult> RequestRemoteControlPermission(int targetProcessId)
  {
    Console.WriteLine($"Remote control permission requested for process {targetProcessId}");
    return Task.FromResult(HubResult.Ok());
  }

  public Task<HubResult> SendChatMessage(ChatMessageHubDto dto)
  {
    Console.WriteLine($"Sending chat message from {dto.SenderName} ({dto.SenderEmail}): {dto.Message}");
    return Task.FromResult(HubResult.Ok());
  }

  public Task<HubResult> StreamDirectoryContents(DirectoryContentsStreamRequestHubDto dto)
  {
    Console.WriteLine($"Streaming directory contents for {dto.DirectoryPath} (stream {dto.StreamId})");
    return HubResult.Ok().AsTaskResult();
  }

  public Task<HubResult> StreamFileContents(StreamFileContentsRequestHubDto dto)
  {
    Console.WriteLine($"Streaming log file contents for {dto.Kind}/{dto.Username}/{dto.FileName} (stream {dto.StreamId})");
    return HubResult.Ok().AsTaskResult();
  }

  public Task<HubResult> StreamSubdirectories(SubdirectoriesStreamRequestHubDto dto)
  {
    Console.WriteLine($"Streaming subdirectories for {dto.DirectoryPath} (stream {dto.StreamId})");
    return HubResult.Ok().AsTaskResult();
  }

  public Task<HubResult> TestVncConnection(int port)
  {
    return HubResult.Ok().AsTaskResult();
  }

  public Task UninstallAgent(string reason)
  {
    Console.WriteLine($"Uninstalling agent for reason: {reason}");
    return Task.CompletedTask;
  }

  public Task<HubResult<FileDownloadResponseHubDto>> UploadArchiveToViewer(FileArchiveDownloadHubDto dto)
  {
    Console.WriteLine($"Received archive download request for {dto.ArchiveFileName}");
    return HubResult.Ok(new FileDownloadResponseHubDto(FileSize: 0, FileDisplayName: dto.ArchiveFileName)).AsTaskResult();
  }

  public Task<HubResult<FileDownloadResponseHubDto>> UploadFileToViewer(FileDownloadHubDto dto)
  {
    Console.WriteLine($"Received file download request for {dto.FilePath}");
    return HubResult.Ok(new FileDownloadResponseHubDto(FileSize: 0, FileDisplayName: "Test.zip")).AsTaskResult();
  }

  public Task<ValidateFilePathResponseDto> ValidateFilePath(ValidateFilePathHubDto dto)
  {
    Console.WriteLine($"Received validate file path request for {dto.FileName} in {dto.DirectoryPath}");
    return Task.FromResult(new ValidateFilePathResponseDto(true));
  }
}

