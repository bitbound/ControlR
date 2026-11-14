using ControlR.Web.Client.Components.Shared;

namespace ControlR.Web.Client.Tests;

/// <summary>
/// The extension suffix is the only thing that turns on Bash highlighting today, so these pin the
/// boundary: anything that is not clearly a shell script stays PowerShell.
/// </summary>
public class ScriptEditorLanguageTests
{
  [Theory]
  [InlineData("Cleanup.ps1")]
  [InlineData("module.psm1")]
  [InlineData("notes.txt")]
  [InlineData("sh")]
  [InlineData("Restart")]
  public void ForScriptName_WhenNameIsNotAShellScript_ReturnsPowerShell(string name)
  {
    Assert.Equal(CodeViewLanguage.PowerShell, ScriptEditorLanguage.ForScriptName(name));
  }

  [Theory]
  [InlineData("backup.sh")]
  [InlineData("Backup.SH")]
  [InlineData("install.bash")]
  public void ForScriptName_WhenNameHasAShellExtension_ReturnsBash(string name)
  {
    Assert.Equal(CodeViewLanguage.Bash, ScriptEditorLanguage.ForScriptName(name));
  }

  /// <summary>
  /// The Monaco id must be one the basic-languages module actually registers, or the editor
  /// silently renders plain text. Monaco spells shell as "shell", never "bash".
  /// </summary>
  [Theory]
  [InlineData(CodeViewLanguage.PowerShell, "powershell")]
  [InlineData(CodeViewLanguage.Bash, "shell")]
  [InlineData(CodeViewLanguage.CSharp, "csharp")]
  [InlineData(CodeViewLanguage.Log, "log")]
  [InlineData(CodeViewLanguage.None, "plaintext")]
  public void MonacoLanguageFor_ReturnsRegisteredMonacoIds(CodeViewLanguage language, string expected)
  {
    Assert.Equal(expected, CodeView.MonacoLanguageFor(language));
  }
}
