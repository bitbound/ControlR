using ControlR.Agent.Common.Services.FileManager;
using ControlR.Agent.Shared.Services;
using ControlR.Libraries.Shared.Services;
using ControlR.Libraries.Shared.Services.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlR.Agent.Common.Tests;

/// <summary>
/// Pins that a failed upload archive does not strand its temporary zip in the temp directory.
/// </summary>
public class FileManagerUploadArchiveTests
{
  [Fact]
  public async Task ResolveTargetFilePath_WhenAddingADirectoryThrows_DeletesTheTempZip()
  {
    var fileSystem = new Mock<IFileSystem>();
    var targetPath = "/base/target-dir";
    fileSystem.Setup(x => x.DirectoryExists(targetPath)).Returns(true);

    var directoryInfo = new Mock<IFileSystemDirectory>();
    directoryInfo.Setup(x => x.Name).Returns("target-dir");
    fileSystem.Setup(x => x.GetDirectoryInfo(targetPath)).Returns(directoryInfo.Object);

    fileSystem.Setup(x => x.CreateFile(It.IsAny<string>())).Returns(new MemoryStream());
    fileSystem.Setup(x => x.GetFiles(targetPath)).Throws(new InvalidOperationException("enumeration failed"));

    var fileManager = CreateManager(fileSystem.Object);

    var result = await fileManager.ResolveTargetFilePath(targetPath);

    Assert.False(result.IsSuccess);
    fileSystem.Verify(x => x.DeleteFile(It.IsAny<string>()), Times.Once);
  }

  private static FileManager CreateManager(IFileSystem fileSystem)
  {
    return new FileManager(
      fileSystem,
      new Mock<IFileSystemPathProvider>().Object,
      new Mock<ISystemEnvironment>().Object,
      NullLogger<FileManager>.Instance);
  }
}