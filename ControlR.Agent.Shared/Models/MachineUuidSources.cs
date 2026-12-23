namespace ControlR.Agent.Shared.Models;

/// <summary>
///   The source names recorded in <see cref="MachineUuid.Source"/> for each platform identifier read.
/// </summary>
public static class MachineUuidSources
{
  /// <summary>
  ///   The Linux firmware identifier read from <c>/sys/class/dmi/id/product_uuid</c>.
  /// </summary>
  public const string Dmi = "Dmi";

  /// <summary>
  ///   The macOS platform UUID read through IOKit.
  /// </summary>
  public const string IOKit = "IOKit";

  /// <summary>
  ///   The Linux installation identifier read from <c>/etc/machine-id</c>.
  /// </summary>
  public const string MachineId = "MachineId";

  /// <summary>
  ///   No identifier source produced a value.
  /// </summary>
  public const string None = "None";

  /// <summary>
  ///   The Windows system UUID read from the SMBIOS firmware table.
  /// </summary>
  public const string Smbios = "Smbios";
}
