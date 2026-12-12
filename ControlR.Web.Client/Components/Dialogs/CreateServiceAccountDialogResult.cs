namespace ControlR.Web.Client.Components.Dialogs;

public sealed record CreateServiceAccountDialogResult(
  string Name,
  string? Description,
  string? CredentialName,
  DateTimeOffset? CredentialExpiresAt,
  ServiceAccountAccessMode AccessMode);
