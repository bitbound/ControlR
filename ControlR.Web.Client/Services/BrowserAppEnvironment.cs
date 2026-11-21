using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

namespace ControlR.Web.Client.Services;

internal class BrowserAppEnvironment(IWebAssemblyHostEnvironment hostEnvironment) : IAppEnvironment
{
  private readonly IWebAssemblyHostEnvironment _hostEnvironment = hostEnvironment;

  public bool IsDevelopment()
  {
    return _hostEnvironment.IsDevelopment();
  }

  public bool IsProduction()
  {
    return _hostEnvironment.IsProduction();
  }
}
