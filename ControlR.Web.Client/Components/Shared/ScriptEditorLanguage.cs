namespace ControlR.Web.Client.Components.Shared;

/// <summary>
/// Chooses the editor language from the script name's extension. A ".sh" or ".bash" name highlights
/// as shell, and everything else is PowerShell. This drives colorization only, and script execution
/// runs PowerShell regardless of name.
/// </summary>
public static class ScriptEditorLanguage
{
  public static CodeViewLanguage ForScriptName(string scriptName) =>
    scriptName.EndsWith(".sh", StringComparison.OrdinalIgnoreCase) ||
    scriptName.EndsWith(".bash", StringComparison.OrdinalIgnoreCase)
      ? CodeViewLanguage.Bash
      : CodeViewLanguage.PowerShell;
}
