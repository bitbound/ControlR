using System.Threading.Channels;
using ControlR.Libraries.Api.Contracts.Dtos;
using ControlR.Libraries.Api.Contracts.Dtos.HubDtos;

namespace ControlR.Libraries.Api.Contracts.Hubs;

public interface IAgentHub
{
  /// <summary>
  ///   Proves the caller owns the device's keypair and adopts its identity. Carries everything that
  ///   needs the signature: the key bootstrap for a never-seen device, tenant resolution, and
  ///   decommission handling. The server remembers the result on the connection, so beats that
  ///   follow need no signature.
  /// </summary>
  Task<HubResult<DeviceResponseDto>> AuthenticateAgent(SignedDto<DeviceUpdateRequestDto> signedDto);

  ChannelReader<byte[]> GetFileStreamFromViewer(FileUploadHubDto dto);
  Task<bool> SendChatResponse(ChatResponseHubDto responseDto);
  Task SendDesktopPreviewStream(Guid streamId, ChannelReader<byte[]> jpegChunks);

  /// <summary>
  ///   Reports telemetry for an already-authenticated connection. The agent awaits the result and
  ///   re-runs the handshake on a failure, so a rejection has to stay distinguishable from an
  ///   accepted beat. The row itself is written later, by the drain.
  /// </summary>
  Task<HubResult> SendDeviceHeartbeat(AgentHeartbeatRequestDto dto);

  Task SendDirectoryContentsStream(Guid streamId, bool directoryExists, ChannelReader<FileSystemEntryDto[]> entryChunks);
  Task<HubResult> SendFileContentStream(Guid streamId, ChannelReader<byte[]> fileChunks);
  Task SendSubdirectoriesStream(Guid streamId, ChannelReader<FileSystemEntryDto[]> subdirectoryChunks);
  Task SendTerminalOutputToViewer(string viewerConnectionId, TerminalOutputDto outputDto);

  [Obsolete("Use AuthenticateAgent and SendDeviceHeartbeat. (deprecated 2026-11-06, v0.31.x)")]
  Task<HubResult<DeviceResponseDto>> UpdateDeviceSigned(SignedDto<DeviceUpdateRequestDto> signedDto);
}
