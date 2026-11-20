using Microsoft.Extensions.Logging;
using Xunit;

namespace ControlR.Libraries.TestingUtilities;

public class XunitLogger<T>(ITestOutputHelper testOutput) : XunitLogger(testOutput, typeof(T).Name), ILogger<T>
{
}
