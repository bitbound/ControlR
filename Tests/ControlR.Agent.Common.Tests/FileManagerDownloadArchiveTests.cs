using ControlR.Agent.Common.Services.FileManager;
using ControlR.Agent.Shared.Services;
using ControlR.Libraries.Shared.Services;
using ControlR.Libraries.Shared.Services.FileSystem;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ControlR.Agent.Common.Tests;

/// <summary>
/// Pins that a failed download archive does not strand its temporary zip in the temp directory.
/// </summary>
public class FileManagerDownloadArchiveTests
{
  [Fact]
  public async Task CreateDownloadArchive_WhenAddingADirectoryThrows_DeletesTheTempZip()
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

    var result = await fileManager.CreateDownloadArchive([targetPath], "archive.zip");

    Assert.False(result.IsSuccess);
    fileSystem.Verify(x => x.DeleteFile(It.IsAny<string>()), Times.Once);
  }

  [Fact]
  public async Task CreateDownloadArchive_WhenASubdirectoryIsASymlink_SkipsIt()
  {
    var fileSystem = new Mock<IFileSystem>();
    var root = "/base/root";
    var regularSub = root + "/regular";
    var symlinkSub = root + "/symlinked";

    fileSystem.Setup(x => x.DirectoryExists(root)).Returns(true);

    var rootInfo = new Mock<IFileSystemDirectory>();
    rootInfo.Setup(x => x.Name).Returns("root");
    fileSystem.Setup(x => x.GetDirectoryInfo(root)).Returns(rootInfo.Object);

    fileSystem.Setup(x => x.GetDirectories(root)).Returns(new[] { regularSub, symlinkSub });
    fileSystem.Setup(x => x.GetFiles(root)).Returns(new string[0]);

    var regularInfo = new Mock<IFileSystemDirectory>();
    regularInfo.Setup(x => x.Name).Returns("regular");
    fileSystem.Setup(x => x.GetDirectoryInfo(regularSub)).Returns(regularInfo.Object);
    fileSystem.Setup(x => x.GetFiles(regularSub)).Returns(new string[0]);
    fileSystem.Setup(x => x.GetDirectories(regularSub)).Returns(new string[0]);

    var symlinkInfo = new Mock<IFileSystemDirectory>();
    symlinkInfo.Setup(x => x.Name).Returns("symlinked");
    symlinkInfo.Setup(x => x.Attributes).Returns(FileAttributes.ReparsePoint);
    fileSystem.Setup(x => x.GetDirectoryInfo(symlinkSub)).Returns(symlinkInfo.Object);
    fileSystem.Setup(x => x.GetFiles(symlinkSub)).Returns(new string[0]);
    fileSystem.Setup(x => x.GetDirectories(symlinkSub)).Returns(new string[0]);
    fileSystem.Setup(x => x.ResolveLinkTarget(symlinkSub, false)).Returns(new Mock<IFileSystemItemInfo>().Object);

    fileSystem.Setup(x => x.CreateFile(It.IsAny<string>())).Returns(new MemoryStream());

    var fileManager = CreateManager(fileSystem.Object);

    var result = await fileManager.CreateDownloadArchive([root], "archive.zip");

    Assert.True(result.IsSuccess);
    fileSystem.Verify(x => x.GetFiles(regularSub), Times.Once);
    fileSystem.Verify(x => x.GetFiles(symlinkSub), Times.Never);
  }

  [Fact]
  public async Task CreateDownloadArchive_WhenTheLinkProbeThrowsForARegularDirectory_ArchivesItAnyway()
  {
    var fileSystem = new Mock<IFileSystem>();
    var root = "/base/root";
    var sub = root + "/sub";

    fileSystem.Setup(x => x.DirectoryExists(root)).Returns(true);

    var rootInfo = new Mock<IFileSystemDirectory>();
    rootInfo.Setup(x => x.Name).Returns("root");
    fileSystem.Setup(x => x.GetDirectoryInfo(root)).Returns(rootInfo.Object);

    fileSystem.Setup(x => x.GetDirectories(root)).Returns(new[] { sub });
    fileSystem.Setup(x => x.GetFiles(root)).Returns(new string[0]);

    var subInfo = new Mock<IFileSystemDirectory>();
    subInfo.Setup(x => x.Name).Returns("sub");
    fileSystem.Setup(x => x.GetDirectoryInfo(sub)).Returns(subInfo.Object);
    fileSystem.Setup(x => x.GetFiles(sub)).Returns(new string[0]);
    fileSystem.Setup(x => x.GetDirectories(sub)).Returns(new string[0]);

    // A volume without reparse support fails the probe instead of answering null; a directory that
    // does not claim to be a link must never reach it, or the whole subdirectory is dropped.
    fileSystem.Setup(x => x.ResolveLinkTarget(sub, false)).Throws(new IOException("the reparse query failed"));

    fileSystem.Setup(x => x.CreateFile(It.IsAny<string>())).Returns(new MemoryStream());

    var fileManager = CreateManager(fileSystem.Object);

    var result = await fileManager.CreateDownloadArchive([root], "archive.zip");

    Assert.True(result.IsSuccess);
    fileSystem.Verify(x => x.GetDirectories(sub), Times.Once);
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