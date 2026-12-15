using ControlR.Libraries.Shared.Helpers;

namespace ControlR.Libraries.Shared.Tests;

/// <summary>
/// Golden values pin the hash algorithm, the big-endian seed layout and the 16-byte truncation.
/// Changing any of the three silently rewrites every derived id, including persisted device ids.
/// </summary>
public class DeterministicGuidTests
{
  [Fact]
  public void Create_IntAndSameTextString_ReturnDifferentGuids()
  {
    Assert.NotEqual(DeterministicGuid.Create(5), DeterministicGuid.Create("5"));
  }

  [Fact]
  public void Create_Int_ReturnsKnownGuid()
  {
    Assert.Equal(Guid.Parse("f28a1f22-2a37-0695-4f2e-f7d7712216a9"), DeterministicGuid.Create(5));
    Assert.Equal(Guid.Parse("da9e0e86-99f3-bf5d-a494-0dc2fc5fba91"), DeterministicGuid.Create(1001));
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  public void Create_NullOrEmptyString_ThrowsArgumentNullException(string? value)
  {
    Assert.Throws<ArgumentNullException>(() => DeterministicGuid.Create(value!));
  }

  [Fact]
  public void Create_String_ReturnsKnownGuid()
  {
    Assert.Equal(Guid.Parse("7d122def-7be3-2b94-aad0-6145e54b0c61"), DeterministicGuid.Create("5"));
    Assert.Equal(Guid.Parse("3fb0e6e3-fb29-35c7-b34b-6b3cc7bbd1f3"), DeterministicGuid.Create("device.read"));
  }
}
