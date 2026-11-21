namespace ControlR.Web.Client.Components.Dialogs;

/// <summary>
/// A folder as the move picker shows it. <see cref="Id"/> is null for the tree root, and
/// <see cref="Path"/> is the root-to-folder chain joined with " / ".
/// </summary>
public sealed record ScriptFolderOption(Guid? Id, string Path);
