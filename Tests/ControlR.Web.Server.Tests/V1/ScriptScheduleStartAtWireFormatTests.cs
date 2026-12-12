using System.Text.Json;
using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

namespace ControlR.Web.Server.Tests.V1;

/// <summary>
/// A schedule's StartAt is a wall clock in its own TimeZoneId. The server accepts and emits it with no
/// offset, and a value that carries one arrives in a Kind the V1 controller refuses.
/// </summary>
public class ScriptScheduleStartAtWireFormatTests
{
  private const string ScriptId = "11111111-1111-1111-1111-111111111111";

  [Fact]
  public void StartAt_SerializesWithoutZOrOffset()
  {
    var request = new ScriptScheduleCreateRequestDto(
      Name: "Nightly",
      ScriptId: Guid.Parse(ScriptId),
      RepeatInterval: ScriptRepeatInterval.Daily,
      StartAt: new DateTime(2026, 1, 1, 9, 30, 0),
      TimeZoneId: "America/Los_Angeles",
      IsEnabled: true,
      Targets: []);

    var json = JsonSerializer.Serialize(request, JsonSerializerOptions.Web);

    Assert.Contains("\"startAt\":\"2026-01-01T09:30:00\"", json);
    Assert.DoesNotContain("2026-01-01T09:30:00Z", json);
  }

  [Fact]
  public void StartAt_WithANumericOffset_BindsAsSomethingTheControllerRefuses()
  {
    var request = DeserializeWithStartAt("2026-01-01T09:30:00+02:00");

    Assert.NotEqual(DateTimeKind.Unspecified, request.StartAt.Kind);
  }

  [Fact]
  public void StartAt_WithAZSuffix_BindsAsSomethingTheControllerRefuses()
  {
    var request = DeserializeWithStartAt("2026-01-01T09:30:00Z");

    Assert.NotEqual(DateTimeKind.Unspecified, request.StartAt.Kind);
  }

  [Fact]
  public void StartAt_WithoutAnOffset_BindsAsAnUnspecifiedWallClock()
  {
    var request = DeserializeWithStartAt("2026-01-01T09:30:00");

    Assert.Equal(DateTimeKind.Unspecified, request.StartAt.Kind);
    Assert.Equal(new DateTime(2026, 1, 1, 9, 30, 0), request.StartAt);
  }

  private static ScriptScheduleCreateRequestDto DeserializeWithStartAt(string startAt)
  {
    var json = $$"""
      {
        "name": "Nightly",
        "scriptId": "{{ScriptId}}",
        "repeatInterval": 1,
        "startAt": "{{startAt}}",
        "timeZoneId": "America/Los_Angeles",
        "isEnabled": true,
        "targets": []
      }
      """;
    return JsonSerializer.Deserialize<ScriptScheduleCreateRequestDto>(json, JsonSerializerOptions.Web)!;
  }
}
