
namespace ControlR.Benchmarks.RemoteControl;

public class Program
{
  public static void Main()
  {
    BandwidthComparison.Run();

    Console.WriteLine();

    ChangedAreasBenchmark.Run();

    Console.WriteLine();

    EncodeSpeedBenchmark.Run();
  }
}
