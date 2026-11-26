using ControlR.Agent.Common.Interfaces;

namespace ControlR.Agent.Common.Services.Mac;

public class DesktopClientFileVerifierMac : IDesktopClientFileVerifier
{
  public Result VerifyFile(string executablePath)
  {
    return Result.Ok();
  }
}
