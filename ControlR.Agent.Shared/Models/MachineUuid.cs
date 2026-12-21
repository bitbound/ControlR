namespace ControlR.Agent.Shared.Models;

/// <summary>
///   The machine identifier reported on each heartbeat and the source that produced it. A null value
///   beside a named source means that source was read and held no usable identifier.
/// </summary>
public readonly record struct MachineUuid(string? Value, string Source)
{
  public const int MaxValueLength = 64;
  public const int MaxSourceLength = 32;

  private const string UninitializedMachineId = "uninitialized";
  private static readonly Guid _dmiPlaceholder = new("03000201-0300-0201-0300-020103000201");

  public static MachineUuid None { get; } = new(null, Sources.None);

  /// <summary>
  ///   Normalizes a raw identifier. Guid-shaped values are stored lowercase in dashed form, and
  ///   placeholders are stored as null so they never reach the server as a value.
  /// </summary>
  public static MachineUuid FromRaw(string? raw, string source)
  {
    var trimmed = raw?.Trim();

    if (string.IsNullOrEmpty(trimmed) ||
        string.Equals(trimmed, UninitializedMachineId, StringComparison.OrdinalIgnoreCase))
    {
      return new MachineUuid(null, source);
    }

    if (Guid.TryParse(trimmed, out var guid))
    {
      return guid == Guid.Empty || guid == _dmiPlaceholder
        ? new MachineUuid(null, source)
        : new MachineUuid(guid.ToString("D"), source);
    }

    return trimmed.Length <= MaxValueLength
      ? new MachineUuid(trimmed, source)
      : new MachineUuid(null, source);
  }

  public static class Sources
  {
    public const string Dmi = "Dmi";
    public const string IOKit = "IOKit";
    public const string MachineId = "MachineId";
    public const string None = "None";
    public const string Smbios = "Smbios";
  }
}
