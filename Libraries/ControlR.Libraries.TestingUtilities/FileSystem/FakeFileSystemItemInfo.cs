using ControlR.Libraries.Shared.Services.FileSystem;

namespace ControlR.Libraries.TestingUtilities.FileSystem;

public sealed class FakeFileSystemItemInfo(string fullName) : IFileSystemItemInfo
{
  public FileAttributes Attributes { get; init; } = FileAttributes.Normal;

  public DateTime CreationTime { get; init; } = DateTime.UtcNow;

  public bool Exists { get; init; } = true;

  public string FullName { get; init; } = fullName;

  public DateTime LastWriteTime { get; init; } = DateTime.UtcNow;

  public string Name { get; init; } = Path.GetFileName(fullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
}
