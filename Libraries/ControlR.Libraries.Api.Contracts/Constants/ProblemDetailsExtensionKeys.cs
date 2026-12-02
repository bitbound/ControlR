namespace ControlR.Libraries.Api.Contracts.Constants;

/// <summary>
/// Names of the ProblemDetails extension members ControlR writes on failure responses, shared by the
/// server that writes them and the clients that read them.
/// </summary>
public static class ProblemDetailsExtensionKeys
{
  public const string InstallerKeyRejectionCause = "rejectionCause";
}
