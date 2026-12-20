namespace ControlR.Web.Client.Extensions;

public static class DialogServiceExtensions
{
  public static async Task<bool> ShowConfirmation(
    this IDialogService dialogService,
    string title,
    string message,
    string confirmText = "Yes",
    string cancelText = "No",
    MaxWidth maxWidth = MaxWidth.Small)
  {
    var dialogOptions = new DialogOptions
    {
      BackdropClick = false,
      FullWidth = true,
      MaxWidth = maxWidth
    };

    var parameters = new DialogParameters
    {
      { "Message", message },
      { "ConfirmText", confirmText },
      { "CancelText", cancelText }
    };

    var dialogRef = await dialogService.ShowAsync<MudMessageBox>(title, parameters, dialogOptions);
    var result = await dialogRef.Result;
    
    return result is not null && !result.Canceled && result.Data is bool confirmed && confirmed;
  }

  /// <summary>
  /// Returns the name and timeout the author entered, or null when the dialog was canceled.
  /// </summary>
  public static async Task<CreateScriptDialogResult?> ShowCreateScriptDialog(
    this IDialogService dialogService,
    string initialName,
    Func<string?, string?> nameValidator)
  {
    var dialogOptions = new DialogOptions
    {
      BackdropClick = false,
      FullWidth = true,
      MaxWidth = MaxWidth.Small
    };

    var parameters = new DialogParameters<CreateScriptDialog>
    {
      { x => x.InitialName, initialName },
      { x => x.NameValidator, nameValidator }
    };

    var dialogRef = await dialogService.ShowAsync<CreateScriptDialog>("New Script", parameters, dialogOptions);
    var result = await dialogRef.Result;

    return result is not null && !result.Canceled && result.Data is CreateScriptDialogResult createResult
      ? createResult
      : null;
  }

  /// <summary>
  /// Returns true only when the caller confirmed a delete they are permitted to make.
  /// </summary>
  public static async Task<bool> ShowDeleteScriptDialog(
    this IDialogService dialogService,
    string scriptName,
    IReadOnlyList<string> scheduleNames,
    bool canDeleteSchedules)
  {
    var dialogOptions = new DialogOptions
    {
      FullWidth = true,
      MaxWidth = MaxWidth.Small
    };

    var parameters = new DialogParameters<DeleteScriptDialog>
    {
      { x => x.ScriptName, scriptName },
      { x => x.ScheduleNames, scheduleNames },
      { x => x.CanDeleteSchedules, canDeleteSchedules }
    };

    var dialogRef = await dialogService.ShowAsync<DeleteScriptDialog>("Delete Script", parameters, dialogOptions);
    var result = await dialogRef.Result;

    return result is not null && !result.Canceled && result.Data is true;
  }

  public static async Task<EditGroupDialogResult?> ShowEditGroupDialog(
    this IDialogService dialogService,
    string title,
    string name,
    string? description)
  {
    var dialogOptions = new DialogOptions
    {
      FullWidth = true,
      MaxWidth = MaxWidth.Small
    };

    var parameters = new DialogParameters<EditGroupDialog>
    {
      { x => x.Name, name },
      { x => x.Description, description }
    };

    var dialogRef = await dialogService.ShowAsync<EditGroupDialog>(title, parameters, dialogOptions);
    var result = await dialogRef.Result;

    if (result is null || result.Canceled || result.Data is not EditGroupDialogResult editResult)
    {
      return null;
    }

    return editResult;
  }

  /// <summary>
  /// Returns the destination folder, or null when the move was canceled. A null FolderId inside the
  /// result means the tree root, which is a choice rather than a cancel.
  /// </summary>
  public static async Task<MoveScriptDialogResult?> ShowMoveScriptDialog(
    this IDialogService dialogService,
    string scriptName,
    IReadOnlyList<ScriptFolderOption> options,
    Guid? currentFolderId)
  {
    var dialogOptions = new DialogOptions
    {
      FullWidth = true,
      MaxWidth = MaxWidth.Small
    };

    var parameters = new DialogParameters<MoveScriptDialog>
    {
      { x => x.ScriptName, scriptName },
      { x => x.Options, options },
      { x => x.CurrentFolderId, currentFolderId }
    };

    var dialogRef = await dialogService.ShowAsync<MoveScriptDialog>("Move Script", parameters, dialogOptions);
    var result = await dialogRef.Result;

    return result is not null && !result.Canceled && result.Data is MoveScriptDialogResult moveResult
      ? moveResult
      : null;
  }

  public static async Task<string?> ShowPrompt(
    this IDialogService dialogService,
    string title,
    string? subtitle = null,
    string? inputLabel = null,
    string? inputHintText = null,
    MaxWidth maxWidth = MaxWidth.Small,
    string? initialValue = null,
    Func<string?, string?>? validator = null)
  {
    inputHintText ??= "Enter your response here.";

    var dialogOptions = new DialogOptions
    {
      BackdropClick = false,
      FullWidth = true,
      MaxWidth = maxWidth
    };

    var parameters = new DialogParameters
    {
      { nameof(PromptDialog.Title), title },
      { nameof(PromptDialog.Subtitle), subtitle },
      { nameof(PromptDialog.InputLabel), inputLabel },
      { nameof(PromptDialog.InputHintText), inputHintText },
      { nameof(PromptDialog.InitialValue), initialValue },
      { nameof(PromptDialog.Validator), validator }
    };

    var dialogRef = await dialogService.ShowAsync<PromptDialog>(title, parameters, dialogOptions);
    var result = await dialogRef.Result;
    if (result?.Data is string { } response)
    {
      return response;
    }

    return null;
  }
}
