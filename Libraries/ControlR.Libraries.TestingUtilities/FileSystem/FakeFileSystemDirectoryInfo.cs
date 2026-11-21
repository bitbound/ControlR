using ControlR.Libraries.Shared.Services.FileSystem;

namespace ControlR.Libraries.TestingUtilities.FileSystem;

public sealed class FakeFileSystemDirectoryInfo(string fullName) : IFileSystemDirectory
{
  public FileAttributes Attributes { get; init; } = FileAttributes.Directory;

  public DateTime CreationTime { get; init; } = DateTime.UtcNow;

  public bool Exists { get; init; } = true;

  public string FullName { get; init; } = fullName;

  public DateTime LastWriteTime { get; init; } = DateTime.UtcNow;

  public string Name { get; init; } = Path.GetFileName(fullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

  public IFileSystemDirectory? Parent { get; init; }
}
