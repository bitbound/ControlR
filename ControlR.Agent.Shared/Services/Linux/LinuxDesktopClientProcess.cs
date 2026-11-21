
namespace ControlR.Agent.Shared.Services.Linux;

/// <summary>
/// A running DesktopClient process found by the executable it is running.
/// </summary>
/// <param name="ProcessId">The process id.</param>
/// <param name="OwnerUid">
/// The real uid that owns the process, or -1 when it could not be read. The agent spawns the login
/// screen client as root, while a user session client runs under its own uid, so this tells the two
/// apart without asking systemd.
/// </param>
/// <param name="InUserSlice">
/// Whether the process sits in a systemd user slice. The agent spawns the greeter client under its
/// own system service, so that client stays in the service's system slice, while a client started by
/// any user manager (root's included, since the desktop unit is enabled globally) sits in that
/// user's slice. An unreadable cgroup reports true, so the system-slice claim stays fail closed.
/// </param>
public readonly record struct LinuxDesktopClientProcess(int ProcessId, int OwnerUid, bool InUserSlice);
