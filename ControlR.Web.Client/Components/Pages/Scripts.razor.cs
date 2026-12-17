using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using ControlR.Web.Client.Components.Shared;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using System.Net;

namespace ControlR.Web.Client.Components.Pages;

public partial class Scripts : JsInteropableComponent
{
  private const string MyScriptsLabel = "My Scripts";
  private const string TenantLibraryLabel = "Tenant Library";

  private readonly List<ScriptViewModel> _scriptItems = [];

  private Guid _callerId;
  private bool _canDeleteSchedules;
  private bool _canDeleteTenant;
  private bool _canPersonal;
  private bool _canReadAuditLogs;
  private bool _canReadTenant;
  private bool _canWriteTenant;
  private bool _disposed;
  private string? _editingContent;
  private string? _editingDescription;
  private string? _editingName;
  private int? _editingTimeoutSeconds;
  private IDisposable? _folderChangeRegistration;
  private List<TreeItemData<ScriptFolderNode>> _folderItems = [];
  private bool _isBusy;
  private bool _isLoadingTree = true;
  private (Guid? FolderId, Guid? LibraryOwnerId)? _loadedNode;
  private DotNetObjectReference<Scripts>? _saveShortcutRef;
  private IDisposable? _scriptChangeRegistration;
  private ScriptFolderNode? _selectedFolderNode;
  private ScriptViewModel? _selectedScript;

  [Inject]
  public required AuthenticationStateProvider AuthState { get; init; }

  [Inject]
  public required IControlrApi ControlrApi { get; init; }

  [Inject]
  public required IDialogService DialogService { get; init; }
  public string? EditingContent
  {
    get => _editingContent;
    set
    {
      _editingContent = value;
      if (_selectedScript is { } script)
      {
        script.Content = value;
        script.HasUnsavedChanges = true;
      }
      RenderIfNotDisposed();
    }
  }
  public string? EditingDescription
  {
    get => _editingDescription;
    set
    {
      _editingDescription = value;
      if (_selectedScript is { } script)
      {
        script.Description = value;
        script.HasUnsavedChanges = true;
      }
      RenderIfNotDisposed();
    }
  }
  public string? EditingName
  {
    get => _editingName;
    set
    {
      _editingName = value;
      if (_selectedScript is { } script)
      {
        script.Name = value ?? string.Empty;
        script.HasUnsavedChanges = true;
      }
      RenderIfNotDisposed();
    }
  }
  public int? EditingTimeoutSeconds
  {
    get => _editingTimeoutSeconds;
    set
    {
      _editingTimeoutSeconds = value;
      if (_selectedScript is { } script)
      {
        script.TimeoutSeconds = value;
        script.HasUnsavedChanges = true;
      }
      RenderIfNotDisposed();
    }
  }

  // True only when the caller holds neither library permission. An empty tree on its own is not a
  // permission signal, since a failed refresh also leaves the store empty.
  public bool HasNoScriptLibrary => !_canReadTenant && !_canPersonal;
  public bool IsBusy
  {
    get => _isBusy;
    set
    {
      _isBusy = value;
      RenderIfNotDisposed();
    }
  }
  public bool IsLoadingTree
  {
    get => _isLoadingTree;
    set
    {
      _isLoadingTree = value;
      RenderIfNotDisposed();
    }
  }

  [Inject]
  public required IScriptFolderStore ScriptFolderStore { get; init; }
  public List<ScriptViewModel> ScriptItems => _scriptItems;

  [Inject]
  public required IScriptStore ScriptStore { get; init; }
  public ScriptViewModel? SelectedScript
  {
    get => _selectedScript;
    set
    {
      _selectedScript = value;
      RenderIfNotDisposed();
    }
  }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  private bool CanDeleteSelectedScript =>
    SelectedScript is { } script && CanDeleteLibrary(script.OwnerUserId);

  // A null body means the fetch has not landed (or failed); saving then would overwrite the stored
  // script with an empty buffer. An empty string is a real, saved body and stays savable. A null timeout
  // means the author has not chosen one yet, and there is no default to fall back on.
  private bool CanSave =>
    !IsBusy && CanWriteSelectedScript && SelectedScript is not null &&
    ScriptNameError(EditingName) is null && EditingContent is not null && EditingTimeoutSeconds is not null;
  private bool CanWriteSelectedLibrary =>
    SelectedFolderNode is { } node && CanWriteLibrary(node.LibraryOwnerId);
  private bool CanWriteSelectedScript =>
    SelectedScript is { } script && CanWriteLibrary(script.OwnerUserId);

  /// <summary>
  /// The editor language follows the script name's extension, so a ".sh" script highlights as
  /// shell and everything else stays PowerShell.
  /// </summary>
  private CodeViewLanguage EditorLanguage =>
    SelectedScript is { } script
      ? ScriptEditorLanguage.ForScriptName(script.Name)
      : CodeViewLanguage.PowerShell;
  private List<TreeItemData<ScriptFolderNode>> FolderItems
  {
    get => _folderItems;
    set
    {
      _folderItems = value;
      RenderIfNotDisposed();
    }
  }

  /// <summary>
  /// The editor's name check, shaped for a field's Validation parameter.
  /// </summary>
  private Func<string?, string?> ScriptNameValidator =>
    candidate => ScriptNameError(candidate);
  private ScriptFolderNode? SelectedFolderNode
  {
    get => _selectedFolderNode;
    set
    {
      _selectedFolderNode = value;
      RenderIfNotDisposed();
    }
  }

  public bool CanDeleteLibrary(Guid? ownerId) =>
    ownerId is null ? _canDeleteTenant : ownerId == _callerId && _canPersonal;

  /// <summary>
  /// Whether the caller may write in a library. The tenant library needs the tenant write
  /// permission; a personal library is the caller's own and needs self-write.
  /// </summary>
  public bool CanWriteLibrary(Guid? ownerId) =>
    ownerId is null ? _canWriteTenant : ownerId == _callerId && _canPersonal;

  /// <summary>
  /// The Ctrl+S shortcut handler. CanSave gates it so the shortcut is inert outside a savable edit.
  /// </summary>
  [JSInvokable]
  public Task OnSaveShortcut()
  {
    return CanSave ? SaveScript() : Task.CompletedTask;
  }

  /// <summary>
  /// Mirrors the server's folder name rules, so a create or rename prompt cannot submit a name the
  /// server would reject. The slash rule exists because the move picker renders a folder as a
  /// "Parent / Child" path, so a name carrying the separator makes two different folders print
  /// identically.
  /// </summary>
  internal static string? FolderNameError(string? candidate, HashSet<string> takenNames)
  {
    var name = candidate?.Trim();

    if (string.IsNullOrEmpty(name))
    {
      return "A folder needs a name.";
    }

    if (name.Length > DtoLimits.ScriptFolderNameMaxLength)
    {
      return $"A folder name may be at most {DtoLimits.ScriptFolderNameMaxLength} characters.";
    }

    if (name.Contains('/', StringComparison.Ordinal))
    {
      return "A folder name may not contain '/'.";
    }

    return takenNames.Contains(name)
      ? $"A folder named '{name}' already exists here."
      : null;
  }

  /// <summary>
  /// Mirrors the server's script name rules. Uniqueness is per folder and per library, matching the
  /// server's unique index, which is case-sensitive.
  /// </summary>
  internal static string? ScriptNameError(string? candidate, HashSet<string> takenNames)
  {
    var name = candidate?.Trim();

    if (string.IsNullOrEmpty(name))
    {
      return "A script needs a name.";
    }

    if (name.Length > DtoLimits.ScriptNameMaxLength)
    {
      return $"A script name may be at most {DtoLimits.ScriptNameMaxLength} characters.";
    }

    return takenNames.Contains(name)
      ? $"A script named '{name}' already exists here."
      : null;
  }

  protected override void Dispose(bool disposing)
  {
    if (disposing)
    {
      _disposed = true;
      _scriptChangeRegistration?.Dispose();
      _folderChangeRegistration?.Dispose();
    }

    base.Dispose(disposing);
  }

  protected override async ValueTask DisposeAsync(bool disposing)
  {
    if (disposing)
    {
      if (IsJsModuleReady)
      {
        await JsModule.InvokeVoidAsync("unregisterSaveShortcut", ComponentClosing);
      }

      _saveShortcutRef?.Dispose();
      _saveShortcutRef = null;
    }

    await base.DisposeAsync(disposing);
  }

  protected override async Task OnAfterRenderAsync(bool firstRender)
  {
    await base.OnAfterRenderAsync(firstRender);

    if (firstRender)
    {
      await WaitForJsModule(ComponentClosing);

      _saveShortcutRef = DotNetObjectReference.Create(this);
      await JsModule.InvokeVoidAsync("registerSaveShortcut", _saveShortcutRef, ComponentClosing);
    }
  }

  protected override async Task OnInitializedAsync()
  {
    await base.OnInitializedAsync();

    var state = await AuthState.GetAuthenticationStateAsync();
    _canReadTenant = state.User.HasClientPolicy(PolicyNames.RequireScriptsRead);
    _canWriteTenant = state.User.HasClientPolicy(PolicyNames.RequireScriptsWrite);
    _canDeleteSchedules = state.User.HasClientPolicy(PolicyNames.RequireScriptSchedulesDelete);
    _canDeleteTenant = state.User.HasClientPolicy(PolicyNames.RequireScriptsDelete);
    _canPersonal = state.User.HasClientPolicy(PolicyNames.RequireScriptsSelfWrite);
    _canReadAuditLogs =
      state.User.HasClientPolicy(PolicyNames.RequireAuditLogsRead) ||
      state.User.HasClientPolicy(PolicyNames.RequireServerAuditLogsRead);
    _callerId = state.User.TryGetUserId(out var userId) ? userId : Guid.Empty;

    _scriptChangeRegistration = ScriptStore.RegisterChangeHandler(this, OnStoresChanged);
    _folderChangeRegistration = ScriptFolderStore.RegisterChangeHandler(this, OnStoresChanged);

    IsLoadingTree = true;

    try
    {
      await ScriptFolderStore.Refresh();
      await ScriptStore.Refresh();
      RebuildTree();
      EnsureNodeSelected();
      await LoadScripts();
    }
    finally
    {
      IsLoadingTree = false;
    }
  }

  // Suggests a name that is not already taken so the create prompt opens valid. The server's unique
  // index is case-sensitive, so the comparison is too. A stale local list can still lose a race to
  // another editor. The server then answers 409 and the page shows it.
  private static string UniqueName(string baseName, IEnumerable<string> existingNames)
  {
    var taken = existingNames.ToHashSet(StringComparer.Ordinal);

    if (!taken.Contains(baseName))
    {
      return baseName;
    }

    for (var suffix = 2; ; suffix++)
    {
      var candidate = $"{baseName} {suffix}";
      if (!taken.Contains(candidate))
      {
        return candidate;
      }
    }
  }

  /// <summary>
  /// Every folder in the script's library as a root-to-folder path, the library root itself first.
  /// Paths are assembled from the flat store, the same way the tree is, so the move picker never
  /// needs its own hierarchy. A script only moves within its own library.
  /// </summary>
  private List<ScriptFolderOption> BuildFolderOptions(ScriptViewModel script)
  {
    var rootLabel = script.OwnerUserId is null ? TenantLibraryLabel : MyScriptsLabel;
    var options = new List<ScriptFolderOption> { new(null, rootLabel) };

    var folderOptions = ScriptFolderStore.Items
      .Where(f => f.OwnerUserId == script.OwnerUserId)
      .Select(folder =>
      {
        var segments = new List<string> { folder.Name };
        // A concurrent move can leave a cycle, and walking it without a visited set never terminates.
        var visited = new HashSet<Guid> { folder.Id };
        var cursor = folder.ParentId;

        while (cursor is { } parentId && visited.Add(parentId) && ScriptFolderStore.TryGet(parentId, out var parent))
        {
          segments.Add(parent.Name);
          cursor = parent.ParentId;
        }

        segments.Reverse();
        return new ScriptFolderOption(folder.Id, string.Join(" / ", segments));
      })
      // The store orders siblings by name alone, so without this a child sorts in under a parent
      // whose own name sorts later.
      .OrderBy(option => option.Path, StringComparer.OrdinalIgnoreCase)
      .ToList();

    options.AddRange(folderOptions);
    return options;
  }

  private void ClearEditor()
  {
    SelectedScript = null;
    _editingName = null;
    _editingDescription = null;
    _editingContent = null;
    _editingTimeoutSeconds = null;
  }

  /// <summary>
  /// Closes the editor when the selected script left the folder or library being viewed.
  /// </summary>
  private void CloseEditorIfMovedOutOfView(ScriptViewModel script)
  {
    if (SelectedScript != script || SelectedFolderNode is not { } node)
    {
      return;
    }

    var stillVisible = node.FolderId is { } viewedFolder
      ? script.FolderId == viewedFolder
      : script.FolderId == null && script.OwnerUserId == node.LibraryOwnerId;

    if (!stillVisible)
    {
      ClearEditor();
    }
  }

  private async Task CreateFolder()
  {
    if (SelectedFolderNode is not { } node || await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var parentId = node.FolderId;
    var personal = node.LibraryOwnerId is not null;
    var takenNames = ScriptFolderStore.Items
      .Where(f => f.ParentId == parentId && f.OwnerUserId == node.LibraryOwnerId)
      .Select(f => f.Name)
      .ToHashSet(StringComparer.Ordinal);
    var promptName = await DialogService.ShowPrompt(
      "New Folder",
      inputLabel: "Name",
      inputHintText: "Names must be unique within a folder and cannot contain '/'.",
      initialValue: UniqueName("New folder", takenNames),
      validator: candidate => FolderNameError(candidate, takenNames));

    if (string.IsNullOrWhiteSpace(promptName))
    {
      return;
    }

    IsBusy = true;
    try
    {
      var result = await ControlrApi.V1.ScriptFolders.CreateFolder(
        tenantId,
        new ScriptFolderCreateRequestDto(promptName.Trim(), parentId, personal));

      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      await ScriptFolderStore.AddOrUpdate(result.Value);
      RebuildTree();
    }
    finally
    {
      IsBusy = false;
    }
  }

  private async Task CreateScript()
  {
    if (SelectedFolderNode is not { } node || await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var folderId = node.FolderId;
    var personal = node.LibraryOwnerId is not null;
    var takenNames = ScriptStore.Items
      .Where(s => s.FolderId == folderId && s.OwnerUserId == node.LibraryOwnerId)
      .Select(s => s.Name)
      .ToHashSet(StringComparer.Ordinal);
    var promptName = await DialogService.ShowPrompt(
      "New Script",
      inputLabel: "Name",
      inputHintText: "Names must be unique within a folder.",
      initialValue: UniqueName("Untitled script", takenNames),
      validator: candidate => ScriptNameError(candidate, takenNames));

    if (string.IsNullOrWhiteSpace(promptName))
    {
      return;
    }

    // There is no default timeout, so the author chooses one before the script exists.
    var promptTimeout = await DialogService.ShowPrompt(
      "New Script",
      inputLabel: "Script timeout (seconds)",
      inputHintText: "How long the script may run on a device before the agent stops it.",
      validator: candidate => int.TryParse(candidate, out var seconds) &&
        seconds >= DtoLimits.ScriptTimeoutSecondsMin &&
        seconds <= DtoLimits.ScriptTimeoutSecondsMax
          ? null
          : $"Enter a whole number between {DtoLimits.ScriptTimeoutSecondsMin} and {DtoLimits.ScriptTimeoutSecondsMax}.");

    if (!int.TryParse(promptTimeout, out var timeoutSeconds))
    {
      return;
    }

    IsBusy = true;
    try
    {
      var result = await ControlrApi.V1.Scripts.CreateScript(
        tenantId,
        new ScriptCreateRequestDto(promptName.Trim(), null, string.Empty, folderId, timeoutSeconds, personal));

      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      var created = result.Value;
      var summary = new ScriptViewModel(
        new ScriptSummaryDto(
          created.Id,
          created.Name,
          created.Description,
          created.FolderId,
          created.CreatedAt,
          created.UpdatedAt,
          created.OwnerUserId))
      {
        Content = created.Content,
        TimeoutSeconds = created.TimeoutSeconds
      };

      await ScriptStore.AddOrUpdate(summary);
      await SelectScript(summary);
    }
    finally
    {
      IsBusy = false;
    }
  }

  // Prefer the tenant library root so the page opens on the shared library rather than an empty
  // personal one. Falls back to the first root when the caller cannot read the tenant library.
  private ScriptFolderNode? DefaultRootNode() =>
    (FolderItems.FirstOrDefault(item => item.Value?.LibraryOwnerId is null) ?? FolderItems.FirstOrDefault())?.Value;

  private async Task DeleteFolder(Guid folderId)
  {
    if (!ScriptFolderStore.TryGet(folderId, out var folder))
    {
      return;
    }

    var confirmed = await DialogService.ShowMessageBoxAsync(
      "Delete Folder",
      $"Are you sure you want to delete \"{folder.Name}\"? Only empty folders can be deleted.",
      "Delete", "Cancel");

    if (!confirmed.GetValueOrDefault())
    {
      return;
    }

    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    IsBusy = true;
    try
    {
      var result = await ControlrApi.V1.ScriptFolders.DeleteFolder(folderId, tenantId);
      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      // Cleared before the store fires, so the change handler's rebuild sees the real selection.
      if (SelectedFolderNode?.FolderId == folderId)
      {
        SelectedFolderNode = null;
        _loadedNode = null;
      }

      await ScriptFolderStore.Remove(folderId);
    }
    finally
    {
      IsBusy = false;
    }
  }

  private async Task DeleteScript(ScriptViewModel script)
  {
    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    // A delete takes the schedules still on the script with it, so the caller sees them before confirming.
    var schedules = await ControlrApi.V1.Scripts.GetScriptSchedules(script.Id, tenantId);

    if (!schedules.IsSuccess)
    {
      Snackbar.Add(schedules.Reason, Severity.Error);
      return;
    }

    var scheduleNames = schedules.Value.Items.Select(x => x.Name).ToArray();
    var confirmed = await DialogService.ShowDeleteScriptDialog(script.Name, scheduleNames, _canDeleteSchedules);

    if (!confirmed)
    {
      return;
    }

    IsBusy = true;
    try
    {
      var result = await ControlrApi.V1.Scripts.DeleteScript(script.Id, tenantId);
      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      await ScriptStore.Remove(script.Id);

      if (SelectedScript == script)
      {
        ClearEditor();
      }
    }
    finally
    {
      IsBusy = false;
    }
  }

  private Task DeleteSelectedScript()
  {
    return SelectedScript is { } script ? DeleteScript(script) : Task.CompletedTask;
  }

  // Lands on a library root when nothing is selected and records it as the node on screen, so a
  // later click on that same root is not mistaken for navigation and does not clear the editor.
  private void EnsureNodeSelected()
  {
    // A folder deleted elsewhere disappears from the store on refresh; drop the stale selection.
    if (SelectedFolderNode is { FolderId: { } folderId } && !ScriptFolderStore.TryGet(folderId, out _))
    {
      SelectedFolderNode = null;
    }

    SelectedFolderNode ??= DefaultRootNode();
    _loadedNode = SelectedFolderNode is { } node ? (node.FolderId, node.LibraryOwnerId) : null;
  }

  private Task LoadScripts()
  {
    _scriptItems.Clear();

    // Only the two libraries the page shows: the tenant library and the caller's own. Other users'
    // personal scripts are readable through the API with others-read but have no tree here.
    var visible = ScriptStore.Items.Where(s => s.OwnerUserId is null || s.OwnerUserId == _callerId);

    if (SelectedFolderNode is { } node)
    {
      _scriptItems.AddRange(node.FolderId is { } folderId
        ? visible.Where(s => s.FolderId == folderId)
        : visible.Where(s => s.FolderId == null && s.OwnerUserId == node.LibraryOwnerId));
    }

    RenderIfNotDisposed();
    return Task.CompletedTask;
  }

  private async Task MoveScript(ScriptViewModel script)
  {
    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var target = await DialogService.ShowMoveScriptDialog(
      script.Name,
      BuildFolderOptions(script),
      script.FolderId);

    if (target is null)
    {
      return;
    }

    IsBusy = true;
    try
    {
      var result = await ControlrApi.V1.Scripts.MoveScript(
        script.Id,
        tenantId,
        new ScriptMoveRequestDto(target.FolderId));

      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      // The move answers with the stamped version and nothing else, so the mover adopts that version
      // and records the destination the dialog chose.
      script.UpdatedAt = result.Value.UpdatedAt;
      script.FolderId = target.FolderId;

      // A clean script drops its cached body so the next open refetches the latest content; a dirty one
      // keeps its edits, and a save after a third party's post-move save conflicts and the dialog recovers it.
      if (!script.HasUnsavedChanges)
      {
        script.Content = null;
      }

      Snackbar.Add($"Moved \"{script.Name}\".", Severity.Success);

      // The moved script must not stay open when it left the node on screen, the same mismatch
      // folder navigation closes the editor to prevent. A library root lists its root scripts, so
      // the library is part of the check, not just the folder id.
      CloseEditorIfMovedOutOfView(script);

      await LoadScripts();
    }
    finally
    {
      IsBusy = false;
    }
  }

  private Task OnDescriptionChanged(string? value)
  {
    EditingDescription = value;
    return Task.CompletedTask;
  }

  /// <summary>
  /// Folder navigation closes the current script. Leaving it open would show a body that is not in
  /// the folder on screen, and the editor has no breadcrumb to say where it belongs. The library is
  /// part of the comparison because both library roots have a null folder id.
  /// </summary>
  private Task OnFolderSelectionChanged()
  {
    (Guid? FolderId, Guid? LibraryOwnerId)? node = SelectedFolderNode is { } selected
      ? (selected.FolderId, selected.LibraryOwnerId)
      : null;

    if (node != _loadedNode)
    {
      _loadedNode = node;
      ClearEditor();
    }

    return LoadScripts();
  }

  private Task OnNameChanged(string? value)
  {
    EditingName = value;
    return Task.CompletedTask;
  }

  private Task OnScriptSelected(ScriptViewModel? script)
  {
    return script is null ? Task.CompletedTask : SelectScript(script);
  }

  // Store handlers run on whichever thread refreshed the store. Marshal the rebuild and render
  // onto the renderer's dispatcher so a refresh from another thread cannot touch bound state.
  private Task OnStoresChanged()
  {
    return InvokeAsync(() =>
    {
      RebuildTree();

      // Deleting the selected folder clears the selection; land on a library root rather than an
      // empty pane while both roots are still in the tree.
      EnsureNodeSelected();

      return LoadScripts();
    });
  }

  private void RebuildTree()
  {
    // The page shows two libraries. Other users' personal folders are readable through the API with
    // others-read but have no tree here.
    var folders = ScriptFolderStore.Items
      .Where(f => f.OwnerUserId is null || f.OwnerUserId == _callerId)
      .ToList();
    var knownIds = folders.Select(f => f.Id).ToHashSet();

    // Children is read-only once set, so every node points at its own mutable bucket and the
    // parent links are filled in afterwards.
    var childBuckets = folders.ToDictionary(f => f.Id, _ => new List<TreeItemData<ScriptFolderNode>>());

    var nodes = folders.ToDictionary(
      f => f.Id,
      f => new TreeItemData<ScriptFolderNode>
      {
        Value = new ScriptFolderNode(f.Id, f.Name, f.OwnerUserId),
        Text = f.Name,
        Icon = Icons.Material.Filled.Folder,
        Expandable = true,
        Expanded = true,
        Children = childBuckets[f.Id]
      });

    var roots = new List<TreeItemData<ScriptFolderNode>>();
    List<TreeItemData<ScriptFolderNode>>? personalRootChildren = null;
    List<TreeItemData<ScriptFolderNode>>? tenantRootChildren = null;

    // A personal tree exists only for a caller who holds self-write; the tenant tree only for a
    // caller who may read the tenant library.
    if (_canPersonal)
    {
      personalRootChildren = [];
      roots.Add(new TreeItemData<ScriptFolderNode>
      {
        Value = new ScriptFolderNode(null, MyScriptsLabel, _callerId),
        Text = MyScriptsLabel,
        Icon = Icons.Material.Filled.Person,
        Expandable = true,
        Expanded = true,
        Children = personalRootChildren
      });
    }

    if (_canReadTenant)
    {
      tenantRootChildren = [];
      roots.Add(new TreeItemData<ScriptFolderNode>
      {
        Value = new ScriptFolderNode(null, TenantLibraryLabel, null),
        Text = TenantLibraryLabel,
        Icon = Icons.Material.Filled.LibraryBooks,
        Expandable = true,
        Expanded = true,
        Children = tenantRootChildren
      });
    }

    foreach (var folder in folders)
    {
      if (folder.ParentId is { } parentId && knownIds.Contains(parentId))
      {
        childBuckets[parentId].Add(nodes[folder.Id]);
      }
      else
      {
        var libraryRoot = folder.OwnerUserId is null ? tenantRootChildren : personalRootChildren;
        libraryRoot?.Add(nodes[folder.Id]);
      }
    }

    FolderItems = roots;
  }

  private async Task RenameFolder(Guid folderId)
  {
    if (!ScriptFolderStore.TryGet(folderId, out var folder))
    {
      return;
    }

    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var takenNames = ScriptFolderStore.Items
      .Where(f => f.Id != folder.Id && f.ParentId == folder.ParentId && f.OwnerUserId == folder.OwnerUserId)
      .Select(f => f.Name)
      .ToHashSet(StringComparer.Ordinal);
    var newName = await DialogService.ShowPrompt(
      "Rename Folder",
      subtitle: $"Currently \"{folder.Name}\".",
      inputLabel: "Name",
      inputHintText: "Names must be unique within a folder and cannot contain '/'.",
      initialValue: folder.Name,
      validator: candidate => FolderNameError(candidate, takenNames));

    if (string.IsNullOrWhiteSpace(newName))
    {
      return;
    }

    // The rename is a full-folder write that carries the parent, so the parent must be the
    // server's current one. A move landing while the prompt was open would otherwise be undone
    // silently, and the store only refreshes at page load. The read-then-write window remains;
    // closing it durably needs a rename-only request the server can apply without a parent.
    await ScriptFolderStore.Refresh();

    if (!ScriptFolderStore.TryGet(folderId, out var current) || current.Name == newName.Trim())
    {
      return;
    }

    IsBusy = true;
    try
    {
      var result = await ControlrApi.V1.ScriptFolders.UpdateFolder(
        folderId,
        tenantId,
        new ScriptFolderUpdateRequestDto(newName.Trim(), current.ParentId));

      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      await ScriptFolderStore.AddOrUpdate(result.Value);

      // The rebuild from the store carries the new name; the selection must follow it or the
      // highlight lands on nothing.
      if (SelectedFolderNode?.FolderId == folderId)
      {
        SelectedFolderNode = new ScriptFolderNode(result.Value.Id, result.Value.Name, result.Value.OwnerUserId);
      }
    }
    finally
    {
      IsBusy = false;
    }
  }

  private void RenderIfNotDisposed()
  {
    if (!_disposed)
    {
      StateHasChanged();
    }
  }

  private async Task SaveScript()
  {
    if (SelectedScript is not { } script ||
        string.IsNullOrWhiteSpace(EditingName) ||
        EditingTimeoutSeconds is not { } timeoutSeconds)
    {
      return;
    }

    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    IsBusy = true;
    try
    {
      var result = await ControlrApi.V1.Scripts.UpdateScript(
        script.Id,
        tenantId,
        new ScriptUpdateRequestDto(
          EditingName,
          EditingDescription,
          EditingContent ?? string.Empty,
          script.FolderId,
          timeoutSeconds,
          script.UpdatedAt));

      if (!result.IsSuccess)
      {
        if (result.StatusCode == HttpStatusCode.PreconditionFailed &&
            await DialogService.ShowConfirmation(
              "Reload script",
              "This script changed since you loaded it. Reload the latest version? Your unsaved edits will be discarded.",
              "Reload",
              "Keep editing"))
        {
          // Clearing the dirty flag lets the store merge run its clean path, which pulls the server's
          // name, description, and folder into the view model; skipping it would keep the user's last
          // known values, and the next save would silently revert a rename or move made by someone else.
          script.Content = null;
          script.HasUnsavedChanges = false;
          await ScriptStore.Refresh();

          if (ScriptStore.TryGet(script.Id, out _))
          {
            await SelectScript(script);
            CloseEditorIfMovedOutOfView(script);
            await LoadScripts();

            if (SelectedScript == script && script.Content is not null)
            {
              Snackbar.Add("Script reloaded.", Severity.Info);
            }
          }
          else
          {
            // The script was deleted elsewhere and the refresh dropped it from the list, so there is nothing to reload.
            ClearEditor();
            await LoadScripts();
            Snackbar.Add("This script no longer exists.", Severity.Info);
          }
        }
        else
        {
          Snackbar.Add(result.Reason, Severity.Error);
        }

        return;
      }

      script.Name = result.Value.Name;
      script.Description = result.Value.Description;
      script.TimeoutSeconds = result.Value.TimeoutSeconds;
      script.UpdatedAt = result.Value.UpdatedAt;
      script.HasUnsavedChanges = false;
      Snackbar.Add("Script saved.", Severity.Success);
    }
    finally
    {
      IsBusy = false;
    }
  }

  /// <summary>
  /// Checks the name in the editor against the other scripts in the open script's folder and
  /// library. The open script's own name is never a conflict.
  /// </summary>
  private string? ScriptNameError(string? candidate)
  {
    if (SelectedScript is not { } script)
    {
      return null;
    }

    var takenNames = ScriptStore.Items
      .Where(s => s.Id != script.Id && s.FolderId == script.FolderId && s.OwnerUserId == script.OwnerUserId)
      .Select(s => s.Name)
      .ToHashSet(StringComparer.Ordinal);

    return ScriptNameError(candidate, takenNames);
  }

  private async Task SelectScript(ScriptViewModel script)
  {
    SelectedScript = script;
    _editingName = script.Name;
    _editingDescription = script.Description;
    _editingContent = script.Content;
    _editingTimeoutSeconds = script.TimeoutSeconds;
    RenderIfNotDisposed();

    if (script.Content is not null)
    {
      return;
    }

    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    // Block Save and Delete while the body loads. Without this, CanSave accepts the empty buffer
    // mid-fetch and a click overwrites the stored script.
    IsBusy = true;
    try
    {
      var result = await ControlrApi.V1.Scripts.GetScript(script.Id, tenantId);
      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      // An edit made while this fetch was in flight is the technician's, not the server's. Writing the
      // fetched body over it would discard input they can still see on screen, and leave the tree showing
      // an unsaved dot for an edit that no longer exists.
      if (script.HasUnsavedChanges)
      {
        return;
      }

      script.Content = result.Value.Content;
      script.TimeoutSeconds = result.Value.TimeoutSeconds;
      script.UpdatedAt = result.Value.UpdatedAt;

      // Only push the fetched body in if this script is still the one on screen.
      if (SelectedScript == script)
      {
        _editingContent = result.Value.Content;
        _editingTimeoutSeconds = result.Value.TimeoutSeconds;
        RenderIfNotDisposed();
      }
    }
    finally
    {
      IsBusy = false;
    }
  }

  private async Task ShowHistory()
  {
    if (SelectedScript is not { } script)
    {
      return;
    }

    var parameters = new DialogParameters<AuditHistoryDialog>
    {
      { x => x.TargetType, AuditLogTargetTypes.ScriptDefinition },
      { x => x.TargetId, script.Id }
    };

    var options = new DialogOptions { FullWidth = true, MaxWidth = MaxWidth.Large };

    await DialogService.ShowAsync<AuditHistoryDialog>($"History for {script.Name}", parameters, options);
  }

  private sealed record ScriptFolderNode(Guid? FolderId, string Name, Guid? LibraryOwnerId);
}
