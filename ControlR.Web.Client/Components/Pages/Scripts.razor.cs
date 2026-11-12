using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using Microsoft.AspNetCore.Components.Authorization;

namespace ControlR.Web.Client.Components.Pages;

public partial class Scripts
{
  private string? _editingContent;
  private string? _editingDescription;
  private string? _editingName;
  private IDisposable? _folderChangeRegistration;
  private List<TreeItemData<ScriptFolderNode>> _folderItems = [];
  private bool _isBusy;
  private bool _isLoadingTree = true;
  private IDisposable? _scriptChangeRegistration;
  private readonly List<ScriptViewModel> _scriptItems = [];
  private ScriptFolderNode? _selectedFolderNode;
  private ScriptViewModel? _selectedScript;

  [Inject]
  public required AuthenticationStateProvider AuthState { get; init; }

  [Inject]
  public required IDialogService DialogService { get; init; }

  [Inject]
  public required IControlrApi ControlrApi { get; init; }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  [Inject]
  public required IScriptFolderStore ScriptFolderStore { get; init; }

  [Inject]
  public required IScriptStore ScriptStore { get; init; }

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
      StateHasChanged();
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
      StateHasChanged();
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
      StateHasChanged();
    }
  }

  public bool IsBusy
  {
    get => _isBusy;
    set
    {
      _isBusy = value;
      StateHasChanged();
    }
  }

  public bool IsLoadingTree
  {
    get => _isLoadingTree;
    set
    {
      _isLoadingTree = value;
      StateHasChanged();
    }
  }

  public List<ScriptViewModel> ScriptItems => _scriptItems;

  public ScriptViewModel? SelectedScript
  {
    get => _selectedScript;
    set
    {
      _selectedScript = value;
      StateHasChanged();
    }
  }

  public void Dispose()
  {
    _scriptChangeRegistration?.Dispose();
    _folderChangeRegistration?.Dispose();
  }

  private bool CanSave => !IsBusy && SelectedScript is not null && !string.IsNullOrWhiteSpace(EditingName);

  private List<TreeItemData<ScriptFolderNode>> FolderItems
  {
    get => _folderItems;
    set
    {
      _folderItems = value;
      StateHasChanged();
    }
  }

  private ScriptFolderNode? SelectedFolderNode
  {
    get => _selectedFolderNode;
    set
    {
      _selectedFolderNode = value;
      StateHasChanged();
    }
  }

  protected override async Task OnInitializedAsync()
  {
    _scriptChangeRegistration = ScriptStore.RegisterChangeHandler(this, OnStoresChangedAsync);
    _folderChangeRegistration = ScriptFolderStore.RegisterChangeHandler(this, OnStoresChangedAsync);

    IsLoadingTree = true;

    try
    {
      await ScriptFolderStore.Refresh();
      await ScriptStore.Refresh();
      RebuildTree();
      await LoadScriptsAsync();
    }
    finally
    {
      IsLoadingTree = false;
    }
  }

  private async Task CreateFolderAsync()
  {
    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    IsBusy = true;
    try
    {
      var result = await ControlrApi.V1.ScriptFolders.CreateFolder(
        tenantId,
        new ScriptFolderCreateRequestDto("New folder", SelectedFolderNode?.FolderId));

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

  private async Task CreateScriptAsync()
  {
    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    IsBusy = true;
    try
    {
      var result = await ControlrApi.V1.Scripts.CreateScript(
        tenantId,
        new ScriptCreateRequestDto("Untitled script", null, string.Empty, SelectedFolderNode?.FolderId));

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
          created.UpdatedAt))
      {
        Content = created.Content
      };

      await ScriptStore.AddOrUpdate(summary);
      await SelectScriptAsync(summary);
    }
    finally
    {
      IsBusy = false;
    }
  }

  private async Task DeleteScriptAsync()
  {
    if (SelectedScript is not { } script)
    {
      return;
    }

    var confirmed = await DialogService.ShowMessageBoxAsync(
      "Delete Script",
      $"Are you sure you want to delete \"{script.Name}\"?",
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
      var result = await ControlrApi.V1.Scripts.DeleteScript(script.Id, tenantId);
      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      await ScriptStore.Remove(script.Id);

      if (SelectedScript == script)
      {
        SelectedScript = null;
        _editingName = null;
        _editingDescription = null;
        _editingContent = null;
      }
    }
    finally
    {
      IsBusy = false;
    }
  }

  private Task LoadScriptsAsync()
  {
    _scriptItems.Clear();
    _scriptItems.AddRange(
      SelectedFolderNode?.FolderId is { } folderId
        ? ScriptStore.Items.Where(s => s.FolderId == folderId)
        : ScriptStore.Items);

    StateHasChanged();
    return Task.CompletedTask;
  }

  private Task OnDescriptionChanged(string? value)
  {
    EditingDescription = value;
    return Task.CompletedTask;
  }

  private Task OnNameChanged(string? value)
  {
    EditingName = value;
    return Task.CompletedTask;
  }

  private Task OnScriptSelectedAsync(ScriptViewModel? script)
  {
    return script is null ? Task.CompletedTask : SelectScriptAsync(script);
  }

  private Task OnStoresChangedAsync()
  {
    RebuildTree();
    return LoadScriptsAsync();
  }

  private void RebuildTree()
  {
    var folders = ScriptFolderStore.Items.ToList();
    var knownIds = folders.Select(f => f.Id).ToHashSet();

    // Children is read-only once set, so every node points at its own mutable bucket and the
    // parent links are filled in afterwards.
    var childBuckets = folders.ToDictionary(f => f.Id, _ => new List<TreeItemData<ScriptFolderNode>>());

    var nodes = folders.ToDictionary(
      f => f.Id,
      f => new TreeItemData<ScriptFolderNode>
      {
        Value = new ScriptFolderNode(f.Id, f.Name),
        Text = f.Name,
        Icon = Icons.Material.Filled.Folder,
        Expandable = true,
        Expanded = true,
        Children = childBuckets[f.Id]
      });

    var roots = new List<TreeItemData<ScriptFolderNode>>
    {
      new()
      {
        Value = new ScriptFolderNode(null, "All scripts"),
        Text = "All scripts",
        Icon = Icons.Material.Filled.LibraryBooks,
        Expandable = false
      }
    };

    foreach (var folder in folders)
    {
      if (folder.ParentId is { } parentId && knownIds.Contains(parentId))
      {
        childBuckets[parentId].Add(nodes[folder.Id]);
      }
      else
      {
        roots.Add(nodes[folder.Id]);
      }
    }

    FolderItems = roots;
  }

  private async Task SaveScriptAsync()
  {
    if (SelectedScript is not { } script || string.IsNullOrWhiteSpace(EditingName))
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
          script.FolderId));

      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      script.Name = result.Value.Name;
      script.Description = result.Value.Description;
      script.HasUnsavedChanges = false;
      Snackbar.Add("Script saved.", Severity.Success);
    }
    finally
    {
      IsBusy = false;
    }
  }

  private async Task SelectScriptAsync(ScriptViewModel script)
  {
    SelectedScript = script;
    _editingName = script.Name;
    _editingDescription = script.Description;
    _editingContent = script.Content;
    StateHasChanged();

    if (script.Content is not null)
    {
      return;
    }

    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var result = await ControlrApi.V1.Scripts.GetScript(script.Id, tenantId);
    if (!result.IsSuccess)
    {
      Snackbar.Add(result.Reason, Severity.Error);
      return;
    }

    script.Content = result.Value.Content;

    // Only push the fetched body in if this script is still the one on screen.
    if (SelectedScript == script)
    {
      _editingContent = result.Value.Content;
      StateHasChanged();
    }
  }

  private sealed record ScriptFolderNode(Guid? FolderId, string Name);
}
