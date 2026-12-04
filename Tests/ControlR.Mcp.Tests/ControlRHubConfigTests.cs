namespace ControlR.Mcp.Tests;

[Collection(EnvironmentSensitiveCollection.Name)]
public class ControlRHubConfigTests
{
  [Fact]
  public void TryCreate_AcceptsHttpAndHttpsAndTrimsSurroundingWhitespace()
  {
    using var env = new EnvironmentScope(baseUrl: "  http://hub.example.com  ", pat: "  token  ");

    Assert.True(ControlRHubConfig.TryCreate(out var config, out var error));
    Assert.Equal("http://hub.example.com/", config!.BaseUrl.ToString());
    Assert.Equal("token", config.PersonalAccessToken);

    using var secureEnv = new EnvironmentScope(baseUrl: "  https://hub.example.com  ", pat: "token");

    Assert.True(ControlRHubConfig.TryCreate(out var secureConfig, out _));
    Assert.Equal("https://hub.example.com/", secureConfig!.BaseUrl.ToString());
  }

  [Fact]
  public void TryCreate_NeverRepeatsTheCredentialInItsFailureText()
  {
    using var env = new EnvironmentScope(baseUrl: "not a url", pat: "super-secret-token");

    Assert.False(ControlRHubConfig.TryCreate(out var config, out var error));
    Assert.Null(config);
    Assert.DoesNotContain("super-secret-token", error);
  }

  [Fact]
  public void TryCreate_ParsesTheTenantIdFromTheEnvironment()
  {
    using var env = new EnvironmentScope(
      baseUrl: "https://hub.example.com",
      pat: "token",
      tenantId: $"  {HubTestHost.TenantId.ToUpperInvariant()}  ");

    Assert.True(ControlRHubConfig.TryCreate(out var config, out var error));
    Assert.Equal(Guid.Parse(HubTestHost.TenantId), config!.TenantId);
  }

  [Theory]
  [InlineData("not-a-url")]
  [InlineData("ftp://hub.example.com")]
  [InlineData("/relative/path")]
  public void TryCreate_RejectsANonHttpAbsoluteUrl(string value)
  {
    using var env = new EnvironmentScope(baseUrl: value, pat: "token");

    Assert.False(ControlRHubConfig.TryCreate(out var config, out var error));
    Assert.Null(config);
    Assert.Contains("CONTROLR_BASE_URL", error);
  }

  [Theory]
  [InlineData("not-a-guid")]
  [InlineData("00000000-0000-0000-0000-000000000000")]
  public void TryCreate_RejectsATenantIdTheHubWouldRefuse(string value)
  {
    using var env = new EnvironmentScope(
      baseUrl: "https://hub.example.com",
      pat: "token",
      tenantId: value);

    Assert.False(ControlRHubConfig.TryCreate(out var config, out var error));
    Assert.Null(config);
    Assert.Contains("CONTROLR_TENANT_ID", error);
  }

  [Fact]
  public void TryCreate_RejectsAUrlWithAPathBase()
  {
    using var env = new EnvironmentScope(baseUrl: "https://hub.example.com/controlr", pat: "token");

    Assert.False(ControlRHubConfig.TryCreate(out var config, out var error));
    Assert.Null(config);
    Assert.Contains("CONTROLR_BASE_URL", error);
  }

  [Fact]
  public void TryCreate_TreatsWhitespaceAsMissing()
  {
    using var env = new EnvironmentScope(baseUrl: "   ", pat: "\t");

    Assert.False(ControlRHubConfig.TryCreate(out var config, out var error));
    Assert.Null(config);
    Assert.Contains("CONTROLR_BASE_URL", error);
  }

  [Fact]
  public void TryCreate_WhenBaseUrlMissing_NamesOnlyThatVariable()
  {
    using var env = new EnvironmentScope(pat: "a-secret-value");

    Assert.False(ControlRHubConfig.TryCreate(out var config, out var error));
    Assert.Null(config);
    Assert.Contains("CONTROLR_BASE_URL", error);
    Assert.DoesNotContain("CONTROLR_PAT", error);
    Assert.DoesNotContain("CONTROLR_TENANT_ID", error);
  }

  [Fact]
  public void TryCreate_WhenEveryVariableIsMissing_NamesAllThree()
  {
    using var env = new EnvironmentScope(tenantId: null);

    Assert.False(ControlRHubConfig.TryCreate(out var config, out var error));
    Assert.Null(config);
    Assert.Contains("CONTROLR_BASE_URL", error);
    Assert.Contains("CONTROLR_PAT", error);
    Assert.Contains("CONTROLR_TENANT_ID", error);
  }

  [Fact]
  public void TryCreate_WhenPatMissing_NamesOnlyThatVariable()
  {
    using var env = new EnvironmentScope(baseUrl: "https://hub.example.com");

    Assert.False(ControlRHubConfig.TryCreate(out var config, out var error));
    Assert.Null(config);
    Assert.Contains("CONTROLR_PAT", error);
    Assert.DoesNotContain("CONTROLR_BASE_URL", error);
    Assert.DoesNotContain("CONTROLR_TENANT_ID", error);
  }

  [Fact]
  public void TryCreate_WhenTenantIdMissing_NamesOnlyThatVariable()
  {
    using var env = new EnvironmentScope(
      baseUrl: "https://hub.example.com",
      pat: "token",
      tenantId: null);

    Assert.False(ControlRHubConfig.TryCreate(out var config, out var error));
    Assert.Null(config);
    Assert.Contains("CONTROLR_TENANT_ID", error);
    Assert.DoesNotContain("CONTROLR_BASE_URL", error);
    Assert.DoesNotContain("CONTROLR_PAT", error);
  }

  [Fact]
  public void TryCreate_WhenTheBaseUrlIsPlainHttpOnARemoteHost_StillAcceptsButWarnsOnStderr()
  {
    using var env = new EnvironmentScope(baseUrl: "http://hub.example.com", pat: "token");
    var originalError = Console.Error;
    using var capture = new StringWriter();
    Console.SetError(capture);
    try
    {
      Assert.True(ControlRHubConfig.TryCreate(out var config, out _));
      Assert.Equal("http://hub.example.com/", config!.BaseUrl.ToString());
    }
    finally
    {
      Console.SetError(originalError);
    }

    Assert.Contains("unencrypted", capture.ToString());
  }

  [Fact]
  public void TryCreate_WhenTheBaseUrlIsPlainHttpOnLoopback_DoesNotWarn()
  {
    using var env = new EnvironmentScope(baseUrl: "http://localhost:9000", pat: "token");
    var originalError = Console.Error;
    using var capture = new StringWriter();
    Console.SetError(capture);
    try
    {
      Assert.True(ControlRHubConfig.TryCreate(out var config, out _));
      Assert.NotNull(config);
    }
    finally
    {
      Console.SetError(originalError);
    }

    Assert.Equal(string.Empty, capture.ToString());
  }
}
