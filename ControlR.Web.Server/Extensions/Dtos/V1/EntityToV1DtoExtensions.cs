using System.Collections.Immutable;

namespace ControlR.Web.Server.Extensions.Dtos.V1;

public static class EntityToV1DtoExtensions
{
  public static V1Dtos.CreateInstallerKeyResponseDto ToV1ResponseDto(this AgentInstallerKey key, string plaintextKey)
  {
    return new V1Dtos.CreateInstallerKeyResponseDto(
      key.Id,
      key.CreatorId,
      key.KeyType,
      plaintextKey,
      key.CreatedAt,
      key.AllowedUses,
      key.Expiration,
      key.FriendlyName);
  }

  public static V1Dtos.DeviceResponseDto ToV1ResponseDto(this Device device, bool isOutdated)
  {
    return new V1Dtos.DeviceResponseDto(
      device.Name,
      device.AgentVersion,
      device.CpuUtilization,
      device.Id,
      device.Is64Bit,
      device.IsOnline,
      device.LastSeen,
      device.OsArchitecture,
      device.Platform,
      device.ProcessorCount,
      device.ConnectionId,
      device.OsDescription,
      device.TenantId,
      device.TotalMemory,
      device.TotalStorage,
      device.UsedMemory,
      device.UsedStorage,
      device.CurrentUsers,
      device.MacAddresses,
      device.PublicIpV4,
      device.PublicIpV6,
      device.LocalIpV4,
      device.LocalIpV6,
      device.Drives,
      isOutdated,
      device.DnsHostName)
    {
      Alias = device.Alias,
      TagIds = device.Tags?.Select(x => x.Id).ToImmutableArray(),
      CustomerId = device.CustomerId,
      CustomerName = device.Customer?.Name
    };
  }

  public static V1Dtos.Scripts.ScriptResponseDto ToV1ResponseDto(this ScriptDefinition script)
  {
    return new V1Dtos.Scripts.ScriptResponseDto(
      script.Id,
      script.Name,
      script.Description,
      script.Content,
      script.FolderId,
      script.CreatedAt,
      script.UpdatedAt,
      script.OwnerUserId,
      script.TimeoutSeconds);
  }

  public static V1Dtos.Scripts.ScriptFolderResponseDto ToV1ResponseDto(this ScriptFolder folder)
  {
    return new V1Dtos.Scripts.ScriptFolderResponseDto(
      folder.Id,
      folder.Name,
      folder.ParentId,
      folder.CreatedAt,
      folder.OwnerUserId);
  }

  public static V1Dtos.Tags.TagResponseDto ToV1ResponseDto(this Tag tag)
  {
    var deviceIds = tag
      .Devices?
      .Select(x => x.Id)
      .ToList() ?? [];

    return new V1Dtos.Tags.TagResponseDto(
      tag.Id,
      tag.Name,
      tag.Type,
      deviceIds);
  }

  public static V1Dtos.Scripts.ScriptRunDto ToV1RunDto(this ScriptRun run)
  {
    return new V1Dtos.Scripts.ScriptRunDto(
      run.Id,
      run.ScheduleId,
      run.StartedAt,
      run.FinishedAt,
      run.Status,
      run.TotalTargets,
      run.CompletedCount,
      run.FailedCount,
      run.SkippedCount);
  }

  public static V1Dtos.Scripts.ScriptRunResultDto ToV1RunResultDto(this ScriptRunResult result)
  {
    return new V1Dtos.Scripts.ScriptRunResultDto(
      result.Id,
      result.RunId,
      result.DeviceId,
      result.DeviceName ?? result.Device?.Name ?? string.Empty,
      result.Status,
      result.StartedAt,
      result.FinishedAt,
      result.ExitCode,
      result.Stdout,
      result.StdoutTruncated,
      result.Stderr,
      result.StderrTruncated,
      result.TimedOut,
      result.Reason);
  }

  public static V1Dtos.Scripts.ScriptScheduleDto ToV1ScheduleDto(this ScriptSchedule schedule)
  {
    var targets = schedule
      .Targets?
      .Select(target => new V1Dtos.Scripts.ScriptScheduleTargetDto(
        target.Kind,
        target.DeviceId,
        target.DeviceGroupId,
        target.TagId))
      .ToList() ?? [];

    return new V1Dtos.Scripts.ScriptScheduleDto(
      schedule.Id,
      schedule.Name,
      schedule.ScriptId,
      schedule.IntervalMinutes,
      schedule.CatchUpMissedRuns,
      schedule.IsEnabled,
      schedule.NextRunAt,
      schedule.LastRunAt,
      schedule.CreatedById,
      schedule.CreatedAt,
      schedule.UpdatedAt,
      targets);
  }

  public static V1Dtos.Scripts.ScriptSummaryDto ToV1SummaryDto(this ScriptDefinition script)
  {
    return new V1Dtos.Scripts.ScriptSummaryDto(
      script.Id,
      script.Name,
      script.Description,
      script.FolderId,
      script.CreatedAt,
      script.UpdatedAt,
      script.OwnerUserId);
  }

  public static V1Dtos.DeviceSummaryDto ToV1SummaryDto(this Device device)
  {
    return new V1Dtos.DeviceSummaryDto(
      device.Id,
      device.LastSeen,
      device.AgentVersion);
  }
}
