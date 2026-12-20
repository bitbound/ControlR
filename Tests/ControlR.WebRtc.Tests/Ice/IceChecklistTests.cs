using System.Net;
using ControlR.WebRtc.Ice;

namespace ControlR.WebRtc.Tests.Ice;

public class IceChecklistTests
{
  [OptInFact("ControlR_RunWebRtcTests")]
  public void AddPair_WhenAnEqualPairIsListed_KeepsTheStoredInstance()
  {
    var checklist = new IceChecklist();
    var stored = Add(checklist, Pair(Host(2130706431, "10.0.0.1", 40000), "10.0.0.2"));
    var equalButDistinct = Pair(Host(2130706431, "10.0.0.1", 40000), "10.0.0.2");

    Assert.Same(stored, Add(checklist, equalButDistinct));
    Assert.Single(checklist.Pairs);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void AddPair_WhenTheNewPairIsPrunedByTheCap_ReturnsNull()
  {
    var checklist = new IceChecklist(pairCountLimit: 1);
    var kept = Add(checklist, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.2"));

    Assert.Null(checklist.AddPair(Pair(Host(100, "10.0.0.1", 40002), "10.0.0.3")));
    Assert.Single(checklist.Pairs);
    Assert.Same(kept, checklist.Pairs[0]);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void AddValidPair_WhenAnEqualPairIsListed_KeepsTheFirstInstance()
  {
    var checklist = new IceChecklist();
    var stored = checklist.AddValidPair(Pair(Host(2130706431, "10.0.0.1", 40000), "10.0.0.2"));

    Assert.Same(stored, checklist.AddValidPair(Pair(Host(2130706431, "10.0.0.1", 40000), "10.0.0.2")));
    Assert.False(stored.Nominated);
    Assert.Single(checklist.ValidPairs);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void EnqueueTriggered_WhenAlreadyQueued_DoesNotDuplicateThePair()
  {
    var checklist = new IceChecklist();
    var pair = Add(checklist, Pair(Host(2130706431, "10.0.0.1", 40000), "10.0.0.2"));

    checklist.EnqueueTriggered(pair);
    checklist.EnqueueTriggered(Pair(Host(2130706431, "10.0.0.1", 40000), "10.0.0.2"));

    Assert.Equal(pair, checklist.TakeNextCheck());
    Assert.Null(checklist.TakeNextCheck());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void FormPairs_AppliesThePairCountLimitToTheHighestPriorities()
  {
    var local = new[] { Host(300, "10.0.0.1", 40001), Host(200, "10.0.0.1", 40002), Host(100, "10.0.0.1", 40003) };

    var pairs = IceChecklist.FormPairs(local, [Host(1694498815, "10.0.0.2", 9)], IceRole.Controlling, pairCountLimit: 2);

    Assert.Equal(new uint[] { 300, 200 }, pairs.Select(pair => pair.Local.Priority).ToArray());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void FormPairs_PairsLinkLocalCandidatesOnlyWithLinkLocalCandidates()
  {
    var local = new[] { Host(2130706431, "fe80::1", 40001) };
    var remote = new[] { Host(1694498815, "2001:db8::2", 10), Host(1694498814, "fe80::2", 11) };

    var pairs = IceChecklist.FormPairs(local, remote, IceRole.Controlling);

    var pair = Assert.Single(pairs);
    Assert.Equal(new IPEndPoint(IPAddress.Parse("fe80::2"), 11), pair.Remote.EndPoint);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void FormPairs_PairsOnlyWithinComponentAndAddressFamily()
  {
    var local = new[]
    {
      Host(2130706431, "10.0.0.1", 40001),
      Host(2130706430, "10.0.0.1", 40002, componentId: 2),
      Host(2130706429, "fe80::1", 40003),
    };
    var remote = new[] { Host(1694498815, "10.0.0.2", 9), Host(1694498814, "2001:db8::2", 10) };

    var pairs = IceChecklist.FormPairs(local, remote, IceRole.Controlling);

    var localPair = Assert.Single(pairs);
    Assert.Equal(new IPEndPoint(IPAddress.Parse("10.0.0.1"), 40001), localPair.Local.EndPoint);
    Assert.Equal(new IPEndPoint(IPAddress.Parse("10.0.0.2"), 9), localPair.Remote.EndPoint);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void FormPairs_PruneKeepsTheHigherPriorityOfPairsSharingBaseAndRemote()
  {
    // RFC 8445 section 6.1.2.4: the srflx candidate checks from the same base as the host
    // candidate, so the pair through the srflx candidate is redundant with the host pair and the
    // lower pair priority is dropped.
    var local = new[] { Host(2130706431, "10.0.0.1", 40000), ServerReflexive("203.0.113.9", 50000, "10.0.0.1", 40000) };

    var pairs = IceChecklist.FormPairs(local, [Host(1694498815, "10.0.0.2", 9)], IceRole.Controlling);

    var pair = Assert.Single(pairs);
    Assert.Equal(IceCandidateType.Host, pair.Local.Type);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void FormPairs_ReturnsThePairsInDescendingPriorityOrder()
  {
    var local = new[] { Host(100, "10.0.0.1", 40001), Host(300, "10.0.0.1", 40002), Host(200, "10.0.0.1", 40003) };

    var pairs = IceChecklist.FormPairs(local, [Host(1694498815, "10.0.0.2", 9)], IceRole.Controlling);

    Assert.Equal(new uint[] { 300, 200, 100 }, pairs.Select(pair => pair.Local.Priority).ToArray());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void PruneComponent_WhenOnePairIsNominated_RemovesTheOthersAndTheirQueuedChecks()
  {
    var checklist = new IceChecklist();
    var nominated = Add(checklist, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.2"));
    var doomed = Add(checklist, Pair(Host(200, "10.0.0.1", 40002), "10.0.0.3"));
    var otherComponent = Add(checklist, Pair(Host(300, "10.0.0.1", 40001, componentId: 2), "10.0.0.2", componentId: 2));
    nominated.State = IceCandidatePairState.Succeeded;
    otherComponent.State = IceCandidatePairState.Succeeded;
    checklist.EnqueueTriggered(doomed);

    var removed = checklist.PruneComponent(1, nominated);

    Assert.Same(doomed, Assert.Single(removed));
    Assert.DoesNotContain(doomed, checklist.Pairs);
    Assert.Contains(nominated, checklist.Pairs);
    Assert.Contains(otherComponent, checklist.Pairs);
    Assert.Null(checklist.TakeNextCheck());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void SetInitialPairStates_WhenATrickledPairIsBelowATopmostPairWithoutASucceededOne_StaysFrozen()
  {
    // RFC 8838 section 12 rule 3.
    var previous = new IceChecklist();
    Add(previous, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.2"));
    var fresh = new IceChecklist();
    Add(fresh, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.2")).State = IceCandidatePairState.Waiting;
    var trickled = Add(fresh, Pair(Host(200, "10.0.0.1", 40002), "10.0.0.9"));

    fresh.SetInitialPairStates(previous);

    Assert.Equal(IceCandidatePairState.Frozen, trickled.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void SetInitialPairStates_WhenATrickledPairJoinsAFoundationWithASucceededPair_StartsItWaiting()
  {
    // RFC 8838 section 12 rule 2, which leaves a carried pair's state alone.
    var previous = new IceChecklist();
    var carried = Add(previous, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.2"));
    var fresh = new IceChecklist();
    Add(fresh, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.2")).State = IceCandidatePairState.Succeeded;
    var trickled = Add(fresh, Pair(Host(200, "10.0.0.1", 40002), "10.0.0.9"));

    fresh.SetInitialPairStates(previous);

    Assert.Equal(IceCandidatePairState.Succeeded, fresh.Pairs.Single(pair => pair.Equals(carried)).State);
    Assert.Equal(IceCandidatePairState.Waiting, trickled.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void SetInitialPairStates_WhenATrickledPairOutranksItsFoundation_StartsItWaiting()
  {
    // RFC 8838 section 12 rule 1 makes the new topmost pair of a column Waiting.
    var previous = new IceChecklist();
    Add(previous, Pair(Host(200, "10.0.0.1", 40002), "10.0.0.2"));
    var fresh = new IceChecklist();
    Add(fresh, Pair(Host(200, "10.0.0.1", 40002), "10.0.0.2")).State = IceCandidatePairState.Failed;
    var trickled = Add(fresh, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.9"));

    fresh.SetInitialPairStates(previous);

    Assert.Equal(IceCandidatePairState.Waiting, trickled.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void SetInitialPairStates_WhenTheChecklistIsFirstFormed_StartsTheTopmostPairOfEachFoundationWaiting()
  {
    // RFC 8445 section 6.1.2.6 unfreezes the topmost pair of each foundation and leaves the rest Frozen.
    var checklist = new IceChecklist();
    var top = Add(checklist, Pair(Host(300, "10.0.0.1", 40001, foundation: "f1"), "10.0.0.2"));
    var lower = Add(checklist, Pair(Host(200, "10.0.0.1", 40002, foundation: "f1"), "10.0.0.3"));
    var otherTop = Add(checklist, Pair(Host(250, "10.0.0.1", 40003, foundation: "f2"), "10.0.0.4"));

    checklist.SetInitialPairStates(new IceChecklist());

    Assert.Equal(IceCandidatePairState.Waiting, top.State);
    Assert.Equal(IceCandidatePairState.Frozen, lower.State);
    Assert.Equal(IceCandidatePairState.Waiting, otherTop.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TakeNextCheck_FallsThroughTheFoundationsAndEndsEmpty()
  {
    var checklist = new IceChecklist();
    var first = Add(checklist, Pair(Host(300, "10.0.0.1", 40001, foundation: "f1"), "10.0.0.2"));
    var second = Add(checklist, Pair(Host(200, "10.0.0.1", 40002, foundation: "f2"), "10.0.0.2"));

    first.State = IceCandidatePairState.Waiting;

    Assert.Equal(first, checklist.TakeNextCheck());
    Assert.Equal(second, checklist.TakeNextCheck());
    Assert.Null(checklist.TakeNextCheck());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TakeNextCheck_KeepsFoundationsFrozenWhileTheFoundationHasWorkInFlight()
  {
    var checklist = new IceChecklist();
    var inFoundationOne = Add(checklist, Pair(Host(300, "10.0.0.1", 40001, foundation: "f1"), "10.0.0.2"));
    var alsoFoundationOne = Add(checklist, Pair(Host(250, "10.0.0.1", 40002, foundation: "f1"), "10.0.0.3"));
    var otherFoundation = Add(checklist, Pair(Host(200, "10.0.0.4", 40003, foundation: "f2"), "10.0.0.2"));
    inFoundationOne.State = IceCandidatePairState.Waiting;

    Assert.Equal(inFoundationOne, checklist.TakeNextCheck());
    Assert.Equal(otherFoundation, checklist.TakeNextCheck());
    Assert.Equal(IceCandidatePairState.Frozen, alsoFoundationOne.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TakeNextCheck_PicksTheTriggeredPairBeforeTheHighestPriorityWaitingPair()
  {
    var checklist = new IceChecklist();
    var high = Add(checklist, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.2"));
    var triggered = Add(checklist, Pair(Host(100, "10.0.0.1", 40002), "10.0.0.2"));
    high.State = IceCandidatePairState.Waiting;

    checklist.EnqueueTriggered(triggered);

    Assert.Equal(triggered, checklist.TakeNextCheck());
    Assert.Equal(IceCandidatePairState.InProgress, triggered.State);
    Assert.Equal(high, checklist.TakeNextCheck());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void TakeNextCheck_WhenPrioritiesTie_PicksTheLowerComponentId()
  {
    var checklist = new IceChecklist();
    // The higher component id is added first so the tie-break, not the stable sort's insertion
    // order, decides the outcome. RFC 8445 section 6.1.4.2 step 3.
    var secondComponent = Add(checklist, Pair(Host(300, "10.0.0.1", 40001, componentId: 2), "10.0.0.2", componentId: 2));
    var firstComponent = Add(checklist, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.2", componentId: 1));
    firstComponent.State = IceCandidatePairState.Waiting;
    secondComponent.State = IceCandidatePairState.Waiting;

    Assert.Equal(firstComponent, checklist.TakeNextCheck());
    Assert.Equal(secondComponent, checklist.TakeNextCheck());
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void UnfreezeFoundation_MovesOnlyTheSameFoundationFromFrozenToWaiting()
  {
    var checklist = new IceChecklist();
    var same = Add(checklist, Pair(Host(300, "10.0.0.1", 40002, foundation: "f1"), "10.0.0.3"));
    var other = Add(checklist, Pair(Host(200, "10.0.0.1", 40003, foundation: "f2"), "10.0.0.2"));

    checklist.UnfreezeFoundation("f1|remotef");

    Assert.Equal(IceCandidatePairState.Waiting, same.State);
    Assert.Equal(IceCandidatePairState.Frozen, other.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void UpdateState_WhenEveryComponentHasANominatedValidPair_Completes()
  {
    var checklist = new IceChecklist();
    var pair = Add(checklist, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.2"));
    checklist.AddValidPair(pair).Nominated = true;

    checklist.UpdateState();

    Assert.Equal(IceChecklistState.Completed, checklist.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void UpdateState_WhenPairsAreTerminalWithoutAValidPairForAComponent_Fails()
  {
    var checklist = new IceChecklist();
    var pair = Add(checklist, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.2"));
    pair.State = IceCandidatePairState.Failed;

    checklist.UpdateState();

    Assert.Equal(IceChecklistState.Failed, checklist.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void UpdateState_WhenValidPairIsNotNominated_StaysRunning()
  {
    var checklist = new IceChecklist();
    var pair = Add(checklist, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.2"));
    checklist.AddValidPair(pair);
    pair.State = IceCandidatePairState.Succeeded;

    checklist.UpdateState();

    Assert.Equal(IceChecklistState.Running, checklist.State);
  }

  [OptInFact("ControlR_RunWebRtcTests")]
  public void UpdateState_WhileAnyPairHasChecksRemaining_StaysRunning()
  {
    var checklist = new IceChecklist();
    var failed = Add(checklist, Pair(Host(300, "10.0.0.1", 40001), "10.0.0.2"));
    Add(checklist, Pair(Host(200, "10.0.0.1", 40002), "10.0.0.2"));
    failed.State = IceCandidatePairState.Failed;

    checklist.UpdateState();

    Assert.Equal(IceChecklistState.Running, checklist.State);
  }

  private static IceCandidatePair Add(IceChecklist checklist, IceCandidatePair pair)
  {
    return checklist.AddPair(pair) ?? throw new InvalidOperationException("The pair was expected to survive the cap.");
  }

  private static IceCandidate Host(uint priority, string address, int port, int componentId = 1, string foundation = "localf")
  {
    return new IceCandidate
    {
      Foundation = foundation,
      Priority = priority,
      Address = IPAddress.Parse(address),
      Port = port,
      Type = IceCandidateType.Host,
      ComponentId = componentId,
    };
  }

  private static IceCandidatePair Pair(IceCandidate local, string remoteAddress, int componentId = 1)
  {
    var remote = new IceCandidate
    {
      Foundation = "remotef",
      Priority = 1694498815,
      Address = IPAddress.Parse(remoteAddress),
      Port = 9 + componentId,
      Type = IceCandidateType.Host,
      ComponentId = componentId,
    };
    return new IceCandidatePair(local, remote, IceRole.Controlling);
  }

  private static IceCandidate ServerReflexive(string address, int port, string baseAddress, int basePort)
  {
    return new IceCandidate
    {
      Foundation = "srflxf",
      Priority = IceCandidate.ComputePriority(IceCandidateType.ServerReflexive, 65535, 1),
      Address = IPAddress.Parse(address),
      Port = port,
      Type = IceCandidateType.ServerReflexive,
      RelatedAddress = IPAddress.Parse(baseAddress),
      RelatedPort = basePort,
    };
  }
}
