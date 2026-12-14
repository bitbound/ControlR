namespace ControlR.Libraries.Analyzers.Tests;

public class RequestOriginAnalyzerTests
{
  [Fact]
  public async Task Analyze_WhenSourceBuildsUrlsFromConfiguration_ReportsNothing()
  {
    const string source = """
      using System;
      using Microsoft.AspNetCore.Http;

      class Probe
      {
        Uri M(HttpRequest request, string baseUrl)
        {
          var accept = request.Headers["Accept"];
          var path = request.Path;
          return new Uri(new Uri(baseUrl + accept.ToString() + path.Value), "/");
        }
      }
      """;

    var diagnostics = await AnalyzerHarness.GetDiagnosticsAsync(new RequestOriginAnalyzer(), source);

    Assert.Empty(AnalyzerHarness.FlaggedLines(diagnostics));
  }

  [Fact]
  public async Task Analyze_WhenSourceDerivesAnOriginFromTheRequest_ReportsEveryRead()
  {
    const string source = """
      using System;
      using Microsoft.AspNetCore.Components;
      using Microsoft.AspNetCore.Http;
      using Microsoft.AspNetCore.Http.Extensions;
      using Microsoft.AspNetCore.Routing;
      using Microsoft.Net.Http.Headers;

      class Probe
      {
        void M(HttpRequest request, HttpContext context, NavigationManager nav, LinkGenerator linker, string key)
        {
          _ = request.Scheme;
          _ = request.Host;
          _ = request.Headers["Host"];
          _ = request.Headers[HeaderNames.Host];
          _ = request.Headers.Host;
          _ = request.GetDisplayUrl();
          _ = request.GetEncodedUrl();
          _ = UriHelper.GetDisplayUrl(request);
          _ = linker.GetUriByName(context, "probe", null);
          _ = linker.GetUriByName(null, "probe", null);
          _ = nav.BaseUri;
          _ = nav.ToAbsoluteUri("/x");
          _ = request.Headers[key];
        }
      }
      """;

    var diagnostics = await AnalyzerHarness.GetDiagnosticsAsync(new RequestOriginAnalyzer(), source);

    Assert.Equal([12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23], AnalyzerHarness.FlaggedLines(diagnostics));
    Assert.All(diagnostics, diagnostic => Assert.Equal("CR0002", diagnostic.Id));
  }
}
