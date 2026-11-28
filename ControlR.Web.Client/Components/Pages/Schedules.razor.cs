using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DeviceGroups;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using Microsoft.AspNetCore.Components.Authorization;

namespace ControlR.Web.Client.Components.Pages;

public partial class Schedules
{
  private static readonly string[] _timeZoneIds = [.. TimeZoneInfo.GetSystemTimeZones().Select(x => x.Id)];

  private IDisposable? _deviceChangeRegistration;
  private List<DeviceGroupDto> _deviceGroups = [];
  private bool _editingCatchUpMissedRuns;
  private bool _editingIsEnabled = true;
  private string? _editingName;
  private ScriptRepeatInterval _editingRepeatInterval = ScriptRepeatInterval.Hourly;
  private Guid _editingScriptId;
  private DateTime? _editingStartDate;
  private TimeSpan? _editingStartTime;
  private List<ScriptScheduleTargetDto> _editingTargets = [];
  private string _editingTimeZoneId = TimeZoneInfo.Local.Id;
  private bool _isBusy;
  private bool _isLoading = true;
  private Guid _newTargetId;
  private ScriptScheduleTargetKind _newTargetKind = ScriptScheduleTargetKind.Device;
  private List<ScriptRunResultDto> _results = [];
  private List<ScriptRunDto> _runs = [];
  private List<ScriptScheduleDto> _scheduleItems = [];
  private IDisposable? _scriptChangeRegistration;
  private ScriptRunDto? _selectedRun;
  private ScriptScheduleDto? _selectedSchedule;
  private IDisposable? _tagChangeRegistration;

  [Inject]
  public required AuthenticationStateProvider AuthState { get; init; }

  [Inject]
  public required IControlrApi ControlrApi { get; init; }

  [Inject]
  public required IDeviceStore DeviceStore { get; init; }

  [Inject]
  public required IDialogService DialogService { get; init; }
  public bool IsBusy
  {
    get => _isBusy;
    set
    {
      _isBusy = value;
      StateHasChanged();
    }
  }
  public bool IsLoading
  {
    get => _isLoading;
    set
    {
      _isLoading = value;
      StateHasChanged();
    }
  }

  [Inject]
  public required IScriptStore ScriptStore { get; init; }
  public ScriptScheduleDto? SelectedSchedule
  {
    get => _selectedSchedule;
    set
    {
      _selectedSchedule = value;
      StateHasChanged();
    }
  }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  [Inject]
  public required ITagStore TagStore { get; init; }

  private bool CanSave =>
    !IsBusy &&
    SelectedSchedule is not null &&
    !string.IsNullOrWhiteSpace(_editingName) &&
    _editingScriptId != Guid.Empty &&
    !string.IsNullOrWhiteSpace(_editingTimeZoneId) &&
    _editingStartDate is not null &&
    _editingStartTime is not null &&
    _editingTargets.Count > 0;

  // The pickers hold a wall clock, and DateTime.Today carries a Kind the API refuses.
  private DateTime EditingStartAt => DateTime.SpecifyKind(
    (_editingStartDate ?? DateTime.Today).Date + (_editingStartTime ?? TimeSpan.Zero),
    DateTimeKind.Unspecified);

  private bool HasUnsavedChanges =>
    SelectedSchedule is { } schedule &&
    (_editingName != schedule.Name ||
     _editingScriptId != schedule.ScriptId ||
     _editingRepeatInterval != schedule.RepeatInterval ||
     EditingStartAt != schedule.StartAt ||
     _editingTimeZoneId != schedule.TimeZoneId ||
     _editingCatchUpMissedRuns != schedule.CatchUpMissedRuns ||
     _editingIsEnabled != schedule.IsEnabled ||
     !_editingTargets.SequenceEqual(schedule.Targets));

  public void Dispose()
  {
    _deviceChangeRegistration?.Dispose();
    _scriptChangeRegistration?.Dispose();
    _tagChangeRegistration?.Dispose();
  }

  protected override async Task OnInitializedAsync()
  {
    _deviceChangeRegistration = DeviceStore.RegisterChangeHandler(this, OnTargetNamesChanged);
    _scriptChangeRegistration = ScriptStore.RegisterChangeHandler(this, OnScriptsChanged);
    _tagChangeRegistration = TagStore.RegisterChangeHandler(this, OnTargetNamesChanged);
    IsLoading = true;

    try
    {
      await ScriptStore.Refresh();
      await DeviceStore.Refresh();
      await TagStore.Refresh();
      await LoadSchedules();
    }
    finally
    {
      IsLoading = false;
    }
  }

  private static string NameFor(IEnumerable<string> names)
  {
    return names.FirstOrDefault() ?? "Unknown";
  }

  private void AddTarget()
  {
    if (_newTargetId == Guid.Empty)
    {
      return;
    }

    var target = _newTargetKind switch
    {
      ScriptScheduleTargetKind.Device => new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Device, _newTargetId, null, null),
      ScriptScheduleTargetKind.DeviceGroup => new ScriptScheduleTargetDto(ScriptScheduleTargetKind.DeviceGroup, null, _newTargetId, null),
      _ => new ScriptScheduleTargetDto(ScriptScheduleTargetKind.Tag, null, null, _newTargetId)
    };

    if (!_editingTargets.Any(x => x == target))
    {
      _editingTargets.Add(target);
    }

    _newTargetId = Guid.Empty;
    StateHasChanged();
  }

  private async Task<bool> ConfirmDiscard()
  {
    var confirmed = await DialogService.ShowMessageBoxAsync(
      "Unsaved changes",
      "The editor has unsaved changes. Discard them and switch schedules?",
      "Discard", "Cancel");

    return confirmed.GetValueOrDefault();
  }

  private async Task CreateSchedule()
  {
    // One unsaved draft at a time. Two of them look identical in the list and saving either clears
    // both, so a second click opens the draft that is already there instead of adding another.
    if (_scheduleItems.FirstOrDefault(x => x.Id == Guid.Empty) is { } existing)
    {
      await OnScheduleSelected(existing);
      return;
    }

    var draft = new ScriptScheduleDto(
      Guid.Empty,
      "New schedule",
      ScriptStore.Items.FirstOrDefault()?.Id ?? Guid.Empty,
      ScriptRepeatInterval.Hourly,
      DateTime.Now,
      TimeZoneInfo.Local.Id,
      true,
      null,
      null,
      Guid.Empty,
      DateTimeOffset.UtcNow,
      null,
      [],
      false);

    _scheduleItems.Add(draft);
    await OnScheduleSelected(draft);
  }

  private async Task DeleteSchedule()
  {
    if (SelectedSchedule is not { } schedule)
    {
      return;
    }

    var confirmed = await DialogService.ShowMessageBoxAsync(
      "Delete Schedule",
      $"Are you sure you want to delete \"{schedule.Name}\"? Its run history goes with it.",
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
      if (schedule.Id != Guid.Empty)
      {
        var result = await ControlrApi.V1.ScriptSchedules.DeleteSchedule(schedule.Id, tenantId);
        if (!result.IsSuccess)
        {
          Snackbar.Add(result.Reason, Severity.Error);
          return;
        }
      }

      _scheduleItems.RemoveAll(x => x == schedule);
      SelectedSchedule = null;
      _runs = [];
      _results = [];
      _selectedRun = null;
    }
    finally
    {
      IsBusy = false;
    }
  }

  private string DescribeTarget(ScriptScheduleTargetDto target)
  {
    return target.Kind switch
    {
      ScriptScheduleTargetKind.Device => NameFor(DeviceStore.Items.Where(d => d.Id == target.DeviceId).Select(d => d.Name)),
      ScriptScheduleTargetKind.DeviceGroup => NameFor(_deviceGroups.Where(g => g.Id == target.DeviceGroupId).Select(g => g.Name)),
      _ => NameFor(TagStore.Items.Where(t => t.Id == target.TagId).Select(t => t.Name))
    };
  }

  private async Task LoadDeviceGroups()
  {
    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var result = await ControlrApi.V1.DeviceGroups.GetAllDeviceGroups(tenantId);
    if (result.IsSuccess)
    {
      _deviceGroups = result.Value.Items.ToList();
    }
  }

  private void LoadEditor(ScriptScheduleDto schedule)
  {
    _editingName = schedule.Name;
    _editingScriptId = schedule.ScriptId;
    _editingRepeatInterval = schedule.RepeatInterval;
    _editingStartDate = schedule.StartAt.Date;
    _editingStartTime = schedule.StartAt.TimeOfDay;
    _editingTimeZoneId = schedule.TimeZoneId;
    _editingCatchUpMissedRuns = schedule.CatchUpMissedRuns;
    _editingIsEnabled = schedule.IsEnabled;
    _editingTargets = [.. schedule.Targets];

    // A target staged in the picker belongs to the schedule being left, not the one being opened.
    _newTargetId = Guid.Empty;
    _newTargetKind = ScriptScheduleTargetKind.Device;

    _runs = [];
    _results = [];
    _selectedRun = null;
    StateHasChanged();
  }

  private async Task LoadResults(ScriptRunDto run)
  {
    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var result = await ControlrApi.V1.ScriptSchedules.GetScheduleRunResults(run.ScheduleId, run.Id, tenantId);
    if (!result.IsSuccess)
    {
      Snackbar.Add(result.Reason, Severity.Error);
      return;
    }

    _results = result.Value.Items.ToList();
    StateHasChanged();
  }

  private async Task LoadRuns()
  {
    if (SelectedSchedule is not { } schedule || schedule.Id == Guid.Empty)
    {
      _runs = [];
      _results = [];
      _selectedRun = null;
      StateHasChanged();
      return;
    }

    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var result = await ControlrApi.V1.ScriptSchedules.GetScheduleRuns(schedule.Id, tenantId);
    if (!result.IsSuccess)
    {
      Snackbar.Add(result.Reason, Severity.Error);
      return;
    }

    _runs = result.Value.Items.ToList();

    // A run that was still in flight when the pane was last read has finished by now, so a refresh keeps
    // the selection and refetches its device rows. Clearing it here would empty the pane the technician
    // is watching. Selecting a different schedule runs LoadEditor, which drops the selection first, so
    // this can never carry a run across from another schedule.
    if (_selectedRun is { } selected)
    {
      _selectedRun = _runs.FirstOrDefault(x => x.Id == selected.Id);
      if (_selectedRun is not null)
      {
        await LoadResults(_selectedRun);
        return;
      }
    }

    _results = [];
    StateHasChanged();
  }

  private async Task LoadSchedules()
  {
    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var result = await ControlrApi.V1.ScriptSchedules.GetAllSchedules(tenantId);
    if (!result.IsSuccess)
    {
      Snackbar.Add(result.Reason, Severity.Error);
      return;
    }

    var drafts = _scheduleItems.Where(x => x.Id == Guid.Empty).ToList();
    _scheduleItems = [.. result.Value.Items, .. drafts];

    // The target picker reads groups from this list rather than from a store, so a refresh that does
    // not re-fetch them leaves a group created elsewhere permanently unselectable.
    await LoadDeviceGroups();
    StateHasChanged();
  }

  private Task OnCatchUpChanged(bool value)
  {
    _editingCatchUpMissedRuns = value;
    return Task.CompletedTask;
  }

  private Task OnEnabledChanged(bool value)
  {
    _editingIsEnabled = value;
    return Task.CompletedTask;
  }

  private Task OnNameChanged(string? value)
  {
    _editingName = value;
    return Task.CompletedTask;
  }

  private Task OnNewTargetIdChanged(Guid value)
  {
    _newTargetId = value;
    return Task.CompletedTask;
  }

  private Task OnNewTargetKindChanged(ScriptScheduleTargetKind value)
  {
    _newTargetKind = value;
    _newTargetId = Guid.Empty;
    return Task.CompletedTask;
  }

  private Task OnRepeatIntervalChanged(ScriptRepeatInterval value)
  {
    _editingRepeatInterval = value;
    return Task.CompletedTask;
  }

  private async Task OnResultRowClick(TableRowClickEventArgs<ScriptRunResultDto> args)
  {
    if (args.Item is not { } result)
    {
      return;
    }

    var sections = new List<string>();
    var stdout = result.Stdout;
    var stderr = result.Stderr;

    if (!string.IsNullOrWhiteSpace(stdout))
    {
      sections.Add(result.StdoutTruncated ? stdout + "\n\n(stdout truncated)" : stdout);
    }

    if (!string.IsNullOrWhiteSpace(stderr))
    {
      sections.Add(result.StderrTruncated ? stderr + "\n\n(stderr truncated)" : stderr);
    }

    var options = new DialogOptions { FullWidth = true, MaxWidth = MaxWidth.ExtraLarge };
    var parameters = new DialogParameters<ScriptRunOutputDialog>
    {
      { x => x.Title, $"{result.DeviceName} - {result.Status}" },
      { x => x.Body, string.Join("\n\n", sections) }
    };

    await DialogService.ShowAsync<ScriptRunOutputDialog>(
      $"{result.DeviceName} - {result.Status}",
      parameters,
      options);
  }

  private async Task OnRunRowClick(TableRowClickEventArgs<ScriptRunDto> args)
  {
    await OnRunSelected(args.Item);
  }

  private async Task OnRunSelected(ScriptRunDto? run)
  {
    if (run is null)
    {
      return;
    }

    _selectedRun = run;
    StateHasChanged();
    await LoadResults(run);
  }

  private async Task OnScheduleSelected(ScriptScheduleDto? schedule)
  {
    if (schedule is null || schedule.Id == SelectedSchedule?.Id)
    {
      return;
    }

    if (HasUnsavedChanges && !await ConfirmDiscard())
    {
      return;
    }

    SelectedSchedule = schedule;
    LoadEditor(schedule);
    await LoadRuns();
  }

  private Task OnScriptChanged(Guid value)
  {
    _editingScriptId = value;
    return Task.CompletedTask;
  }

  private async Task OnScriptsChanged()
  {
    if (_editingScriptId == Guid.Empty)
    {
      _editingScriptId = ScriptStore.Items.FirstOrDefault()?.Id ?? Guid.Empty;
      await InvokeAsync(StateHasChanged);
    }
  }

  private Task OnStartDateChanged(DateTime? value)
  {
    _editingStartDate = value;
    return Task.CompletedTask;
  }

  private Task OnStartTimeChanged(TimeSpan? value)
  {
    _editingStartTime = value;
    return Task.CompletedTask;
  }

  // Target chips and the picker's option list read device and tag names out of the stores at render
  // time, so a change in either store only reaches the page through a re-render. The stores raise
  // their handlers on whatever thread refreshed them, which a hub reconnect does off the renderer's
  // dispatcher, so the render has to be marshaled onto it.
  private async Task OnTargetNamesChanged()
  {
    await InvokeAsync(StateHasChanged);
  }

  private Task OnTimeZoneChanged(string? value)
  {
    _editingTimeZoneId = value ?? string.Empty;
    return Task.CompletedTask;
  }

  private Task RemoveTarget(ScriptScheduleTargetDto target)
  {
    _editingTargets.Remove(target);
    StateHasChanged();
    return Task.CompletedTask;
  }

  private Color ResultColor(ScriptRunResultStatus status)
  {
    return status switch
    {
      ScriptRunResultStatus.Succeeded => Color.Success,
      ScriptRunResultStatus.Pending or ScriptRunResultStatus.Dispatched => Color.Info,
      ScriptRunResultStatus.TimedOut or ScriptRunResultStatus.Expired or ScriptRunResultStatus.DeviceOffline
        or ScriptRunResultStatus.StillRunning => Color.Warning,
      _ => Color.Error
    };
  }

  private Color RunColor(ScriptRunStatus status)
  {
    return status switch
    {
      ScriptRunStatus.Completed => Color.Success,
      ScriptRunStatus.PartiallyCompleted => Color.Warning,
      ScriptRunStatus.Failed => Color.Error,
      _ => Color.Info
    };
  }

  private async Task RunNow()
  {
    if (SelectedSchedule is not { } schedule || schedule.Id == Guid.Empty)
    {
      Snackbar.Add("Save the schedule before running it.", Severity.Warning);
      return;
    }

    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    IsBusy = true;
    try
    {
      var result = await ControlrApi.V1.ScriptSchedules.RunSchedule(schedule.Id, tenantId);
      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      Snackbar.Add("Run requested. It starts within about thirty seconds.", Severity.Info);
      await LoadRuns();
    }
    finally
    {
      IsBusy = false;
    }
  }

  private async Task SaveSchedule()
  {
    if (SelectedSchedule is not { } schedule || !CanSave)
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
      var targets = _editingTargets.ToList();
      ScriptScheduleDto saved;

      if (schedule.Id == Guid.Empty)
      {
        var created = await ControlrApi.V1.ScriptSchedules.CreateSchedule(
          tenantId,
          new ScriptScheduleCreateRequestDto(
            _editingName!.Trim(),
            _editingScriptId,
            _editingRepeatInterval,
            EditingStartAt,
            _editingTimeZoneId,
            IsEnabled: _editingIsEnabled,
            Targets: targets,
            CatchUpMissedRuns: _editingCatchUpMissedRuns));

        if (!created.IsSuccess)
        {
          Snackbar.Add(created.Reason, Severity.Error);
          return;
        }

        _scheduleItems.RemoveAll(x => x.Id == Guid.Empty);
        saved = created.Value;
      }
      else
      {
        var updated = await ControlrApi.V1.ScriptSchedules.UpdateSchedule(
          schedule.Id,
          tenantId,
          new ScriptScheduleUpdateRequestDto(
            _editingName!.Trim(),
            _editingScriptId,
            _editingRepeatInterval,
            EditingStartAt,
            _editingTimeZoneId,
            IsEnabled: _editingIsEnabled,
            Targets: targets,
            CatchUpMissedRuns: _editingCatchUpMissedRuns));

        if (!updated.IsSuccess)
        {
          Snackbar.Add(updated.Reason, Severity.Error);
          return;
        }

        saved = updated.Value;
      }

      await LoadSchedules();

      // The reloaded list holds fresh instances, so the selection has to be re-resolved from it by
      // id or the list loses the highlight for the schedule still open in the editor. Runs are
      // reloaded because the editor refresh clears them.
      var selected = _scheduleItems.FirstOrDefault(x => x.Id == saved.Id) ?? saved;
      SelectedSchedule = selected;
      LoadEditor(selected);
      await LoadRuns();
      Snackbar.Add("Schedule saved.", Severity.Success);
    }
    finally
    {
      IsBusy = false;
    }
  }

  private Task<IEnumerable<string>> SearchTimeZones(string query, CancellationToken cancellationToken)
  {
    var matches = string.IsNullOrWhiteSpace(query)
      ? _timeZoneIds
      : _timeZoneIds.Where(x => x.Contains(query, StringComparison.OrdinalIgnoreCase));

    return Task.FromResult(matches.Take(50));
  }

  private List<(Guid Id, string Name)> TargetOptions()
  {
    return _newTargetKind switch
    {
      ScriptScheduleTargetKind.Device =>
        DeviceStore.Items.Select(d => (d.Id, d.Name)).ToList(),
      ScriptScheduleTargetKind.DeviceGroup =>
        _deviceGroups.Select(g => (g.Id, g.Name)).ToList(),
      _ => TagStore.Items.Select(t => (t.Id, t.Name)).ToList()
    };
  }
}
