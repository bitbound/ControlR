namespace ControlR.DesktopClient.Common.ServiceInterfaces;

public interface IUserInteractionService
{
  Task<bool> ShowConsentDialog(string requesterName, CancellationToken cancellationToken);
}
