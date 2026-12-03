namespace ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1;

public record CreateInstallerKeyResponseDto(
  Guid Id,
  Guid CreatorId,
  InstallerKeyType KeyType,
  string KeySecret,
  DateTimeOffset CreatedAt,
  uint? AllowedUses = null,
  DateTimeOffset? Expiration = null,
  string? FriendlyName = null,
  bool RevokeBlocksAuth = false,
  bool RevokeAutoUninstalls = false,
  bool AutoDelete = false)
{
  public static CreateInstallerKeyResponseDto From(InternalDtos.CreateInstallerKeyResponseDto internalDto)
  {
    return new CreateInstallerKeyResponseDto(
      internalDto.Id,
      internalDto.CreatorId,
      internalDto.KeyType,
      internalDto.KeySecret,
      internalDto.CreatedAt,
      internalDto.AllowedUses,
      internalDto.Expiration,
      internalDto.FriendlyName,
      RevokeBlocksAuth: internalDto.RevokeBlocksAuth,
      RevokeAutoUninstalls: internalDto.RevokeAutoUninstalls,
      AutoDelete: internalDto.AutoDelete);
  }
}
