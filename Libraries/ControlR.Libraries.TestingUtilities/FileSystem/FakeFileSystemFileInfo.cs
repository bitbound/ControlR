using ControlR.Libraries.Shared.Services.FileSystem;

namespace ControlR.Libraries.TestingUtilities.FileSystem;

public sealed class FakeFileSystemFileInfo(string fullName) : IFileSystemFile
{
  public FileAttributes Attributes { get; init; } = FileAttributes.Normal;

  public string FullName { get; init; } = fullName;

  public DateTime LastWriteTime { get; init; } = DateTime.UtcNow;

  public long Length { get; init; }

  public string Name { get; init; } = Path.GetFileName(fullName);
}
