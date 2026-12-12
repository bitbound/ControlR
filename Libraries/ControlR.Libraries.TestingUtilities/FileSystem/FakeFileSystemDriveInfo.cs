using ControlR.Libraries.Shared.Services.FileSystem;

namespace ControlR.Libraries.TestingUtilities.FileSystem;

public sealed class FakeFileSystemDriveInfo(string name, string rootPath) : IFileSystemDrive
{
  public string DriveFormat { get; init; } = string.Empty;

  public DriveType DriveType { get; init; } = DriveType.Fixed;

  public bool IsReady { get; init; } = true;

  public string Name { get; init; } = name;

  public IFileSystemDirectory RootDirectory { get; init; } = new FakeFileSystemDirectoryInfo(rootPath);

  public long TotalFreeSpace { get; init; }

  public long TotalSize { get; init; }

  public string VolumeLabel { get; init; } = string.Empty;
}
