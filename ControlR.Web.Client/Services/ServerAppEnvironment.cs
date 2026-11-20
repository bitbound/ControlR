using Microsoft.Extensions.Hosting;

namespace ControlR.Web.Client.Services;

internal class ServerAppEnvironment(IHostEnvironment hostEnvironment) : IAppEnvironment
{
  private readonly IHostEnvironment _hostEnvironment = hostEnvironment;

  public bool IsDevelopment()
  {
    return _hostEnvironment.IsDevelopment();
  }

  public bool IsProduction()
  {
    return _hostEnvironment.IsProduction();
  }
}
