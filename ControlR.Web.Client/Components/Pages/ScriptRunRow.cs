using ControlR.Libraries.Api.Contracts.Dtos.ServerApi.V1.Scripts;

namespace ControlR.Web.Client.Components.Pages;

/// <summary>
/// A run as the grid sees it. The start time is offered as a local <see cref="DateTime"/> because
/// MudBlazor has no filter definition for <see cref="DateTimeOffset"/>, so that column would otherwise
/// open an empty operator list. The filter name is translated back to the run's own property before the
/// request leaves the browser.
/// </summary>
public record ScriptRunRow(ScriptRunDto Run)
{
  public DateTime StartedLocal => Run.StartedAt.ToLocalTime().DateTime;
}
