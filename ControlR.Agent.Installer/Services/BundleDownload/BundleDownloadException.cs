namespace ControlR.Agent.Installer.Services.BundleDownload;

/// <summary>Raised when the bundle cannot be downloaded from the server.</summary>
internal class BundleDownloadException : InvalidOperationException
{
  public BundleDownloadException(string reason) : base(reason) { }
}
