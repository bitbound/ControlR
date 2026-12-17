using System.Reflection;
using ControlR.WebRtc.Ice;

namespace ControlR.WebRtc.Tests.Ice;

// Reports what the agents were doing when ICE failed to conclude, for a test's failure message.
internal static class IceAgentDiagnostics
{
  public static string Describe(IceAgent agent)
  {
    var checklist = typeof(IceAgent).GetField("_checklist", BindingFlags.Instance | BindingFlags.NonPublic)!
        .GetValue(agent)!;
    var pairs = (IReadOnlyList<IceCandidatePair>)checklist.GetType().GetProperty("Pairs")!.GetValue(checklist)!;
    var described = string.Join(", ", pairs.Select(pair => $"{pair.Local.Address}:{pair.Local.Port}->{pair.Remote.Address}:{pair.Remote.Port} {pair.State}"));
    return $"state {agent.ChecklistState}, role {agent.Role}, local {agent.LocalCandidates.Count}, remote {agent.RemoteCandidates.Count}, valid {agent.ValidPairs.Count}, selected {agent.SelectedPair is not null}, pairs [{described}]";
  }

  public static async Task WaitForConclusionAsync(IceAgent offerer, IceAgent answerer, CancellationToken cancellationToken)
  {
    try
    {
      await offerer.Completion.WaitAsync(cancellationToken);
      await answerer.Completion.WaitAsync(cancellationToken);
    }
    catch (OperationCanceledException exception)
    {
      Assert.Fail($"ICE did not conclude before the deadline. Offerer: {Describe(offerer)}. Answerer: {Describe(answerer)}. Exception: {exception}");
    }
  }
}
