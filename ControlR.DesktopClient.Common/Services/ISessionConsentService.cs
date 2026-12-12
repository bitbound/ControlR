namespace ControlR.DesktopClient.Common.Services;

public interface ISessionConsentService
{
  Task<bool> RequestConsent(string requesterName, CancellationToken cancellationToken);
}
