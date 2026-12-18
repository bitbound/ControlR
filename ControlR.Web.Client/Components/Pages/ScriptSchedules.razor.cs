using ControlR.Libraries.Api.Contracts.FilterSort;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Customers;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.DeviceGroups;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;
using Microsoft.AspNetCore.Components.Authorization;

namespace ControlR.Web.Client.Components.Pages;

public partial class ScriptSchedules
{
  private static readonly TimeZoneOption[] _timeZones =
  [.. TimeZoneInfo.GetSystemTimeZones()
    .Select(x => new TimeZoneOption(x.Id, BuildTimeZoneLabel(x)))
    .OrderBy(x => x.Label)];

  private bool _canDeleteSchedules;
  private bool _canReadAuditLogs;
  private bool _canWriteTenant;
  private List<CustomerDto> _customers = [];
  private IDisposable? _deviceChangeRegistration;
  private List<DeviceGroupDto> _deviceGroups = [];
  private bool _disposed;
  private bool _editingIsEnabled = true;
  private string? _editingName;
  private ScriptRepeatInterval _editingRepeatInterval = ScriptRepeatInterval.Hourly;
  private Guid _editingScriptId;
  private DateTime? _editingStartDate;
  private TimeSpan? _editingStartTime;
  private FilterMatchMode _editingTargetFilterMatchMode = FilterMatchMode.All;
  private List<ScriptScheduleTargetDto> _editingTargets = [];
  private string _editingTimeZoneId = TimeZoneInfo.Local.Id;
  private ScriptWeekDays? _editingWeekDays;
  private bool _isBusy;
  private bool _isLoading = true;
  private Guid? _newTargetId;
  private ScriptScheduleTargetKind _newTargetKind = ScriptScheduleTargetKind.Device;
  private string? _resultSearchText;
  private MudDataGrid<ScriptRunResultDto>? _resultsGrid;
  private bool _resultsLoading;
  private int _resultsPerPage = 25;
  private ElementReference _resultsSection;
  private MudDataGrid<ScriptRunRow>? _runsGrid;
  private bool _runsLoading;
  private int _runsPerPage = 10;
  private int _runsTotal;
  private List<ScriptScheduleDto> _scheduleItems = [];
  private int _scheduleListKey;
  private IDisposable? _scriptChangeRegistration;
  private bool _scrollToResults;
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
      RenderIfNotDisposed();
    }
  }
  public bool IsLoading
  {
    get => _isLoading;
    set
    {
      _isLoading = value;
      RenderIfNotDisposed();
    }
  }

  [Inject]
  public required IJsInterop JsInterop { get; init; }

  [Inject]
  public required IScriptStore ScriptStore { get; init; }
  public ScriptScheduleDto? SelectedSchedule
  {
    get => _selectedSchedule;
    set
    {
      _selectedSchedule = value;
      RenderIfNotDisposed();
    }
  }

  [Inject]
  public required ISnackbar Snackbar { get; init; }

  [Inject]
  public required ITagStore TagStore { get; init; }

  private bool CanSave => !IsBusy && _canWriteTenant && SaveBlockedReason is null;
  private IEnumerable<DayOfWeek> EditingDays => Enum.GetValues<DayOfWeek>()
    .Where(day => ((_editingWeekDays ?? ScriptWeekDays.None) & (ScriptWeekDays)(1 << (int)day)) != 0);

  // The pickers hold a wall clock, and DateTime.Today carries a Kind the API refuses.
  private DateTime EditingStartAt => DateTime.SpecifyKind(
    (_editingStartDate ?? DateTime.Today).Date + (_editingStartTime ?? TimeSpan.Zero),
    DateTimeKind.Unspecified);
  private ScriptWeekDays? EditingWeekDays =>
    _editingRepeatInterval == ScriptRepeatInterval.Weekly ? _editingWeekDays : null;
  private bool HasUnsavedChanges =>
    SelectedSchedule is { } schedule &&
    (_editingName != schedule.Name ||
     _editingScriptId != SavedScriptId(schedule) ||
     _editingRepeatInterval != schedule.RepeatInterval ||
     EditingStartAt != schedule.StartAt ||
     _editingTimeZoneId != schedule.TimeZoneId ||
     EditingWeekDays != SavedWeekDays(schedule) ||
     _editingTargetFilterMatchMode != schedule.TargetFilterMatchMode ||
     _editingIsEnabled != schedule.IsEnabled ||
     !_editingTargets.SequenceEqual(schedule.Targets));
  private string? SaveBlockedReason
  {
    get
    {
      if (SelectedSchedule is null)
      {
        return "Select a schedule.";
      }

      if (string.IsNullOrWhiteSpace(_editingName))
      {
        return "Give the schedule a name.";
      }

      if (_editingScriptId == Guid.Empty)
      {
        return "Choose the script to run.";
      }

      if (_editingStartDate is null || _editingStartTime is null)
      {
        return "Choose the date and time of the first run.";
      }

      if (string.IsNullOrWhiteSpace(_editingTimeZoneId))
      {
        return "Choose a time zone.";
      }

      if (_editingRepeatInterval == ScriptRepeatInterval.Weekly && EditingWeekDays is null or ScriptWeekDays.None)
      {
        return "Choose at least one day of the week.";
      }

      return _editingTargets.Count == 0 ? "Add at least one target." : null;
    }
  }

  public void Dispose()
  {
    _disposed = true;
    _deviceChangeRegistration?.Dispose();
    _scriptChangeRegistration?.Dispose();
    _tagChangeRegistration?.Dispose();
  }

  protected override async Task OnAfterRenderAsync(bool firstRender)
  {
    if (!_scrollToResults)
    {
      return;
    }

    // The results panel only exists once the row click has rendered, so the scroll follows the render
    // rather than the click.
    _scrollToResults = false;
    await JsInterop.ScrollToElement(_resultsSection);
  }

  protected override async Task OnInitializedAsync()
  {
    var state = await AuthState.GetAuthenticationStateAsync();
    _canWriteTenant = state.User.HasClientPolicy(PolicyNames.RequireScriptSchedulesWrite);
    _canDeleteSchedules = state.User.HasClientPolicy(PolicyNames.RequireScriptSchedulesDelete);
    _canReadAuditLogs =
      state.User.HasClientPolicy(PolicyNames.RequireAuditLogsRead) ||
      state.User.HasClientPolicy(PolicyNames.RequireServerAuditLogsRead);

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
    catch (Exception ex)
    {
      Snackbar.Add($"Could not load schedules. {ex.Message}", Severity.Error);
    }
    finally
    {
      IsLoading = false;
    }
  }

  private static string BuildTimeZoneLabel(TimeZoneInfo zone)
  {
    var offset = zone.GetUtcOffset(DateTime.UtcNow);
    var sign = offset < TimeSpan.Zero ? "-" : "+";
    var magnitude = offset.Duration();

    return $"(UTC{sign}{magnitude.Hours:00}:{magnitude.Minutes:00}) {zone.Id.Replace('_', ' ')}";
  }

  private static IReadOnlyList<ColumnFilter> Filters<T>(GridState<T> state)
  {
    return [.. state.FilterDefinitions.Select(x => new ColumnFilter
    {
      PropertyName = x.Column?.PropertyName,
      Operator = x.Operator,
      // A date filter has to survive the browser's culture and carry the browser's offset, so it
      // travels as a round-trip value built from the local instant.
      Value = x.Value is DateTime date ? ToRoundTrip(date) : x.Value?.ToString(),
    })];
  }

  private static string KindLabel(ScriptScheduleTargetKind kind)
  {
    return kind switch
    {
      ScriptScheduleTargetKind.Device => "Device",
      ScriptScheduleTargetKind.DeviceGroup => "Group",
      ScriptScheduleTargetKind.Tag => "Tag",
      _ => "Customer"
    };
  }

  private static string NameFor(IEnumerable<string> names)
  {
    return names.FirstOrDefault() ?? "Unknown";
  }

  private static List<ColumnFilter> RunFilters(GridState<ScriptRunRow> state)
  {
    return [.. Filters(state).Select(x => new ColumnFilter
    {
      PropertyName = RunPropertyName(x.PropertyName),
      Operator = x.Operator,
      Value = x.Value,
    })];
  }

  // The grid sorts on the local start time, and the server sorts on the instant it came from. The two
  // order the same way, so only the property name has to cross over.
  private static string? RunPropertyName(string? name)
  {
    return name == nameof(ScriptRunRow.StartedLocal) ? nameof(ScriptRunDto.StartedAt) : name;
  }

  private static IReadOnlyList<ColumnSort> RunSorts(GridState<ScriptRunRow> state)
  {
    return [.. state.SortDefinitions.Select(x => new ColumnSort
    {
      PropertyName = RunPropertyName(x.SortBy),
      Descending = x.Descending,
      SortOrder = x.Index,
    })];
  }

  // A schedule stopped by a script delete carries no script, so the editor starts on the empty sentinel.
  private static Guid SavedScriptId(ScriptScheduleDto schedule) => schedule.ScriptId ?? Guid.Empty;

  // A weekly schedule saved without a mask runs on the anchor's weekday, so the editor shows that day
  // rather than an empty row of buttons.
  private static ScriptWeekDays? SavedWeekDays(ScriptScheduleDto schedule)
  {
    return schedule.RepeatInterval == ScriptRepeatInterval.Weekly
      ? schedule.WeekDays ?? (ScriptWeekDays)(1 << (int)schedule.StartAt.DayOfWeek)
      : null;
  }

  private static IReadOnlyList<ColumnSort> Sorts<T>(GridState<T> state)
  {
    return [.. state.SortDefinitions.Select(x => new ColumnSort
    {
      PropertyName = x.SortBy,
      Descending = x.Descending,
      SortOrder = x.Index,
    })];
  }

  // The server reads a date filter as an ISO round-trip value, so the browser's culture cannot change
  // which day it means.
  private static string ToRoundTrip(DateTime localDate)
  {
    return new DateTimeOffset(DateTime.SpecifyKind(localDate, DateTimeKind.Local)).ToString("O");
  }

  private void AddTarget()
  {
    if (_newTargetId is not { } id)
    {
      return;
    }

    AddTargetId(_newTargetKind, id);
    _newTargetId = null;
    RenderIfNotDisposed();
  }

  private void AddTargetId(ScriptScheduleTargetKind kind, Guid id)
  {
    var target = kind switch
    {
      ScriptScheduleTargetKind.Device => new ScriptScheduleTargetDto(kind, id, null, null),
      ScriptScheduleTargetKind.DeviceGroup => new ScriptScheduleTargetDto(kind, null, id, null),
      ScriptScheduleTargetKind.Tag => new ScriptScheduleTargetDto(kind, null, null, id),
      _ => new ScriptScheduleTargetDto(kind, null, null, null, id)
    };

    if (!_editingTargets.Any(x => x == target))
    {
      _editingTargets.Add(target);
    }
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
    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var taken = _scheduleItems.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
    var name = await DialogService.ShowPrompt(
      "New Schedule",
      inputLabel: "Name",
      inputHintText: "Names must be unique within the tenant.",
      initialValue: "New schedule",
      validator: candidate => string.IsNullOrWhiteSpace(candidate)
        ? "A schedule needs a name."
        : taken.Contains(candidate.Trim()) ? "That name is already used." : null);

    if (string.IsNullOrWhiteSpace(name))
    {
      return;
    }

    var scriptId = ScriptStore.Items.FirstOrDefault()?.Id ?? Guid.Empty;
    if (scriptId == Guid.Empty)
    {
      Snackbar.Add("Create a script before scheduling one.", Severity.Warning);
      return;
    }

    IsBusy = true;
    try
    {
      var created = await ControlrApi.V1.ScriptSchedules.CreateSchedule(
        tenantId,
        new ScriptScheduleCreateRequestDto(
          name.Trim(),
          scriptId,
          ScriptRepeatInterval.Daily,
          DateTime.SpecifyKind(DateTime.Now, DateTimeKind.Unspecified),
          TimeZoneInfo.Local.Id,
          IsEnabled: false,
          Targets: []));

      if (!created.IsSuccess)
      {
        Snackbar.Add(created.Reason, Severity.Error);
        return;
      }

      await LoadSchedules();
      SelectedSchedule = _scheduleItems.FirstOrDefault(x => x.Id == created.Value.Id) ?? created.Value;
      LoadEditor(SelectedSchedule);
      Snackbar.Add("Schedule created. Choose its targets, then save.", Severity.Success);
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Could not create the schedule. {ex.Message}", Severity.Error);
    }
    finally
    {
      IsBusy = false;
    }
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
      var result = await ControlrApi.V1.ScriptSchedules.DeleteSchedule(schedule.Id, tenantId);
      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      _scheduleItems.RemoveAll(x => x.Id == schedule.Id);
      SelectedSchedule = null;
      _selectedRun = null;
      Snackbar.Add("Schedule deleted.", Severity.Success);
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Could not delete the schedule. {ex.Message}", Severity.Error);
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
      ScriptScheduleTargetKind.Tag => NameFor(TagStore.Items.Where(t => t.Id == target.TagId).Select(t => t.Name)),
      _ => NameFor(_customers.Where(c => c.Id == target.CustomerId).Select(c => c.Name))
    };
  }

  private async Task LoadCustomers()
  {
    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var result = await ControlrApi.V1.Customers.GetAllCustomers(tenantId);
    if (result.IsSuccess)
    {
      _customers = [.. result.Value.Items];
    }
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
      _deviceGroups = [.. result.Value.Items];
    }
  }

  private void LoadEditor(ScriptScheduleDto schedule)
  {
    _editingName = schedule.Name;
    _editingScriptId = SavedScriptId(schedule);
    _editingRepeatInterval = schedule.RepeatInterval;
    _editingStartDate = schedule.StartAt.Date;
    _editingStartTime = schedule.StartAt.TimeOfDay;
    _editingTimeZoneId = schedule.TimeZoneId;
    _editingWeekDays = SavedWeekDays(schedule);
    _editingTargetFilterMatchMode = schedule.TargetFilterMatchMode;
    _editingIsEnabled = schedule.IsEnabled;
    _editingTargets = [.. schedule.Targets];

    // A target staged in the picker belongs to the schedule being left, not the one being opened.
    _newTargetId = null;
    _newTargetKind = ScriptScheduleTargetKind.Device;

    _selectedRun = null;
    _resultSearchText = null;
    RenderIfNotDisposed();
  }

  private async Task<GridData<ScriptRunResultDto>> LoadResultRows(
    GridState<ScriptRunResultDto> state,
    CancellationToken cancellationToken)
  {
    if (_selectedRun is not { } run || await AuthState.GetTenantId() is not { } tenantId)
    {
      return new GridData<ScriptRunResultDto> { TotalItems = 0, Items = [] };
    }

    _resultsLoading = true;

    try
    {
      var request = new ScriptRunResultSearchRequestDto
      {
        SearchText = _resultSearchText,
        Page = state.Page,
        PageSize = state.PageSize,
        SortDefinitions = Sorts(state),
        FilterDefinitions = Filters(state),
      };

      var result = await ControlrApi.V1.ScriptSchedules.SearchScheduleRunResults(
        run.ScheduleId, run.Id, tenantId, request, cancellationToken);

      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return new GridData<ScriptRunResultDto> { TotalItems = 0, Items = [] };
      }

      return new GridData<ScriptRunResultDto> { TotalItems = result.Value.TotalItems, Items = result.Value.Items };
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Could not load results. {ex.Message}", Severity.Error);
      return new GridData<ScriptRunResultDto> { TotalItems = 0, Items = [] };
    }
    finally
    {
      _resultsLoading = false;
    }
  }

  private async Task<GridData<ScriptRunRow>> LoadRunRows(
    GridState<ScriptRunRow> state,
    CancellationToken cancellationToken)
  {
    if (SelectedSchedule is not { } schedule || await AuthState.GetTenantId() is not { } tenantId)
    {
      return new GridData<ScriptRunRow> { TotalItems = 0, Items = [] };
    }

    _runsLoading = true;

    try
    {
      var request = new ScriptRunSearchRequestDto
      {
        Page = state.Page,
        PageSize = state.PageSize,
        SortDefinitions = RunSorts(state),
        FilterDefinitions = RunFilters(state),
      };

      var result = await ControlrApi.V1.ScriptSchedules.SearchScheduleRuns(
        schedule.Id, tenantId, request, cancellationToken);

      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return new GridData<ScriptRunRow> { TotalItems = 0, Items = [] };
      }

      _runsTotal = result.Value.TotalItems;
      return new GridData<ScriptRunRow>
      {
        TotalItems = result.Value.TotalItems,
        Items = [.. result.Value.Items.Select(run => new ScriptRunRow(run))],
      };
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Could not load runs. {ex.Message}", Severity.Error);
      return new GridData<ScriptRunRow> { TotalItems = 0, Items = [] };
    }
    finally
    {
      _runsLoading = false;
    }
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

    _scheduleItems = [.. result.Value.Items];

    // The target picker reads groups and customers from these lists rather than from a store, so a
    // refresh that does not re-fetch them leaves a row created elsewhere permanently unselectable.
    await LoadDeviceGroups();
    await LoadCustomers();
    RenderIfNotDisposed();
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

  private Task OnNewTargetIdChanged(Guid? value)
  {
    _newTargetId = value;
    return Task.CompletedTask;
  }

  private Task OnNewTargetKindChanged(ScriptScheduleTargetKind value)
  {
    _newTargetKind = value;
    _newTargetId = null;
    return Task.CompletedTask;
  }

  private Task OnRepeatIntervalChanged(ScriptRepeatInterval value)
  {
    _editingRepeatInterval = value;

    if (value == ScriptRepeatInterval.Weekly && _editingWeekDays is null or ScriptWeekDays.None)
    {
      _editingWeekDays = (ScriptWeekDays)(1 << (int)EditingStartAt.DayOfWeek);
    }

    return Task.CompletedTask;
  }

  private async Task OnResultRowClick(DataGridRowClickEventArgs<ScriptRunResultDto> args)
  {
    if (args.Item is not { } result ||
      _selectedRun is not { } run ||
      await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var fetched = await ControlrApi.V1.ScriptSchedules.GetScheduleRunResultOutput(
      run.ScheduleId, run.Id, result.Id, tenantId);

    if (!fetched.IsSuccess)
    {
      Snackbar.Add(fetched.Reason, Severity.Error);
      return;
    }

    var sections = new List<string>();
    var output = fetched.Value;

    if (!string.IsNullOrWhiteSpace(output.Stdout))
    {
      sections.Add(output.StdoutTruncated ? output.Stdout + "\n\n(stdout truncated)" : output.Stdout);
    }

    if (!string.IsNullOrWhiteSpace(output.Stderr))
    {
      sections.Add(output.StderrTruncated ? output.Stderr + "\n\n(stderr truncated)" : output.Stderr);
    }

    var options = new DialogOptions { FullWidth = true, MaxWidth = MaxWidth.ExtraLarge };
    var parameters = new DialogParameters<ScriptRunOutputDialog>
    {
      { x => x.Title, $"{result.DeviceName} - {result.Status}" },
      { x => x.Body, sections.Count == 0 ? "This device produced no output." : string.Join("\n\n", sections) }
    };

    await DialogService.ShowAsync<ScriptRunOutputDialog>(
      $"{result.DeviceName} - {result.Status}",
      parameters,
      options);
  }

  private Task OnResultSearchChanged(string? value)
  {
    _resultSearchText = value;
    return _resultsGrid?.ReloadServerData() ?? Task.CompletedTask;
  }

  private async Task OnRunRowClick(DataGridRowClickEventArgs<ScriptRunRow> args)
  {
    if (args.Item is not { } row)
    {
      return;
    }

    _selectedRun = row.Run;
    _resultSearchText = null;
    _scrollToResults = true;

    // The results grid mounts on the first selection and loads itself. After that it has to be told.
    await InvokeAsync(RenderIfNotDisposed);

    if (_resultsGrid is not null)
    {
      await _resultsGrid.ReloadServerData();
    }
  }

  private async Task OnScheduleSelected(ScriptScheduleDto? schedule)
  {
    if (schedule is null || schedule.Id == SelectedSchedule?.Id)
    {
      return;
    }

    if (HasUnsavedChanges && !await ConfirmDiscard())
    {
      // MudList moves its highlight on the click itself, so re-key it to rebuild from
      // SelectedValue, which still points at the schedule being kept.
      _scheduleListKey++;
      return;
    }

    SelectedSchedule = schedule;
    LoadEditor(schedule);
    await ReloadRuns();
  }

  private Task OnScriptChanged(Guid value)
  {
    _editingScriptId = value;
    return Task.CompletedTask;
  }

  private async Task OnScriptsChanged()
  {
    // A schedule stopped by a script delete keeps its empty selector, so saving stays blocked until an
    // editor names a script on purpose.
    if (_editingScriptId == Guid.Empty && SelectedSchedule?.ScriptId is not null)
    {
      _editingScriptId = ScriptStore.Items.FirstOrDefault()?.Id ?? Guid.Empty;
      await InvokeAsync(RenderIfNotDisposed);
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

  private Task OnTargetFilterMatchModeChanged(FilterMatchMode value)
  {
    _editingTargetFilterMatchMode = value;
    return Task.CompletedTask;
  }

  // Target chips and the picker's option list read names out of the stores at render time, so a change
  // in either store only reaches the page through a re-render marshaled onto the renderer's dispatcher.
  private async Task OnTargetNamesChanged()
  {
    await InvokeAsync(RenderIfNotDisposed);
  }

  private Task OnTimeZoneChanged(string value)
  {
    _editingTimeZoneId = value;
    return Task.CompletedTask;
  }

  private Task OnWeekDaysChanged(IEnumerable<DayOfWeek> values)
  {
    _editingWeekDays = values.Aggregate(
      ScriptWeekDays.None,
      (mask, day) => mask | (ScriptWeekDays)(1 << (int)day));

    return Task.CompletedTask;
  }

  private async Task PickDevices()
  {
    var options = new DialogOptions { FullWidth = true, MaxWidth = MaxWidth.Medium };
    var parameters = new DialogParameters<DevicePickerDialog> { { x => x.MultiSelect, true } };
    var dialog = await DialogService.ShowAsync<DevicePickerDialog>("Select Devices", parameters, options);
    var result = await dialog.Result;

    if (result is null || result.Canceled || result.Data is not List<InternalDtos.DeviceResponseDto> devices)
    {
      return;
    }

    foreach (var device in devices)
    {
      AddTargetId(ScriptScheduleTargetKind.Device, device.Id);
    }

    RenderIfNotDisposed();
  }

  private async Task PreviewTargets()
  {
    if (_editingTargets.Count == 0)
    {
      Snackbar.Add("Add a target before previewing.", Severity.Warning);
      return;
    }

    if (await AuthState.GetTenantId() is not { } tenantId)
    {
      return;
    }

    var options = new DialogOptions { FullWidth = true, MaxWidth = MaxWidth.Medium };
    var parameters = new DialogParameters<ScriptTargetPreviewDialog>
    {
      { x => x.TenantId, tenantId },
      { x => x.Targets, ([.. _editingTargets]) },
      { x => x.TargetFilterMatchMode, _editingTargetFilterMatchMode }
    };

    await DialogService.ShowAsync<ScriptTargetPreviewDialog>("Targeted devices", parameters, options);
  }

  private async Task RefreshRuns()
  {
    await ReloadRuns();

    if (_selectedRun is not null && _resultsGrid is not null)
    {
      await _resultsGrid.ReloadServerData();
    }

    Snackbar.Add($"{_runsTotal} runs found.", Severity.Success);
  }

  private async Task ReloadRuns()
  {
    if (_runsGrid is not null)
    {
      await _runsGrid.ReloadServerData();
    }
  }

  private Task RemoveTarget(ScriptScheduleTargetDto target)
  {
    _editingTargets.Remove(target);
    RenderIfNotDisposed();
    return Task.CompletedTask;
  }

  private void RenderIfNotDisposed()
  {
    if (!_disposed)
    {
      StateHasChanged();
    }
  }

  private Color ResultColor(ScriptRunResultStatus status)
  {
    return status switch
    {
      ScriptRunResultStatus.Succeeded => Color.Success,
      ScriptRunResultStatus.Created or ScriptRunResultStatus.Dispatched => Color.Info,
      ScriptRunResultStatus.TimedOut or ScriptRunResultStatus.Expired or ScriptRunResultStatus.Cancelled => Color.Warning,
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
    if (SelectedSchedule is not { } schedule)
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
      var result = await ControlrApi.V1.ScriptSchedules.RunSchedule(schedule.Id, tenantId);
      if (!result.IsSuccess)
      {
        Snackbar.Add(result.Reason, Severity.Error);
        return;
      }

      Snackbar.Add("Run queued for execution.", Severity.Info);
      await ReloadRuns();
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Could not request a run. {ex.Message}", Severity.Error);
    }
    finally
    {
      IsBusy = false;
    }
  }

  private string RunRowClass(ScriptRunRow row, int _)
  {
    return row.Run.Id == _selectedRun?.Id ?
      "cursor-pointer schedule-row-selected" :
      "cursor-pointer";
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
          Targets: [.. _editingTargets],
          TargetFilterMatchMode: _editingTargetFilterMatchMode,
          WeekDays: EditingWeekDays));

      if (!updated.IsSuccess)
      {
        Snackbar.Add(updated.Reason, Severity.Error);
        return;
      }

      await LoadSchedules();

      // The reloaded list holds fresh instances, so the selection has to be re-resolved from it by id.
      var selected = _scheduleItems.FirstOrDefault(x => x.Id == updated.Value.Id) ?? updated.Value;
      SelectedSchedule = selected;
      LoadEditor(selected);
      await ReloadRuns();
      Snackbar.Add("Schedule saved.", Severity.Success);
    }
    catch (Exception ex)
    {
      Snackbar.Add($"Could not save the schedule. {ex.Message}", Severity.Error);
    }
    finally
    {
      IsBusy = false;
    }
  }

  private async Task ShowHistory()
  {
    if (SelectedSchedule is not { } schedule)
    {
      return;
    }

    var parameters = new DialogParameters<AuditHistoryDialog>
    {
      { x => x.TargetType, AuditLogTargetTypes.ScriptSchedule },
      { x => x.TargetId, schedule.Id }
    };

    var options = new DialogOptions { FullWidth = true, MaxWidth = MaxWidth.Large };

    await DialogService.ShowAsync<AuditHistoryDialog>($"History for {schedule.Name}", parameters, options);
  }

  private List<(Guid Id, string Name)> TargetOptions()
  {
    return _newTargetKind switch
    {
      ScriptScheduleTargetKind.DeviceGroup => [.. _deviceGroups.Select(g => (g.Id, g.Name))],
      ScriptScheduleTargetKind.Tag => [.. TagStore.Items.Select(t => (t.Id, t.Name))],
      ScriptScheduleTargetKind.Customer => [.. _customers.Select(c => (c.Id, c.Name))],
      _ => []
    };
  }

  private sealed record TimeZoneOption(string Id, string Label);
}
