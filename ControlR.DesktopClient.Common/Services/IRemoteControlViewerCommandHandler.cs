using ControlR.Libraries.Api.Contracts.Dtos.RemoteControlDtos;
using ControlR.Libraries.Shared.Primitives;

namespace ControlR.DesktopClient.Common.Services;

/// <summary>
/// Executes remote control commands issued by the viewer, independent of the transport that carried them.
/// Results that the viewer needs beyond success or failure are published over the messenger for the
/// session's stream to deliver.
/// </summary>
public interface IRemoteControlViewerCommandHandler
{
  Task<Result> Handle(RemoteControlDtoWrapper wrapper);
}
