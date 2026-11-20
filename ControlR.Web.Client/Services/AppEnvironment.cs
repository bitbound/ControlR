namespace ControlR.Web.Client.Services;

public interface IAppEnvironment
{
  bool IsDevelopment();
  bool IsProduction();
}