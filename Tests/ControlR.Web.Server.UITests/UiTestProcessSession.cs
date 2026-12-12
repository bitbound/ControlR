using System.Collections.Concurrent;
using System.Diagnostics;

namespace ControlR.Web.Server.UITests;

internal sealed record UiTestProcessSession(
  string Name,
  Process Process,
  ConcurrentQueue<string> OutputLog);
