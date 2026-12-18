using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ControlR.DesktopClient.Common;
using ControlR.DesktopClient.Common.ServiceInterfaces;
using ControlR.DesktopClient.Common.ViewModels;
using ControlR.DesktopClient.Mac.Services;
using ControlR.DesktopClient.Views.Mac;
using ControlR.Libraries.Api.Contracts.Enums;

namespace ControlR.DesktopClient.ViewModels.Mac;

public interface IPermissionsViewModelMac : IPermissionsViewModel
{
  string? AccessibilityGrantInstructions { get; }
  string AccessibilityPaneName { get; }
  IAsyncRelayCommand GrantMacAccessibilityPermissionCommand { get; }
  IAsyncRelayCommand GrantMacScreenCapturePermissionCommand { get; }
  bool IsMacAccessibilityPermissionGranted { get; }
  bool IsMacScreenCapturePermissionGranted { get; }
  IRelayCommand OpenAccessibilitySettingsCommand { get; }
  IRelayCommand OpenScreenCaptureSettingsCommand { get; }
  string? PermissionStatusMessage { get; }
  MessageSeverity PermissionStatusSeverity { get; }
  string ScreenRecordingPaneName { get; }
  void RefreshPermissionStatus();
  Task SetPermissionValues();
}

[SuppressMessage("Performance", "CA1822:Mark members as static")]
public partial class PermissionsViewModelMac(
  IMacInterop macInterop,
  IDesktopClientPermissionService desktopClientPermissionService) : ViewModelBase<PermissionsViewMac>, IPermissionsViewModelMac
{
  private readonly IDesktopClientPermissionService _desktopClientPermissionService = desktopClientPermissionService;
  private readonly IMacInterop _macInterop = macInterop;
  private readonly Version _macOSVersion = macInterop.GetMacOSProductVersion();

  [ObservableProperty]
  private bool _isMacAccessibilityPermissionGranted;

  [ObservableProperty]
  private bool _isMacScreenCapturePermissionGranted;

  [ObservableProperty]
  private string? _permissionStatusMessage;

  [ObservableProperty]
  private MessageSeverity _permissionStatusSeverity = MessageSeverity.Information;

  [ObservableProperty]
  public partial string? AccessibilityGrantInstructions { get; set; }

  public string AccessibilityPaneName => GetAccessibilityPaneName(_macOSVersion);

  public string ScreenRecordingPaneName => _macOSVersion >= new Version(27, 3)
    ? Localization.MacScreenSystemAudioRecordingPane
    : Localization.ScreenRecording;

  public void RefreshPermissionStatus()
  {
    ApplyPermissionState(_macInterop.IsMacAccessibilityPermissionGranted(), _macInterop.IsMacScreenCapturePermissionGranted());
  }

  public async Task SetPermissionValues()
  {
    var platformState = await _desktopClientPermissionService.GetPlatformPermissionState();
    ApplyPermissionState(platformState.IsAccessibilityGranted == true, platformState.IsScreenCaptureGranted == true);
  }

  protected override async Task OnInitializeAsync()
  {
    await base.OnInitializeAsync();
    await SetPermissionValues();
  }

  private static string GetAccessibilityPaneName(Version version)
  {
    if (version >= new Version(27, 3))
    {
      return Localization.MacSystemAppProtectionOverridePane;
    }

    if (version >= new Version(27, 0))
    {
      return Localization.MacDeviceControlAndDataAccessPane;
    }

    return Localization.Accessibility;
  }

  private void ApplyPermissionState(bool accessibilityGranted, bool screenCaptureGranted)
  {
    IsMacAccessibilityPermissionGranted = accessibilityGranted;
    IsMacScreenCapturePermissionGranted = screenCaptureGranted;
    PermissionStatusMessage = accessibilityGranted && screenCaptureGranted ? null : Localization.MacPermissionStaleHint;
    PermissionStatusSeverity = MessageSeverity.Information;
    AccessibilityGrantInstructions = _macOSVersion >= new Version(27, 3) && !accessibilityGranted
      ? Localization.MacAccessibilityGrantInstructions
      : null;
  }

  [RelayCommand]
  private async Task GrantMacAccessibilityPermission()
  {
    if (_macOSVersion >= new Version(27, 3))
    {
      // 27.3 shows no prompt for non-assistive apps. The call only registers the request.
      _macInterop.RequestAccessibilityPermission();
      _macInterop.OpenAccessibilityPreferences();
      await SetPermissionValues();
      return;
    }

    if (!_macInterop.RequestAccessibilityPermission())
    {
      PermissionStatusMessage = Localization.MacAccessibilityPermissionRestartRequired;
      PermissionStatusSeverity = MessageSeverity.Warning;
    }

    await SetPermissionValues();
  }

  [RelayCommand]
  private async Task GrantMacScreenCapturePermission()
  {
    if (!_macInterop.RequestScreenCapturePermission())
    {
      PermissionStatusMessage = Localization.MacScreenCapturePermissionRestartRequired;
      PermissionStatusSeverity = MessageSeverity.Warning;
    }

    await SetPermissionValues();
  }

  [RelayCommand]
  private void OpenAccessibilitySettings()
  {
    _macInterop.OpenAccessibilityPreferences();
  }

  [RelayCommand]
  private void OpenScreenCaptureSettings()
  {
    _macInterop.OpenScreenRecordingPreferences();
  }
}
