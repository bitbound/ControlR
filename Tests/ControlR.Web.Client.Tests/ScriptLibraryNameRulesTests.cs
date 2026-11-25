using ControlR.Libraries.Api.Contracts.Constants;
using ControlR.Web.Client.Components.Pages;

namespace ControlR.Web.Client.Tests;

/// <summary>
/// The script library prompts refuse a name the server would reject, so these pin the rules the
/// prompts enforce: a blank name, the length ceilings, case-sensitive uniqueness within a folder,
/// and the folder separator that the move picker's path labels are built from.
/// </summary>
public class ScriptLibraryNameRulesTests
{
  private static readonly HashSet<string> _takenFolderNames = ["Ops"];
  private static readonly HashSet<string> _takenScriptNames = ["Run.ps1"];

  [Fact]
  public void FolderNameError_WhenNameContainsASlash_ReturnsTheSlashReason()
  {
    Assert.Equal("A folder name may not contain '/'.", Scripts.FolderNameError("Ops / Nightly", _takenFolderNames));
  }

  [Fact]
  public void FolderNameError_WhenNameExceedsTheCeiling_ReturnsTheLengthReason()
  {
    var name = new string('a', DtoLimits.ScriptFolderNameMaxLength + 1);
    Assert.Equal($"A folder name may be at most {DtoLimits.ScriptFolderNameMaxLength} characters.", Scripts.FolderNameError(name, _takenFolderNames));
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   ")]
  public void FolderNameError_WhenNameIsBlank_ReturnsTheReason(string? name)
  {
    Assert.Equal("A folder needs a name.", Scripts.FolderNameError(name, _takenFolderNames));
  }

  [Fact]
  public void FolderNameError_WhenSiblingUsesTheName_ReturnsTheConflictReason()
  {
    Assert.Equal("A folder named 'Ops' already exists here.", Scripts.FolderNameError("Ops", _takenFolderNames));
  }

  [Fact]
  public void FolderNameError_WhenSiblingUsesTheSameNameInAnotherCase_Accepts()
  {
    Assert.Null(Scripts.FolderNameError("ops", _takenFolderNames));
  }

  [Fact]
  public void ScriptNameError_WhenNameExceedsTheCeiling_ReturnsTheLengthReason()
  {
    var name = new string('a', DtoLimits.ScriptNameMaxLength + 1);
    Assert.Equal($"A script name may be at most {DtoLimits.ScriptNameMaxLength} characters.", Scripts.ScriptNameError(name, _takenScriptNames));
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("   ")]
  public void ScriptNameError_WhenNameIsBlank_ReturnsTheReason(string? name)
  {
    Assert.Equal("A script needs a name.", Scripts.ScriptNameError(name, _takenScriptNames));
  }

  [Fact]
  public void ScriptNameError_WhenSiblingUsesTheName_ReturnsTheConflictReason()
  {
    Assert.Equal("A script named 'Run.ps1' already exists here.", Scripts.ScriptNameError("Run.ps1", _takenScriptNames));
  }

  [Fact]
  public void ScriptNameError_WhenSiblingUsesTheSameNameInAnotherCase_Accepts()
  {
    Assert.Null(Scripts.ScriptNameError("run.ps1", _takenScriptNames));
  }
}
