using System.ComponentModel.DataAnnotations;
using ControlR.Web.Server.Data.Entities.Bases;

namespace ControlR.Web.Server.Data.Entities;

public class AgentInstallerKeyUsage : TenantEntityBase
{
    public AgentInstallerKey? AgentInstallerKey { get; set; }

    // Null once the key is deleted. The row is audit history, so it outlives the key that wrote it.
    public Guid? AgentInstallerKeyId { get; set; }

    [StringLength(100)]
    public string? DeviceAlias { get; set; }

    public Guid DeviceId { get; set; }

    // What the device was called when it enrolled, so the row still identifies a device that has
    // since been deleted.
    [StringLength(Device.MaxNameLength)]
    public string? DeviceName { get; set; }

    public string? RemoteIpAddress { get; set; }
}
