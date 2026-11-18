using ControlR.Assist.Services;
using ControlR.Libraries.Shared.Constants;

namespace ControlR.Assist.Tests;

public sealed class AssistSettingsServiceLogPathTests
{
  [Fact]
  public void GetLogDirectoryPath_PlacesTheLogUnderTheSettingsDirectory()
  {
    var path = AssistSettingsService.GetLogDirectoryPath("dev1");

    Assert.StartsWith(AssistSettingsService.AppDataDirectoryPath, path);
    Assert.EndsWith("dev1", path);
  }

  // The id arrives on the command line, so traversal and illegal file name characters must land
  // on the default segment inside the settings directory, not somewhere else on disk.
  [Theory]
  [InlineData(".")]
  [InlineData("..")]
  [InlineData("../../x")]
  [InlineData(@"..\..\x")]
  [InlineData("/etc/cron.d")]
  [InlineData(@"C:\Windows\Temp")]
  [InlineData("a:b")]
  [InlineData("a*b")]
  public void GetLogDirectoryPath_WithInvalidInstanceId_FallsBackToTheDefault(string instanceId)
  {
    var path = AssistSettingsService.GetLogDirectoryPath(instanceId);

    Assert.StartsWith(AssistSettingsService.AppDataDirectoryPath, path);
    Assert.EndsWith(AppConstants.DefaultInstanceId, path);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   ")]
  public void GetLogDirectoryPath_WithNoInstanceId_UsesTheDefault(string? instanceId)
  {
    var path = AssistSettingsService.GetLogDirectoryPath(instanceId);

    Assert.EndsWith(AppConstants.DefaultInstanceId, path);
  }

  [Fact]
  public void GetLogDirectoryPath_WithValidInstanceId_UsesItTrimmed()
  {
    var path = AssistSettingsService.GetLogDirectoryPath(" exp ");

    Assert.EndsWith("exp", path);
  }

  // Two copies of the app derive the same directory, so the process id in the file name is what
  // keeps them off one another's log file.
  [Fact]
  public void LogFilePath_CarriesTheProcessId()
  {
    var path = AssistSettingsService.LogFilePath;

    Assert.StartsWith(AssistSettingsService.LogDirectoryPath, path);
    Assert.EndsWith($"assist-{Environment.ProcessId}-.log", path);
  }
}