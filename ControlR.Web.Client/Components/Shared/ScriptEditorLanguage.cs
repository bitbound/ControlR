namespace ControlR.Web.Client.Components.Shared;

/// <summary>
/// Chooses the editor language from the script name's extension. A ".sh" or ".bash" name highlights
/// as shell; everything else stays PowerShell, which is what the library has always held. This
/// drives colorization only; script execution still runs PowerShell regardless of name.
/// </summary>
public static class ScriptEditorLanguage
{
  public static CodeViewLanguage ForScriptName(string scriptName) =>
    scriptName.EndsWith(".sh", StringComparison.OrdinalIgnoreCase) ||
    scriptName.EndsWith(".bash", StringComparison.OrdinalIgnoreCase)
      ? CodeViewLanguage.Bash
      : CodeViewLanguage.PowerShell;
}
