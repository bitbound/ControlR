using ControlR.Libraries.Ipc;
using ControlR.Libraries.Shared.Services.Processes;

namespace ControlR.Agent.Common.Services;

public record IpcServerRecord(IProcess Process, IIpcServer Server);
