namespace ControlR.Agent.Installer.Services.BundleDownload;

/// <summary>Raised when the downloaded bundle does not match the SHA-256 the server announced.</summary>
internal class BundleHashMismatchException : InvalidOperationException
{
  public BundleHashMismatchException(string reason) : base(reason) { }
}
