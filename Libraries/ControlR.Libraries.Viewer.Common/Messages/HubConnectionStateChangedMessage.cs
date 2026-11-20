using Microsoft.AspNetCore.SignalR.Client;

namespace ControlR.Libraries.Viewer.Common.Messages;

public record HubConnectionStateChangedMessage(HubConnectionState NewState);
