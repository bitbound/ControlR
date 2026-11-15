using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using ControlR.Libraries.Api.Contracts.Dtos.Devices;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace ControlR.Web.Server.Services.DeviceManagement;

/// <summary>
///   Copies agent-reported values onto a <see cref="Device"/> entity one property at a time, leaving
///   every column the agent does not own alone.
/// </summary>
/// <remarks>
///   Callers mark the entity <see cref="EntityState.Unchanged"/> before applying, so snapshot change
///   tracking narrows the resulting <c>UPDATE</c> to the columns that actually differ. Marking the
///   entity <c>Modified</c> instead rewrites every column from whatever the read happened to return,
///   which silently reverts a concurrent edit to <c>Alias</c>, <c>CustomerId</c>, or
///   <c>DeviceGroupId</c> that lands between the read and the write. <c>Device</c> has no concurrency
///   token, so nothing else would catch it.
///   <para>
///   Collections are only assigned when their contents differ. EF compares a reassigned array or owned
///   collection by reference, so an unconditional reassignment of byte-identical content marks the
///   column modified on every pass.
///   </para>
/// </remarks>
internal static class DevicePropertyWriter
{
  private const BindingFlags DtoBindingFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy;

  private static readonly ConcurrentDictionary<Type, ImmutableDictionary<string, PropertyInfo>> _dtoProperties = [];

  /// <summary>
  ///   Replaces the drives only when their contents differ. They are mapped with
  ///   <c>OwnsMany(...).ToJson()</c>, so a reassigned list rewrites the whole JSON document. A null
  ///   collection declines to overwrite, matching <see cref="ApplyDto"/>, so a caller that forgot the
  ///   admission check cannot throw here.
  /// </summary>
  internal static void ApplyDrives(Device device, IEnumerable<Drive>? drives)
  {
    if (drives is null)
    {
      return;
    }

    var newDrives = drives as IReadOnlyCollection<Drive> ?? drives.ToList();

    if (ContentsEqual(device.Drives, newDrives))
    {
      return;
    }

    device.Drives = [.. newDrives];
  }

  /// <summary>
  ///   Copies every entity property that the DTO also declares, except <paramref name="excludeProperties"/>.
  ///   Strings longer than the column's maximum length are truncated rather than rejected.
  /// </summary>
  internal static void ApplyDto<TDto>(EntityEntry entry, TDto dto, params string[] excludeProperties)
    where TDto : notnull
  {
    var dtoProps = _dtoProperties.GetOrAdd(
      typeof(TDto),
      t => t.GetProperties(DtoBindingFlags).ToImmutableDictionary(x => x.Name));

    foreach (var prop in entry.Properties)
    {
      var propName = prop.Metadata.Name;

      if (excludeProperties.Contains(propName) ||
          !dtoProps.TryGetValue(propName, out var propInfo))
      {
        continue;
      }

      var dtoValue = propInfo.GetValue(dto);

      if (dtoValue == null)
      {
        // Can't assign null to a non-nullable value type; skip.
        if (prop.Metadata.ClrType.IsValueType && Nullable.GetUnderlyingType(prop.Metadata.ClrType) == null)
        {
          continue;
        }

        // Can't assign null to a non-nullable reference type; skip.
        if (!prop.Metadata.ClrType.IsValueType && !prop.Metadata.IsNullable)
        {
          continue;
        }
      }
      else if (ContentsEqual(prop.CurrentValue, dtoValue))
      {
        // Leaving CurrentValue untouched keeps the column out of the UPDATE.
        continue;
      }

      var maxLength = prop.Metadata.GetMaxLength();

      if (maxLength is > 0 &&
          prop.Metadata.ClrType == typeof(string) &&
          dtoValue is string dtoString &&
          dtoString.Length > maxLength.Value)
      {
        prop.CurrentValue = dtoString[..maxLength.Value];
      }
      else
      {
        prop.CurrentValue = dtoValue;
      }
    }
  }

  /// <summary>
  ///   Value comparison for what the agent reports. Everything arrives as a fresh instance over
  ///   MessagePack, so reference equality never holds and this is what keeps an unchanged column out of
  ///   the <c>UPDATE</c>. For a collection, EF compares a reassigned one by reference, so an
  ///   unconditional reassignment of identical content marks the column modified anyway.
  /// </summary>
  private static bool ContentsEqual(object? current, object? incoming)
  {
    if (ReferenceEquals(current, incoming))
    {
      return true;
    }

    if (current is null || incoming is null)
    {
      return false;
    }

    var currentSeq = current as IEnumerable;
    var incomingSeq = incoming as IEnumerable;

    if (current is string || incoming is string || currentSeq is null || incomingSeq is null)
    {
      return current.Equals(incoming);
    }

    // Both collection sides are always concrete arrays or lists here (the mapped collection columns and
    // their DTO mirrors), so materializing costs nothing meaningful and avoids leaking a disposable
    // enumerator from a lazily-yielded source.
    return currentSeq.Cast<object?>().SequenceEqual(incomingSeq.Cast<object?>());
  }
}
